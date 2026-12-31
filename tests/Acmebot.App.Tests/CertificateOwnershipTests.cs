using System.Text.Json;

using Acmebot.App.Acme;
using Acmebot.App.Functions.Http;
using Acmebot.App.Functions.Orchestration;
using Acmebot.App.Models;
using Acmebot.App.Services;

using Azure.Security.KeyVault.Certificates;

using Microsoft.AspNetCore.Http;
using Microsoft.DurableTask;
using Microsoft.DurableTask.Client;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

using static Acmebot.App.Tests.CertificateTestSupport;

namespace Acmebot.App.Tests;

[Collection(AppServiceAuthenticationCollection.Name)]
public sealed class CertificateOwnershipTests
{
    [Fact]
    public async Task AddCertificate_WithPrevalidatedAuthorization_AllowsMissingDnsProvider()
    {
        using var authentication = new AppServiceAuthenticationScope("true");
        var context = CreateHttpContext();
        var starter = new RecordingDurableTaskClient();
        var policy = JsonSerializer.Deserialize<CertificatePolicyItem>("""
            {"certificateName":"example-com","dnsNames":["example.com"],"keyType":"RSA","keySize":2048,"usePrevalidatedAuthorization":true}
            """)!;

        await Assert.ThrowsAsync<ReachedOperationException>(() => CreateAddCertificate(context, CertificateState.Missing).HttpStart(context.Request, policy, starter));

        var scheduledPolicy = Assert.IsType<CertificatePolicyItem>(starter.Input);
        Assert.True(scheduledPolicy.UsePrevalidatedAuthorization);
        Assert.Equal("", scheduledPolicy.DnsProviderName);
    }

    [Theory]
    [InlineData(CertificateState.Missing, null, false)]
    [InlineData(CertificateState.Managed, null, false)]
    [InlineData(CertificateState.OtherEndpoint, null, false)]
    [InlineData(CertificateState.Managed, "true", true)]
    [InlineData(CertificateState.Unmanaged, "true", true)]
    [InlineData(CertificateState.Unmanaged, "True", true)]
    public async Task AddCertificate_WhenReplacementIsAllowed_SchedulesIssuance(CertificateState state, string? replaceExisting, bool expectedReplaceExisting)
    {
        using var authentication = new AppServiceAuthenticationScope("true");
        var context = CreateHttpContext(replaceExisting);
        var starter = new RecordingDurableTaskClient();

        await Assert.ThrowsAsync<ReachedOperationException>(() => CreateAddCertificate(context, state).HttpStart(context.Request, CreatePolicy(), starter));

        var policy = Assert.IsType<CertificatePolicyItem>(starter.Input);
        Assert.Equal("example-com", policy.CertificateName);
        Assert.Equal(expectedReplaceExisting, policy.ReplaceExisting);
    }

    [Fact]
    public async Task AddCertificate_WhenRequestBodySetsReplaceExisting_UsesOnlyQueryParameter()
    {
        using var authentication = new AppServiceAuthenticationScope("true");
        var context = CreateHttpContext();
        var starter = new RecordingDurableTaskClient();
        var policy = CreatePolicy();
        policy.ReplaceExisting = true;
        policy.IsRenewal = true;

        await Assert.ThrowsAsync<ReachedOperationException>(() => CreateAddCertificate(context, CertificateState.Managed).HttpStart(context.Request, policy, starter));

        Assert.False(Assert.IsType<CertificatePolicyItem>(starter.Input).ReplaceExisting);
        Assert.False(Assert.IsType<CertificatePolicyItem>(starter.Input).IsRenewal);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("false", false)]
    [InlineData("1", false)]
    [InlineData("yes", false)]
    // The request body alone can never authorize replacement.
    [InlineData(null, true)]
    public async Task AddCertificate_WhenUnmanagedCertificateExistsWithoutOptIn_ReturnsConflict(string? replaceExisting, bool bodyReplaceExisting)
    {
        using var authentication = new AppServiceAuthenticationScope("true");
        var context = CreateHttpContext(replaceExisting);
        var starter = new RecordingDurableTaskClient();
        var policy = CreatePolicy();
        policy.ReplaceExisting = bodyReplaceExisting;

        var result = await CreateAddCertificate(context, CertificateState.Unmanaged).HttpStart(context.Request, policy, starter);

        AssertProblem(result, StatusCodes.Status409Conflict, "replaceExisting=true");
        Assert.Null(starter.Input);
    }

