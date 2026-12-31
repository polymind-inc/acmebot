using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Acmebot.App.Providers;

using Azure.Core;
using Azure.Core.Pipeline;
using Azure.ResourceManager;

using Xunit;

namespace Acmebot.App.Tests;

public sealed class AzureDnsProviderTests
{
    private const string Subscription = "11111111-1111-1111-1111-111111111111";
    private static readonly DnsZone s_zone = new()
    {
        Name = "_acme-challenge.example.org",
        Id = $"/subscriptions/{Subscription}/resourceGroups/test/providers/Microsoft.Network/dnsZones/_acme-challenge.example.org"
    };

    [Fact]
    public async Task Add_WhenMissing_CreatesConditionallyWithOwnershipMarker()
    {
        using var handler = new DnsHandler(HttpStatusCode.NotFound, HttpStatusCode.Created);
        await handler.ChangeAsync();

        var write = Assert.Single(handler.Writes);
        Assert.Equal(HttpMethod.Put, write.Method);
        Assert.Equal("*", write.IfNoneMatch);
        Assert.Null(write.IfMatch);
        Assert.Equal("true", write.Properties.GetProperty("metadata").GetProperty("acmebot-ns-apex-created").GetString());
        Assert.Equal(["token"], write.Values);
    }

    [Theory]
    [InlineData(false, HttpStatusCode.Conflict)]
    [InlineData(false, HttpStatusCode.PreconditionFailed)]
    [InlineData(true, HttpStatusCode.Conflict)]
    [InlineData(true, HttpStatusCode.PreconditionFailed)]
    public async Task Write_WhenConflicting_RereadsAndPreservesConcurrentChanges(bool cleanup, HttpStatusCode conflict)
    {
        using var handler = new DnsHandler(HttpStatusCode.OK, conflict, HttpStatusCode.OK, HttpStatusCode.OK)
        {
            Cleanup = cleanup
        };
        await handler.ChangeAsync();

        Assert.Equal(2, handler.Reads);
        Assert.Equal(2, handler.Writes.Count);
        Assert.Equal("\"1\"", handler.Writes[0].IfMatch);
        var retry = handler.Writes[1];
        Assert.Equal(HttpMethod.Put, retry.Method);
        Assert.Null(retry.IfNoneMatch);
        Assert.Equal("\"2\"", retry.IfMatch);
        Assert.Equal(300, retry.Properties.GetProperty("TTL").GetInt32());
        Assert.Equal("other", retry.Properties.GetProperty("metadata").GetProperty("owner").GetString());
        Assert.Equal(cleanup ? ["existing", "new"] : ["existing", "new", "token"], retry.Values);
    }

    [Fact]
    public async Task Cleanup_WhenOwnedSetBecomesEmpty_DeletesConditionally()
    {
        using var handler = new DnsHandler(HttpStatusCode.OK, HttpStatusCode.NoContent) { Cleanup = true, Owned = true };
        await handler.ChangeAsync();

        var write = Assert.Single(handler.Writes);
        Assert.Equal(HttpMethod.Delete, write.Method);
        Assert.Equal("\"1\"", write.IfMatch);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Write_WithoutETag_RefusesMutation(bool cleanup)
    {
        using var handler = new DnsHandler(HttpStatusCode.OK) { Cleanup = cleanup, OmitETag = true };
        await Assert.ThrowsAsync<PreconditionException>(handler.ChangeAsync);
        Assert.Empty(handler.Writes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Write_WhenConflictsPersist_StopsAfterFiveAttempts(bool cleanup)
    {
        var responses = Enumerable.Range(0, 5).SelectMany(_ => new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });
        using var handler = new DnsHandler(responses.ToArray()) { Cleanup = cleanup };
        await Assert.ThrowsAsync<PreconditionException>(handler.ChangeAsync);
        Assert.Equal(5, handler.Reads);
        Assert.Equal(5, handler.Writes.Count);
    }

    private sealed record Write(HttpMethod Method, string? IfMatch, string? IfNoneMatch, JsonElement Properties)
    {
        public string?[] Values => Properties.GetProperty("TXTRecords").EnumerateArray()
            .Select(record => record.GetProperty("value")[0].GetString()).ToArray();
    }

    private sealed class DnsHandler(params HttpStatusCode[] responses) : HttpMessageHandler
    {
        private readonly Queue<HttpStatusCode> _responses = new(responses);
        public bool Cleanup { get; init; }
        public bool Owned { get; init; }
        public bool OmitETag { get; init; }
        public int Reads { get; private set; }
        public List<Write> Writes { get; } = [];

        public Task ChangeAsync()
        {
            var options = new ArmClientOptions { Transport = new HttpClientTransport(this), Retry = { MaxRetries = 0 } };
            var provider = new AzureDnsProvider(new ArmClient(new TestCredential(), Subscription, options));
            var cancellation = TestContext.Current.CancellationToken;
            return Cleanup
                ? provider.RemoveApexTxtValuesAsync(s_zone, ["token"], cancellation)
                : provider.AddApexTxtValuesAsync(s_zone, ["token"], cancellation);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.EndsWith("/TXT/@", Uri.UnescapeDataString(request.RequestUri!.AbsolutePath), StringComparison.OrdinalIgnoreCase);
            var status = _responses.Dequeue();
            if (request.Method == HttpMethod.Get)
            {
                Reads++;
            }
            else
            {
                var properties = request.Method == HttpMethod.Put
                    ? (await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken)).GetProperty("properties")
                    : default;
                Writes.Add(new Write(request.Method, request.Headers.IfMatch.SingleOrDefault()?.ToString(),
                    request.Headers.IfNoneMatch.SingleOrDefault()?.ToString(), properties));
            }

            if (status == HttpStatusCode.NoContent)
            {
                return new HttpResponseMessage(status);
            }

            if ((int)status >= 400)
            {
                return new HttpResponseMessage(status) { Content = JsonContent.Create(new { error = new { code = status.ToString(), message = "Test error" } }) };
            }

            var values = new List<string>();
            if (!Owned)
            {
                values.Add("existing");
                if (Reads > 1)
                {
                    values.Add("new");
                }
            }
            if (Cleanup)
            {
                values.Add("token");
            }

            var data = new
            {
                id = s_zone.Id + "/TXT/@",
                name = "@",
                type = "Microsoft.Network/dnsZones/TXT",
                etag = OmitETag ? null : $"\"{Reads}\"",
                properties = new
                {
                    TTL = 300,
                    metadata = new Dictionary<string, string> { ["owner"] = "other", ["acmebot-ns-apex-created"] = Owned ? "true" : "false" },
                    TXTRecords = values.Select(value => new { value = new[] { value } })
                }
            };
            return new HttpResponseMessage(status) { Content = JsonContent.Create(data, options: JsonSerializerOptions.Default) };
        }
    }

    private sealed class TestCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => new("test", DateTimeOffset.UtcNow.AddHours(1));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }
}
