using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

using Acmebot.App.Options;

namespace Acmebot.App.Providers;

public class AcmeDnsProvider : IDnsProvider
{
    private readonly AcmeDnsClient _acmeDnsClient;
    private readonly IReadOnlyDictionary<string, AcmeDnsZoneOptions> _zoneOptions;

    public AcmeDnsProvider(AcmeDnsOptions options) : this(options, null)
    {
    }

    internal AcmeDnsProvider(AcmeDnsOptions options, HttpMessageHandler? handler)
    {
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

        _zoneOptions = normalizedZones.ToDictionary(x => x.Name, x => x.Options, StringComparer.OrdinalIgnoreCase);
        _acmeDnsClient = new AcmeDnsClient(options.Endpoint, handler);
        PropagationDelay = TimeSpan.FromSeconds(options.PropagationSeconds);
    }

    public string Name => "acme-dns";

    public TimeSpan PropagationDelay { get; }

    public Task<IReadOnlyList<DnsZone>> ListZonesAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<DnsZone> zones = _zoneOptions.Values
                                                    .Select(x => new DnsZone
                                                    {
                                                        Id = x.Name,
                                                        Name = x.Name
                                                    })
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

        if (!_zoneOptions.TryGetValue(zone.Name, out var zoneOption))
        {
            throw new InvalidOperationException($"No acme-dns configuration was found for zone '{zone.Name}'.");
        }

        var distinctValues = values.Distinct(StringComparer.Ordinal).ToArray();

        // acme-dns rotates two TXT records, allowing apex and wildcard challenges together.
        if (distinctValues.Length > 2)
        {
            throw new InvalidOperationException($"acme-dns supports at most two distinct TXT values per delegated record. Zone '{zone.Name}' requires {distinctValues.Length}.");
        }

        foreach (var value in distinctValues)
        {
            await _acmeDnsClient.UpdateTxtRecordAsync(zoneOption, value, cancellationToken);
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
