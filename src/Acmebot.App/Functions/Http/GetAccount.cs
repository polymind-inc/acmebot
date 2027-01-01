using Acmebot.Acme;
using Acmebot.Acme.Models;
using Acmebot.App.Acme;
using Acmebot.App.Models;
using Acmebot.App.Options;
using Acmebot.App.Services;

using Azure.Functions.Worker.Extensions.HttpApi;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Options;

namespace Acmebot.App.Functions.Http;

public class GetAccount(
    IHttpContextAccessor httpContextAccessor,
    AcmeClientFactory acmeClientFactory,
    IOptions<AcmebotOptions> options) : HttpFunctionBase(httpContextAccessor)
{
    private readonly Uri _directoryUrl = options.Value.Endpoint;

    [Function($"{nameof(GetAccount)}_{nameof(HttpStart)}")]
    public async Task<IActionResult> HttpStart(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "api/account")] HttpRequest req)
    {
        if (!IsAuthenticationEnabled || User.Identity?.IsAuthenticated != true)
        {
            return Unauthorized();
        }

        var token = req.HttpContext.RequestAborted;
        var acmeContext = await acmeClientFactory.GetAccountInfoContextAsync(token);
        var directory = await acmeContext.Client.RefreshDirectoryAsync(token);
        var pending = await acmeClientFactory.IsRolloverPendingAsync(acmeContext, token);

        req.HttpContext.Response.Headers.CacheControl = "no-store";
        return Ok(CreateAccountItem(acmeContext, _directoryUrl, AppRoleService.CanRolloverAccountKey(User), directory, pending));
    }

    internal static AccountItem CreateAccountItem(AcmeClientContext acmeContext, Uri directoryUrl, bool canRollover = false,
        AcmeDirectoryResource? directory = null, bool pending = false)
    {
        ArgumentNullException.ThrowIfNull(acmeContext);
        ArgumentNullException.ThrowIfNull(directoryUrl);
        directory ??= acmeContext.Directory;

        return new AccountItem
        {
            DirectoryUrl = directoryUrl,
            SigningAlgorithm = acmeContext.Signer.Algorithm,
            KeyChangeSupported = directory.KeyChange is not null,
            RolloverPending = pending,
            CanRollover = canRollover,
            CaaIdentities = directory.Metadata?.CaaIdentities ?? [],
            DnsPersist01 = new DnsPersist01MetadataItem
            {
                PreProvisioningMetadataAvailable = AcmeDnsPersist01Validation.IsPreProvisioningAvailable(directory),
                IssuerDomainNames = directory.Metadata?.IssuerDomainNames ?? [],
                AccountHashPrefix = directory.Metadata?.AccountHashPrefix
            }
        };
    }
}