    [Theory]
    [InlineData(CertificateState.Managed)]
    [InlineData(CertificateState.OtherEndpoint)]
    public async Task RenewCertificate_WhenManagedByAcmebot_SchedulesIssuanceWithoutCertificateId(CertificateState state)
    {
        using var authentication = new AppServiceAuthenticationScope("true");
        var context = CreateHttpContext();
        var starter = new RecordingDurableTaskClient();

        await Assert.ThrowsAsync<ReachedOperationException>(() => CreateRenewCertificate(context, state).HttpStart(context.Request, "example-com", starter));

        var policy = Assert.IsType<CertificatePolicyItem>(starter.Input);
        Assert.Equal("example-com", policy.CertificateName);
        Assert.Equal("Azure DNS", policy.DnsProviderName);
        Assert.True(policy.UsePrevalidatedAuthorization);
        Assert.Null(policy.CertificateId);
        Assert.True(policy.IsRenewal);
        Assert.False(policy.ReplaceExisting);
    }

    [Theory]
    [InlineData(CertificateState.Missing, false)]
    [InlineData(CertificateState.Managed, false)]
    [InlineData(CertificateState.OtherEndpoint, false)]
    [InlineData(CertificateState.Unmanaged, true)]
    public async Task FinalizeOrder_WhenCertificateCanBeWritten_CreatesKeyVaultCertificate(CertificateState state, bool replaceExisting)
    {
        var client = CreateClient(state);
        var policy = CreatePolicy();
        policy.ReplaceExisting = replaceExisting;

        // The fake throws once a Key Vault certificate operation starts, proving the ownership recheck passed.
        await Assert.ThrowsAsync<ReachedOperationException>(() => CreateOrderActivities(client).FinalizeOrder((policy, null!), TestContext.Current.CancellationToken));

        Assert.Equal(1, client.CreateCount);
    }

    [Fact]
    public async Task FinalizeOrder_CancellationStopsBeforeAccessingKeyVault()
    {
        var client = CreateClient(CertificateState.Managed);
        var activities = CreateOrderActivities(client);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => activities.FinalizeOrder((CreatePolicy(), null!), cancellation.Token));

