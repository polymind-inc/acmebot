using Acmebot.App.Models;
using Acmebot.App.Services;

using Azure.Functions.Worker.Extensions.HttpApi;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;

using FromBodyAttribute = Microsoft.Azure.Functions.Worker.Http.FromBodyAttribute;

namespace Acmebot.App.Functions.Http;

public class UpdateCertificatePolicy(
    IHttpContextAccessor httpContextAccessor,
    AppRoleService appRoleService,
    CertificateOperationService certificateOperationService) : HttpFunctionBase(httpContextAccessor)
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

        var result = await certificateOperationService.UpdateCertificatePolicyAsync(certificateName, policy, req.HttpContext.RequestAborted);

        return result switch
        {
            PolicyUpdateResult.Updated => Ok(),
            PolicyUpdateResult.NotFound => Problem($"The certificate '{certificateName}' was not found.", statusCode: StatusCodes.Status404NotFound),
            PolicyUpdateResult.Unmanaged => ConflictProblem($"The certificate '{certificateName}' is not managed by this Acmebot endpoint."),
            PolicyUpdateResult.KeyReuseEnabled => ConflictProblem($"The key policy for '{certificateName}' cannot be changed while key reuse is enabled."),
            PolicyUpdateResult.HsmMismatch => Problem("Changing the key's HSM protection is not supported.", statusCode: StatusCodes.Status400BadRequest),
            PolicyUpdateResult.Pending => ConflictProblem($"Inspect the pending operation for '{certificateName}' in Key Vault. Wait for active work to finish. Delete an abandoned operation only after confirming that no issuance or renewal is running, then retry."),
            PolicyUpdateResult.KeyReuseChanged => ConflictProblem("Key reuse was enabled during the update. Check the saved policy in Key Vault."),
            PolicyUpdateResult.InvalidPolicy => Problem(VaultRejection, statusCode: StatusCodes.Status400BadRequest),
            PolicyUpdateResult.Conflict => ConflictProblem(VaultRejection),
            _ => throw new InvalidOperationException($"Unexpected policy update result: {result}.")
        };
    }

    private const string VaultRejection = "Key Vault rejected the policy. Check the key settings and any pending certificate operation.";

    private IActionResult ConflictProblem(string detail) => Problem(detail, statusCode: StatusCodes.Status409Conflict);
}
