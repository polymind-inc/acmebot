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
        catch (AcmeProtocolException ex)
        {
            return RolloverFailed(ex);
        }
        catch (Azure.RequestFailedException ex)
        {
            return RolloverFailed(ex);
        }
        catch (HttpRequestException ex)
        {
            return RolloverFailed(ex);
        }
        catch (IOException ex)
        {
            return RolloverFailed(ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            return RolloverFailed(ex);
        }
        catch (TimeoutException ex)
        {
            return RolloverFailed(ex);
        }
        catch (OperationCanceledException ex) when (!req.HttpContext.RequestAborted.IsCancellationRequested)
        {
            return RolloverFailed(ex);
        }
        // Rollover records the original failure first if releasing the lock also fails.
        catch (AggregateException ex) when (
            ex.InnerException is AcmeProtocolException or Azure.RequestFailedException or HttpRequestException
                or IOException or UnauthorizedAccessException or TimeoutException ||
            ex.InnerException is OperationCanceledException && !req.HttpContext.RequestAborted.IsCancellationRequested)
        {
            return RolloverFailed(ex.InnerException);
        }

        IActionResult RolloverFailed(Exception cause)
        {
            // Exception messages can contain CA responses or sensitive state.
            int? status = cause switch
            {
                AcmeProtocolException acme => (int)acme.StatusCode,
                Azure.RequestFailedException storage => storage.Status,
                HttpRequestException http => (int?)http.StatusCode,
                _ => null
            };
            LogFailed(logger, caller, cause.GetType().Name, status);
            return Problem("Could not confirm account key rollover. Keep all account files and retry the rollover. If it still fails, check storage and CA support for ES384.",
                statusCode: StatusCodes.Status502BadGateway);
        }
    }

    [LoggerMessage(LogLevel.Information, "ACME account rollover request completed for ES384. Caller: {Caller}")]
    private static partial void LogCompleted(ILogger logger, string caller);

    [LoggerMessage(LogLevel.Error, "ACME account rollover failed. Caller: {Caller}, Failure: {Failure}, Status: {Status}")]
    private static partial void LogFailed(ILogger logger, string caller, string failure, int? status);
}
