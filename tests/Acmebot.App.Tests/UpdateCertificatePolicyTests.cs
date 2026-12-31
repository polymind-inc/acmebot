using System.Net.Http.Json;
using System.Text.Json;

using Acmebot.App.Functions.Http;
using Acmebot.App.Models;
using Acmebot.App.Services;

using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Security.KeyVault.Certificates;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

using Xunit;

using static Acmebot.App.Tests.CertificateTestSupport;

namespace Acmebot.App.Tests;

[Collection(AppServiceAuthenticationCollection.Name)]
public sealed class UpdateCertificatePolicyTests
{
    [Theory]
    [InlineData(CertificateState.Missing, 404)]
    [InlineData(CertificateState.Unmanaged, 409)]
    [InlineData(CertificateState.OtherEndpoint, 409)]
    public async Task RequiresCurrentEndpoint(CertificateState state, int status)
    {
        var result = await UpdateAsync(CreateClient(state), new CertificateKeyPolicy { KeyType = "EC", KeyCurveName = "P-384" });

        AssertProblem(result, status, "example-com");
    }

    [Theory]
    [InlineData("RSA", 1024, null)]
    [InlineData("EC", 2048, "P-384")]
    [InlineData("RSA", 3072, "P-256")]
    [InlineData("EC", null, "P-999")]
    [InlineData("unknown", 2048, null)]
    public async Task RejectsInvalidKeys(string type, int? size, string? curve)
    {
        var result = await UpdateAsync(CreateClient(CertificateState.Missing), new CertificateKeyPolicy { KeyType = type, KeySize = size, KeyCurveName = curve });

        Assert.Equal(400, Assert.IsAssignableFrom<ObjectResult>(result).StatusCode);
    }

    [Fact]
    public async Task WhenKeyReuseIsEnabled_RejectsChangeWithoutWriting()
    {
        var certificate = CreateCertificate(CertificateState.Managed);
        certificate.Policy.ReuseKey = true;
        var client = new FakeCertificateClient(certificate);

        var result = await UpdateAsync(client, new CertificateKeyPolicy { KeyType = "EC", KeyCurveName = "P-384" });

        AssertProblem(result, StatusCodes.Status409Conflict, "key reuse");
        Assert.Null(client.UpdatedPolicy);
        Assert.True(certificate.Policy.ReuseKey);
        Assert.Equal(CertificateKeyType.Rsa, certificate.Policy.KeyType);
    }

    [Theory]
    [InlineData("RSA", "EC-HSM")]
    [InlineData("RSA-HSM", "EC")]
    public async Task RejectsChangesToHsmProtectionWithoutWriting(string originalType, string requestedType)
    {
        var certificate = CreateCertificate(CertificateState.Managed);
        certificate.Policy.KeyType = originalType;
        var client = new FakeCertificateClient(certificate);

        var result = await UpdateAsync(client, new CertificateKeyPolicy { KeyType = requestedType, KeyCurveName = "P-384" });

        AssertProblem(result, StatusCodes.Status400BadRequest, "HSM protection");
        Assert.Null(client.UpdatedPolicy);
    }

    [Theory]
    [InlineData("EC", "EC", 384, "P-384", false)]
    [InlineData("EC", "RSA", 4096, null, false)]
    [InlineData("EC", "RSA", 3072, null, null)]
    [InlineData("EC-HSM", "RSA-HSM", 3072, null, false)]
    [InlineData("RSA-HSM", "EC-HSM", 384, "P-384", false)]
    public async Task PreservesCertificateAndKeyReuse(string originalType, string type, int expectedSize, string? curve, bool? reuseKey)
    {
        var certificate = CreateCertificate(CertificateState.Managed);
        certificate.Policy.ReuseKey = reuseKey;
        certificate.Policy.KeyType = originalType;
        if (originalType is "EC" or "EC-HSM")
        {
            certificate.Policy.KeySize = null;
            certificate.Policy.KeyCurveName = "P-256";
        }

        var client = new FakeCertificateClient(certificate);

        var result = await UpdateAsync(client, new CertificateKeyPolicy { KeyType = type, KeySize = curve is null ? expectedSize : null, KeyCurveName = curve });

        Assert.IsType<OkResult>(result);
        Assert.NotNull(client.UpdatedPolicy);
        Assert.Null(client.UpdatedPolicy.Subject);
        Assert.Null(client.UpdatedPolicy.ReuseKey);
        Assert.Equal("CN=example.com", certificate.Policy.Subject);
        var renewal = await CreateOperationService(client).GetCertificatePolicyAsync("example-com", TestContext.Current.CancellationToken);
        Assert.Equal(type, renewal.KeyType);
        Assert.Equal(expectedSize, renewal.KeySize);
        Assert.Equal(curve, renewal.KeyCurveName);
        Assert.Equal(reuseKey, renewal.ReuseKey);
        Assert.True(renewal.UsePrevalidatedAuthorization);
        Assert.Equal("example.com", Assert.Single(renewal.DnsNames));
    }

