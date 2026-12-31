using Acmebot.Acme;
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

        var acmeContext = await acmeClientFactory.CreateClientAsync();

        req.HttpContext.Response.Headers.CacheControl = "no-store";
        return Ok(CreateAccountItem(acmeContext, _directoryUrl, AppRoleService.CanRolloverAccountKey(User)));
    }

    internal static AccountItem CreateAccountItem(AcmeClientContext acmeContext, Uri directoryUrl, bool canRollover = false)
    {
        ArgumentNullException.ThrowIfNull(acmeContext);
        ArgumentNullException.ThrowIfNull(directoryUrl);

        return new AccountItem
        {
            DirectoryUrl = directoryUrl,
            SigningAlgorithm = acmeContext.Signer.Algorithm,
            KeyChangeSupported = acmeContext.Directory.KeyChange is not null,
            CanRollover = canRollover,
            CaaIdentities = acmeContext.Directory.Metadata?.CaaIdentities ?? [],
            DnsPersist01 = new DnsPersist01MetadataItem
            {
                PreProvisioningMetadataAvailable = AcmeDnsPersist01Validation.IsPreProvisioningAvailable(acmeContext.Directory),
                IssuerDomainNames = acmeContext.Directory.Metadata?.IssuerDomainNames ?? [],
                AccountHashPrefix = acmeContext.Directory.Metadata?.AccountHashPrefix
            }
        };
    }
}
