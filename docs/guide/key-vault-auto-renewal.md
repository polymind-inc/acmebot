---
title: "Azure Key Vault Certificate Auto-Renewal with ACME CAs"
description: "Learn which certificates Azure Key Vault renews by itself, and how to automate the rest with ACME CAs such as Let's Encrypt, ZeroSSL, and Google Trust Services."
---

# Key Vault Certificate Auto-Renewal

Azure Key Vault can renew certificates automatically, but only self-signed certificates and those issued through its integrated certificate authorities (CAs), DigiCert and GlobalSign. For certificates from other CAs, Key Vault can notify you before expiry, and the renewal itself is up to you.

This page helps you check which case applies and automate renewal for CAs that support ACME. If you have already decided to use Acmebot, go to [Getting Started](./getting-started).

## What Key Vault Renews

| Certificate | Automatic renewal by Key Vault | What you need |
| --- | --- | --- |
| Issued through the DigiCert or GlobalSign integration | Yes | A CA account connected to the vault and an auto-renew policy |
| Self-signed | Yes | An auto-renew policy |
| Created from a CSR that another CA signed | No | A new version, a new CSR, and a merge for each renewal |
| Imported PFX or PEM file | No | A new certificate imported for each renewal |

See [Renew your Azure Key Vault certificates](https://learn.microsoft.com/azure/key-vault/certificates/overview-renew-certificate) for the Microsoft guidance on each case.

The integration is separate from ACME. For example, GlobalSign certificates can be issued through the Key Vault integration or through GlobalSign's ACME service, and each has its own account setup.

### Check an Existing Certificate

Use the Azure CLI to see which issuer a certificate uses:

```bash
az keyvault certificate show --vault-name <vault-name> --name <certificate-name> --query "policy.issuerParameters.name" --output tsv
```

| Result | Meaning |
| --- | --- |
| `Unknown` | Key Vault has no connection to the CA and does not renew the certificate. |
| `Self` | The certificate is self-signed. |
| Another name | The name of a CA connection configured in the vault. |

Certificates issued by Acmebot also show `Unknown`, because Acmebot communicates with the CA instead of Key Vault.

## Choose a Renewal Method

| Method | Good fit | Consider |
| --- | --- | --- |
| Managed certificate of the Azure service | One service, and its domain and CA rules meet your needs | You cannot share or export the certificate in most cases. |
| Key Vault integration | You already buy certificates from DigiCert or GlobalSign | Only these two CAs are available. |
| Your own script or pipeline | You need custom steps or use a CA without ACME | You maintain scheduling, retries, credentials, and alerts. |
| Acmebot | You want certificates from an ACME CA in Key Vault, shared across Azure services | You operate a Function App in your subscription. |

## How Acmebot Automates It

Acmebot performs the same CSR and merge steps that you would otherwise do by hand:

1. It requests a certificate order from the ACME CA.
2. It proves control of the domain with a DNS-01 record in [your DNS provider](./dns-providers), then removes the record.
3. Key Vault generates the CSR for a new certificate version.
4. The CA signs the CSR, and Acmebot merges the result into Key Vault.

Before the certificate expires, Acmebot repeats the process and adds a new version under the same name. Services that reference the certificate without a version can pick it up. The CA can suggest the renewal time through ACME Renewal Information (ARI). Otherwise, Acmebot renews when 30% of the lifetime remains. See [Scheduled Renewal](./operations#scheduled-renewal).

Acmebot works with Let's Encrypt, ZeroSSL, Google Trust Services, GlobalSign, SSL.com, and other compatible ACME v2 CAs. Check the [CSR compatibility limitations](./certificate-authorities#csr-compatibility-limitations) before choosing a CA that is not on the verified list.

## Move an Existing Certificate to Acmebot

You can keep the certificate name, so services that use an unversioned reference do not need a new one.

1. [Deploy Acmebot](./deployment) and select the existing Key Vault.
2. Issue a test certificate under a different name and confirm that it completes.
3. Check that the new certificate will meet the needs of every service that uses the current one, including DNS names, key type, and CA.
4. Issue the certificate with the same name as the existing one. The dashboard asks you to confirm the replacement. With the CLI, add `--replace-existing`.
5. Verify the certificate that each public endpoint serves.

::: warning
Unversioned references start using the new certificate after replacement. Issue it from a production CA endpoint, not from a staging endpoint.
:::

After the replacement, Acmebot renews the certificate and any previous renewal through a Key Vault CA integration stops. If you pay for the previous certificate, check its subscription with the CA.

## Monitor Renewals

Automatic renewal still needs monitoring:

- Send Acmebot's `Failed` events to a [webhook](./operations#webhook-notifications).
- Use the Key Vault [Event Grid events](https://learn.microsoft.com/azure/event-grid/event-schema-key-vault) `CertificateNewVersionCreated` and `CertificateExpired` as an independent check.
- Confirm that each service [picks up the new version](./certificate-lifetimes#check-your-azure-services).

The `CertificateNearExpiry` event fires 30 days before expiry. With a 90-day certificate renewed at the default 30% threshold, about 27 days remain at renewal, so this event can fire on every normal cycle. Do not treat it as a failure by itself for short-lived certificates.

## Next Steps

- Deploy and issue a first certificate: [Getting Started](./getting-started)
- Connect certificates to App Service, Application Gateway, Front Door, and others: [Azure Service Integration](./service-integration)
- Plan for 100-day and 47-day certificates: [Shorter Certificate Lifetimes](./certificate-lifetimes)
