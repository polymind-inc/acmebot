using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using Acmebot.App.Options;

namespace Acmebot.App.Providers;

public class EasyDnsProvider : IDnsProvider
{
    private readonly EasyDnsClient _easyDnsClient;

    public EasyDnsProvider(EasyDnsOptions options)
        : this(options, new HttpClientHandler(), TimeProvider.System, null)
    {
    }

    internal EasyDnsProvider(EasyDnsOptions options, HttpMessageHandler handler, TimeProvider timeProvider, Func<TimeSpan, CancellationToken, Task>? delay)
    {
        _easyDnsClient = new EasyDnsClient(options.ApiToken, options.ApiKey, new RateLimitHandler(handler, timeProvider, delay));
    }

    public string Name => "EasyDNS";

    public TimeSpan PropagationDelay => TimeSpan.FromSeconds(60);

    public async Task<IReadOnlyList<DnsZone>> ListZonesAsync(CancellationToken cancellationToken = default)
    {
        var domains = await _easyDnsClient.ListDomainsAsync(cancellationToken);

        return domains.Select(x => new DnsZone { Id = x, Name = x }).ToArray();
    }

    public async Task CreateTxtRecordAsync(DnsZone zone, string relativeRecordName, string[] values, CancellationToken cancellationToken = default)
    {
        foreach (var value in values)
        {
            var record = new RecordParam
            {
                Domain = zone.Name,
                Host = relativeRecordName,
                Type = "TXT",
                Ttl = 60,
                RData = value
            };

            await _easyDnsClient.CreateRecordAsync(zone.Name, record, cancellationToken);
        }
    }

