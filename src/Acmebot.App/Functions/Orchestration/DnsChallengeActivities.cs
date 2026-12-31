using Acmebot.Acme.Challenges;
using Acmebot.Acme.Models;
using Acmebot.App.Acme;
using Acmebot.App.Extensions;
using Acmebot.App.Models;
using Acmebot.App.Providers;
using Acmebot.App.Services;

using DnsClient;

using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace Acmebot.App.Functions.Orchestration;

public partial class DnsChallengeActivities(
    ILookupClient lookupClient,
    AcmeClientFactory acmeClientFactory,
    DnsZoneQueryService dnsZoneQueryService,
    ILogger<DnsChallengeActivities> logger)
{
    [Function(nameof(Dns01Precondition))]
    public async Task<IReadOnlyList<DnsZone>> Dns01Precondition([ActivityTrigger] CertificatePolicyItem certificatePolicyItem)
    {
        if (string.IsNullOrWhiteSpace(certificatePolicyItem.DnsProviderName))
        {
            throw new PreconditionException($"The certificate '{certificatePolicyItem.CertificateName}' has no DNS provider recorded. Set the DNS provider in the certificate's Acmebot metadata or, for a legacy certificate, add the DnsProvider tag in Key Vault, then retry renewal. Use the exact provider name shown in the dashboard.");
        }

        var provider = dnsZoneQueryService.GetProvider(certificatePolicyItem.DnsProviderName);
        if (provider is AcmeDnsProvider && !string.IsNullOrEmpty(certificatePolicyItem.DnsAlias) &&
            certificatePolicyItem.DnsNames.Distinct(StringComparer.OrdinalIgnoreCase).Count() > 2)
        {
            throw new PreconditionException("An acme-dns alias supports at most two distinct DNS names. Use separate mappings or split the certificate.");
        }

        var zones = await provider.ListZonesAsync();

        var recordZones = new List<DnsZone>();
        var notFoundZoneDnsNames = new List<string>();

        foreach (var dnsName in certificatePolicyItem.AliasedDnsNames)
        {
            var identifier = dnsName.StartsWith("*.", StringComparison.Ordinal) ? dnsName[2..] : dnsName;
            var challengeRecordName = $"_acme-challenge.{identifier}";

            // An acme-dns registration covers one domain and its wildcard. Other providers
            // match the full record name so separately delegated _acme-challenge zones take precedence.
            var zone = provider is AcmeDnsProvider
                ? zones.FirstOrDefault(x => string.Equals(x.Name, identifier, StringComparison.OrdinalIgnoreCase))
                : zones.FindDnsZone(challengeRecordName);

            if (zone is null)
            {
                notFoundZoneDnsNames.Add(dnsName);
                continue;
            }

            recordZones.Add(zone);
        }

        if (notFoundZoneDnsNames.Count > 0)
        {
            throw new PreconditionException($"No DNS zone was found for the following domain name(s): {string.Join(", ", notFoundZoneDnsNames)}.");
        }

        foreach (var zone in recordZones.DistinctBy(x => x.Id).Where(x => x.NameServers is { Count: > 0 }))
        {
            var queryResult = await lookupClient.QueryAsync(zone.Name, QueryType.NS);

            var expectedNameServers = zone.NameServers
                                          .Select(x => x.TrimEnd('.'))
                                          .ToArray();

            var actualNameServers = queryResult.Answers
                                               .OfType<DnsClient.Protocol.NsRecord>()
                                               .Select(x => x.NSDName.Value.TrimEnd('.'))
                                               .ToArray();

            if (!actualNameServers.Intersect(expectedNameServers, StringComparer.OrdinalIgnoreCase).Any())
            {
                throw new PreconditionException($"The delegated name servers for DNS zone '{zone.Name}' do not match the expected configuration. Expected: {string.Join(", ", expectedNameServers)}. Actual: {string.Join(", ", actualNameServers)}.");
            }
        }

        return recordZones.DistinctBy(zone => zone.Id).ToArray();
    }

    [Function(nameof(Dns01Authorization))]
    public async Task<(IReadOnlyList<AcmeChallengeResult>, int)> Dns01Authorization([ActivityTrigger] (string, string?, IReadOnlyList<Uri>, IReadOnlyList<DnsZone>) input, CancellationToken cancellationToken)
    {
        var (dnsProviderName, dnsAlias, authorizationUrls, zones) = input;

        if (authorizationUrls.Count == 0)
        {
            return ([], 0);
        }

        var acmeContext = await acmeClientFactory.CreateClientAsync();
        var acmeClient = acmeContext.Client;

        var challengeResults = new List<AcmeChallengeResult>();

        foreach (var authorizationUrl in authorizationUrls)
        {
            var authorization = (await acmeClient.GetAuthorizationAsync(acmeContext.Account, authorizationUrl, cancellationToken)).Resource;

            if (authorization.Status == AcmeAuthorizationStatuses.Valid)
            {
                continue;
            }

            var challenge = authorization.Challenges.FirstOrDefault(x => x.Type == AcmeChallengeTypes.Dns01);

            if (challenge is null)
            {
                throw new PreconditionException("DNS-01 validation cannot be used for domains that have already been validated with HTTP-01.");
            }

            var challengeInstruction = AcmeChallengeInstructions.CreateDns01(acmeContext.Account, authorization, challenge);

            challengeResults.Add(new AcmeChallengeResult
            {
                Url = challenge.Url,
                DnsRecordName = string.IsNullOrEmpty(dnsAlias) ? challengeInstruction.RecordName.TrimEnd('.') : $"_acme-challenge.{dnsAlias}",
                DnsRecordValue = challengeInstruction.RecordValue
            });
        }

        if (challengeResults.Count == 0)
        {
            return ([], 0);
        }

        var provider = dnsZoneQueryService.GetProvider(dnsProviderName);
        var attemptedRecords = new List<(DnsZone Zone, string RecordName, string[] Values, bool ProtectedApex)>();

        try
        {
            foreach (var lookup in challengeResults.ToLookup(x => x.DnsRecordName, StringComparer.OrdinalIgnoreCase))
            {
                var dnsRecordName = lookup.Key;

                var zone = zones.FindDnsZone(dnsRecordName);

                if (zone is null)
                {
                    throw new PreconditionException($"No DNS zone was found for record '{dnsRecordName}'.");
                }

                var acmeDnsRecordName = GetRelativeRecordName(dnsRecordName, zone);

                var values = lookup.Select(x => x.DnsRecordValue).ToArray();

                if (string.IsNullOrEmpty(acmeDnsRecordName) && provider is IProtectedApexTxtProvider protectedProvider)
                {
                    // Use the provider's management API to merge and protect apex TXT
                    // records. Record the attempt even if Azure's response is lost.
                    attemptedRecords.Add((zone, acmeDnsRecordName, values, true));
                    await protectedProvider.AddApexTxtValuesAsync(zone, values, cancellationToken);
                }
                else
                {
                    // Preserve the existing IDnsProvider behavior for non-apex
                    // challenges and for providers without protected apex support.
                    await provider.DeleteTxtRecordAsync(zone, acmeDnsRecordName, cancellationToken);
                    attemptedRecords.Add((zone, acmeDnsRecordName, values, false));
                    await provider.CreateTxtRecordAsync(zone, acmeDnsRecordName, values, cancellationToken);
                }
            }

            return (challengeResults, (int)provider.PropagationDelay.TotalSeconds);
        }
        catch
        {
            // Cleanup must remain possible after cancellation, but must not wait indefinitely.
            using var cleanupTimeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));

            foreach (var (zone, recordName, values, protectedApex) in attemptedRecords)
            {
                try
                {
                    if (protectedApex)
                    {
                        await ((IProtectedApexTxtProvider)provider).RemoveApexTxtValuesAsync(zone, values, cleanupTimeout.Token);
                    }
                    else
                    {
                        await provider.DeleteTxtRecordAsync(zone, recordName, cleanupTimeout.Token);
                    }
                }
                catch (Exception ex)
                {
                    // Continue cleaning up the other records and preserve the original failure.
                    LogDnsRecordCleanupFailed(logger, ex, dnsProviderName, zone.Name, recordName);
                }
            }

            throw;
        }
    }

    [Function(nameof(CheckDnsChallenge))]
    public async Task CheckDnsChallenge([ActivityTrigger] IReadOnlyList<AcmeChallengeResult> challengeResults)
    {
        foreach (var lookup in challengeResults.ToLookup(x => x.DnsRecordName, StringComparer.OrdinalIgnoreCase))
        {
            var dnsRecordName = lookup.Key;
            IDnsQueryResponse queryResult;

            try
            {
                queryResult = await lookupClient.QueryAsync(dnsRecordName, QueryType.TXT);
            }
            catch (DnsResponseException ex)
            {
                throw new RetriableActivityException($"DNS query for '{dnsRecordName}' returned an error response: {ex.DnsError}.", ex);
            }

            var txtRecords = queryResult.Answers
                                        .OfType<DnsClient.Protocol.TxtRecord>()
                                        .ToArray();

            if (txtRecords.Length == 0)
            {
                throw new RetriableActivityException($"DNS query for '{dnsRecordName}' did not return any TXT records yet.");
            }

            foreach (var challengeResult in lookup)
            {
                if (!txtRecords.Any(x => x.Text.Contains(challengeResult.DnsRecordValue)))
                {
                    throw new RetriableActivityException($"DNS TXT record '{dnsRecordName}' does not contain the expected value. Expected: '{challengeResult.DnsRecordValue}'. Actual: '{string.Join(", ", txtRecords.SelectMany(x => x.Text))}'.");
                }
            }
        }
    }

    [Function(nameof(CleanupDnsChallenge))]
    public async Task CleanupDnsChallenge([ActivityTrigger] (string, IReadOnlyList<AcmeChallengeResult>, IReadOnlyList<DnsZone>) input, CancellationToken cancellationToken)
    {
        var (dnsProviderName, challengeResults, zones) = input;

        if (challengeResults.Count == 0)
        {
            return;
        }

        var provider = dnsZoneQueryService.GetProvider(dnsProviderName);
        var failures = new List<Exception>();

        foreach (var lookup in challengeResults.ToLookup(x => x.DnsRecordName, StringComparer.OrdinalIgnoreCase))
        {
            var dnsRecordName = lookup.Key;

            var zone = zones.FindDnsZone(dnsRecordName);

            if (zone is null)
            {
                continue;
            }

            var acmeDnsRecordName = GetRelativeRecordName(dnsRecordName, zone);

            try
            {
                if (string.IsNullOrEmpty(acmeDnsRecordName) && provider is IProtectedApexTxtProvider protectedProvider)
                {
                    await protectedProvider.RemoveApexTxtValuesAsync(zone, lookup.Select(x => x.DnsRecordValue).ToArray(), cancellationToken);
                }
                else
                {
                    await provider.DeleteTxtRecordAsync(zone, acmeDnsRecordName, cancellationToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                LogDnsRecordCleanupFailed(logger, ex, dnsProviderName, zone.Name, dnsRecordName);
                failures.Add(new InvalidOperationException($"Could not remove DNS TXT record '{dnsRecordName}'.", ex));
            }
        }

        if (failures.Count > 0)
        {
            throw new AggregateException("DNS challenge cleanup failed.", failures);
        }
    }

    private static string GetRelativeRecordName(string dnsRecordName, DnsZone zone)
    {
        if (string.Equals(dnsRecordName, zone.Name, StringComparison.OrdinalIgnoreCase))
        {
            return "";
        }

        var zoneSuffix = $".{zone.Name}";

        return dnsRecordName.EndsWith(zoneSuffix, StringComparison.OrdinalIgnoreCase)
            ? dnsRecordName[..^zoneSuffix.Length]
            : dnsRecordName;
    }

    [LoggerMessage(LogLevel.Error, "DNS challenge record cleanup failed. DnsProviderName: {DnsProviderName}. ZoneName: {ZoneName}. RecordName: {RecordName}")]
    private static partial void LogDnsRecordCleanupFailed(ILogger logger, Exception exception, string dnsProviderName, string zoneName, string recordName);
}
