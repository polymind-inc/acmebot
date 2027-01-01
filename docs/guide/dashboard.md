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

**Signing key** shows the algorithm used to sign ACME requests. ES256 (P-256) is marked **Deprecated**. Changing a certificate policy does not rotate the account key. Expand **DNS-PERSIST-01** to review the CA's pre-provisioning metadata.

### Account key rollover

To move an existing account to ES384, assign the [account management role](/reference/security#app-roles) and confirm your CA advertises `keyChange` and accepts ES384. Upgrade every worker sharing the account first. Wait for orders and DNS challenges to finish. In-flight requests signed by the old key can fail after the CA switches keys.

1. Protect and back up the account state. Review any [DNS-PERSIST-01 authorizations](/guide/dns-persist-01#protect-the-acme-account-key) with the CA.
2. Open **Account**, expand **Switch to P-384** and select **Confirm switch to P-384**.
3. Reopen **Account** and verify **ES384**. The account URL and issued certificates stay unchanged. Acmebot does not edit DNS records.
4. Make a new protected backup of `account.json`, `account_key.json` and `account_key_rollover.json` together. Never restore a pre-rollover backup over the current state. It lacks the new signing key and the candidate needed for recovery.

If interrupted, keep all state files together. Reopen **Account**, expand **Resume key rollover** and select **Confirm recovery**. Acmebot checks whether the CA already accepted the saved candidate, even if the CA no longer advertises `keyChange`. If the CA reports a different account, stop and investigate with the CA. After recovery, complete steps 3 and 4.

While recovery is pending, Acmebot checks that the CA still accepts the previous key before starting certificate operations. If the check fails, resume the rollover before retrying those operations.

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

The form defaults to RSA 2048. When you select EC, the default curve is `P-384`. If your service requires `P-256`, select it explicitly. Existing certificates keep their configured key policy on renewal.

Turn on **Reuse key on renewal** to keep the same private key when the certificate is renewed.

### ACME Profile

Set ACME Profile when the certificate should use a specific profile advertised by the configured ACME directory. If omitted, Acmebot uses the deployment-level `Acmebot__PreferredProfile` setting when configured. The selected profile is saved with the certificate metadata and reused during renewal.

### Tags

Custom tags are written to the Key Vault certificate. The `Acmebot` tag is reserved for internal metadata and cannot be set manually.

## Change the Key for Future Renewals

For a deployment-wide inventory, reissuance with key reuse enabled and endpoint verification, see [Migrating to P-384](./migration-p384).

Open a managed certificate and select the pencil icon beside **Key**. Choose a key type and size or curve, then select **Save**.

The new policy applies to the next manual or automatic renewal. Saving leaves the current certificate and renewal schedule unchanged. The **Key** field in the list and details shows the current certificate's public key. After switching from P-256 to P-384, it shows **EC P-256** with **Next renewal: EC P-384** until renewal succeeds. It then shows only **EC P-384**.

**Unknown** means the dashboard could not read the current key. **Policy** identifies the configured key when the current key is unknown or the policy cannot be edited. HSM protection comes from the policy.

The key policy is read-only when **Key reuse** is enabled. HSM-backed certificates retain their HSM protection.

Acmebot flags P-256 and P-256K in the **Key** column. Open the certificate for guidance. If the next renewal already uses P-384, P-521 or RSA, verify the key after renewal. Otherwise select P-384 when the policy is editable. For certificates managed elsewhere, contact the issuer.

With **Key reuse** enabled, renewal keeps the current key even if the policy specifies a different curve. If the current key uses P-256 or P-256K, reissue with a new P-384 key to switch curves. A policy warning alone does not require reissuance.

Selecting P-256 or P-256K during issuance or editing displays a warning. You can still issue, save and renew.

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