        Assert.Equal(0, client.ReadCount);
        Assert.Equal(0, client.CreateCount);
    }

    [Fact]
    public async Task FinalizeOrder_ExplicitIssuanceKeepsRequestedKeySettings()
    {
        var client = CreateClient(CertificateState.Managed);
        var policy = CreatePolicy();
        policy.KeySize = 4096;

        await Assert.ThrowsAsync<ReachedOperationException>(() => CreateOrderActivities(client).FinalizeOrder((policy, null!), TestContext.Current.CancellationToken));

        Assert.Equal(4096, client.CreatedPolicy?.KeySize);
    }

    [Fact]
    public async Task FinalizeOrder_RenewalDoesNotRecreateDeletedCertificate()
    {
        var client = CreateClient(CertificateState.Missing);
        var policy = CreatePolicy();
        policy.IsRenewal = true;

        var error = await Assert.ThrowsAsync<Azure.RequestFailedException>(() =>
            CreateOrderActivities(client).FinalizeOrder((policy, null!), TestContext.Current.CancellationToken));

        Assert.Equal(404, error.Status);
        Assert.Equal(0, client.CreateCount);
    }

    [Fact]
    public async Task FinalizeOrder_WhenCertificateBecameUnmanagedWithoutOptIn_DoesNotWriteKeyVault()
    {
        var client = CreateClient(CertificateState.Unmanaged);

        var exception = await Assert.ThrowsAsync<PreconditionException>(() => CreateOrderActivities(client).FinalizeOrder((CreatePolicy(), null!), TestContext.Current.CancellationToken));

        Assert.Contains("replaceExisting=true", exception.Message);
        Assert.Equal(0, client.CreateCount);
    }

    [Theory]
    [InlineData(CertificateState.Missing, StatusCodes.Status404NotFound)]
    [InlineData(CertificateState.Unmanaged, StatusCodes.Status409Conflict)]
    public async Task RenewCertificate_WhenNotManagedByAcmebot_ReturnsProblem(CertificateState state, int expectedStatusCode)
    {
        using var authentication = new AppServiceAuthenticationScope("true");
        var context = CreateHttpContext();
        var starter = new RecordingDurableTaskClient();

        var result = await CreateRenewCertificate(context, state).HttpStart(context.Request, "example-com", starter);

        AssertProblem(result, expectedStatusCode, "example-com");
        Assert.Null(starter.Input);
    }

    [Fact]
    public async Task RevokeCertificate_WhenIssuedByCurrentEndpoint_RevokesCertificate()
    {
        using var authentication = new AppServiceAuthenticationScope("true");
        var context = CreateHttpContext();

        // The ACME state store throws once revocation starts, proving the ownership checks passed.
        await Assert.ThrowsAsync<ReachedOperationException>(() => CreateRevokeCertificate(context, CertificateState.Managed).HttpStart(context.Request, "example-com"));
    }

    [Theory]
    [InlineData(CertificateState.Missing, StatusCodes.Status404NotFound)]
    [InlineData(CertificateState.Unmanaged, StatusCodes.Status409Conflict)]
    [InlineData(CertificateState.OtherEndpoint, StatusCodes.Status409Conflict)]
    public async Task RevokeCertificate_WhenNotIssuedByCurrentEndpoint_ReturnsProblem(CertificateState state, int expectedStatusCode)
    {
        using var authentication = new AppServiceAuthenticationScope("true");
        var context = CreateHttpContext();

        var result = await CreateRevokeCertificate(context, state).HttpStart(context.Request, "example-com");

        AssertProblem(result, expectedStatusCode, "example-com");
    }

    private static AddCertificate CreateAddCertificate(HttpContext context, CertificateState state)
        => new(new HttpContextAccessor { HttpContext = context }, new AppRoleService(TestOptions), CreateOperationService(state), NullLogger<AddCertificate>.Instance);

    private static RenewCertificate CreateRenewCertificate(HttpContext context, CertificateState state)
        => new(new HttpContextAccessor { HttpContext = context }, new AppRoleService(TestOptions), CreateOperationService(state), NullLogger<RenewCertificate>.Instance);

    private static RevokeCertificate CreateRevokeCertificate(HttpContext context, CertificateState state)
        => new(new HttpContextAccessor { HttpContext = context }, new AppRoleService(TestOptions), CreateOperationService(state), TestOptions, NullLogger<RevokeCertificate>.Instance);

    private static AcmeOrderActivities CreateOrderActivities(CertificateClient client)
        => new(new AcmeClientFactory(TestOptions, new ThrowingStateStore()), client, null!, TestOptions, NullLogger<AcmeOrderActivities>.Instance);

    private static CertificatePolicyItem CreatePolicy() => new()
    {
        CertificateName = "example-com",
        DnsNames = ["example.com"],
        DnsProviderName = "Azure DNS",
        KeyType = "RSA",
        KeySize = 2048
    };

    private sealed class RecordingDurableTaskClient() : DurableTaskClient("test")
    {
        public object? Input { get; private set; }

        // Record the input and stop before the function builds its status URL, which needs routing.
        public override Task<string> ScheduleNewOrchestrationInstanceAsync(TaskName orchestratorName, object? input = null, StartOrchestrationOptions? options = null, CancellationToken cancellation = default)
        {
            Input = input;

            throw new ReachedOperationException();
        }

        public override Task RaiseEventAsync(string instanceId, string eventName, object? eventPayload = null, CancellationToken cancellation = default) => throw new NotSupportedException();
        public override Task<OrchestrationMetadata> WaitForInstanceStartAsync(string instanceId, bool getInputsAndOutputs = false, CancellationToken cancellation = default) => throw new NotSupportedException();
        public override Task<OrchestrationMetadata> WaitForInstanceCompletionAsync(string instanceId, bool getInputsAndOutputs = false, CancellationToken cancellation = default) => throw new NotSupportedException();
        public override Task SuspendInstanceAsync(string instanceId, string? reason = null, CancellationToken cancellation = default) => throw new NotSupportedException();
        public override Task ResumeInstanceAsync(string instanceId, string? reason = null, CancellationToken cancellation = default) => throw new NotSupportedException();
        public override Task<OrchestrationMetadata?> GetInstancesAsync(string instanceId, bool getInputsAndOutputs = false, CancellationToken cancellation = default) => throw new NotSupportedException();
        public override Microsoft.DurableTask.AsyncPageable<OrchestrationMetadata> GetAllInstancesAsync(OrchestrationQuery? filter = null) => throw new NotSupportedException();
        public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
