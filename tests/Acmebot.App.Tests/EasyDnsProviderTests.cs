using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

using Acmebot.App.Options;
using Acmebot.App.Providers;

using Xunit;

namespace Acmebot.App.Tests;

public sealed class EasyDnsProviderTests
{
    private static readonly EasyDnsOptions s_options = new() { ApiToken = "test-token", ApiKey = "test-key" };

    [Fact]
    public async Task ListZonesAsync_SendsBasicCredentialsAndReturnsDomains()
    {
        // The live API differs from the Swagger documentation here: GET /user returns "data" as an object rather
        // than an array, and the domain list returns each domain as a numerically keyed entry rather than in a
        // "data.index" array.
        using var handler = new RecordingHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/user" => Json(new { data = new { user = "test-user" } }),
            "/domains/list/test-user" => Json(new
            {
                data = new Dictionary<string, object>
                {
                    ["0"] = new { name = "example.com" },
                    ["1"] = new { name = "example.net" },
                    ["user"] = "test-user"
                }
            }),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        });
        var provider = CreateProvider(handler);

        var zones = await provider.ListZonesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["example.com", "example.net"], zones.Select(x => x.Name));
        Assert.Equal(["example.com", "example.net"], zones.Select(x => x.Id));
        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, request =>
        {
            Assert.Equal("Basic", request.Authorization?.Scheme);
            Assert.Equal(Convert.ToBase64String(Encoding.UTF8.GetBytes("test-token:test-key")), request.Authorization?.Parameter);
        });
    }

    [Fact]
    public async Task ListZonesAsync_WithoutUser_Throws()
    {
        using var handler = new RecordingHandler(_ => Json(new { data = new { } }));
        var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() => provider.ListZonesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CreateTxtRecordAsync_PutsEachValue()
    {
        // The Swagger documentation gives a minimum TTL of 300 seconds, but the live API accepts 60.
        using var handler = new RecordingHandler(_ => Json(new { data = new { } }));
        var provider = CreateProvider(handler);
        var zone = new DnsZone { Id = "example.com", Name = "example.com" };

        await provider.CreateTxtRecordAsync(zone, "_acme-challenge", ["value-1", "value-2"], TestContext.Current.CancellationToken);

        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, request =>
        {
            Assert.Equal(HttpMethod.Put, request.Method);
            Assert.Equal("/zones/records/add/example.com/TXT", request.Path);
        });

        var bodies = handler.Requests.Select(x => JsonDocument.Parse(x.Body!).RootElement).ToArray();

        Assert.Equal(["value-1", "value-2"], bodies.Select(x => x.GetProperty("rdata").GetString()));
        Assert.All(bodies, body =>
        {
            Assert.Equal("example.com", body.GetProperty("domain").GetString());
            Assert.Equal("_acme-challenge", body.GetProperty("host").GetString());
            Assert.Equal("TXT", body.GetProperty("type").GetString());
            Assert.Equal(60, body.GetProperty("ttl").GetInt32());
        });
    }

    [Fact]
    public async Task DeleteTxtRecordAsync_DeletesOnlyMatchingTxtRecordsAndIgnoresNotFound()
    {
        // The live API returns record IDs as strings, although the Swagger documentation types them as integers.
        using var handler = new RecordingHandler(request => request.Method == HttpMethod.Get
            ? Json(new
            {
                data = new object[]
                {
                    new { id = "101", domain = "example.com", host = "_acme-challenge", type = "TXT", rdata = "a", ttl = "60", prio = "0" },
                    new { id = "102", domain = "example.com", host = "_acme-challenge", type = "TXT", rdata = "b", ttl = "60", prio = "0" },
                    new { id = "103", domain = "example.com", host = "_acme-challenge", type = "CNAME", rdata = "c", ttl = "60", prio = "0" },
                    new { id = "104", domain = "example.com", host = "www", type = "TXT", rdata = "d", ttl = "60", prio = "0" }
                }
            })
            : request.RequestUri!.AbsolutePath.EndsWith("/101", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK));
        var provider = CreateProvider(handler);
        var zone = new DnsZone { Id = "example.com", Name = "example.com" };

        await provider.DeleteTxtRecordAsync(zone, "_acme-challenge", TestContext.Current.CancellationToken);

        Assert.Equal("/zones/records/all/example.com/search/_acme-challenge", handler.Requests[0].Path);
        Assert.Equal(
            ["/zones/records/example.com/101", "/zones/records/example.com/102"],
            handler.Requests.Where(x => x.Method == HttpMethod.Delete).Select(x => x.Path));
    }

    [Fact]
    public async Task DeleteTxtRecordAsync_MatchesHostAndTypeCaseInsensitively()
    {
        using var handler = new RecordingHandler(request => request.Method == HttpMethod.Get
            ? Json(new
            {
                data = new object[]
                {
                    new { id = "201", domain = "example.com", host = "_ACME-Challenge.WWW", type = "txt", rdata = "a", ttl = "60", prio = "0" },
                    new { id = "202", domain = "example.com", host = "_acme-challenge.www", type = "TXT", rdata = "b", ttl = "60", prio = "0" },
                    new { id = "203", domain = "example.com", host = "_acme-challenge", type = "TXT", rdata = "c", ttl = "60", prio = "0" }
                }
            })
            : new HttpResponseMessage(HttpStatusCode.OK));
        var provider = CreateProvider(handler);
        var zone = new DnsZone { Id = "example.com", Name = "example.com" };

        await provider.DeleteTxtRecordAsync(zone, "_acme-challenge.www", TestContext.Current.CancellationToken);

        Assert.Equal(
            ["/zones/records/example.com/201", "/zones/records/example.com/202"],
            handler.Requests.Where(x => x.Method == HttpMethod.Delete).Select(x => x.Path));
    }

    [Fact]
    public async Task ListZonesAsync_ParsesDocumentedIndexArray()
    {
        // This is the domain list format in the Swagger documentation. The live API has not been observed to use it,
        // but it is supported in case easyDNS returns it.
        using var handler = new RecordingHandler(request => request.RequestUri!.AbsolutePath == "/user"
            ? Json(new { data = new { user = "test-user" } })
            : Json(new
            {
                data = new
                {
                    user = "test-user",
                    index = new object[]
                    {
                        new { name = "example.com", link = "/domain/example.com" },
                        new { name = "example.net", link = "/domain/example.net" }
                    }
                }
            }));
        var provider = CreateProvider(handler);

        var zones = await provider.ListZonesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["example.com", "example.net"], zones.Select(x => x.Name));
    }

    [Fact]
    public async Task ListZonesAsync_ResolvesUserOnce()
    {
        using var handler = new RecordingHandler(request => request.RequestUri!.AbsolutePath == "/user"
            ? Json(new { data = new { user = "test-user" } })
            : Json(new { data = new Dictionary<string, object> { ["0"] = new { name = "example.com" }, ["user"] = "test-user" } }));
        var provider = CreateProvider(handler);

        await provider.ListZonesAsync(TestContext.Current.CancellationToken);
        await provider.ListZonesAsync(TestContext.Current.CancellationToken);

        Assert.Single(handler.Requests, x => x.Path == "/user");
        Assert.Equal(2, handler.Requests.Count(x => x.Path == "/domains/list/test-user"));
    }

    [Fact]
    public async Task Requests_AreSpacedAtLeastOneSecondApart()
    {
        using var handler = new RecordingHandler(_ => Json(new { data = new { } }));
        var clock = new ManualTimeProvider();
        var provider = CreateProvider(handler, clock);
        var zone = new DnsZone { Id = "example.com", Name = "example.com" };

        await provider.CreateTxtRecordAsync(zone, "_acme-challenge", ["value-1", "value-2", "value-3"], TestContext.Current.CancellationToken);

        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal([TimeSpan.FromMilliseconds(1100), TimeSpan.FromMilliseconds(1100)], clock.Delays);
    }

    [Fact]
    public async Task Requests_RetryRateLimitedResponseWithBackoff()
    {
        var attempts = 0;
        using var handler = new RecordingHandler(_ => ++attempts == 1
            ? new HttpResponseMessage((HttpStatusCode)420)
            : Json(new { data = new { } }));
        var clock = new ManualTimeProvider();
        var provider = CreateProvider(handler, clock);
        var zone = new DnsZone { Id = "example.com", Name = "example.com" };

        await provider.CreateTxtRecordAsync(zone, "_acme-challenge", ["value-1"], TestContext.Current.CancellationToken);

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(handler.Requests[0].Body, handler.Requests[1].Body);
        Assert.Contains("value-1", handler.Requests[1].Body, StringComparison.Ordinal);
        Assert.Equal(TimeSpan.FromSeconds(2), clock.Delays[0]);
    }

    [Fact]
    public async Task Requests_HonorRetryAfterForRateLimitedResponse()
    {
        // easyDNS does not currently send a Retry-After header.
        // This test ensures the header is honored if easyDNS starts including it on rate-limited responses.
        var attempts = 0;
        using var handler = new RecordingHandler(_ =>
        {
            if (++attempts > 1)
            {
                return Json(new { data = new { } });
            }

            var response = new HttpResponseMessage((HttpStatusCode)420);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(5));
            return response;
        });
        var clock = new ManualTimeProvider();
        var provider = CreateProvider(handler, clock);
        var zone = new DnsZone { Id = "example.com", Name = "example.com" };

        await provider.CreateTxtRecordAsync(zone, "_acme-challenge", ["value-1"], TestContext.Current.CancellationToken);

        Assert.Equal(TimeSpan.FromSeconds(5), clock.Delays[0]);
    }

    [Fact]
    public async Task Requests_HonorRetryAfterUpToSixtySeconds()
    {
        var attempts = 0;
        using var handler = new RecordingHandler(_ => ++attempts > 1 ? Json(new { data = new { } }) : RateLimited(TimeSpan.FromSeconds(60)));
        var clock = new ManualTimeProvider();
        var provider = CreateProvider(handler, clock);
        var zone = new DnsZone { Id = "example.com", Name = "example.com" };

        await provider.CreateTxtRecordAsync(zone, "_acme-challenge", ["value-1"], TestContext.Current.CancellationToken);

        Assert.Equal(TimeSpan.FromSeconds(60), clock.Delays[0]);
    }

    [Fact]
    public async Task Requests_RetryAfterLongerThanSixtySeconds_FailsWithoutRetrying()
    {
        using var handler = new RecordingHandler(_ => RateLimited(TimeSpan.FromSeconds(3600)));
        var clock = new ManualTimeProvider();
        var provider = CreateProvider(handler, clock);
        var zone = new DnsZone { Id = "example.com", Name = "example.com" };

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => provider.CreateTxtRecordAsync(zone, "_acme-challenge", ["value-1"], TestContext.Current.CancellationToken));

        Assert.Equal(
            "easyDNS asked to wait 3600 seconds before retrying, which is longer than the 60 seconds Acmebot waits. " +
            "The API rate limit was exceeded; try again later.",
            exception.Message);
        Assert.Single(handler.Requests);
        Assert.Empty(clock.Delays);
    }

    [Fact]
    public async Task Requests_StopRetryingAfterBoundedAttempts()
    {
        using var handler = new RecordingHandler(_ => new HttpResponseMessage((HttpStatusCode)420));
        var clock = new ManualTimeProvider();
        var provider = CreateProvider(handler, clock);
        var zone = new DnsZone { Id = "example.com", Name = "example.com" };

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => provider.CreateTxtRecordAsync(zone, "_acme-challenge", ["value-1"], TestContext.Current.CancellationToken));

        Assert.Equal((HttpStatusCode)420, exception.StatusCode);
        Assert.Equal(4, handler.Requests.Count);
        Assert.Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8)], clock.Delays);
    }

    [Fact]
    public async Task DeleteTxtRecordAsync_FollowsRecordPagination()
    {
        // The Swagger documentation does not list start or max as query parameters for record listings, but the live
        // API honors them. It also types "data" as a single record; the live API returns an array, and both are
        // supported.
        using var handler = new RecordingHandler(request =>
        {
            if (request.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.OK);
            }

            return request.RequestUri!.Query == "?start=2&max=2"
                ? Json(new
                {
                    data = new { id = "303", domain = "example.com", host = "_acme-challenge", type = "TXT", rdata = "c", ttl = "60", prio = "0" },
                    count = 1,
                    total = 3,
                    start = 2,
                    max = 2
                })
                : Json(new
                {
                    data = new object[]
                    {
                        new { id = "301", domain = "example.com", host = "www", type = "A", rdata = "192.0.2.1", ttl = "60", prio = "0" },
                        new { id = "302", domain = "example.com", host = "_acme-challenge", type = "TXT", rdata = "b", ttl = "60", prio = "0" }
                    },
                    count = 2,
                    total = 3,
                    start = 0,
                    max = 2
                });
        });
        var provider = CreateProvider(handler);
        var zone = new DnsZone { Id = "example.com", Name = "example.com" };

        await provider.DeleteTxtRecordAsync(zone, "_acme-challenge", TestContext.Current.CancellationToken);

        Assert.Equal(["", "?start=2&max=2"], handler.Requests.Where(x => x.Method == HttpMethod.Get).Select(x => x.Query));
        Assert.Equal(
            ["/zones/records/example.com/302", "/zones/records/example.com/303"],
            handler.Requests.Where(x => x.Method == HttpMethod.Delete).Select(x => x.Path));
    }

    [Fact]
    public async Task DeleteTxtRecordAsync_UsesDefaultPageSizeWhenMaxIsMissing()
    {
        // The default page size of 1000 is not in the Swagger documentation; it was observed on the live API.
        using var handler = new RecordingHandler(request =>
        {
            if (request.Method != HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.OK);
            }

            return request.RequestUri!.Query == ""
                ? Json(new
                {
                    data = new object[] { new { id = "401", domain = "example.com", host = "_acme-challenge", type = "TXT", rdata = "a", ttl = "60", prio = "0" } },
                    count = 1,
                    total = 2,
                    start = 0
                })
                : Json(new
                {
                    data = new object[] { new { id = "402", domain = "example.com", host = "_acme-challenge", type = "TXT", rdata = "b", ttl = "60", prio = "0" } },
                    count = 1,
                    total = 2,
                    start = 1
                });
        });
        var provider = CreateProvider(handler);
        var zone = new DnsZone { Id = "example.com", Name = "example.com" };

        await provider.DeleteTxtRecordAsync(zone, "_acme-challenge", TestContext.Current.CancellationToken);

        Assert.Equal(["", "?start=1&max=1000"], handler.Requests.Where(x => x.Method == HttpMethod.Get).Select(x => x.Query));
        Assert.Equal(2, handler.Requests.Count(x => x.Method == HttpMethod.Delete));
    }

    [Fact]
    public async Task Requests_RetryRateLimitErrorReturnedInSuccessfulResponse()
    {
        // The Swagger documentation lists 420 as an HTTP status code, but the live API has been observed to return
        // it as an error object in the body of an HTTP 200 response.
        var attempts = 0;
        using var handler = new RecordingHandler(_ => ++attempts == 1
            ? Json(new { error = new { code = 420, message = "Enhance Your Calm. Rate limit exceeded (too many requests)" } })
            : Json(new { data = new { } }));
        var clock = new ManualTimeProvider();
        var provider = CreateProvider(handler, clock);
        var zone = new DnsZone { Id = "example.com", Name = "example.com" };

        await provider.CreateTxtRecordAsync(zone, "_acme-challenge", ["value-1"], TestContext.Current.CancellationToken);

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(TimeSpan.FromSeconds(2), clock.Delays[0]);
    }

    [Fact]
    public async Task ListZonesAsync_RejectedCredentials_FailsAfterBoundedAttempts()
    {
        // easyDNS answers invalid credentials with HTTP 200 and an error object with code 420, although the
        // Swagger documentation lists 420 as an HTTP status code.
        using var handler = new RecordingHandler(_ => Json(new
        {
            error = new { code = 420, message = "Enhance Your Calm. Rate limit exceeded (too many requests) OR you did NOT provide any credentials with your request!" }
        }));
        var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => provider.ListZonesAsync(TestContext.Current.CancellationToken));

        Assert.Equal((HttpStatusCode)420, exception.StatusCode);
        Assert.Contains("credentials", exception.Message, StringComparison.Ordinal);
        Assert.Equal(4, handler.Requests.Count);
    }

    [Theory]
    [InlineData("{\"error\":{\"code\":403,\"message\":\"Access denied\"}}", 403, "Access denied")]
    [InlineData("{\"msg\":\"Record not valid\",\"status\":409}", 409, "Record not valid")]
    public async Task Requests_FailOnErrorReturnedInSuccessfulResponse(string body, int expectedCode, string expectedMessage)
    {
        using var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        });
        var provider = CreateProvider(handler);
        var zone = new DnsZone { Id = "example.com", Name = "example.com" };

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => provider.CreateTxtRecordAsync(zone, "_acme-challenge", ["value-1"], TestContext.Current.CancellationToken));

        Assert.Equal((HttpStatusCode)expectedCode, exception.StatusCode);
        Assert.Contains(expectedMessage, exception.Message, StringComparison.Ordinal);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task DeleteTxtRecordAsync_IgnoresRecordsThatNoLongerExist()
    {
        // easyDNS returns HTTP 406 when deleting a record ID that no longer exists. The Swagger documentation
        // does not list 406 for this endpoint.
        using var handler = new RecordingHandler(request => request.Method == HttpMethod.Get
            ? Json(new
            {
                data = new object[]
                {
                    new { id = "501", domain = "example.com", host = "_acme-challenge", type = "TXT", rdata = "a", ttl = "60", prio = "0" },
                    new { id = "502", domain = "example.com", host = "_acme-challenge", type = "TXT", rdata = "b", ttl = "60", prio = "0" }
                }
            })
            : request.RequestUri!.AbsolutePath.EndsWith("/501", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.NotAcceptable)
                {
                    Content = JsonContent.Create(new { error = new { code = 406, message = "Provided id is invalid or you do not have permission to access it." } })
                }
                : Json(new { data = new { } }));
        var provider = CreateProvider(handler);
        var zone = new DnsZone { Id = "example.com", Name = "example.com" };

        await provider.DeleteTxtRecordAsync(zone, "_acme-challenge", TestContext.Current.CancellationToken);

        Assert.Equal(2, handler.Requests.Count(x => x.Method == HttpMethod.Delete));
    }

    [Fact]
    public async Task DeleteTxtRecordAsync_SearchesForMultiLabelRecordName()
    {
        // The Swagger documentation only says search matches the keyword against existing records. The live API
        // matches it case-insensitively as part of longer names and in record values, and treats "_" as a
        // wildcard, so results are filtered for an exact match.
        using var handler = new RecordingHandler(request => request.Method == HttpMethod.Get
            ? Json(new
            {
                data = new object[]
                {
                    new { id = "601", domain = "example.com", host = "_acme-challenge.www", type = "TXT", rdata = "a", ttl = "60", prio = "0" },
                    new { id = "602", domain = "example.com", host = "_acme-challenge.www2", type = "TXT", rdata = "b", ttl = "60", prio = "0" },
                    new { id = "603", domain = "example.com", host = "other", type = "TXT", rdata = "_acme-challenge.www", ttl = "60", prio = "0" }
                }
            })
            : Json(new { data = new { } }));
        var provider = CreateProvider(handler);
        var zone = new DnsZone { Id = "example.com", Name = "example.com" };

        await provider.DeleteTxtRecordAsync(zone, "_acme-challenge.www", TestContext.Current.CancellationToken);

        Assert.Equal("/zones/records/all/example.com/search/_acme-challenge.www", handler.Requests[0].Path);
        Assert.Equal(
            ["/zones/records/example.com/601"],
            handler.Requests.Where(x => x.Method == HttpMethod.Delete).Select(x => x.Path));
    }

    [Fact]
    public async Task Requests_RateLimitErrorMessageExplainsBothCauses()
    {
        using var handler = new RecordingHandler(_ => new HttpResponseMessage((HttpStatusCode)420));
        var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => provider.ListZonesAsync(TestContext.Current.CancellationToken));

        Assert.Equal(
            "easyDNS rejected the request with error code 420 after 4 attempts. " +
            "The API rate limit was exceeded or the credentials were rejected; check Acmebot__EasyDns__ApiToken and Acmebot__EasyDns__ApiKey. " +
            "By default, easyDNS allows one request per second and 500 requests per day.",
            exception.Message);
    }

    [Fact]
    public async Task Requests_ErrorWithoutMessage_ReportsCodeOnly()
    {
        using var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"error\":{\"code\":403}}", Encoding.UTF8, "application/json")
        });
        var provider = CreateProvider(handler);
        var zone = new DnsZone { Id = "example.com", Name = "example.com" };

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => provider.CreateTxtRecordAsync(zone, "_acme-challenge", ["value-1"], TestContext.Current.CancellationToken));

        Assert.Equal("easyDNS returned error 403.", exception.Message);
    }

    [Fact]
    public async Task Requests_FailedResponse_IncludesEasyDnsMessage()
    {
        // The Swagger documentation describes errors as {"msg":"...","status":409}, but the live API returns
        // {"error":{"code":409,"message":"..."}}. Both formats are supported.
        using var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.Conflict)
        {
            Content = new StringContent("{\"error\":{\"code\":409,\"message\":\"Record already exists\"}}", Encoding.UTF8, "application/json")
        });
        var provider = CreateProvider(handler);
        var zone = new DnsZone { Id = "example.com", Name = "example.com" };

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => provider.CreateTxtRecordAsync(zone, "_acme-challenge", ["value-1"], TestContext.Current.CancellationToken));

        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Equal("easyDNS returned error 409: Record already exists", exception.Message);
    }

    [Fact]
    public async Task Requests_FailedResponseWithoutJson_ReportsStatus()
    {
        using var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)
        {
            Content = new StringContent("<html>error</html>", Encoding.UTF8, "text/html")
        });
        var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => provider.ListZonesAsync(TestContext.Current.CancellationToken));

        Assert.Equal(HttpStatusCode.InternalServerError, exception.StatusCode);
        Assert.Equal("easyDNS returned HTTP 500 (Internal Server Error).", exception.Message);
    }

    [Fact]
    public async Task Requests_SuccessfulResponseWithoutJson_IsReportedAsUnexpected()
    {
        using var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html>maintenance</html>", Encoding.UTF8, "text/html")
        });
        var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => provider.ListZonesAsync(TestContext.Current.CancellationToken));

        Assert.Equal("easyDNS returned an unexpected text/html response with HTTP 200.", exception.Message);
    }

    private static EasyDnsProvider CreateProvider(HttpMessageHandler handler, ManualTimeProvider? clock = null)
    {
        clock ??= new ManualTimeProvider();

        return new EasyDnsProvider(s_options, handler, clock, clock.DelayAsync);
    }

    private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    private static HttpResponseMessage RateLimited(TimeSpan retryAfter)
    {
        var response = new HttpResponseMessage((HttpStatusCode)420);
        response.Headers.RetryAfter = new RetryConditionHeaderValue(retryAfter);
        return response;
    }

    private sealed record RecordedRequest(HttpMethod Method, string Path, string Query, AuthenticationHeaderValue? Authorization, string? Body);

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<RecordedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);

            Requests.Add(new RecordedRequest(request.Method, request.RequestUri!.AbsolutePath, request.RequestUri.Query, request.Headers.Authorization, body));

            return responder(request);
        }
    }

    /// <summary>
    /// Advances time instantly instead of waiting, and records every requested delay.
    /// </summary>
    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

        public List<TimeSpan> Delays { get; } = [];

        public override DateTimeOffset GetUtcNow() => _now;

        public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            Delays.Add(delay);
            _now += delay;

            return Task.CompletedTask;
        }
    }
}
