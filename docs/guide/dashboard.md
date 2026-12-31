---
description: "Manage Acmebot certificates and ARI-aware renewal status from the built-in dashboard served by the Function App."
---

# Dashboard

The dashboard is the primary interface for Acmebot. The Function App serves the dashboard, and the dashboard calls the same-origin `/api/*` endpoints.

<img class="screenshot" src="/images/dashboard.webp" width="2560" height="1600" alt="Acmebot dashboard listing certificates with their expiry and automatic renewal status">

## Access

The dashboard requires authenticated requests, so configure App Service Authentication on the Function App before using it. Once authentication is enabled, open the Function App URL in a browser. If the dashboard returns `401 Unauthorized`, check the authentication configuration first.

## Current Configuration

Select **Configuration** in the header to view the ACME directory, contact email, preferred chain and profile, general settings, and settings for each configured DNS provider. Credentials appear only as **Configured** or **Not configured**; their values are never returned to the browser. URL user information, query strings, and fragments are omitted.

The panel is read-only and available to authenticated users. Opening or refreshing it does not register an ACME account, contact DNS providers, or change settings. **Configured** indicates a nonblank credential value, not successful authentication. Unset managed identity client IDs use the default identity: providers inherit the app-wide identity, which uses the system-assigned identity when its client ID is also unset.

Change settings through the Function App configuration. The panel shows the settings currently loaded by Acmebot; **Refresh** reloads this view and does not apply pending Azure configuration changes.

## ACME Account Information

Select **Account** in the header to view the directory URL and CAA identities with copy buttons. The panel also shows the CA's DNS-PERSIST-01 issuer domain names, account hash prefix, and whether valid pre-provisioning metadata is available. CAA identities are separate from persistent-validation issuer names. Missing or malformed pre-provisioning metadata shows **Not available**. If the server does not report this metadata, the status is **Unknown**.

::: info
The first successful load registers an ACME account if one does not exist yet. Configure the contact email and any required external account binding credentials before opening the panel. It does not create a certificate order or modify DNS records.
:::

These values describe the configured CA and its advertised metadata. Acmebot does not support issuance through DNS-PERSIST-01 yet. See [DNS-PERSIST-01](/guide/dns-persist-01).

## Certificate List

The dashboard lists certificates from the configured Key Vault and marks each one by category:

- Managed by Acmebot and issued for the current ACME endpoint.
- Managed by Acmebot but issued for another ACME endpoint.
- Not managed by Acmebot.

The certificate list groups certificates by the matching configured DNS zone.
If no zone matches, the dashboard uses the first DNS name's registrable domain
from the Public Suffix List, including private suffixes. For example,
`www.example.co.uk` appears under `example.co.uk`.

Only enabled certificates with Acmebot metadata for the current endpoint are selected for scheduled renewal. Renewal status is tracked per managed certificate, including its current state, next check time, and last check time.

## DNS Zone List

The dashboard lists zones from all configured DNS providers. If a provider fails to list its zones, none of its zones appear, while zones from other providers remain available. Check Application Insights if expected zones are missing.

Before issuing your first certificate, select **Issue Certificate** and open the DNS zone list. Seeing the expected zones confirms that DNS credentials, managed identity permissions, and network access are configured correctly.

## Issue a Certificate

Select **Issue Certificate** to open the form, then:

