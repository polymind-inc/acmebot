using Acmebot.App.Extensions;
using Acmebot.App.Models;
using Acmebot.App.Options;
using Acmebot.App.Services;

using Azure;
using Azure.Functions.Worker.Extensions.HttpApi;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Options;

using FromBodyAttribute = Microsoft.Azure.Functions.Worker.Http.FromBodyAttribute;

namespace Acmebot.App.Functions.Http;

public class UpdateCertificatePolicy(
    IHttpContextAccessor httpContextAccessor,
    AppRoleService appRoleService,
    CertificateOperationService certificateOperationService,
    IOptions<AcmebotOptions> options) : HttpFunctionBase(httpContextAccessor)
{
    [Function($"{nameof(UpdateCertificatePolicy)}_{nameof(HttpStart)}")]
    public async Task<IActionResult> HttpStart(
        [HttpTrigger(AuthorizationLevel.Anonymous, "patch", Route = "api/certificates/{certificateName}/policy")] HttpRequest req,
        string certificateName,
        [FromBody] CertificateKeyPolicy policy)
    {
        if (!IsAuthenticationEnabled || User.Identity?.IsAuthenticated != true)
        {
            return Unauthorized();
        }

        if (!appRoleService.HasIssueCertificateRole(User))
        {
            return Forbid();
        }

        if (!TryValidateModel(policy))
        {
            return ValidationProblem(ModelState);
        }

        var cancellationToken = req.HttpContext.RequestAborted;
        var certificate = await certificateOperationService.FindCertificateAsync(certificateName, cancellationToken);

        if (certificate is null)
        {
            return Problem($"The certificate '{certificateName}' was not found.", statusCode: StatusCodes.Status404NotFound);
        }

        if (!certificate.Properties.IsIssuedByAcmebot() || !certificate.Properties.IsSameEndpoint(options.Value.Endpoint))
        {
            return Problem($"The certificate '{certificateName}' is not managed by this Acmebot endpoint.", statusCode: StatusCodes.Status409Conflict);
        }

        if (certificate.Policy.ReuseKey == true)
        {
            return Problem($"The key policy for '{certificateName}' cannot be changed while key reuse is enabled.", statusCode: StatusCodes.Status409Conflict);
        }

        var isHsm = certificate.Policy.KeyType?.ToString().EndsWith("-HSM", StringComparison.Ordinal) == true;

        if (isHsm != policy.KeyType.EndsWith("-HSM", StringComparison.Ordinal))
        {
            return Problem("Changing the key's HSM protection is not supported.", statusCode: StatusCodes.Status400BadRequest);
        }

        try
        {
            await certificateOperationService.UpdateCertificatePolicyAsync(certificate, policy, cancellationToken);
        }
        catch (RequestFailedException ex) when (ex.Status is 400 or 409)
        {
            return Problem("Key Vault rejected the policy. Check the key settings and any pending certificate operation.", statusCode: ex.Status);
        }

        return Ok();
    }
}
