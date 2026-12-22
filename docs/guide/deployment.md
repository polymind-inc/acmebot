---
description: "Deploy Acmebot v5 to Azure Functions Flex Consumption, storing ACME state in Azure Storage and certificates in Azure Key Vault."
---

# Deployment

Acmebot v5 is generally available and is the current release for new deployments. It runs on Azure Functions Flex Consumption with the .NET isolated worker and stores ACME state in Azure Storage. The standard deployment template targets the Azure public cloud.

## Deploy to Azure

<div class="deploy-buttons">
  <a href="https://portal.azure.com/#create/Microsoft.Template/uri/https%3A%2F%2Fraw.githubusercontent.com%2Fpolymind-inc%2Facmebot%2Fmaster%2Fdeploy%2Fazuredeploy.json/uiFormDefinitionUri/https%3A%2F%2Fraw.githubusercontent.com%2Fpolymind-inc%2Facmebot%2Fmaster%2Fdeploy%2FuiFormDefinition.json">Azure Public</a>
</div>

## Template Inputs

### Basics

The Basics step selects the subscription, resource group, region, and resource names. The prefixed naming mode generates names such as `func-<prefix>`, `plan-<prefix>`, `kv-<prefix>`, `appi-<prefix>`, and `log-<prefix>`. Use custom names when you need to match an existing naming standard; the template validates Azure naming rules before deployment.

### ACME

The ACME step configures the directory endpoint, the contact email for the ACME account, and optional external account binding credentials.

Use the same endpoint consistently for renewals. Acmebot renews only certificates that it issued for the currently configured endpoint.

### DNS Provider

Choose a provider for DNS-01 validation. You can add more providers later through Function App settings. Treat provider credentials as secrets and rotate them with the provider's normal process.

