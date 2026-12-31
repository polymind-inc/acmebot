using System.Security.Claims;
using System.Text.Json;

using Acmebot.App.Acme;
using Acmebot.App.Options;
using Acmebot.App.Services;

using Azure;
using Azure.Security.KeyVault.Certificates;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using Xunit;

namespace Acmebot.App.Tests;

public enum CertificateState
{
    Missing,
    Managed,
    OtherEndpoint,
    Unmanaged
}

internal static class CertificateTestSupport
{
    internal static IOptions<AcmebotOptions> TestOptions { get; } = Microsoft.Extensions.Options.Options.Create(new AcmebotOptions
    {
        Contacts = "admin@example.com",
        Endpoint = new Uri("https://acme.example/directory"),
        VaultBaseUrl = "https://vault.example/"
    });

    private static readonly IServiceProvider s_requestServices = new ServiceCollection()
        .AddLogging()
        .AddMvcCore()
        .AddDataAnnotations()
        .Services
        .BuildServiceProvider();

    internal static FakeCertificateClient CreateClient(CertificateState state)
        => new(state == CertificateState.Missing ? null : CreateCertificate(state));

    internal static CertificateOperationService CreateOperationService(CertificateState state)
        => CreateOperationService(CreateClient(state));

    internal static CertificateOperationService CreateOperationService(CertificateClient client)
        => new(new AcmeClientFactory(TestOptions, new ThrowingStateStore()), client, TestOptions);

    internal static DefaultHttpContext CreateHttpContext(string? replaceExisting = null)
    {
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "admin@example.com")], "aad")),
            // Model validation and problem responses resolve their MVC services from the request.
            RequestServices = s_requestServices
        };

        if (replaceExisting is not null)
        {
            context.Request.QueryString = QueryString.Create("replaceExisting", replaceExisting);
        }

        return context;
    }

    internal static KeyVaultCertificateWithPolicy CreateCertificate(CertificateState state)
    {
        var names = new SubjectAlternativeNames();
        names.DnsNames.Add("example.com");
        var policy = new CertificatePolicy(WellKnownIssuerNames.Unknown, "CN=example.com", names)
        {
            KeyType = CertificateKeyType.Rsa,
            KeySize = 2048
        };
        var properties = CertificateModelFactory.CertificateProperties(
            id: new Uri("https://vault.example/certificates/example-com/version"),
            name: "example-com");

        if (state != CertificateState.Unmanaged)
        {
            properties.Tags["Acmebot"] = JsonSerializer.Serialize(new
            {
                endpoint = state == CertificateState.Managed ? "acme.example" : "other.example",
                dnsProvider = "Azure DNS",
                usePrevalidatedAuthorization = true,
                certificateId = "certificate-id"
            });
        }

        return CertificateModelFactory.KeyVaultCertificateWithPolicy(properties, null, null, [], policy);
    }

    internal static void AssertProblem(IActionResult result, int expectedStatusCode, string expectedDetail)
    {
        var objectResult = Assert.IsType<ObjectResult>(result, exactMatch: false);
        var problem = Assert.IsType<ProblemDetails>(objectResult.Value);

        Assert.Equal(expectedStatusCode, objectResult.StatusCode);
        Assert.Contains(expectedDetail, problem.Detail);
    }

    internal sealed class ReachedOperationException : Exception;

    private sealed class PendingOperation : CertificateOperation
    {
        public override CertificateOperationProperties Properties { get; } = CertificateModelFactory.CertificateOperationProperties(status: "inProgress");
    }

    internal sealed class FakeCertificateClient(KeyVaultCertificateWithPolicy? certificate) : CertificateClient
    {
        public bool Pending { get; init; }
        public Action? BeforeUpdate { get; init; }

        public override Task<CertificateOperation> GetCertificateOperationAsync(string certificateName, CancellationToken cancellationToken = default)
            => Pending ? Task.FromResult<CertificateOperation>(new PendingOperation()) : throw new RequestFailedException(404, "No pending operation");

        public CertificatePolicy? UpdatedPolicy { get; private set; }

        public override Task<Response<CertificatePolicy>> UpdateCertificatePolicyAsync(string certificateName, CertificatePolicy policy, CancellationToken cancellationToken = default)
        {
            Assert.Equal("example-com", certificateName);
            UpdatedPolicy = policy;
            BeforeUpdate?.Invoke();
            certificate!.Policy.KeyType = policy.KeyType;
            certificate.Policy.KeySize = policy.KeySize;
            certificate.Policy.KeyCurveName = policy.KeyCurveName;
            certificate.Policy.ReuseKey = policy.ReuseKey ?? certificate.Policy.ReuseKey;
            return Task.FromResult(Response.FromValue(certificate.Policy, null!));
        }

        public int ReadCount { get; private set; }

        public override Task<Response<KeyVaultCertificateWithPolicy>> GetCertificateAsync(string certificateName, CancellationToken cancellationToken = default)
        {
            ReadCount++;
            Assert.Equal("example-com", certificateName);

            return certificate is null
                ? Task.FromException<Response<KeyVaultCertificateWithPolicy>>(new RequestFailedException(404, "Not found"))
                : Task.FromResult(Response.FromValue(certificate, null!));
        }

        public int CreateCount { get; private set; }
        public CertificatePolicy? CreatedPolicy { get; private set; }

        public override Task<CertificateOperation> StartCreateCertificateAsync(string certificateName, CertificatePolicy policy, bool? enabled = null, IDictionary<string, string>? tags = null, bool? preserveCertificateOrder = null, CancellationToken cancellationToken = default)
        {
            CreateCount++;
            CreatedPolicy = policy;

            throw new ReachedOperationException();
        }
    }

    internal sealed class ThrowingStateStore : IAcmeStateStore
    {
        public Task<IAcmeStateStoreLock> AcquireLockAsync(CancellationToken cancellationToken = default) => throw new ReachedOperationException();
        public Task<TState?> LoadAsync<TState>(string path, CancellationToken cancellationToken = default) => throw new ReachedOperationException();
        public Task<bool> TryCreateAsync<TState>(TState value, string path, CancellationToken cancellationToken = default) => throw new ReachedOperationException();
        public Task SaveAsync<TState>(TState value, string path, CancellationToken cancellationToken = default) => throw new ReachedOperationException();
    }
}
