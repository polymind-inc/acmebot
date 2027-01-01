using System.Security.Claims;

using Acmebot.Acme;
using Acmebot.App.Acme;
using Acmebot.App.Functions.Http;
using Acmebot.App.Options;
using Acmebot.App.Services;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace Acmebot.App.Tests;

[Collection(AppServiceAuthenticationCollection.Name)]
public sealed class HttpAuthenticationTests
{
    [Theory]
    [InlineData(nameof(AddCertificate))]
    [InlineData(nameof(RenewCertificate))]
    [InlineData(nameof(RevokeCertificate))]
    [InlineData(nameof(UpdateCertificatePolicy))]
    [InlineData(nameof(RolloverAccountKey))]
    public async Task HttpFunctions_WhenAuthenticatedWithoutRequiredRole_ReturnForbidden(string functionName)
    {
        using var authentication = new AppServiceAuthenticationScope("true");
        var context = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity("aad")) };
        var accessor = new HttpContextAccessor { HttpContext = context };
        var roles = new AppRoleService(Microsoft.Extensions.Options.Options.Create(new AcmebotOptions
        {
            Contacts = "admin@example.com",
            Endpoint = new Uri("https://ca.example/directory"),
            VaultBaseUrl = "https://vault.example/",
            RequireAppRoles = true
        }));

        var result = functionName switch
        {
            nameof(AddCertificate) => await new AddCertificate(accessor, roles, null!, null!).HttpStart(context.Request, null!, null!),
            nameof(RenewCertificate) => await new RenewCertificate(accessor, roles, null!, null!).HttpStart(context.Request, "certificate", null!),
            nameof(RevokeCertificate) => await new RevokeCertificate(accessor, roles, null!, null!, null!).HttpStart(context.Request, "certificate"),
            nameof(UpdateCertificatePolicy) => await new UpdateCertificatePolicy(accessor, roles, null!).HttpStart(context.Request, "certificate", null!),
            nameof(RolloverAccountKey) => await new RolloverAccountKey(accessor, null!, NullLogger<RolloverAccountKey>.Instance).HttpStart(context.Request),
            _ => throw new ArgumentOutOfRangeException(nameof(functionName))
        };

        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<StatusCodeResult>(result).StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rollover_UnexpectedFailurePropagates(bool cleanupFailed)
    {
        Exception failure = new InvalidOperationException();
        if (cleanupFailed)
        {
            failure = new AggregateException(failure, new Azure.RequestFailedException(500, "cleanup"));
        }

        Assert.Same(failure, await Record.ExceptionAsync(() => InvokeRolloverAsync(failure, TestContext.Current.CancellationToken)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rollover_OperationalFailureReturnsSanitizedResponse(bool cleanupFailed)
    {
        Exception[] failures =
        [
            new AcmeProtocolException(System.Net.HttpStatusCode.BadRequest, "sensitive"),
            new AcmeProtocolException(System.Net.HttpStatusCode.OK, "sensitive"),
            new Azure.RequestFailedException(503, "sensitive"),
            new HttpRequestException("sensitive"),
            new IOException("sensitive"),
            new UnauthorizedAccessException("sensitive"),
            new TimeoutException("sensitive"),
            new OperationCanceledException("sensitive", new CancellationToken(canceled: true))
        ];

        foreach (var failure in failures)
        {
            var cause = cleanupFailed ? new AggregateException(failure, new IOException()) : failure;
            var result = await InvokeRolloverAsync(cause, TestContext.Current.CancellationToken);
            var response = Assert.IsAssignableFrom<ObjectResult>(result);
            Assert.Equal(StatusCodes.Status502BadGateway, response.StatusCode);
            var detail = Assert.IsType<ProblemDetails>(response.Value).Detail;
            Assert.Contains("Keep all account files", detail);
            Assert.DoesNotContain("sensitive", detail);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rollover_RequestCancellationPropagates(bool cleanupFailed)
    {
        var aborted = new CancellationToken(canceled: true);
        Exception failure = new OperationCanceledException(aborted);
        if (cleanupFailed)
        {
            failure = new AggregateException(failure, new IOException("cleanup"));
        }

        Assert.Same(failure, await Record.ExceptionAsync(() => InvokeRolloverAsync(failure, aborted)));
    }

    private static async Task<IActionResult> InvokeRolloverAsync(Exception failure, CancellationToken requestAborted)
    {
        using var authentication = new AppServiceAuthenticationScope("true");
        var context = CertificateTestSupport.CreateHttpContext();
        context.RequestAborted = requestAborted;
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("roles", "Acmebot.ManageAccount")], "aad"));
        context.Request.Headers["X-Acmebot-Confirm"] = "ES384";
        using var factory = new AcmeClientFactory(CertificateTestSupport.TestOptions, new CertificateTestSupport.ThrowingStateStore(), () => throw failure);
        var function = new RolloverAccountKey(new HttpContextAccessor { HttpContext = context }, factory, NullLogger<RolloverAccountKey>.Instance);
        return await function.HttpStart(context.Request);
    }

    [Fact]
    public async Task Rollover_AdminMustExplicitlyConfirmTargetAlgorithm()
    {
        using var authentication = new AppServiceAuthenticationScope("true");
        var context = CertificateTestSupport.CreateHttpContext();
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("roles", "Acmebot.ManageAccount")], "aad"));
        var function = new RolloverAccountKey(new HttpContextAccessor { HttpContext = context }, null!, NullLogger<RolloverAccountKey>.Instance);
        var result = await function.HttpStart(context.Request);
        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsAssignableFrom<ObjectResult>(result).StatusCode);
    }

    public static IEnumerable<object?[]> RejectedRequests()
    {
        string[] functions = [nameof(AddCertificate), nameof(GetAccount), nameof(GetCertificateRenewals), nameof(GetCertificates), nameof(GetConfiguration), nameof(GetDnsZones), nameof(GetOperation), nameof(RenewCertificate), nameof(RevokeCertificate), nameof(RolloverAccountKey), nameof(StaticPage), nameof(UpdateCertificatePolicy)];

        foreach (var function in functions)
        {
            // An authenticated principal can be forged when the identity headers are untrusted.
            yield return [function, null, true];
            yield return [function, "false", true];
            yield return [function, "invalid", true];
            yield return [function, "true", false];
        }
    }

    [Theory]
    [MemberData(nameof(RejectedRequests))]
    public async Task HttpFunctions_WithoutTrustedAuthentication_RejectBeforeUsingServices(string functionName, string? authenticationSetting, bool authenticated)
    {
        using var authentication = new AppServiceAuthenticationScope(authenticationSetting);
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim("roles", "Acmebot.IssueCertificate"),
                new Claim("roles", "Acmebot.RevokeCertificate"),
                new Claim("roles", "Acmebot.ManageAccount")
            ], authenticated ? "aad" : null))
        };
        var accessor = new HttpContextAccessor { HttpContext = context };
        var options = Microsoft.Extensions.Options.Options.Create(new AcmebotOptions
        {
            Contacts = "admin@example.com",
            Endpoint = new Uri("https://ca.example/directory"),
            VaultBaseUrl = "https://vault.example/"
        });

        // Null dependencies make any access to certificate, DNS, ACME or orchestration services fail.
        var result = functionName switch
        {
            nameof(AddCertificate) => await new AddCertificate(accessor, null!, null!, null!).HttpStart(context.Request, null!, null!),
            nameof(GetAccount) => await new GetAccount(accessor, null!, options).HttpStart(context.Request),
            nameof(RolloverAccountKey) => await new RolloverAccountKey(accessor, null!, NullLogger<RolloverAccountKey>.Instance).HttpStart(context.Request),
            nameof(GetCertificateRenewals) => await new GetCertificateRenewals(accessor, null!, null!).HttpStart(context.Request, null!),
            nameof(GetCertificates) => await new GetCertificates(accessor, null!, null!).HttpStart(context.Request),
            nameof(GetConfiguration) => new GetConfiguration(accessor, null!).HttpStart(context.Request),
            nameof(GetDnsZones) => await new GetDnsZones(accessor, null!, null!).HttpStart(context.Request),
            nameof(GetOperation) => await new GetOperation(accessor, null!).HttpStart(context.Request, "operation", null!),
            nameof(RenewCertificate) => await new RenewCertificate(accessor, null!, null!, null!).HttpStart(context.Request, "certificate", null!),
            nameof(RevokeCertificate) => await new RevokeCertificate(accessor, null!, null!, null!, null!).HttpStart(context.Request, "certificate"),
            nameof(StaticPage) => new StaticPage(accessor).Serve(context.Request),
            nameof(UpdateCertificatePolicy) => await new UpdateCertificatePolicy(accessor, null!, null!).HttpStart(context.Request, "certificate", null!),
            _ => throw new ArgumentOutOfRangeException(nameof(functionName))
        };

        Assert.IsType<UnauthorizedResult>(result);
    }
}