    public async Task DeleteTxtRecordAsync(DnsZone zone, string relativeRecordName, CancellationToken cancellationToken = default)
    {
        var records = await _easyDnsClient.SearchRecordsAsync(zone.Name, relativeRecordName, cancellationToken);

        // Search also returns records whose name or value contains the search term, so only exact matches are deleted.
        var recordsToDelete = records.Where(x =>
            string.Equals(x.Host, relativeRecordName, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.Type, "TXT", StringComparison.OrdinalIgnoreCase));

        foreach (var record in recordsToDelete)
        {
            try
            {
                await _easyDnsClient.DeleteRecordAsync(zone.Name, record.Id, cancellationToken);
            }
            catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NotAcceptable)
            {
                if (ex.StatusCode == HttpStatusCode.NotAcceptable)
                {
                    var remainingRecords = await _easyDnsClient.SearchRecordsAsync(zone.Name, relativeRecordName, cancellationToken);

                    if (remainingRecords.Any(x => x.Id == record.Id))
                    {
                        throw;
                    }
                }
            }
        }
    }

    private class EasyDnsClient
    {
        // Each page costs a request against the easyDNS rate limits, so the number of pages is bounded.
        private const int MaxRecordPages = 50;

        // easyDNS returns up to 1000 records per page by default and reports its page size in "max".
        private const int DefaultRecordPageSize = 1000;

        public EasyDnsClient(string apiToken, string apiKey, HttpMessageHandler handler)
        {
            _httpClient = DnsProviderHttpClient.Create("https://rest.easydns.net/", handler);

            var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{apiToken}:{apiKey}"));

            _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        }

        private readonly HttpClient _httpClient;

        private string? _user;

        public async Task<IReadOnlyList<string>> ListDomainsAsync(CancellationToken cancellationToken = default)
        {
            var user = await GetUserAsync(cancellationToken);

            var domainResponse = await _httpClient.GetFromJsonAsync<DataResponse>($"domains/list/{Uri.EscapeDataString(user)}", cancellationToken);

            return ParseDomainNames(domainResponse?.Data);
        }

        private async Task<string> GetUserAsync(CancellationToken cancellationToken)
        {
            // The user behind the API credentials does not change, so it is resolved once to save requests.
            if (_user is not null)
            {
                return _user;
            }

            var userResponse = await _httpClient.GetFromJsonAsync<UserInfoResponse>("user", cancellationToken);
            var user = userResponse?.Data?.User;

            if (string.IsNullOrEmpty(user))
            {
                throw new InvalidOperationException("easyDNS did not return the user associated with the API credentials.");
            }

            _user = user;

            return user;
        }

        public async Task<IReadOnlyList<Record>> SearchRecordsAsync(string zone, string recordName, CancellationToken cancellationToken = default)
        {
            var searchPath = $"zones/records/all/{zone}/search/{Uri.EscapeDataString(recordName)}";
            var records = new List<Record>();
            var start = 0;
            var pageSize = DefaultRecordPageSize;

            for (var page = 0; page < MaxRecordPages; page++)
            {
                var path = page == 0 ? searchPath : $"{searchPath}?start={start}&max={pageSize}";

                var response = await _httpClient.GetFromJsonAsync<DataResponse>(path, cancellationToken);

                var pageRecords = ParseRecords(response?.Data);

                records.AddRange(pageRecords);

                if (response?.Total is not { } total || records.Count >= total)
                {
                    return records;
                }

                var count = response.Count is > 0 ? response.Count.Value : pageRecords.Count;

                if (count <= 0)
                {
                    throw new InvalidOperationException($"Paging through easyDNS search results for '{recordName}' in '{zone}' made no progress at offset {start}.");
                }

                start = (response.Start ?? start) + count;

                // Request later pages with the page size easyDNS used for the first page, so each page costs one request.
                if (page == 0 && response.Max is > 0)
                {
                    pageSize = response.Max.Value;
                }
            }

            throw new InvalidOperationException($"easyDNS search results for '{recordName}' in '{zone}' exceeded {MaxRecordPages} pages.");
        }

        public async Task DeleteRecordAsync(string zone, long recordId, CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.DeleteAsync($"zones/records/{zone}/{recordId}", cancellationToken);

            response.EnsureSuccessStatusCode();
        }

        public async Task CreateRecordAsync(string zone, RecordParam record, CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.PutAsJsonAsync($"zones/records/add/{zone}/{record.Type}", record, cancellationToken);

            response.EnsureSuccessStatusCode();
        }

        private static IReadOnlyList<string> ParseDomainNames(JsonElement? data)
        {
            if (data is not { ValueKind: JsonValueKind.Object } value)
            {
                return [];
            }

            var names = new List<string>();

            // The documented format lists domains in an "index" array. The API has also been observed to return
            // each domain as a numerically keyed sibling of the "user" property, so both formats are accepted.
            if (value.TryGetProperty("index", out var index))
            {
                AddDomainNames(index, names);
            }
            else
            {
                foreach (var property in value.EnumerateObject())
                {
                    if (property.Name != "user")
                    {
                        AddDomainNames(property.Value, names);
                    }
                }
            }

            return names.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        private static void AddDomainNames(JsonElement element, List<string> names)
        {
            if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray())
                {
                    AddDomainNames(item, names);
                }
            }
            else if (element.ValueKind == JsonValueKind.Object &&
                     element.TryGetProperty("name", out var name) &&
                     name.ValueKind == JsonValueKind.String &&
                     !string.IsNullOrEmpty(name.GetString()))
            {
                names.Add(name.GetString()!);
            }
        }

        private static IReadOnlyList<Record> ParseRecords(JsonElement? data) => data switch
        {
            // A page can contain an array of records or, for a single record, the record object itself.
            { ValueKind: JsonValueKind.Array } array => array.Deserialize<Record[]>() ?? [],
            { ValueKind: JsonValueKind.Object } item => item.Deserialize<Record>() is { } record ? [record] : [],
            _ => []
        };
    }

    /// <summary>
    /// Keeps requests to the easyDNS API at least one second apart and retries rate-limited requests with a
    /// bounded backoff. easyDNS can report an error, including rate limiting (code 420), either as the HTTP
    /// status or as an "error" object in the body of an HTTP 200 response, so both are checked. A rejected
    /// request was not processed and is safe to send again. Other errors are raised as an
    /// <see cref="HttpRequestException"/> that includes the message returned by easyDNS.
    /// </summary>
    private sealed class RateLimitHandler(HttpMessageHandler innerHandler, TimeProvider timeProvider, Func<TimeSpan, CancellationToken, Task>? delay)
        : DelegatingHandler(innerHandler)
    {
        private const int MaxAttempts = 4;

        private static readonly TimeSpan s_minimumInterval = TimeSpan.FromMilliseconds(1100);
        private static readonly TimeSpan s_initialRetryDelay = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan s_maximumRetryDelay = TimeSpan.FromSeconds(8);

        // A Retry-After from easyDNS is honored up to this limit. A longer wait fails immediately instead of holding up the activity.
        private static readonly TimeSpan s_maximumRetryAfter = TimeSpan.FromSeconds(60);

        private readonly Lock _lock = new();
        private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? ((d, ct) => Task.Delay(d, timeProvider, ct));

        private DateTimeOffset _nextRequestAt = DateTimeOffset.MinValue;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            for (var attempt = 1; ; attempt++)
            {
                await WaitForSlotAsync(cancellationToken);

                var response = await base.SendAsync(request, cancellationToken);

                var error = await ReadErrorAsync(response, cancellationToken);

                if (error is null)
                {
                    return response;
                }

                if (!IsRateLimited(error.StatusCode))
                {
                    response.Dispose();

                    throw new HttpRequestException(error.Message, null, error.StatusCode);
                }

                var retryDelay = GetRetryDelay(response, attempt);

                response.Dispose();

                if (attempt >= MaxAttempts)
                {
                    throw new HttpRequestException(
                        $"easyDNS rejected the request with error code {(int)error.StatusCode} after {MaxAttempts} attempts. " +
                        "The API rate limit was exceeded or the credentials were rejected; check Acmebot__EasyDns__ApiToken and Acmebot__EasyDns__ApiKey. " +
                        "By default, easyDNS allows one request per second and 500 requests per day.",
                        null,
                        error.StatusCode);
                }

                if (retryDelay > s_maximumRetryAfter)
                {
                    throw new HttpRequestException(
                        $"easyDNS asked to wait {retryDelay.TotalSeconds:0} seconds before retrying, which is longer than the {s_maximumRetryAfter.TotalSeconds:0} seconds Acmebot waits. " +
                        "The API rate limit was exceeded; try again later.",
                        null,
                        error.StatusCode);
                }

                await _delay(retryDelay, cancellationToken);
            }
        }

        private Task WaitForSlotAsync(CancellationToken cancellationToken)
        {
            var now = timeProvider.GetUtcNow();
            DateTimeOffset scheduled;

            lock (_lock)
            {
                scheduled = _nextRequestAt > now ? _nextRequestAt : now;
                _nextRequestAt = scheduled + s_minimumInterval;
            }

            var wait = scheduled - now;

            return wait > TimeSpan.Zero ? _delay(wait, cancellationToken) : Task.CompletedTask;
        }

        private TimeSpan GetRetryDelay(HttpResponseMessage response, int attempt)
        {
            var retryAfter = response.Headers.RetryAfter switch
            {
                { Delta: { } delta } => delta,
                { Date: { } date } => date - timeProvider.GetUtcNow(),
                _ => (TimeSpan?)null
            };

            if (retryAfter is { } value && value > TimeSpan.Zero)
            {
                return value;
            }

            var backoff = s_initialRetryDelay * Math.Pow(2, attempt - 1);

            return backoff < s_maximumRetryDelay ? backoff : s_maximumRetryDelay;
        }

        private static bool IsRateLimited(HttpStatusCode statusCode) => (int)statusCode is 420 or 429;

        private static async Task<ApiError?> ReadErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
        {
            var mediaType = response.Content.Headers.ContentType?.MediaType;

            if (mediaType is null || !mediaType.EndsWith("json", StringComparison.OrdinalIgnoreCase))
            {
                if (response.IsSuccessStatusCode)
                {
                    // A successful response without a JSON body, such as a maintenance page, cannot be read as API data.
                    return mediaType is null
                        ? null
                        : new ApiError(response.StatusCode, $"easyDNS returned an unexpected {mediaType} response with HTTP {(int)response.StatusCode}.");
                }

                return new ApiError(response.StatusCode, string.IsNullOrEmpty(response.ReasonPhrase)
                    ? $"easyDNS returned HTTP {(int)response.StatusCode}."
                    : $"easyDNS returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).");
            }

            // Buffer the content so the caller can still read it after it has been inspected here.
            await response.Content.LoadIntoBufferAsync(cancellationToken);

            var bodyError = ReadBodyError(await response.Content.ReadAsStringAsync(cancellationToken));

            if (response.IsSuccessStatusCode)
            {
                // easyDNS can report an error in the body of an HTTP 200 response, so the code in the body is used.
                return bodyError is { } value
                    ? new ApiError(value.Code, FormatMessage(value.Code, value.Message))
                    : null;
            }

            // A failed response keeps its HTTP status code, so callers can still act on it.
            return new ApiError(response.StatusCode, FormatMessage(response.StatusCode, bodyError?.Message ?? ""));
        }

        private static (HttpStatusCode Code, string Message)? ReadBodyError(string content)
        {
            try
            {
                using var document = JsonDocument.Parse(content);
                var root = document.RootElement;

                if (root.ValueKind != JsonValueKind.Object)
                {
                    return null;
                }

                // {"error":{"code":420,"message":"..."}}
                if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object &&
                    TryGetCode(error, "code", out var code))
                {
                    return ((HttpStatusCode)code, GetMessage(error, "message"));
                }

                // {"msg":"...","status":420}
                if (TryGetCode(root, "status", out var status) && status >= 400)
                {
                    return ((HttpStatusCode)status, GetMessage(root, "msg"));
                }
            }
            catch (JsonException)
            {
                // The body is not valid JSON, so there is no error to read from it.
            }

            return null;
        }

        private static string FormatMessage(HttpStatusCode code, string message) =>
            string.IsNullOrWhiteSpace(message) ? $"easyDNS returned error {(int)code}." : $"easyDNS returned error {(int)code}: {message}";

        private static bool TryGetCode(JsonElement element, string propertyName, out int code)
        {
            code = 0;

            if (!element.TryGetProperty(propertyName, out var value))
            {
                return false;
            }

            return value.ValueKind switch
            {
                JsonValueKind.Number => value.TryGetInt32(out code),
                JsonValueKind.String => int.TryParse(value.GetString(), out code),
                _ => false
            };
        }

        private static string GetMessage(JsonElement element, string propertyName) =>
            element.TryGetProperty(propertyName, out var message) && message.ValueKind == JsonValueKind.String
                ? message.GetString() ?? ""
                : "";

        private sealed record ApiError(HttpStatusCode StatusCode, string Message);
    }

    internal class UserInfoResponse
    {
        [JsonPropertyName("data")]
        public UserInfoData? Data { get; set; }
    }

    internal class UserInfoData
    {
        [JsonPropertyName("user")]
        public string? User { get; set; }
    }

    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    internal class DataResponse
    {
        [JsonPropertyName("data")]
        public JsonElement? Data { get; set; }

        [JsonPropertyName("count")]
        public int? Count { get; set; }

        [JsonPropertyName("total")]
        public int? Total { get; set; }

        [JsonPropertyName("start")]
        public int? Start { get; set; }

        [JsonPropertyName("max")]
        public int? Max { get; set; }
    }

    internal class RecordParam
    {
        [JsonPropertyName("domain")]
        public required string Domain { get; set; }

        [JsonPropertyName("host")]
        public required string Host { get; set; }

        [JsonPropertyName("type")]
        public required string Type { get; set; }

        [JsonPropertyName("rdata")]
        public required string RData { get; set; }

        [JsonPropertyName("ttl")]
        public int Ttl { get; set; }

        [JsonPropertyName("prio")]
        public int Prio { get; set; }
    }

    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    internal class Record : RecordParam
    {
        [JsonPropertyName("id")]
        public required long Id { get; set; }
    }
}
