using Acmebot.App.Extensions;
using Acmebot.App.Models;
using Acmebot.App.Providers;

using Microsoft.Extensions.Logging;

namespace Acmebot.App.Services;

public partial class DnsZoneQueryService(IEnumerable<IDnsProvider> dnsProviders, ILogger<DnsZoneQueryService> logger)
{
    public async Task<IReadOnlyList<DnsZoneGroup>> GetAllDnsZonesAsync(CancellationToken cancellationToken = default)
    {
        return await Task.WhenAll(dnsProviders.Select(async dnsProvider =>
        {
            try
            {
                var dnsZones = await dnsProvider.ListZonesAsync(cancellationToken);

                return new DnsZoneGroup
                {
                    DnsProviderName = dnsProvider.Name,
                    DnsZones = dnsZones.Select(x => x.ToDnsZoneItem()).OrderBy(x => x.Name).ToArray()
                };
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Keep other providers available and make this outage visible to operators.
                LogDnsZoneListingFailed(logger, ex, dnsProvider.Name);

                return new DnsZoneGroup
                {
                    DnsProviderName = dnsProvider.Name,
                    DnsZones = []
                };
            }
        }));
    }

    public async Task<IReadOnlyList<DnsZone>> ListZonesAsync(string dnsProviderName, CancellationToken cancellationToken = default)
    {
        return await GetProvider(dnsProviderName).ListZonesAsync(cancellationToken);
    }

    public IDnsProvider GetProvider(string dnsProviderName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dnsProviderName);

        // Distinguish missing provider configuration from a missing zone.
        return dnsProviders.FirstOrDefault(x => x.Name == dnsProviderName)
            ?? throw new PreconditionException($"The DNS provider '{dnsProviderName}' is not configured. Configured DNS providers: {FormatConfiguredProviderNames()}.");
    }

    private string FormatConfiguredProviderNames()
    {
        var names = dnsProviders.Select(x => x.Name).Order(StringComparer.Ordinal).ToArray();

        return names.Length > 0 ? string.Join(", ", names) : "(none)";
    }

    [LoggerMessage(LogLevel.Warning, "Listing DNS zones failed and the provider was reported as having no zones. DnsProviderName: {DnsProviderName}")]
    private static partial void LogDnsZoneListingFailed(ILogger logger, Exception exception, string dnsProviderName);
}