1. Choose a [validation method](#validation-methods). Use **TXT record** unless you delegate validation with CNAME records.
2. Select the DNS zone.
3. Add each DNS name to include in the certificate.
4. To change the certificate name, key, ACME profile, or tags, turn on **Advanced options**.
5. Select **Issue Certificate** and wait for the operation to complete.

With **TXT record**, enter the record name under the selected zone. Leave it empty for the zone apex, or use `*` as the leftmost label for a wildcard certificate.

For [NS-delegated Azure DNS challenge zones](./dns-providers#ns-delegated-azure-dns-challenge-zones), select **TXT record** and the challenge zone. If the DNS name list is empty, the dashboard prefills the corresponding domain and wildcard as removable DNS names.

## Validation Methods

| Method | Use it when |
| --- | --- |
| **TXT record** | A configured DNS provider manages the zone that contains the certificate's DNS names. |
| **CNAME alias** | A configured DNS provider manages a separate zone that you use only for DNS-01 challenges. |

To use **CNAME alias**:

1. Select the zone Acmebot can update.
2. Enter the full DNS names for the certificate. The dashboard generates a unique alias in the selected zone.
3. Create the displayed CNAME records with the DNS provider that hosts each certificate domain.
4. Submit the request after the CNAME records are published.

To choose the alias name yourself, issue the certificate with the CLI `--dns-alias` option or the API `dnsAlias` field.

## Advanced Options

### Certificate Name

Certificate names can contain letters, numbers, and hyphens. If omitted in the dashboard, the dashboard derives a name from the first DNS name by replacing `*` with `wildcard` and dots with hyphens before sending the request.

To switch a certificate that Acmebot does not manage, such as one imported from another certificate authority, issue a certificate with the same name. The dashboard asks for confirmation before replacing it; the ACME certificate is added as a new version of the existing Key Vault certificate.

### Key Type

| Key type | Supported values |
| --- | --- |
| RSA | `2048`, `3072`, `4096` |
| EC | `P-256`, `P-384`, `P-521`, `P-256K` |

The default is RSA 2048. Use EC only when the consuming service supports the selected curve. Turn on **Reuse key on renewal** to keep the same private key when the certificate is renewed.

### ACME Profile

Set ACME Profile when the certificate should use a specific profile advertised by the configured ACME directory. If omitted, Acmebot uses the deployment-level `Acmebot__PreferredProfile` setting when configured. The selected profile is saved with the certificate metadata and reused during renewal.

### Tags

Custom tags are written to the Key Vault certificate. The `Acmebot` tag is reserved for internal metadata and cannot be set manually.

## Change the Key for Future Renewals

Open a certificate managed by the current ACME endpoint and select the pencil icon beside **Key policy**. Choose a key type and size or curve, then select **Save**. Check that the CA and consuming services support the new key. HSM-backed certificates keep their HSM protection.

When **Key reuse** is **Enabled**, the key policy is read-only. Saving a key policy leaves the reuse setting, current certificate version, and renewal schedule unchanged. The dashboard shows the saved policy, which can differ from the key in the active certificate. Manual and automatic renewals use the latest key settings when requesting a new key under the same certificate name.

If Key Vault reports a pending operation, inspect the certificate's operation in Key Vault and check Acmebot's operation status. Wait for active work to finish. A failed issuance can leave an abandoned request. Confirm that no issuance or renewal is running before deleting **only the abandoned pending operation** in Key Vault. Keep the certificate and its versions, then save again.

Manage each certificate from one Function App. Avoid editing the same policy directly in Key Vault at the same time. If a renewal was running during an Acmebot upgrade, check the saved policy after it completes and reapply your changes if the old settings returned.

## Renew a Certificate

Manual renewal reuses the existing Key Vault certificate policy and starts a new issuance orchestration. Use it to rotate a certificate before its scheduled renewal window. Renew is available only for certificates managed by Acmebot.

Each certificate has its own next check time. A check may refresh the renewal schedule before the certificate is due. See [Scheduled renewal](./operations#scheduled-renewal) for timing and retries.

## Revoke a Certificate

Revocation sends the certificate to the configured ACME certificate authority's revoke endpoint, then automatically disables the current Key Vault certificate version. Only certificates that Acmebot issued through the configured ACME endpoint can be revoked. The certificate remains in Key Vault, and disabled certificates are excluded from automatic renewal. After revocation, decide whether to delete or replace the certificate according to your operational policy.

## Operation Status

Issue and renew operations return an operation URL, which the dashboard polls until the operation completes or fails. If an operation fails:

- Read the displayed problem message.
- Check Application Insights for the orchestration instance ID.
- Verify DNS records and provider permissions.
- Retry after fixing the underlying issue.
