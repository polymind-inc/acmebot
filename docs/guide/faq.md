---
description: "Frequently asked questions about Acmebot: ARI-aware automatic renewal, DNS-01 validation, Azure Key Vault storage, and certificate lifecycle."
---

# FAQ

## How does automatic renewal work?

Acmebot checks daily for eligible certificates. Each certificate follows its own renewal schedule based on ACME Renewal Information (ARI) or the configured lifetime threshold. See [Scheduled renewal](./operations#scheduled-renewal) for the default threshold and how to change it.

Timer schedules run in UTC.

::: warning
Do not set `WEBSITE_TIME_ZONE` or `TZ` on the default Flex Consumption deployment: they are [not supported on that plan](https://learn.microsoft.com/azure/azure-functions/functions-app-settings#website_time_zone) and can cause SSL and metrics problems.
:::

## What makes Acmebot's ARI support useful for many certificates?

Acmebot applies ARI per certificate. A certificate can wait for its CA-provided renewal window, retry after a temporary failure, or fall back to the configured threshold without changing the renewal state for other certificates.

## Can I use an existing Key Vault?

Yes. Deploy Acmebot against the existing vault and grant the Function App identity permission to read and manage certificates. For vaults using Azure RBAC, `Key Vault Certificates Officer` is the typical role; vaults using access policies need equivalent certificate permissions. To replace a certificate that is already in the vault, see [Move an Existing Certificate to Acmebot](./key-vault-auto-renewal#move-an-existing-certificate-to-acmebot).

## Can multiple Azure services use the same certificate?

Yes. Acmebot stores the certificate in Key Vault, and multiple services can consume it from there. Each consuming service still needs its own Key Vault access and TLS binding. See [Azure Service Integration](./service-integration).

## How do I remove a certificate from Acmebot management?

Delete it from Key Vault. If it must also be revoked at the certificate authority, revoke it from the dashboard or HTTP API before deleting it. Revocation also disables the current Key Vault certificate version.

A deleted certificate stays in the soft-deleted state for the vault's retention period, which is 90 days by default. You cannot issue a certificate with the same name during that time unless you recover or purge the deleted one. If purge protection is enabled, you cannot purge it early. See [Key Vault soft-delete](https://learn.microsoft.com/azure/key-vault/general/soft-delete-overview).

## How do I reinstall or upgrade Acmebot without losing certificates?

Keep the Key Vault and its certificates in place. Acmebot rediscovers managed certificates from Key Vault metadata after redeployment. When replacing the Function App, use a user-assigned managed identity if you need a stable identity across app recreation.

## How do I add or remove DNS names on an existing certificate?

Issue a new certificate with the desired DNS names, or update the Key Vault certificate policy and renew. For production endpoints, plan the downstream service sync separately: a new Key Vault version does not mean the consuming service has already deployed it.

## Why does the dashboard show no DNS zones?

Common causes are missing provider settings, invalid credentials, insufficient zone permissions, or a provider account that cannot list zones through its API. For Azure DNS, confirm the Function App identity has DNS zone access in the subscription that contains the zone. For external providers, confirm the token can list zones and edit TXT records. See [DNS Providers](./dns-providers).

## Can I use wildcard certificates?

Yes. Acmebot uses DNS-01 validation, so wildcard certificates are supported. Request `*.example.com` from the dashboard or API, and make sure the configured DNS provider controls the validation zone.

## Can I use a private DNS zone?

Azure Private DNS is supported as a provider, but public ACME certificate authorities must be able to resolve the DNS-01 challenge. For public certificates, use public DNS validation unless your DNS design intentionally delegates `_acme-challenge` to a public validation zone.

## How should I store DNS provider secrets?

Provider credentials are Function App app settings, so treat them as secrets. When possible, store each value in Key Vault and reference it with an App Service Key Vault reference. Scope provider tokens to the smallest set of zones Acmebot needs. See [Security](../reference/security) for the full guidance.

## How much does Acmebot cost to run?

For low-volume deployments, the Azure cost is usually small: Acmebot runs on serverless Functions with modest storage and telemetry. Exact cost depends on your region, hosting plan, telemetry volume, certificate volume, and Key Vault usage. Review current Azure pricing for Functions, Storage, Application Insights, Log Analytics, and Key Vault before production rollout.

## Where should I start when issuance or renewal fails?

Start with the operation status, then inspect Application Insights to find whether the failure is in authentication, DNS validation, Key Vault access, ACME CA communication, or downstream service sync. See [Troubleshooting](./troubleshooting).