    [Fact]
    public async Task ConcurrentExternalReuseChangeIsPreservedAndReported()
    {
        var certificate = CreateCertificate(CertificateState.Managed);
        certificate.Policy.ReuseKey = false;
        var client = new FakeCertificateClient(certificate) { BeforeUpdate = () => certificate.Policy.ReuseKey = true };

        var result = await UpdateAsync(client, new CertificateKeyPolicy { KeyType = "EC", KeyCurveName = "P-384" });

        AssertProblem(result, StatusCodes.Status409Conflict, "Key reuse");
        Assert.NotNull(client.UpdatedPolicy);
        Assert.Null(client.UpdatedPolicy.ReuseKey);
        Assert.True(certificate.Policy.ReuseKey);
    }

    [Fact]
    public async Task RejectsPendingCertificateOperation()
    {
        var client = new FakeCertificateClient(CreateCertificate(CertificateState.Managed)) { Pending = true };

        var result = await UpdateAsync(client, new CertificateKeyPolicy { KeyType = "EC", KeyCurveName = "P-384" });

        AssertProblem(result, StatusCodes.Status409Conflict, "pending");
        Assert.Null(client.UpdatedPolicy);
    }

    [Theory]
    [InlineData(400, "Key Vault rejected the policy")]
    [InlineData(404, "The certificate 'example-com' was not found.")]
    [InlineData(409, "Key Vault rejected the policy")]
    public async Task ReportsKeyVaultFailureDuringPolicyWrite(int status, string expectedDetail)
    {
        var client = new FakeCertificateClient(CreateCertificate(CertificateState.Managed))
        {
            BeforeUpdate = () => throw new Azure.RequestFailedException(status, "Key Vault rejection")
        };

        var result = await UpdateAsync(client, new CertificateKeyPolicy { KeyType = "EC", KeyCurveName = "P-384" });

        AssertProblem(result, status, expectedDetail);
    }

    [Theory]
    [InlineData("P-256", 256)]
    [InlineData("P-256K", 256)]
    [InlineData("P-384", 384)]
    [InlineData("P-521", 521)]
    public async Task SendsMatchingCurveAndSizeToKeyVault(string curve, int size)
    {
        using var handler = new PolicyHandler();
        using var http = new HttpClient(handler);
        var client = new CertificateClient(new Uri("https://test.vault.example/"), new TestCredential(),
            new CertificateClientOptions { Transport = new HttpClientTransport(http) });

        var keyPolicy = new CertificateKeyPolicy { KeyType = "EC", KeyCurveName = curve };
        Assert.IsType<OkResult>(await UpdateAsync(client, keyPolicy));

        using var body = JsonDocument.Parse(handler.Body!);
        var key = Assert.Single(body.RootElement.EnumerateObject());
        Assert.Equal("key_props", key.Name);
        Assert.Equal(["crv", "key_size", "kty"], key.Value.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal("EC", key.Value.GetProperty("kty").GetString());
        Assert.Equal(curve, key.Value.GetProperty("crv").GetString());
        Assert.Equal(size, key.Value.GetProperty("key_size").GetInt32());
    }

    private static async Task<IActionResult> UpdateAsync(CertificateClient client, CertificateKeyPolicy policy)
    {
        using var authentication = new AppServiceAuthenticationScope("true");
        var context = CreateHttpContext();
        var function = new UpdateCertificatePolicy(new HttpContextAccessor { HttpContext = context }, new AppRoleService(TestOptions), CreateOperationService(client));

        return await function.HttpStart(context.Request, "example-com", policy);
    }

    private sealed class TestCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => throw new NotSupportedException();
        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => new(new AccessToken("test", DateTimeOffset.UtcNow.AddHours(1)));
    }

    private sealed class PolicyHandler : HttpMessageHandler
    {
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Headers.Authorization is null)
            {
                var challenge = new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized);
                challenge.Headers.WwwAuthenticate.ParseAdd("Bearer authorization=\"https://login.microsoftonline.com/example\", resource=\"https://vault.example\"");
                return challenge;
            }

            if (request.Method == HttpMethod.Get)
            {
                if (request.RequestUri!.AbsolutePath.EndsWith("/pending", StringComparison.Ordinal))
                {
                    return new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
                }

                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new
                    {
                        id = "https://test.vault.example/certificates/example-com/version",
                        tags = CreateCertificate(CertificateState.Managed).Properties.Tags,
                        policy = new { key_props = new { kty = "RSA", key_size = 2048, reuse_key = false } }
                    })
                };
            }

            Assert.Equal(HttpMethod.Patch, request.Method);
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("{}") };
        }
    }
}
