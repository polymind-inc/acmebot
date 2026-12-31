using System.Text.Json;

using Azure;
using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Security.KeyVault.Certificates;

namespace Acmebot.App.Services;

// The SDK requires a policy and serializes an empty CertificatePolicy as {}.
// Key Vault uses its stored policy only when the create request omits the field.
public sealed class KeyVaultRenewalClient
{
    private readonly Uri _vaultUri;
    private readonly HttpPipeline _pipeline;

    public KeyVaultRenewalClient(CertificateClient client, TokenCredential credential)
        : this(client.VaultUri, credential, new CertificateClientOptions())
    {
    }

    internal KeyVaultRenewalClient(Uri vaultUri, TokenCredential credential, CertificateClientOptions options)
    {
        var suffix = vaultUri.Host[(vaultUri.Host.IndexOf('.') + 1)..];
        if (vaultUri.Scheme != Uri.UriSchemeHttps || !vaultUri.IsDefaultPort ||
            suffix is not ("vault.azure.net" or "vault.azure.cn" or "vault.usgovcloudapi.net"))
        {
            throw new ArgumentException("Expected an HTTPS Azure Key Vault endpoint.", nameof(vaultUri));
        }

        _vaultUri = vaultUri;
        _pipeline = HttpPipelineBuilder.Build(options, new BearerTokenAuthenticationPolicy(credential, $"https://{suffix}/.default"));
    }

    internal async Task<byte[]> StartRenewalAsync(string certificateName, IDictionary<string, string> tags, CancellationToken cancellationToken)
    {
        using var request = _pipeline.CreateRequest();
        request.Method = RequestMethod.Post;
        request.Uri.Reset(new Uri(_vaultUri, $"/certificates/{Uri.EscapeDataString(certificateName)}/create?api-version=2026-04-01"));
        request.Headers.SetValue("Content-Type", "application/json");
        request.Content = RequestContent.Create(new { tags, preserveCertOrder = true });

        using var response = await _pipeline.SendRequestAsync(request, cancellationToken);
        if (response.IsError)
        {
            throw new RequestFailedException(response);
        }

        using var operation = JsonDocument.Parse(response.Content);
        return operation.RootElement.GetProperty("csr").GetBytesFromBase64();
    }
}
