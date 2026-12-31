using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

using Acmebot.App.Options;

namespace Acmebot.App.Providers;

public class AcmeDnsProvider : IDnsProvider
{
    private readonly Lazy<Configuration> _configuration;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    private sealed record Configuration(IReadOnlyDictionary<string, AcmeDnsZoneOptions> Zones, AcmeDnsClient Client);

    public AcmeDnsProvider(AcmeDnsOptions options) : this(options, null)
    {
    }

    internal AcmeDnsProvider(AcmeDnsOptions options, HttpMessageHandler? handler, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        // The provider list is shared. Surface configuration errors only when this provider is used.
        _configuration = new Lazy<Configuration>(() => CreateConfiguration(options, handler));
        _delay = delay ?? Task.Delay;
        PropagationDelay = TimeSpan.FromSeconds(options.PropagationSeconds);
    }

    private static Configuration CreateConfiguration(AcmeDnsOptions options, HttpMessageHandler? handler)
    {
        ValidateSettings(options);

        var idnMapping = new IdnMapping();
        var normalizedZones = options.Zones.Select(x => new { Name = idnMapping.GetAscii(x.Name), Options = x }).ToArray();

        var duplicateZoneNames = normalizedZones.GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                                              .Where(x => x.Count() > 1)
                                              .Select(x => x.Key)
                                              .ToArray();

        if (duplicateZoneNames.Length > 0)
        {
            throw new InvalidOperationException($"AcmeDns zone names must be unique. Duplicates: {string.Join(", ", duplicateZoneNames)}.");
        }

        var sharedRegistration = options.Zones.GroupBy(x => x.Subdomain, StringComparer.OrdinalIgnoreCase)
                                              .FirstOrDefault(group => group.Count() > 1);
        if (sharedRegistration is not null)
        {
            throw new InvalidOperationException($"Configure a unique acme-dns Subdomain for each zone. Conflicting zones: {string.Join(", ", sharedRegistration.Select(x => x.Name))}.");
        }

        var zones = normalizedZones.ToDictionary(x => x.Name, x => x.Options, StringComparer.OrdinalIgnoreCase);
        return new Configuration(zones, new AcmeDnsClient(options.Endpoint, handler));
    }

    private static void ValidateSettings(AcmeDnsOptions options)
    {
        if (!Uri.TryCreate(options.Endpoint, UriKind.Absolute, out var endpoint) || endpoint.Scheme is not ("http" or "https"))
        {
            throw new InvalidOperationException("Acmebot:AcmeDns:Endpoint must be an absolute HTTP or HTTPS URL.");
        }

        if (options.PropagationSeconds < 0)
        {
            throw new InvalidOperationException("Acmebot:AcmeDns:PropagationSeconds must be zero or greater.");
        }

        if (options.Zones.Length == 0)
        {
            throw new InvalidOperationException("Acmebot:AcmeDns:Zones must contain at least one domain mapping.");
        }

        // Configuration binding does not enforce C# required members.
        for (var i = 0; i < options.Zones.Length; i++)
        {
            var zone = options.Zones[i];
            RequireZoneSetting(i, nameof(zone.Name), zone.Name);
            RequireZoneSetting(i, nameof(zone.Subdomain), zone.Subdomain);
            RequireZoneSetting(i, nameof(zone.Username), zone.Username);
            RequireZoneSetting(i, nameof(zone.Password), zone.Password);
        }

        static void RequireZoneSetting(int index, string name, string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new InvalidOperationException($"Acmebot:AcmeDns:Zones:{index}:{name} is required.");
            }
        }
    }

    public string Name => "acme-dns";

    public TimeSpan PropagationDelay { get; }

    public Task<IReadOnlyList<DnsZone>> ListZonesAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<DnsZone> zones = _configuration.Value.Zones.Values
            .Select(x => new DnsZone { Id = x.Name, Name = x.Name })
            .ToArray();

        return Task.FromResult(zones);
    }

    public async Task CreateTxtRecordAsync(DnsZone zone, string relativeRecordName, string[] values, CancellationToken cancellationToken = default)
    {
        // A registration controls one delegated record, even when suffix matching found a parent zone.
        if (!string.Equals(relativeRecordName, "_acme-challenge", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Configure a separate acme-dns mapping for '{relativeRecordName}.{zone.Name}'.");
        }

        var configuration = _configuration.Value;
        if (!configuration.Zones.TryGetValue(zone.Name, out var zoneOption))
        {
            throw new InvalidOperationException($"No acme-dns configuration was found for zone '{zone.Name}'.");
        }

        var distinctValues = values.Distinct(StringComparer.Ordinal).ToArray();

        // acme-dns rotates two TXT records, allowing apex and wildcard challenges together.
        if (distinctValues.Length > 2)
        {
            throw new InvalidOperationException($"acme-dns supports at most two distinct TXT values per delegated record. Zone '{zone.Name}' requires {distinctValues.Length}.");
        }

        // acme-dns rotates the oldest row using whole-second timestamps. On immediate
        // redelivery, a tie can send both writes to the same row unless we wait first.
        if (distinctValues.Length == 2)
        {
            await _delay(TimeSpan.FromSeconds(1), cancellationToken);
        }

        foreach (var value in distinctValues)
        {
            await configuration.Client.UpdateTxtRecordAsync(zoneOption, value, cancellationToken);
        }
    }

    public Task DeleteTxtRecordAsync(DnsZone zone, string relativeRecordName, CancellationToken cancellationToken = default)
    {
        // acme-dns exposes update semantics for the delegated record but no delete operation.
        return Task.CompletedTask;
    }

    private class AcmeDnsClient
    {
        public AcmeDnsClient(string endpoint, HttpMessageHandler? handler)
        {
            _httpClient = DnsProviderHttpClient.Create(AppendTrailingSlash(endpoint), handler);
        }

        private readonly HttpClient _httpClient;

        public async Task UpdateTxtRecordAsync(AcmeDnsZoneOptions zone, string txtValue, CancellationToken cancellationToken = default)
        {
            var request = new UpdateRequest
            {
                Subdomain = zone.Subdomain,
                Txt = txtValue
            };

            using var message = new HttpRequestMessage(HttpMethod.Post, "update")
            {
                Content = JsonContent.Create(request)
            };

            message.Headers.TryAddWithoutValidation("X-Api-User", zone.Username);
            message.Headers.TryAddWithoutValidation("X-Api-Key", zone.Password);

            using var response = await _httpClient.SendAsync(message, cancellationToken);

            response.EnsureSuccessStatusCode();
        }

        private static string AppendTrailingSlash(string endpoint)
        {
            return endpoint.EndsWith("/", StringComparison.Ordinal) ? endpoint : $"{endpoint}/";
        }
    }

    private class UpdateRequest
    {
        [JsonPropertyName("subdomain")]
        public required string Subdomain { get; set; }

        [JsonPropertyName("txt")]
        public required string Txt { get; set; }
    }
}
