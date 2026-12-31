using Acmebot.Acme;
using Acmebot.App.Acme;
using Acmebot.App.Services;

using Azure.Functions.Worker.Extensions.HttpApi;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;

namespace Acmebot.App.Functions.Http;

public class RolloverAccountKey(
    IHttpContextAccessor httpContextAccessor,
    AcmeClientFactory factory) : HttpFunctionBase(httpContextAccessor)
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

        try
        {
            await factory.RolloverAsync(req.HttpContext.RequestAborted);
            return Ok();
        }
        catch (PreconditionException ex)
        {
            return Problem(ex.Message, statusCode: StatusCodes.Status409Conflict);
        }
        catch (Exception ex) when (ex is AcmeProtocolException or HttpRequestException or IOException or Azure.RequestFailedException or OperationCanceledException)
        {
            return Problem("Could not confirm account key rollover. Keep all account files and retry the rollover. If it still fails, check storage and CA support for ES384.",
                statusCode: StatusCodes.Status502BadGateway);
        }
    }
}
