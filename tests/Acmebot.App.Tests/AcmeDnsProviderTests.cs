using System.Net;
using System.Text.Json;

using Acmebot.App.Extensions;
using Acmebot.App.Options;
using Acmebot.App.Providers;

using Microsoft.Extensions.Configuration;

using Xunit;

namespace Acmebot.App.Tests;

public sealed class AcmeDnsProviderTests
{
    [Theory]
    [InlineData("bücher.example", "xn--bcher-kva.example")]
    [InlineData("example.com", "EXAMPLE.COM")]
    public async Task CreateTxtRecordAsync_FindsNormalizedZone(string configuredName, string lookupName)
    {
        using var handler = new RecordingHandler();
        var provider = new AcmeDnsProvider(CreateOptions(configuredName), handler);
        var listedZone = Assert.Single(await provider.ListZonesAsync(TestContext.Current.CancellationToken));
        var zone = new DnsZone { Id = listedZone.Id, Name = lookupName };

        await provider.CreateTxtRecordAsync(zone, "_acme-challenge", ["token"], TestContext.Current.CancellationToken);

        Assert.Equal(lookupName.ToLowerInvariant(), listedZone.Name.ToLowerInvariant());
        var request = Assert.Single(handler.Requests);
        Assert.Equal(new Uri("https://acme-dns.example/api/update"), request.Uri);
        Assert.Equal("user", request.Username);
        Assert.Equal("password", request.Password);
        Assert.Equal("subdomain", request.Subdomain);
        Assert.Equal("token", request.Txt);
    }

    [Theory]
    [InlineData("bücher.example", "xn--bcher-kva.example")]
    [InlineData("example.com", "EXAMPLE.COM")]
    public async Task ListZonesAsync_RejectsEquivalentZoneNames(string firstName, string secondName)
    {
        var options = CreateOptions(firstName, secondName);

        var provider = new AcmeDnsProvider(options);
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.ListZonesAsync(TestContext.Current.CancellationToken));

