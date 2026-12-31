using System.Net;

using Acmebot.App.Services;

using Azure;
using Azure.Core.Pipeline;
using Azure.Storage.Blobs;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace Acmebot.App.Tests;

public sealed class BlobDistributedLockProviderTests
{
    private static readonly Uri s_endpoint = new("https://acme.example/directory");

    [Fact]
    public async Task AcquireAsync_IndependentProvidersWaitForLeaseAndReuseLockBlob()
    {
        using var handler = new LeaseStorageHandler();
        using var httpClient = new HttpClient(handler);
        var firstProvider = CreateProvider(httpClient);
        var secondProvider = CreateProvider(httpClient);
        var owner = await firstProvider.AcquireAsync(LockNames.Account(s_endpoint), TestContext.Current.CancellationToken);

        try
        {
            var waiting = secondProvider.AcquireAsync(LockNames.Account(s_endpoint), TestContext.Current.CancellationToken);

            Assert.False(waiting.IsCompleted);
            Assert.Equal(1, handler.AcquiredLeases);
            Assert.Equal("/acmebot-state/locks/accounts/acme.example", handler.LockPath);

            await owner.DisposeAsync();
            await using var next = await waiting.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            Assert.Equal(2, handler.AcquiredLeases);
            Assert.Equal(1, handler.CreatedBlobs);
        }
        finally
        {
            await owner.DisposeAsync();
        }
    }

    [Fact]
    public async Task AcquireAsync_WhenContended_CanBeCancelled()
    {
        using var handler = new LeaseStorageHandler();
        using var httpClient = new HttpClient(handler);
        await using var owner = await CreateProvider(httpClient).AcquireAsync(LockNames.Account(s_endpoint), TestContext.Current.CancellationToken);
        using var cancellation = new CancellationTokenSource();
        var waiting = CreateProvider(httpClient).AcquireAsync(LockNames.Account(s_endpoint), cancellation.Token);

        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        Assert.Equal(1, handler.AcquiredLeases);
    }

    [Fact]
    public async Task AcquireAsync_WhenForbidden_PropagatesErrorWithoutRetrying()
    {
        using var handler = new LeaseStorageHandler { ForbidAcquire = true };
        using var httpClient = new HttpClient(handler);

        var error = await Assert.ThrowsAsync<RequestFailedException>(() => CreateProvider(httpClient).AcquireAsync(LockNames.Account(s_endpoint), TestContext.Current.CancellationToken));

        Assert.Equal(403, error.Status);
        Assert.Equal(1, handler.AcquireAttempts);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(50)]
    public async Task AcquireAsync_WhenResponseIsLate_ReleasesLeaseWithoutStartingWork(int delaySeconds)
    {
        var clock = new TestClock();
        using var handler = new LeaseStorageHandler { OnAcquire = () => clock.Advance(TimeSpan.FromSeconds(delaySeconds)) };
        using var httpClient = new HttpClient(handler);
        var provider = CreateProvider(httpClient, clock);

        await Assert.ThrowsAsync<TimeoutException>(async () =>
        {
            await using var handle = await provider.AcquireAsync("delayed", TestContext.Current.CancellationToken);
        });

        Assert.Equal(1, handler.ReleasedLeases);
    }

    private sealed class TestClock : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        public void Advance(TimeSpan elapsed) => _timestamp += elapsed.Ticks;
    }

    private static BlobDistributedLockProvider CreateProvider(HttpClient httpClient, TimeProvider? clock = null)
    {
        var clientOptions = new BlobClientOptions { Transport = new HttpClientTransport(httpClient) };
        clientOptions.Retry.MaxRetries = 0;
        var container = new BlobContainerClient(new Uri("https://storage.example/acmebot-state"), clientOptions);

        return new BlobDistributedLockProvider(container, NullLogger<BlobDistributedLockProvider>.Instance, clock);
    }

    private sealed class LeaseStorageHandler : HttpMessageHandler
    {
        private readonly Lock _gate = new();
        private bool _containerExists;
        private readonly Dictionary<string, string?> _leases = new();
        private readonly List<HttpResponseMessage> _responses = [];

        public bool ForbidAcquire { get; init; }
        public Action? OnAcquire { get; init; }
        public int ReleasedLeases { get; private set; }
        public int AcquireAttempts { get; private set; }
        public int AcquiredLeases { get; private set; }
        public int CreatedBlobs => _leases.Count;
        public string? LockPath { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            lock (_gate)
            {
                if (request.RequestUri!.Query.Contains("restype=container", StringComparison.Ordinal))
                {
                    if (_containerExists)
                    {
                        return Task.FromResult(Error(HttpStatusCode.Conflict, "ContainerAlreadyExists"));
                    }

                    _containerExists = true;
                    return Task.FromResult(CreateResponse(HttpStatusCode.Created));
                }

                LockPath = request.RequestUri.AbsolutePath;

                if (!request.Headers.TryGetValues("x-ms-lease-action", out var actions))
                {
                    Assert.Contains("*", request.Headers.GetValues("If-None-Match"));

                    if (!_leases.TryAdd(LockPath, null))
                    {
                        return Task.FromResult(Error(HttpStatusCode.Conflict, "BlobAlreadyExists"));
                    }

                    return Task.FromResult(CreateResponse(HttpStatusCode.Created));
                }

                switch (actions.Single())
                {
                    case "acquire":
                        AcquireAttempts++;
                        Assert.Equal("60", request.Headers.GetValues("x-ms-lease-duration").Single());

                        if (ForbidAcquire)
                        {
                            return Task.FromResult(Error(HttpStatusCode.Forbidden, "AuthorizationPermissionMismatch"));
                        }

                        if (_leases[LockPath] is not null)
                        {
                            return Task.FromResult(Error(HttpStatusCode.Conflict, "LeaseAlreadyPresent"));
                        }

                        _leases[LockPath] = Guid.NewGuid().ToString();
                        AcquiredLeases++;
                        OnAcquire?.Invoke();
                        var acquired = CreateResponse(HttpStatusCode.Created);
                        acquired.Headers.Add("x-ms-lease-id", _leases[LockPath]);
                        return Task.FromResult(acquired);
                    case "release":
                        Assert.Equal(_leases[LockPath], request.Headers.GetValues("x-ms-lease-id").Single());
                        _leases[LockPath] = null;
                        ReleasedLeases++;
                        return Task.FromResult(CreateResponse(HttpStatusCode.OK));
                    default:
                        throw new InvalidOperationException("Unexpected lease action.");
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                foreach (var response in _responses)
                {
                    response.Dispose();
                }

                _responses.Clear();
            }

            base.Dispose(disposing);
        }

        private HttpResponseMessage CreateResponse(HttpStatusCode status)
        {
            var response = new HttpResponseMessage(status);
            _responses.Add(response);
            return response;
        }

        private HttpResponseMessage Error(HttpStatusCode status, string code)
        {
            var response = CreateResponse(status);
            response.Content = new StringContent($"<Error><Code>{code}</Code><Message>{code}</Message></Error>");
            response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/xml");
            response.Headers.Add("x-ms-error-code", code);

            return response;
        }
    }
}
