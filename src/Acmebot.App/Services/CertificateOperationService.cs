using Acmebot.App.Acme;
using Acmebot.App.Extensions;
using Acmebot.App.Models;
using Acmebot.App.Options;

using Azure;
using Azure.Security.KeyVault.Certificates;

using Microsoft.Extensions.Options;

namespace Acmebot.App.Services;

internal enum PolicyUpdateResult
{
    Updated,
    NotFound,
    Unmanaged,
    KeyReuseEnabled,
    HsmMismatch,
    Pending,
    KeyReuseChanged,
    InvalidPolicy,
    Conflict
}

public class CertificateOperationService(
    AcmeClientFactory acmeClientFactory,
    CertificateClient certificateClient,
    IOptions<AcmebotOptions> options)
{
    public async Task<KeyVaultCertificateWithPolicy?> FindCertificateAsync(string certificateName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(certificateName);

        try
        {
            return await certificateClient.GetCertificateAsync(certificateName, cancellationToken);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return null;
        }
    }

    public async Task<CertificatePolicyItem> GetCertificatePolicyAsync(string certificateName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(certificateName);

        KeyVaultCertificateWithPolicy certificate = await certificateClient.GetCertificateAsync(certificateName, cancellationToken);

        return certificate.ToCertificatePolicyItem();
    }

    internal async Task<PolicyUpdateResult> UpdateCertificatePolicyAsync(string certificateName, CertificateKeyPolicy key, CancellationToken cancellationToken)
    {
        var certificate = await FindCertificateAsync(certificateName, cancellationToken);

        if (certificate is null)
        {
            return PolicyUpdateResult.NotFound;
        }

        if (!certificate.Properties.IsIssuedByAcmebot() || !certificate.Properties.IsSameEndpoint(options.Value.Endpoint))
        {
            return PolicyUpdateResult.Unmanaged;
        }

        if (certificate.Policy.ReuseKey == true)
        {
            return PolicyUpdateResult.KeyReuseEnabled;
        }

        var isHsm = certificate.Policy.KeyType?.ToString().EndsWith("-HSM", StringComparison.Ordinal) == true;

        if (isHsm != key.KeyType.EndsWith("-HSM", StringComparison.Ordinal))
        {
            return PolicyUpdateResult.HsmMismatch;
        }

        if (await HasPendingCertificateOperationAsync(certificateName, cancellationToken))
        {
            return PolicyUpdateResult.Pending;
        }

        try
        {
            CertificatePolicy saved = await certificateClient.UpdateCertificatePolicyAsync(certificateName, key.ToCertificatePolicy(), cancellationToken);
            return saved.ReuseKey == true ? PolicyUpdateResult.KeyReuseChanged : PolicyUpdateResult.Updated;
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return PolicyUpdateResult.NotFound;
        }
        catch (RequestFailedException ex) when (ex.Status is 400 or 409)
        {
            return ex.Status == 400 ? PolicyUpdateResult.InvalidPolicy : PolicyUpdateResult.Conflict;
        }
    }

    private async Task<bool> HasPendingCertificateOperationAsync(string certificateName, CancellationToken cancellationToken)
    {
        try
        {
            var operation = await certificateClient.GetCertificateOperationAsync(certificateName, cancellationToken);
            return string.Equals(operation.Properties.Status, "inProgress", StringComparison.OrdinalIgnoreCase);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return false;
        }
    }

    public async Task RevokeCertificateAsync(KeyVaultCertificateWithPolicy certificate, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(certificate);

        var acmeContext = await acmeClientFactory.CreateClientAsync();

        await acmeContext.Client.RevokeCertificateAsync(acmeContext.Account, certificate.Cer, cancellationToken: cancellationToken);

        certificate.Properties.Enabled = false;

        await certificateClient.UpdateCertificatePropertiesAsync(certificate.Properties, cancellationToken);
    }
}