If your CA validates domains outside ACME, choose **None (prevalidated authorization)** to deploy without DNS provider settings or credentials. For each new certificate, submit `POST /api/certificates` with `usePrevalidatedAuthorization` set to `true` after the CA has validated the requested domains. See [Using Prevalidated Authorization](../reference/api#using-prevalidated-authorization).

### Identity

The Function App can use either:

- A system-assigned managed identity for a single deployment.
- A user-assigned managed identity for a stable identity across redeployments or multiple apps.

For a user-assigned identity, Acmebot sets `Acmebot__ManagedIdentityClientId` as the app-wide identity.

### Key Vault

The template can create a new Key Vault or use an existing one. New vaults are created with Azure RBAC enabled, and the template assigns the Function App identity the `Key Vault Certificates Officer` role on the selected vault.

For an existing vault, confirm that:

- Azure RBAC is enabled, or equivalent certificate permissions are present.
- The Function App identity can create, merge, update, read, and list certificates.
- Any downstream application identity has the permissions it needs to read or import the certificate.

### Networking

Virtual network integration is disabled by default. Enable it to reach private resources such as an existing Key Vault. Integration routes all outbound Function App traffic through the virtual network. It leaves inbound access to the dashboard and API unchanged.

1. Register `Microsoft.App` in the deployment subscription. Use a subnet of size `/27` or larger. Keep private endpoints and Container Apps environments on separate subnets.
2. Select **Enabled** and choose **Storage account network access**. The default, **Integration subnet only**, [enables a Storage service endpoint](#storage-account-network-access) if needed. Choose **All networks** to integrate the Function App without restricting storage or adding an endpoint.
3. Choose a network in the deployment subscription and region and check the integration subnet resource ID.
   - **New virtual network**. Create a network in the deployment resource group. Review the suggested network and subnet names and address ranges.
   - **New subnet in an existing network**. Select **Add a new subnet to an existing virtual network**, choose the network, and enter a unique subnet name and an unused IPv4 CIDR within its address space.
   - **Existing subnet**. Select the network and subnet. The template rejects delegations to other services.
4. Select **Use the system DNS resolver for DNS challenge checks** if your network blocks Google Public DNS or your validation zone is private. This sets `Acmebot__UseSystemNameServer=true`.

In both storage modes, the template adds the `Microsoft.App/environments` delegation if missing. The deploying identity needs permission to read the network, join the subnet, and create deployments in the virtual network's resource group. Creating a network requires virtual network write permission. Creating a subnet or changing its delegation or service endpoints requires subnet write permission.

For direct ARM or Bicep deployments, supply the full target subnet resource ID in `virtualNetworkSubnetId`. To create a subnet, also set `newSubnetAddressPrefix` (for example, `10.0.1.0/24`). To create its virtual network as well, set `newVirtualNetworkAddressPrefixes` (for example, `["10.0.0.0/16"]`).

Redeployment reuses resources with the same IDs. It does not resize the network or subnet. If the existing subnet has a different prefix from the requested one, deployment fails. Omit `virtualNetworkSubnetId` or pass an empty string to disable integration. Disabling integration leaves the network, subnet, delegation, and service endpoints in place.

Check routing, firewall rules, and DNS before deploying. Allow access to GitHub Releases and Blob Storage for deployment and updates, and to the CA, DNS provider, Azure Storage, Key Vault, and Azure Monitor at runtime. For a private Key Vault, ensure its hostname resolves to the private endpoint from the selected network. See [Azure Functions networking options](https://learn.microsoft.com/azure/azure-functions/functions-networking-options).

#### Storage account network access

For **Integration subnet only**, the template reuses an existing `Microsoft.Storage` or `Microsoft.Storage.Global` endpoint. If neither exists, it adds `Microsoft.Storage` while preserving other endpoints, the security group, NAT gateway, and route table. The template adds any missing delegation and endpoint in one subnet update.

Once the endpoint is ready, the template creates the storage account with the subnet restriction already in effect, then integrates the Function App with the subnet. Switching to **All networks** leaves the endpoint in place.

The deploying identity also needs `Microsoft.Network/virtualNetworks/subnets/joinViaServiceEndpoint/action` on the subnet. See [Azure Storage virtual network rules](https://learn.microsoft.com/azure/storage/common/storage-network-security-virtual-networks).

Enabling a [service endpoint](https://learn.microsoft.com/azure/virtual-network/virtual-network-service-endpoints-overview) changes the source addresses that Storage sees for the entire subnet. Check other apps that rely on public IP rules before deploying. Avoid concurrent subnet changes during deployment and include the endpoint in any separate template that manages the subnet.

The storage firewall denies access by default and allows only the selected subnet. Redeploying in this mode removes other subnet rules, IPv4 and IPv6 rules, resource instance rules, and trusted service exceptions. This covers deployment packages, Functions runtime data, and ACME state. Key Vault and Function App inbound access are unchanged.

For direct deployments, `restrictStorageToSubnet` defaults to `true` and applies only when `virtualNetworkSubnetId` is set. Set it to `false` for **All networks**. Storage authentication is required in both modes.

Disabling VNet integration alone does not reopen a previously restricted storage account. To remove the restriction, redeploy with the subnet still selected and choose **All networks**. Verify that the Function App can access storage before disabling integration.

### Monitoring

The template creates Application Insights and can create or reuse a Log Analytics workspace. Application Insights receives function execution telemetry and outbound HTTP dependency telemetry through OpenTelemetry.

## Provisioned Resources

The standard deployment creates:

| Resource | Purpose |
| --- | --- |
| Function App | Hosts the dashboard, HTTP API, timers, and Durable Functions orchestrations. |
| Flex Consumption plan | Runs the Linux Function App on the `FC1` SKU. |
| Storage account | Stores Functions runtime data, deployment package data, and Acmebot state. |
| Blob container `acmebot-state` | Stores ACME account and nonce state when running in Azure. |
| Blob deployment container | Stores the package used by Flex Consumption deployment. |
| Application Insights | Collects runtime and dependency telemetry. |
| Log Analytics workspace | Backs the Application Insights resource. |
| Key Vault | Stores certificates when you choose to create a new vault. |

## App Settings

The template writes the required Acmebot settings automatically:

```text
Acmebot__Endpoint=<acme-directory-url>
Acmebot__Contacts=<contact-email>
Acmebot__VaultBaseUrl=<key-vault-url>
Acmebot__Environment=AzureCloud
```

It also writes managed identity settings and, when a DNS provider is selected, that provider's settings. For the complete list, see [Configuration](../reference/configuration).

### Additional App Settings

When deploying the template directly, pass optional Function App settings through `additionalAppSettings`. This parameter is a secure object containing a `settings` array of string `name` and `value` pairs. It defaults to `{ "settings": [] }` when omitted.

For example, include this entry in the `parameters` object of an ARM parameters file:

```json
"additionalAppSettings": {
  "value": {
    "settings": [
      {
        "name": "Acmebot__RenewBeforeExpiry",
        "value": "25"
      }
    ]
  }
}
```

Existing template callers that pass an array directly must wrap that array in `{ "settings": [...] }`. In an ARM parameters file, the `value` changes from `[...]` to `{ "settings": [...] }`. Callers that omit the parameter do not need to change. The portal supplies an empty settings array unless you select the system DNS resolver in [Networking](#networking).

Azure Resource Manager treats the entire object as sensitive and does not retain its values in deployment parameter history. If a parent template forwards secret values, its input parameters must also be secure. Keep secrets out of committed parameter files and command-line arguments, and prefer App Service Key Vault references for secret app settings. See [Deployment Parameters](../reference/security#deployment-parameters) for security boundaries and handling values passed through earlier template versions.

## Post-Deployment Steps

1. For DNS-01 with Azure DNS or Azure Private DNS, assign DNS zone permissions to the Function App identity.
2. Enable App Service Authentication and require authenticated requests.
3. Open the dashboard and confirm certificates load. If you configured a DNS provider, check that its zones load.
4. Issue a test certificate from a staging ACME endpoint or a low-risk domain. If you selected **None (prevalidated authorization)**, use the REST API after your CA has validated the test domain.
5. Review Application Insights for failures or repeated retry messages.

## Updating an Existing Deployment

Use the update template to redeploy the application package while preserving existing resources and app settings.

[Update an existing deployment](https://portal.azure.com/#create/Microsoft.Template/uri/https%3A%2F%2Fraw.githubusercontent.com%2Fpolymind-inc%2Facmebot%2Fmaster%2Fdeploy%2Fupdate%2Fazuredeploy.json/uiFormDefinitionUri/https%3A%2F%2Fraw.githubusercontent.com%2Fpolymind-inc%2Facmebot%2Fmaster%2Fdeploy%2Fupdate%2FuiFormDefinition.json)

The update flow asks for the existing Function App and package version. It deploys the `acmebot.zip` asset from GitHub Releases and does not recreate Key Vault, Storage, or monitoring resources.

For Acmebot v4 deployments, use the migration flow instead. See [Migrating from v4 to v5](./migration-v5).

## Terraform

Acmebot is also available from the Terraform Registry.

[Open the Terraform module](https://registry.terraform.io/modules/polymind-inc/acmebot/azurerm/latest)

Use Terraform when you need repeatable deployments, custom network or authentication configuration, or integration with an existing platform module.

## Deployment Checklist

- Use a staging ACME endpoint for the first validation when possible.
- Scope DNS provider credentials to the smallest practical set of zones.
- Use a user-assigned identity if you need a stable app-wide identity across app recreation.
- Confirm Key Vault RBAC and DNS RBAC after deployment.
- Enable dashboard authentication before using the app.
- Configure webhook notifications if certificate operations should alert an operations channel.
