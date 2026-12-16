using Acmebot.Acme.Models;
using Acmebot.App.Acme;
using Acmebot.App.Models;
using Acmebot.App.Providers;

using Microsoft.Azure.Functions.Worker;
using Microsoft.DurableTask;
using Microsoft.Extensions.Logging;

namespace Acmebot.App.Functions.Orchestration;

public partial class CertificateIssuanceOrchestrator
{
    [Function(nameof(IssueCertificate))]
    public async Task IssueCertificate([OrchestrationTrigger] TaskOrchestrationContext context, CertificatePolicyItem certificatePolicyItem)
    {
        var logger = context.CreateReplaySafeLogger<CertificateIssuanceOrchestrator>();

        LogCertificateIssuanceStarted(logger, certificatePolicyItem.CertificateName, string.Join(",", certificatePolicyItem.DnsNames));

        try
        {
            var zones = certificatePolicyItem.UsePrevalidatedAuthorization
                ? Array.Empty<DnsZone>()
                : await context.CallDns01PreconditionAsync(certificatePolicyItem);

            var orderDetails = await context.CallOrderAsync((certificatePolicyItem.DnsNames, certificatePolicyItem.CertificateId, certificatePolicyItem.Profile));

            if (orderDetails.Payload.Status != AcmeOrderStatuses.Ready)
            {
                if (certificatePolicyItem.UsePrevalidatedAuthorization)
                {
                    await context.CallCheckPrevalidatedAuthorizationsAsync(orderDetails.Payload.Authorizations);
                    await context.CallCheckIsReadyAsync((orderDetails, (IReadOnlyList<AcmeChallengeResult>)[]), TaskOptions.FromRetryPolicy(PollingRetryPolicy));
                }
                else
                {
                    await ValidateOrderAsync(context, certificatePolicyItem, orderDetails, zones, logger);
                }
            }

            orderDetails = await context.CallFinalizeOrderAsync((certificatePolicyItem, orderDetails));

            if (orderDetails.Payload.Status != AcmeOrderStatuses.Valid)
            {
                orderDetails = await context.CallCheckIsValidAsync(orderDetails, TaskOptions.FromRetryPolicy(PollingRetryPolicy));
            }

            var certificate = await context.CallMergeCertificateAsync((
                certificatePolicyItem.CertificateName,
                orderDetails,
                (bool?)certificatePolicyItem.UsePrevalidatedAuthorization,
                certificatePolicyItem.DnsProviderName ?? "",
                certificatePolicyItem.DnsAlias,
                certificatePolicyItem.Profile ?? ""));

            await context.CallSendCompletedEventAsync((certificate.Name, certificate.ExpiresOn, certificatePolicyItem.DnsNames));

            LogCertificateIssuanceCompleted(logger, certificate.Name, certificate.ExpiresOn);
        }
        catch (Exception ex)
        {
            LogCertificateIssuanceFailed(logger, ex, certificatePolicyItem.CertificateName, string.Join(",", certificatePolicyItem.DnsNames));

            await context.CallSendFailedEventAsync((certificatePolicyItem.CertificateName, certificatePolicyItem.DnsNames));

            throw;
        }
    }

    private static async Task ValidateOrderAsync(
        TaskOrchestrationContext context,
        CertificatePolicyItem certificatePolicyItem,
        OrderDetails orderDetails,
        IReadOnlyList<DnsZone> zones,
        ILogger logger)
    {
        IReadOnlyList<AcmeChallengeResult> challengeResults = [];
        var propagationSeconds = 0;

        if (orderDetails.Payload.Authorizations.Count > 0)
        {
            (challengeResults, propagationSeconds) = await context.CallDns01AuthorizationAsync((certificatePolicyItem.DnsProviderName, certificatePolicyItem.DnsAlias, orderDetails.Payload.Authorizations, zones));
        }

        if (challengeResults.Count == 0)
        {
            // Valid authorizations can precede the order's transition to Ready.
            await context.CallCheckIsReadyAsync((orderDetails, challengeResults), TaskOptions.FromRetryPolicy(PollingRetryPolicy));
            return;
        }

        var validationSucceeded = false;
        try
        {
            LogDnsChallengePropagationDelay(logger, certificatePolicyItem.CertificateName, propagationSeconds);

            await context.CreateTimer(context.CurrentUtcDateTime.AddSeconds(propagationSeconds), CancellationToken.None);
            await context.CallCheckDnsChallengeAsync(challengeResults, TaskOptions.FromRetryPolicy(PollingRetryPolicy));
            await context.CallAnswerChallengesAsync(challengeResults);
            await context.CallCheckIsReadyAsync((orderDetails, challengeResults), TaskOptions.FromRetryPolicy(PollingRetryPolicy));
            validationSucceeded = true;
        }
        finally
        {
            try
            {
                await context.CallCleanupDnsChallengeAsync((certificatePolicyItem.DnsProviderName, challengeResults, zones));
            }
            catch (Exception ex) when (!validationSucceeded)
            {
                LogDnsChallengeCleanupFailedAfterValidationFailure(logger, ex, certificatePolicyItem.CertificateName);
            }
        }
    }

    // Allow slow DNS propagation and CA processing without increasing the number of queries.
    internal static RetryPolicy PollingRetryPolicy { get; } = new(
        maxNumberOfAttempts: 12,
        firstRetryInterval: TimeSpan.FromSeconds(5),
        backoffCoefficient: 2,
        maxRetryInterval: TimeSpan.FromMinutes(1))
    {
        HandleFailure = taskFailureDetails => taskFailureDetails.IsCausedBy<RetriableActivityException>()
    };

    [LoggerMessage(LogLevel.Information, "Certificate issuance orchestration started. CertificateName: {CertificateName}. DnsNames: {DnsNames}")]
    private static partial void LogCertificateIssuanceStarted(ILogger logger, string certificateName, string dnsNames);

    [LoggerMessage(LogLevel.Information, "DNS challenge propagation wait started. CertificateName: {CertificateName}. DelaySeconds: {DelaySeconds}")]
    private static partial void LogDnsChallengePropagationDelay(ILogger logger, string certificateName, long delaySeconds);

    [LoggerMessage(LogLevel.Error, "DNS challenge cleanup failed after validation failed. CertificateName: {CertificateName}")]
    private static partial void LogDnsChallengeCleanupFailedAfterValidationFailure(ILogger logger, Exception exception, string certificateName);

    [LoggerMessage(LogLevel.Information, "Certificate issuance completed. CertificateName: {CertificateName}. ExpiresOn: {ExpiresOn}")]
    private static partial void LogCertificateIssuanceCompleted(ILogger logger, string certificateName, DateTimeOffset expiresOn);

    [LoggerMessage(LogLevel.Error, "Certificate issuance failed. CertificateName: {CertificateName}. DnsNames: {DnsNames}")]
    private static partial void LogCertificateIssuanceFailed(ILogger logger, Exception exception, string certificateName, string dnsNames);
}
