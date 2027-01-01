using Acmebot.Acme;
using Acmebot.App.Acme;
using Acmebot.App.Services;

using Azure.Functions.Worker.Extensions.HttpApi;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace Acmebot.App.Functions.Http;

public partial class RolloverAccountKey(
    IHttpContextAccessor httpContextAccessor,
    AcmeClientFactory factory,
    ILogger<RolloverAccountKey> logger) : HttpFunctionBase(httpContextAccessor)
{
    [Function($"{nameof(RolloverAccountKey)}_{nameof(HttpStart)}")]
    public async Task<IActionResult> HttpStart(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "api/account/rollover")] HttpRequest req)
    {
        if (!IsAuthenticationEnabled || User.Identity?.IsAuthenticated != true)
        {
            return Unauthorized();
        }

        if (!AppRoleService.CanRolloverAccountKey(User))
        {
            return Forbid();
        }

        if (req.Headers["X-Acmebot-Confirm"].ToString() != "ES384")
        {
            return Problem("Confirm the account key change with X-Acmebot-Confirm: ES384.", statusCode: StatusCodes.Status400BadRequest);
        }

        var caller = User.FindFirst("oid")?.Value ?? User.FindFirst("sub")?.Value ?? User.Identity.Name ?? "unknown";
        try
        {
            var signingAlgorithm = await factory.RolloverAsync(req.HttpContext.RequestAborted);
            LogCompleted(logger, caller);
            return Ok(new { signingAlgorithm });
        }
        catch (PreconditionException ex)
        {
            LogFailed(logger, caller, nameof(PreconditionException), StatusCodes.Status409Conflict);
            return Problem(ex.Message, statusCode: StatusCodes.Status409Conflict);
        }
        catch (Exception ex) when (ClassifyFailure(ex, req.HttpContext.RequestAborted) is { } failure)
        {
            LogFailed(logger, caller, failure.Type, failure.Status);
            return Problem("Could not confirm account key rollover. Keep all account files and retry the rollover. If it still fails, check storage and CA support for ES384.",
                statusCode: StatusCodes.Status502BadGateway);
        }
    }

    private static (string Type, int? Status)? ClassifyFailure(Exception exception, CancellationToken requestAborted)
    {
        // If lock cleanup also failed, classify only the original operation.
        // Do not log exception messages, which can include sensitive data.
        var cause = exception is AggregateException aggregate ? aggregate.InnerException : exception;
        return cause switch
        {
            AcmeProtocolException acme => (acme.GetType().Name, (int)acme.StatusCode),
            Azure.RequestFailedException storage => (storage.GetType().Name, storage.Status),
            HttpRequestException http => (http.GetType().Name, (int?)http.StatusCode),
            IOException or UnauthorizedAccessException or TimeoutException => (cause.GetType().Name, null),
            OperationCanceledException when !requestAborted.IsCancellationRequested => (cause.GetType().Name, null),
            _ => null
        };
    }

    [LoggerMessage(LogLevel.Information, "ACME account rollover request completed for ES384. Caller: {Caller}")]
    private static partial void LogCompleted(ILogger logger, string caller);

    [LoggerMessage(LogLevel.Error, "ACME account rollover failed. Caller: {Caller}, Failure: {Failure}, Status: {Status}")]
    private static partial void LogFailed(ILogger logger, string caller, string failure, int? status);
}
