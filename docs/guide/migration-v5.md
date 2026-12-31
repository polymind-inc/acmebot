---
description: "Migrate Acmebot from v4 to v5, moving to the .NET isolated worker while keeping existing certificates, Key Vault, and DNS settings in place."
---

# Migrating from v4 to v5

Acmebot v5 moves the application from the .NET in-process worker to the .NET isolated worker. Existing certificates, Key Vault, DNS provider settings, managed identity, and monitoring resources can stay in place.

Use the automatic migration unless your environment requires the same changes to be applied through an internal deployment pipeline.

## Terraform Module Deployments

The in-place migration described below does not apply to deployments managed by the former [`shibayan/keyvault-acmebot/azurerm`](https://registry.terraform.io/modules/shibayan/keyvault-acmebot/azurerm/latest) Terraform module.

The v4 and v5 Terraform modules have substantially different resource structures, and the v5 module deploys Acmebot on Azure Functions Flex Consumption. There is no supported Terraform state, import, or in-place upgrade path between them. The recommended approach is to deploy a new v5 environment with the [`polymind-inc/acmebot/azurerm`](https://registry.terraform.io/modules/polymind-inc/acmebot/azurerm/latest) module, verify it, and then retire the v4 environment.

The new deployment can continue to use an existing Key Vault by setting `acmebot.vault_uri`. Recreate and verify the managed identity permissions, DNS provider access, authentication, and application settings for the new Function App before removing the v4 deployment.

## What the Migration Changes

The in-place migration updates only the existing Function App worker setting, .NET site runtime, Run From Package mode, and application package.

| Area | Typical v4 value | v5 value |
| --- | --- | --- |
| Function worker | `FUNCTIONS_WORKER_RUNTIME=dotnet` | `FUNCTIONS_WORKER_RUNTIME=dotnet-isolated` |
| .NET site runtime | `netFrameworkVersion=v8.0` | `netFrameworkVersion=v10.0` |
| Run From Package | `WEBSITE_RUN_FROM_PACKAGE=https://stacmebotprod.blob.core.windows.net/keyvault-acmebot/v4/latest.zip` | `WEBSITE_RUN_FROM_PACKAGE=1` |
| Package deployment | Package URL stored in app settings | GitHub Release asset deployed by ARM OneDeploy or ZIP deploy |
| `Acmebot:Endpoint` | `https://acme-v02.api.letsencrypt.org/` | `https://acme-v02.api.letsencrypt.org/directory` |

v5 does not store the package URL in `WEBSITE_RUN_FROM_PACKAGE`. The v5 GitHub Release asset URL is used only as the deployment source for the ARM template or `az webapp deploy`.

Unlike v4, the v5 ACME client requires the full directory URL in `Acmebot:Endpoint`. The migration template preserves this value, so update it explicitly as part of the steps below. For Let's Encrypt the correct value is `https://acme-v02.api.letsencrypt.org/directory`. For other CAs, use their full directory URL; the path is CA-specific.

The migration preserves existing app settings, except that it removes `FUNCTIONS_INPROC_NET8_ENABLED`, which applies only to the .NET in-process worker.

::: warning
Do not remove `WEBSITE_CONTENTAZUREFILECONNECTIONSTRING` or `WEBSITE_CONTENTSHARE` during an in-place migration; when those settings exist, v5 continues to use the existing Azure Files content share for ACME account state.
:::

The migration template does not recreate the Function App, App Service plan, Storage account, Key Vault, Application Insights, or Log Analytics workspace. To move to the new v5 default architecture on Flex Consumption, deploy a new v5 environment instead of using the in-place migration.

## Before You Start

Plan a short maintenance window. The Function App restarts during migration. Allow any certificate operations in progress to finish before you start.

Before changing the app:

1. Confirm the existing v4 deployment is healthy.
2. Record the Function App name and resource group.
3. Export the current app settings and store the file securely because it may include DNS provider credentials.
4. Confirm the configured managed identities still have Key Vault and DNS provider permissions.
5. Keep the dashboard authentication configuration in place.
6. Check that existing certificates record a DNS provider. For certificates with legacy tags, confirm the `DnsProvider` tag is set. See [Certificates Without a DNS Provider](#certificates-without-a-dns-provider) if it is missing.

You can export the current app settings with Azure CLI:

```bash
az functionapp config appsettings list \
  --resource-group <resource-group> \
  --name <function-app-name> \
  --output json > acmebot-v4-appsettings.json
```

## Automatic Migration

Old and new workers can use different account locks. For both migration and rollback, let active operations finish, stop the old workers, deploy the target package and settings, then start the new workers. Follow the same sequence for manual migration.

The automatic migration uses the ARM template in `deploy/migrate`. The template asks for the existing Function App, preserves current app settings, switches `WEBSITE_RUN_FROM_PACKAGE` to `1`, applies the v5 worker and .NET site runtime settings, and deploys the latest package from GitHub Releases.

<div class="deploy-buttons">
  <a href="https://portal.azure.com/#create/Microsoft.Template/uri/https%3A%2F%2Fraw.githubusercontent.com%2Fpolymind-inc%2Facmebot%2Fmaster%2Fdeploy%2Fmigrate%2Fazuredeploy.json/uiFormDefinitionUri/https%3A%2F%2Fraw.githubusercontent.com%2Fpolymind-inc%2Facmebot%2Fmaster%2Fdeploy%2Fmigrate%2FuiFormDefinition.json">Migrate to v5</a>
</div>

### Portal Steps

1. Select **Migrate to v5** to open the migration template in the Azure portal.
2. Select the subscription that contains the existing Function App.
3. Select the existing Acmebot v4 Function App.
4. Review and create the deployment.
5. Wait for the deployment to complete.
6. Open the Function App's **Settings > Environment variables** and update the existing `Acmebot:Endpoint` setting to the full ACME directory URL. For Let's Encrypt, use `https://acme-v02.api.letsencrypt.org/directory`. If the setting already uses the `Acmebot__Endpoint` name, update that entry instead; keep a single endpoint setting.
7. Apply the app setting change and let the Function App restart before verifying the migration.

### Azure CLI

Run the template deployment against the resource group that contains the existing Function App:

```bash
az deployment group create \
  --resource-group <resource-group> \
  --template-uri https://raw.githubusercontent.com/polymind-inc/acmebot/master/deploy/migrate/azuredeploy.json \
  --parameters functionAppName=<function-app-name>
```

After the deployment completes, update the existing endpoint setting before verifying the migration. This example uses Let's Encrypt; replace the URL with your CA's full directory URL if different. If the existing setting is named `Acmebot__Endpoint`, use that name instead of `Acmebot:Endpoint` in the command, and keep a single endpoint setting.

```bash
az functionapp config appsettings set \
  --resource-group <resource-group> \
  --name <function-app-name> \
  --settings "Acmebot:Endpoint=https://acme-v02.api.letsencrypt.org/directory"
```

Let the Function App restart after the app setting change, then continue with [Verify the Migration](#verify-the-migration).

## Manual Migration

Manual migration is useful when the same changes must be applied through an internal deployment process.

1. Stop the Function App.
2. Preserve all existing Acmebot, DNS provider, Key Vault, Storage, Application Insights, authentication, and webhook settings.
3. Update the existing endpoint setting to the full ACME directory URL. This example uses Let's Encrypt; replace the URL for other CAs. If the existing setting is named `Acmebot__Endpoint`, use that name instead and keep a single endpoint setting:

```bash
az functionapp config appsettings set \
  --resource-group <resource-group> \
  --name <function-app-name> \
  --settings "Acmebot:Endpoint=https://acme-v02.api.letsencrypt.org/directory"
```

4. Set the Function App runtime app settings and remove the in-process worker setting `FUNCTIONS_INPROC_NET8_ENABLED` if it is present. This replaces the v4 URL-based Run From Package setting with `WEBSITE_RUN_FROM_PACKAGE=1`:

```bash
az functionapp config appsettings set \
  --resource-group <resource-group> \
  --name <function-app-name> \
  --settings FUNCTIONS_EXTENSION_VERSION=~4 FUNCTIONS_WORKER_RUNTIME=dotnet-isolated WEBSITE_RUN_FROM_PACKAGE=1

az functionapp config appsettings delete \
  --resource-group <resource-group> \
  --name <function-app-name> \
  --setting-names FUNCTIONS_INPROC_NET8_ENABLED
```

5. Set the .NET site runtime:

```bash
az functionapp config set \
  --resource-group <resource-group> \
  --name <function-app-name> \
  --net-framework-version v10.0
```

6. Deploy the v5 package from the GitHub Release asset. The URL is used only as the deployment source and is not stored in `WEBSITE_RUN_FROM_PACKAGE`:

```bash
az webapp deploy \
  --resource-group <resource-group> \
  --name <function-app-name> \
  --src-url https://github.com/polymind-inc/acmebot/releases/latest/download/acmebot.zip \
  --type zip \
  --async true
```

7. Start or restart the Function App.

```bash
az functionapp restart \
  --resource-group <resource-group> \
  --name <function-app-name>
```

When adding new Acmebot app settings after migration, prefer the double-underscore form used by the v5 documentation, such as `Acmebot__Endpoint`. Existing `Acmebot:` settings can remain in an in-place migration.

## Verify the Migration

After the Function App starts:

1. Open the dashboard and confirm the footer shows an Acmebot v5 version.
2. Confirm existing certificates appear in the dashboard.
3. Confirm existing certificates issued by v4 are shown as Acmebot-managed certificates.
4. Load DNS zones from the dashboard.
5. Renew a low-risk certificate or issue a test certificate from a staging ACME endpoint.
6. Check Application Insights for startup errors, configuration validation failures, and DNS or Key Vault authorization failures.

## Certificates Without a DNS Provider

Some older v4 certificates may have only the `Issuer=Acmebot` and `Endpoint` tags, with no `DnsProvider` tag. Earlier versions could infer the provider during renewal and save it, so certificates that renewed through that path already have a provider recorded. Certificates that still lack it need a metadata update before v5 can renew them.

v5 requires an explicit DNS provider for DNS-01 validation, even when only one provider is configured. If renewal reports that a certificate has no DNS provider recorded:

1. Open the Acmebot dashboard and identify the exact provider name that owns the validation zone, such as `Azure DNS`.
2. In the Azure portal, open the Key Vault, select **Certificates**, and open the affected certificate's current version.
3. If the certificate uses legacy `Issuer` and `Endpoint` tags and has no `Acmebot` tag, add `DnsProvider` with the exact provider name. Preserve all existing tags, including `Issuer`, `Endpoint`, and any `DnsAlias` or custom tags.
4. If the certificate has an `Acmebot` JSON tag, set its `dnsProvider` property instead, preserving the other JSON properties and tags. The `Acmebot` tag takes precedence over legacy tags.
5. Save the tags and retry renewal from the dashboard.

This updates metadata on the existing certificate; reissuing it first is unnecessary. After successful renewal, v5 stores the provider in its `Acmebot` JSON tag for future renewals. Certificates that explicitly use prevalidated authorization do not need a DNS provider.

## Roll Back

If the migrated app does not start and you need to return to v4, restore the app settings that you exported before the migration, including the original `Acmebot:Endpoint` value.

To roll back manually while keeping the non-URL Run From Package mode, reapply the v4 runtime values and deploy the v4 package from the release you are rolling back to. Replace `<v4-endpoint>` with the original endpoint value:

```bash
az functionapp config appsettings set \
  --resource-group <resource-group> \
  --name <function-app-name> \
  --settings FUNCTIONS_WORKER_RUNTIME=dotnet FUNCTIONS_INPROC_NET8_ENABLED=1 WEBSITE_RUN_FROM_PACKAGE=1 "Acmebot:Endpoint=<v4-endpoint>"

az functionapp config set \
  --resource-group <resource-group> \
  --name <function-app-name> \
  --net-framework-version v8.0

az webapp deploy \
  --resource-group <resource-group> \
  --name <function-app-name> \
  --src-url <v4-package-url> \
  --type zip \
  --async true

az functionapp restart \
  --resource-group <resource-group> \
  --name <function-app-name>
```

If the existing setting is named `Acmebot__Endpoint`, use that name instead.

::: warning
v4 does not recognize certificates that v5 issued or renewed, so it does not renew them automatically. v5 stores its metadata in the `Acmebot` tag, which v4 does not read.
:::

For each of these certificates, add the tags that v4 uses to the current version in Key Vault, and keep the existing tags:

| Tag | Value |
| --- | --- |
| `Issuer` | `Acmebot` |
| `Endpoint` | Host name of the ACME endpoint, such as `acme-v02.api.letsencrypt.org` |
| `DnsProvider` | The `dnsProvider` value in the `Acmebot` tag |
| `DnsAlias` | The `dnsAlias` value in the `Acmebot` tag, if present |

Review Application Insights and the Function App log stream before trying the migration again.
