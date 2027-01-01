---
description: "DNS-PERSIST-01 preparation, operator-managed DNS authorization, ACME account key protection, and removal procedures."
---

# DNS-PERSIST-01

DNS-PERSIST-01 is an ACME validation method being standardized for persistent DNS authorization. See the [IETF draft](https://datatracker.ietf.org/doc/html/draft-ietf-acme-dns-persist) and [Let's Encrypt announcement](https://letsencrypt.org/2026/02/18/dns-persist-01) for the protocol and CA rollout plans.

## Current Support

::: info
Acmebot cannot issue or renew certificates through DNS-PERSIST-01 yet. Publishing a persistent record does not change how Acmebot validates domains.
:::

Keep using DNS-01 with a configured DNS provider, and keep its DNS permissions in place. If your CA validates domains outside ACME, you can use [prevalidated authorization](/reference/api#using-prevalidated-authorization) through the REST API; it does not answer DNS-PERSIST-01 challenges.

The dashboard, the API, and `acmebot account show` display the DNS-PERSIST-01 metadata that the configured CA advertises. Acmebot does not generate `_validation-persist` TXT values, verify published records, or report their wildcard policy or expiration. The record format is still under revision.

## DNS Change Management

Acmebot never creates, updates, or deletes `_validation-persist` records. Treat them as persistent issuance authorization and manage them through DNS change management, IaC, or an explicit DNS administrator approval process.

Before publishing a record, identify the domain, CA, and ACME account being authorized, assign an owner, and record the approved scope and review date.

## Obtain Account Information

Open **Account** in the dashboard header, run `acmebot account show --json`, or call [GET /api/account](/reference/api#show-acme-account):

```http
GET /api/account
Accept: application/json
```

| Value | Source and meaning |
| --- | --- |
| Directory URL | The configured `Acmebot__Endpoint`; use it to identify the CA environment. |
| CAA identities | The CA's directory `caaIdentities` metadata; empty if absent. Confirm acceptable persistent-validation issuer names with the CA. |
| DNS-PERSIST-01 issuer domain names | Directory `issuerDomainNames`; shown separately from CAA identities. |
| Account hash prefix | Directory `accountHashPrefix`, or `null` when absent. This is public metadata, not an account key or a generated authorization value. |
| Pre-provisioning metadata available | `dnsPersist01.preProvisioningMetadataAvailable`; true only when the issuer domain names and account hash prefix are both valid. It does not enable record generation or issuance. |

The first successful request registers an account when none exists. Configure the contact email and any required external account binding settings first. The response contains neither the account URL nor private key material.

These values alone are not a ready-to-publish record. Follow the [current draft](https://datatracker.ietf.org/doc/html/draft-ietf-acme-dns-persist) and the CA's instructions for syntax and availability. Older examples that use the raw account URI do not match the current draft.

Review `policy=wildcard` explicitly before authorizing wildcard scope. If using `persistUntil`, track its expiration in the DNS management workflow; Acmebot currently provides no expiry warning.

## Protect the ACME Account Key

With persistent issuance authorization, the ACME account key becomes the primary sensitive asset. Anyone who obtains it can act as that account and may obtain certificates for domains with valid persistent authorization, subject to CA policy. The account key is separate from certificate private keys held in Key Vault.

Acmebot stores account key material in `account_key.json`, alongside `account.json`, grouped by the configured ACME endpoint's host:

| State store | Account key location |
| --- | --- |
| Blob storage, used by deployments without an Azure Files content share | `<endpoint-host>/account_key.json` in the `acmebot-state` container of the storage account configured by `AzureWebJobsStorage`. |
| File system, used when an Azure Files content share is configured | `%HOME%/data/.acmebot/<endpoint-host>/account_key.json`. |

Restrict access to the storage account, content share, backups, and Function App administrative tools. Protect backups with the same controls as the live key. Do not put the account key in DNS, provisioning scripts, source control, or logs. Keep the key and account metadata together when restoring state; deleting the key is not an account rotation procedure.

[Account key rollover](/guide/dashboard#account-key-rollover) preserves the account URL. It does not revoke persistent authorizations or change DNS. Confirm the CA's binding rules before switching and verify authorization afterwards. Protect `account_key_rollover.json` alongside the other state files. It contains the candidate private key and remains after migration.

## Remove Authorization or Roll Back

1. Identify the `_validation-persist` record for the account, CA, and domain being retired. Preserve unrelated authorization records at the same name.
2. Remove it through the approved DNS management workflow and verify the authoritative DNS result.
3. Allow for DNS caches and the CA's permitted reuse of already validated authorization. Removal prevents fresh validation once the change is visible; it may not immediately prevent every issuance based on previously validated data.
4. Revoke already issued certificates separately when required. Deleting a DNS record does not revoke certificates.
5. For Acmebot, retain or restore the DNS-01 provider configuration and verify issuance and renewal through the existing workflow.

If the account key is compromised, remove affected authorizations and follow the CA's account recovery and certificate revocation procedures. Before publishing replacement records, confirm the replacement account and current protocol requirements with the CA.