        Assert.Contains("zone names must be unique", exception.Message);
    }

    [Fact]
    public async Task CreateTxtRecordAsync_UpdatesTwoDistinctValuesOnceEach()
    {
        using var handler = new RecordingHandler();
        var provider = new AcmeDnsProvider(CreateOptions("example.com"), handler, handler.DelayAsync);
        var zone = Assert.Single(await provider.ListZonesAsync(TestContext.Current.CancellationToken));

        await provider.CreateTxtRecordAsync(zone, "_acme-challenge", ["apex", "wildcard", "apex"], TestContext.Current.CancellationToken);

        Assert.Equal(["apex", "wildcard"], handler.Requests.Select(x => x.Txt));
        Assert.All(handler.Responses, x => Assert.True(x.IsDisposed));
    }

    [Fact]
    public async Task CreateTxtRecordAsync_RejectsMoreThanTwoValuesBeforeUpdating()
    {
        using var handler = new RecordingHandler();
        var provider = new AcmeDnsProvider(CreateOptions("example.com"), handler, handler.DelayAsync);
        var zone = Assert.Single(await provider.ListZonesAsync(TestContext.Current.CancellationToken));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            provider.CreateTxtRecordAsync(zone, "_acme-challenge", ["one", "two", "three"], TestContext.Current.CancellationToken));

        Assert.Contains("at most two distinct TXT values", exception.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task CreateTxtRecordAsync_DisposesFailedResponseAndStopsUpdating()
    {
        using var handler = new RecordingHandler(HttpStatusCode.Forbidden);
        var provider = new AcmeDnsProvider(CreateOptions("example.com"), handler, handler.DelayAsync);
        var zone = Assert.Single(await provider.ListZonesAsync(TestContext.Current.CancellationToken));

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() =>
            provider.CreateTxtRecordAsync(zone, "_acme-challenge", ["one", "two"], TestContext.Current.CancellationToken));

        Assert.Equal(HttpStatusCode.Forbidden, exception.StatusCode);
        Assert.Single(handler.Requests);
        Assert.True(Assert.Single(handler.Responses).IsDisposed);
    }

    [Fact]
    public async Task CreateTxtRecordAsync_RejectsUnmappedChildBeforeUpdatingParent()
    {
        using var handler = new RecordingHandler();
        var provider = new AcmeDnsProvider(CreateOptions("example.com"), handler, handler.DelayAsync);
        var zones = await provider.ListZonesAsync(TestContext.Current.CancellationToken);
        var zone = zones.FindDnsZone("_acme-challenge.www.example.com");

        Assert.NotNull(zone);
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            provider.CreateTxtRecordAsync(zone, "_acme-challenge.www", ["token"], TestContext.Current.CancellationToken));

        Assert.Contains("www.example.com", exception.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task CreateTxtRecordAsync_UsesChildRegistrationWhenBothZonesMatch()
    {
        using var handler = new RecordingHandler();
        var options = CreateOptions("example.com", "www.example.com");
        options.Zones[1].Subdomain = "child";
        options.Zones[1].Username = "child-user";
        var provider = new AcmeDnsProvider(options, handler);
        var zones = await provider.ListZonesAsync(TestContext.Current.CancellationToken);
        var zone = zones.FindDnsZone("_acme-challenge.www.example.com");

        Assert.NotNull(zone);
        await provider.CreateTxtRecordAsync(zone, "_acme-challenge", ["token"], TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("child", request.Subdomain);
        Assert.Equal("child-user", request.Username);
    }

    [Theory]
    [InlineData("subdomain")]
    [InlineData("SUBDOMAIN")]
    public async Task ListZonesAsync_RejectsSharedRegistration(string subdomain)
    {
        var options = CreateOptions("example.com", "www.example.com");
        options.Zones[1].Subdomain = subdomain;

        var provider = new AcmeDnsProvider(options);
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.ListZonesAsync(TestContext.Current.CancellationToken));

        Assert.Contains("Subdomain", exception.Message);
    }

    [Fact]
    public async Task CreateTxtRecordAsync_ImmediateRedeliveryStartsInANewSecond()
    {
        using var handler = new RecordingHandler();
        var provider = new AcmeDnsProvider(CreateOptions("example.com"), handler, handler.DelayAsync);
        var token = TestContext.Current.CancellationToken;
        var zone = Assert.Single(await provider.ListZonesAsync(token));

        await provider.CreateTxtRecordAsync(zone, "_acme-challenge", ["apex", "wildcard"], token);
        await provider.CreateTxtRecordAsync(zone, "_acme-challenge", ["apex", "wildcard"], token);

        Assert.Equal([1L, 1L, 2L, 2L], handler.Seconds);
        Assert.Equal(["apex", "wildcard", "apex", "wildcard"], handler.Requests.Select(x => x.Txt));
    }

    [Theory]
    [InlineData("Endpoint", null)]
    [InlineData("Endpoint", " ")]
    [InlineData("Endpoint", "http://dns.example/")]
    [InlineData("Endpoint", "ftp://dns.example/")]
    [InlineData("Zones:0:Name", null)]
    [InlineData("Zones:0:Name", " ")]
    [InlineData("Zones:0:Subdomain", null)]
    [InlineData("Zones:0:Subdomain", " ")]
    [InlineData("Zones:0:Username", null)]
    [InlineData("Zones:0:Username", " ")]
    [InlineData("Zones:0:Password", null)]
    [InlineData("Zones:0:Password", " ")]
    [InlineData("PropagationSeconds", "-1")]
    public async Task ListZonesAsync_RejectsInvalidBoundSettingsWithoutExposingCredentials(string setting, string? value)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Acmebot:AcmeDns:Endpoint"] = "https://dns.example/",
            ["Acmebot:AcmeDns:Zones:0:Name"] = "example.com",
            ["Acmebot:AcmeDns:Zones:0:Subdomain"] = "registration",
            ["Acmebot:AcmeDns:Zones:0:Username"] = "credential-marker-user",
            ["Acmebot:AcmeDns:Zones:0:Password"] = "credential-marker-password"
        };
        var key = $"Acmebot:AcmeDns:{setting}";
        if (value is null)
        {
            settings.Remove(key);
        }
        else
        {
            settings[key] = value;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var options = configuration.GetSection("Acmebot").Get<AcmebotOptions>()!;
        var provider = new AcmeDnsProvider(options.AcmeDns!);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.ListZonesAsync(TestContext.Current.CancellationToken));

        Assert.Contains(key, exception.Message);
        Assert.DoesNotContain("credential-marker", exception.Message);
    }

    [Fact]
    public async Task ListZonesAsync_RequiresAtLeastOneMapping()
    {
        var provider = new AcmeDnsProvider(CreateOptions());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.ListZonesAsync(TestContext.Current.CancellationToken));

        Assert.Contains("Acmebot:AcmeDns:Zones", exception.Message);
    }

    [Fact]
    public async Task ListZonesAsync_AllowsZeroPropagationDelay()
    {
        var options = CreateOptions("example.com");
        options.PropagationSeconds = 0;
        var provider = new AcmeDnsProvider(options);

        Assert.Single(await provider.ListZonesAsync(TestContext.Current.CancellationToken));
        Assert.Equal(TimeSpan.Zero, provider.PropagationDelay);
    }

    private static AcmeDnsOptions CreateOptions(params string[] names) => new()
    {
        Endpoint = "https://acme-dns.example/api",
        Zones = names.Select(name => new AcmeDnsZoneOptions
        {
            Name = name,
            Subdomain = "subdomain",
            Username = "user",
            Password = "password"
        }).ToArray()
    };

    private sealed record RecordedRequest(Uri? Uri, string Username, string Password, string? Subdomain, string? Txt);

    private sealed class RecordingHandler(HttpStatusCode statusCode = HttpStatusCode.OK) : HttpMessageHandler
    {
        private TimeSpan _elapsed;

        public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _elapsed += delay;
            return Task.CompletedTask;
        }

        public List<long> Seconds { get; } = [];
        public List<RecordedRequest> Requests { get; } = [];
        public List<TrackingContent> Responses { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Contains(request.Headers.UserAgent, x => x.Product?.Name == "Acmebot");
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            Seconds.Add((long)_elapsed.TotalSeconds);
            Requests.Add(new RecordedRequest(request.RequestUri,
                Assert.Single(request.Headers.GetValues("X-Api-User")),
                Assert.Single(request.Headers.GetValues("X-Api-Key")),
                body.RootElement.GetProperty("subdomain").GetString(),
                body.RootElement.GetProperty("txt").GetString()));

            var content = new TrackingContent();
            Responses.Add(content);
            return new HttpResponseMessage(statusCode) { Content = content };
        }
    }

    private sealed class TrackingContent() : StringContent("{}")
    {
        public bool IsDisposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }
}
