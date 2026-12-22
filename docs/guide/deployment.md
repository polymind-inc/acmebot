---
description: "Deploy Acmebot v5 to Azure Functions Flex Consumption, storing ACME state in Azure Storage and certificates in Azure Key Vault."
---

# Deployment

Acmebot v5 is generally available and is the current release for new deployments. It runs on Azure Functions Flex Consumption with the .NET isolated worker and stores ACME state in Azure Storage. The standard deployment template targets the Azure public cloud.

## Deploy to Azure

<div class="deploy-buttons">
  <a href="https://portal.azure.com/#create/Microsoft.Template/uri/https%3A%2F%2Fraw.githubusercontent.com%2Fpolymind-inc%2Facmebot%2Fmaster%2Fdeploy%2Fazuredeploy.json/uiFormDefinitionUri/https%3A%2F%2Fraw.githubusercontent.com%2Fpolymind-inc%2Facmebot%2Fmaster%2Fdeploy%2FuiFormDefinition.json">Deploy to Azure</a>
</div>

## Template Inputs

### Basics

The Basics step selects the subscription, resource group, region, and resource names. The prefixed naming mode generates names such as `func-<prefix>`, `plan-<prefix>`, `kv-<prefix>`, `appi-<prefix>`, and `log-<prefix>`. Use custom names when you need to match an existing naming standard; the template validates Azure naming rules before deployment.

### ACME

The ACME step configures the directory endpoint, the contact email for the ACME account, and optional external account binding credentials.

Keep the same endpoint after you issue certificates. Scheduled renewal covers only certificates issued through the currently configured endpoint. If you change the endpoint, renew existing certificates manually to move them to the new one.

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

### Monitoring

The template creates Application Insights and can create or reuse a Log Analytics workspace. Application Insights receives function execution telemetry and outbound HTTP dependency telemetry through OpenTelemetry.

## Provisioned Resources

The standard deployment creates:

| Resource | Purpose |
| --- | --- |
| Function App | Hosts the dashboard, HTTP API, timers, and Durable Functions orchestrations. |
| Flex Consumption plan | Runs the Linux Function App on the `FC1` SKU. |
| Storage account | Stores Functions runtime data, deployment package data, and Acmebot state. |
| Blob container `acmebot-state` | Stores the ACME account details and account key. |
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

Earlier template versions accepted an array directly. If your deployment still passes one, wrap it as `{ "settings": [...] }`. The portal deployment form always passes an empty `settings` array and has no field for custom values.

Azure Resource Manager treats the entire object as sensitive and does not retain its values in deployment parameter history. If a parent template forwards secret values, its input parameters must also be secure. Keep secrets out of committed parameter files and command-line arguments, and prefer App Service Key Vault references for secret app settings. See [Deployment Parameters](../reference/security#deployment-parameters) for security boundaries and handling values passed through earlier template versions.

## Post-Deployment Steps

1. For DNS-01 with Azure DNS or Azure Private DNS, assign DNS zone permissions to the Function App identity.
2. [Enable App Service Authentication](./getting-started#_4-enable-dashboard-authentication) and require authenticated requests.
3. Open the dashboard and confirm certificates load. If you configured a DNS provider, check that its zones load.
4. Issue a test certificate from a staging ACME endpoint or a low-risk domain. If you selected **None (prevalidated authorization)**, use the REST API after your CA has validated the test domain.
5. Review Application Insights for failures or repeated retry messages.

## Updating an Existing Deployment

Use the update template to redeploy the application package while preserving existing resources and app settings.

[Update an existing deployment](https://portal.azure.com/#create/Microsoft.Template/uri/https%3A%2F%2Fraw.githubusercontent.com%2Fpolymind-inc%2Facmebot%2Fmaster%2Fdeploy%2Fupdate%2Fazuredeploy.json/uiFormDefinitionUri/https%3A%2F%2Fraw.githubusercontent.com%2Fpolymind-inc%2Facmebot%2Fmaster%2Fdeploy%2Fupdate%2FuiFormDefinition.json)

::: warning
Before upgrading from v5.1.5 or earlier to v5.1.6 or later, allow in-progress certificate issuance and renewal operations to finish. Operations started by the earlier version cannot resume after the update because the workflow data format changed. Certificates that are only waiting for their next renewal check are not affected.
:::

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
