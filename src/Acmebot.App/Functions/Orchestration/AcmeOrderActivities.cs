using System.Net;
using System.Text.Json;

using Acmebot.Acme;
using Acmebot.Acme.Models;
using Acmebot.App.Acme;
using Acmebot.App.Extensions;
using Acmebot.App.Models;
using Acmebot.App.Options;
using Acmebot.App.Services;

using Azure.Security.KeyVault.Certificates;

using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Acmebot.App.Functions.Orchestration;

public partial class AcmeOrderActivities(
    AcmeClientFactory acmeClientFactory,
    CertificateClient certificateClient,
    KeyVaultRenewalClient renewalClient,
    IOptions<AcmebotOptions> options,
    ILogger<AcmeOrderActivities> logger)
{
    private readonly AcmebotOptions _options = options.Value;

    [Function(nameof(CheckPrevalidatedAuthorizations))]
    public async Task CheckPrevalidatedAuthorizations([ActivityTrigger] IReadOnlyList<Uri> authorizationUrls, CancellationToken cancellationToken)
    {
        var acmeContext = await acmeClientFactory.CreateClientAsync(cancellationToken);

        await CheckPrevalidatedAuthorizationsAsync(acmeContext, authorizationUrls, cancellationToken);
    }

    internal static async Task CheckPrevalidatedAuthorizationsAsync(AcmeClientContext acmeContext, IReadOnlyList<Uri> authorizationUrls, CancellationToken cancellationToken)
    {
        foreach (var authorizationUrl in authorizationUrls)
        {
            var authorization = (await acmeContext.Client.GetAuthorizationAsync(acmeContext.Account, authorizationUrl, cancellationToken)).Resource;

            if (authorization.Status != AcmeAuthorizationStatuses.Valid)
            {
                throw new PreconditionException($"The certificate authority has not prevalidated authorization for '{authorization.Identifier.Value}'. Current status: {authorization.Status}. Complete domain validation with the certificate authority before retrying with usePrevalidatedAuthorization=true.");
            }
        }
    }

    [Function(nameof(Order))]
    public async Task<OrderDetails> Order([ActivityTrigger] (IReadOnlyList<string>, string?, string?) input)
    {
        var (dnsNames, requestedReplaces, requestedProfile) = input;

        var acmeContext = await acmeClientFactory.CreateClientAsync();
        var replaces = acmeContext.Directory.RenewalInfo is not null ? requestedReplaces : null;
        var profile = NormalizeProfile(requestedProfile) ?? NormalizeProfile(_options.PreferredProfile);

        return await CreateOrderAsync(acmeContext, dnsNames, profile, replaces, logger);
    }

    [Function(nameof(AnswerChallenges))]
    public async Task AnswerChallenges([ActivityTrigger] IReadOnlyList<AcmeChallengeResult> challengeResults)
    {
        var acmeContext = await acmeClientFactory.CreateClientAsync();

        foreach (var challengeResult in challengeResults)
        {
            await acmeContext.Client.AnswerChallengeAsync(acmeContext.Account, challengeResult.Url);
        }
    }

    [Function(nameof(CheckIsReady))]
    public async Task CheckIsReady([ActivityTrigger] (OrderDetails, IReadOnlyList<AcmeChallengeResult>) input)
    {
        var (orderDetails, challengeResults) = input;

        var acmeContext = await acmeClientFactory.CreateClientAsync();
        var acmeClient = acmeContext.Client;

        orderDetails = OrderDetails.FromResult(await acmeClient.GetOrderAsync(acmeContext.Account, orderDetails.OrderUrl), orderDetails.OrderUrl);

        if (orderDetails.Payload.Status == AcmeOrderStatuses.Invalid)
        {
            var problems = new List<AcmeProblemDetails>();

            foreach (var challengeResult in challengeResults)
            {
                var challenge = (await acmeClient.GetChallengeAsync(acmeContext.Account, challengeResult.Url)).Resource;

                if (challenge.Status != AcmeChallengeStatuses.Invalid || challenge.Error is null)
                {
                    continue;
                }

                LogAcmeDomainValidationError(logger, JsonSerializer.Serialize(challenge.Error));

                problems.Add(challenge.Error);
            }

            // The certificate authority does not always attach the failure to a challenge, so fall back
            // to the order-level problem before giving up on reporting a cause.
            if (problems.Count == 0 && orderDetails.Payload.Error is { } orderError)
            {
                LogAcmeDomainValidationError(logger, JsonSerializer.Serialize(orderError));

                problems.Add(orderError);
            }

            throw CreateOrderInvalidException(problems);
        }

        if (orderDetails.Payload.Status != AcmeOrderStatuses.Ready)
        {
            throw new RetriableActivityException($"ACME validation is still in progress. Current order status: {orderDetails.Payload.Status}. The operation will be retried automatically.");
        }
    }

    [Function(nameof(FinalizeOrder))]
    public async Task<OrderDetails> FinalizeOrder([ActivityTrigger] (CertificatePolicyItem, OrderDetails) input, CancellationToken cancellationToken)
    {
        var (certificatePolicyItem, orderDetails) = input;

        var csr = await StartCertificateOperationAsync(certificatePolicyItem, cancellationToken);

        var acmeContext = await acmeClientFactory.CreateClientAsync(cancellationToken);

        return OrderDetails.FromResult(
            await acmeContext.Client.FinalizeOrderAsync(
                acmeContext.Account,
                orderDetails.Payload.Finalize ?? throw new InvalidOperationException("The ACME order did not include a finalize URL."),
                csr, cancellationToken),
            orderDetails.OrderUrl);
    }

    private async Task<byte[]> StartCertificateOperationAsync(CertificatePolicyItem certificatePolicyItem, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await EnsureCertificateCanBeWrittenAsync(certificatePolicyItem, cancellationToken);
        var tags = certificatePolicyItem.ToCertificateTags(_options.Endpoint);

        try
        {
            if (certificatePolicyItem.IsRenewal)
            {
                return await renewalClient.StartRenewalAsync(certificatePolicyItem.CertificateName, tags, cancellationToken);
            }

            var certificateOperation = await certificateClient.StartCreateCertificateAsync(
                certificatePolicyItem.CertificateName,
                certificatePolicyItem.ToCertificatePolicy(),
                tags: tags,
                preserveCertificateOrder: true,
                cancellationToken: cancellationToken);

            return certificateOperation.Properties.Csr;
        }
        catch (Azure.RequestFailedException ex) when (ex.Status == (int)HttpStatusCode.Conflict)
        {
            var certificateOperation = await certificateClient.GetCertificateOperationAsync(certificatePolicyItem.CertificateName, cancellationToken);

            return certificateOperation.Properties.Csr;
        }
    }

    [Function(nameof(CheckIsValid))]
    public async Task<OrderDetails> CheckIsValid([ActivityTrigger] OrderDetails orderDetails)
    {
        var acmeContext = await acmeClientFactory.CreateClientAsync();

        orderDetails = OrderDetails.FromResult(await acmeContext.Client.GetOrderAsync(acmeContext.Account, orderDetails.OrderUrl), orderDetails.OrderUrl);

        if (orderDetails.Payload.Status == AcmeOrderStatuses.Invalid)
        {
            throw new InvalidOperationException("The ACME order became invalid during finalization. Review the reported problem and retry the operation.");
        }

        if (orderDetails.Payload.Status != AcmeOrderStatuses.Valid)
        {
            throw new RetriableActivityException($"ACME order finalization is still in progress. Current order status: {orderDetails.Payload.Status}. The operation will be retried automatically.");
        }

        return orderDetails;
    }

    [Function(nameof(MergeCertificate))]
    public async Task<CertificateItem> MergeCertificate([ActivityTrigger] (string, OrderDetails, bool?, string?, string?, string?) input)
    {
        var (certificateName, orderDetails, usePrevalidatedAuthorization, dnsProviderName, dnsAlias, profile) = input;

        var acmeContext = await acmeClientFactory.CreateClientAsync();

        var x509Certificates = await acmeContext.Client.GetOrderCertificateAsync(acmeContext.Account, orderDetails, _options.PreferredChain);

        var mergeCertificateOptions = new MergeCertificateOptions(
            certificateName,
            // Key Vault exports the merged chain in reverse order, so submit it issuer-most-first to produce leaf-first PFX/PEM output.
            x509Certificates
                .Reverse()
                .Select(static certificate => certificate.RawData)
                .ToArray()
        );

        var mergedCertificate = (await certificateClient.MergeCertificateAsync(mergeCertificateOptions)).Value;

        // A reused Key Vault operation may still carry settings from an earlier order.
        mergedCertificate.Properties.Tags.SetIssuanceMetadata(
            AcmeClient.CreateCertificateIdentifier(x509Certificates[0]), usePrevalidatedAuthorization, dnsProviderName, dnsAlias, profile);

        await certificateClient.UpdateCertificatePropertiesAsync(mergedCertificate.Properties);

        return mergedCertificate.ToCertificateItem();
    }

    // Ownership is checked when the operation is accepted, but the workflow can wait for minutes before it
    // writes to Key Vault. Recheck right before writing so an unmanaged certificate imported in the meantime
    // is only replaced when the caller explicitly opted in.
    private async Task EnsureCertificateCanBeWrittenAsync(CertificatePolicyItem certificatePolicyItem, CancellationToken cancellationToken)
    {
        if (certificatePolicyItem.ReplaceExisting)
        {
            return;
        }

        KeyVaultCertificateWithPolicy certificate;

        try
        {
            certificate = await certificateClient.GetCertificateAsync(certificatePolicyItem.CertificateName, cancellationToken);
        }
        catch (Azure.RequestFailedException ex) when (ex.Status == (int)HttpStatusCode.NotFound && !certificatePolicyItem.IsRenewal)
        {
            return;
        }

        if (!certificate.Properties.IsIssuedByAcmebot())
        {
            throw new PreconditionException($"The certificate '{certificatePolicyItem.CertificateName}' is no longer managed by Acmebot and was not replaced. Issue it again with replaceExisting=true to replace it with an ACME certificate.");
        }
    }

    [LoggerMessage(LogLevel.Error, "ACME domain validation failed. ProblemDetails: {ProblemDetailsJson}")]
    private static partial void LogAcmeDomainValidationError(ILogger logger, string problemDetailsJson);

    [LoggerMessage(LogLevel.Warning, "ACME order replacement was already consumed by another order. Retrying without ARI replaces hint. CertificateId: {CertificateId}")]
    private static partial void LogAlreadyReplacedRetry(ILogger logger, string certificateId);

    internal static Exception CreateOrderInvalidException(IReadOnlyList<AcmeProblemDetails> problems)
    {
        if (problems.Count == 0)
        {
            return new InvalidOperationException("ACME validation failed and the order is now invalid, but the certificate authority did not report a problem for the order or any of its challenges. Review the order on the certificate authority and retry the operation.");
        }

        if (problems.All(x => x.Type is { } type && type == AcmeProblemTypes.Dns))
        {
            return new RetriableOrchestratorException("ACME validation failed because of a DNS-related error. The operation will be retried automatically.");
        }

        return new InvalidOperationException($"ACME validation failed and the order is now invalid. Review the reported problem and retry the operation.\nLast problem: {JsonSerializer.Serialize(problems[^1])}");
    }

    internal static async Task<OrderDetails> CreateOrderAsync(AcmeClientContext acmeContext, IReadOnlyList<string> dnsNames, string? profile, string? replaces, ILogger logger)
    {
        var identifiers = dnsNames.Select(x => new AcmeIdentifier
        {
            Type = AcmeIdentifierTypes.Dns,
            Value = x
        }).ToArray();

        try
        {
            var result = await acmeContext.Client.CreateOrderAsync(
                acmeContext.Account,
                identifiers,
                profile: profile,
                replaces: replaces);

            return OrderDetails.FromResult(result);
        }
        catch (AcmeProtocolException ex) when (!string.IsNullOrEmpty(replaces) && ex.IsAlreadyReplaced)
        {
            LogAlreadyReplacedRetry(logger, replaces);

            var result = await acmeContext.Client.CreateOrderAsync(
                acmeContext.Account,
                identifiers,
                profile: profile,
                replaces: null);

            return OrderDetails.FromResult(result);
        }
    }

    private static string? NormalizeProfile(string? profile) => string.IsNullOrWhiteSpace(profile) ? null : profile.Trim();
}
