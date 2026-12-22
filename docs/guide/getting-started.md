---
description: "Step-by-step guide to deploy Acmebot and issue your first certificate into Azure Key Vault with DNS-01 validation and ARI-aware renewal."
---

# Getting Started

This walkthrough deploys a new Acmebot v5 environment and issues a certificate into Azure Key Vault.

## Prerequisites

- An Azure public cloud subscription where you can create Function App, Storage, monitoring, and Key Vault resources.
- Permission to create role assignments, which the template needs when it configures Key Vault access.
- For DNS-01 validation, a DNS zone with a supported provider and credentials or managed identity access that can create and delete TXT records.
- A contact email address for the ACME account.
- A plan for App Service Authentication, typically with Microsoft Entra ID, for dashboard access.

## 1. Choose an ACME Endpoint

For a first test, use a staging endpoint if your certificate authority offers one. For Let's Encrypt, select a custom endpoint and enter `https://acme-staging-v02.api.letsencrypt.org/directory`. See [Staging and Production](./certificate-authorities#staging-and-production) before switching to production. For production, the deployment form includes these verified endpoints:

| CA | Endpoint |
| --- | --- |
| Let's Encrypt | `https://acme-v02.api.letsencrypt.org/directory` |
| GlobalSign | `https://emea.acme.atlas.globalsign.com/directory` |
| Google Trust Services | `https://dv.acme-v02.api.pki.goog/directory` |
| SSL.com ECC | `https://acme.ssl.com/sslcom-dv-ecc` |
| SSL.com RSA | `https://acme.ssl.com/sslcom-dv-rsa` |
| ZeroSSL | `https://acme.zerossl.com/v2/DV90` |

If a verified CA requires external account binding, the deployment form fixes the credential type to EAB. For custom endpoints, select EAB when your CA requires it. See [Certificate Authorities](./certificate-authorities) for details.

## 2. Deploy Acmebot

Open [Deployment](./deployment) and select **Deploy to Azure**. During deployment:

1. Select the subscription, resource group, and region.
2. Choose a resource naming mode.
3. Enter the ACME endpoint and contact email.
4. Configure a DNS provider for DNS-01 or select **None (prevalidated authorization)** if your CA validates domains outside ACME.
5. Choose a system-assigned or user-assigned managed identity.
6. Create a new Key Vault or select an existing one.
7. To use [virtual network integration](./deployment#networking), create or select a virtual network and subnet. The template restricts storage access to that subnet. It configures the `Microsoft.App/environments` delegation and Storage service endpoint only on new subnets. Existing subnets must already have both.
8. Create a new Log Analytics workspace or select an existing one.

The template creates the Function App, Flex Consumption plan, Storage account, Application Insights resource, and required app settings.

## 3. Grant DNS Access

Skip this step if you selected **None (prevalidated authorization)**.

The template configures Key Vault access for the Function App identity, but DNS access depends on the provider.

- **Azure DNS**: assign the Function App identity a role that can read zones and manage TXT records, such as `DNS Zone Contributor`, on the zone or a resource group that contains only the relevant zones.
- **Azure Private DNS**: assign `Private DNS Zone Contributor` on the private zone or resource group.
- **External providers**: use credentials scoped to the hosted zones Acmebot should manage, and prefer least-privilege API tokens when the provider supports them. TransIP also requires [permission to sign with a Key Vault key](./dns-providers#transip-dns).

When possible, store provider secrets in Key Vault and reference them from Function App settings with App Service Key Vault references. The app setting remains readable while the secret value moves under Key Vault access control.

## 4. Enable Dashboard Authentication

The dashboard and HTTP API return `401` until App Service Authentication is enabled on the Function App. To use Microsoft Entra ID:

1. In the Azure portal, open the Function App and select **Settings > Authentication**.
2. Select **Add identity provider**, then choose **Microsoft**.
3. Create an app registration in the current workforce tenant, or select an existing one. Use a single-tenant registration unless users from other tenants need access.
4. Set **Restrict access** to **Require authentication**.
5. Set **Unauthenticated requests** to **HTTP 302 Found redirect** so browsers are sent to the sign-in page.
6. Select **Add**.

See [Configure Microsoft Entra sign-in](https://learn.microsoft.com/azure/app-service/configure-authentication-provider-aad) for all options. To call the API from the CLI or other automation, also review the client application requirements in [CLI authentication](../reference/cli#authentication).

After authentication is enabled, browse to the Function App URL and sign in.

::: warning
By default, every user who can sign in can issue, renew, and revoke certificates. To require app roles for issue, manual renewal, and revoke operations, see [Security](../reference/security).
:::

## 5. Issue Your First Certificate

If you selected **None (prevalidated authorization)**, follow [Using Prevalidated Authorization](../reference/api#using-prevalidated-authorization) to issue through the REST API after your CA has validated the requested domains.

In the dashboard:

1. Select **Issue Certificate**.
2. Select the DNS provider and zone.
3. Enter the record name. Leave it empty for the zone apex, or use `*` for a wildcard certificate.
4. Review the full DNS name that will be requested.
5. Keep the default RSA 2048 key unless you need a different key type.
6. Submit the request.

Acmebot creates the `_acme-challenge` TXT record, waits for propagation, finalizes the ACME order, and stores the certificate in Key Vault.

## 6. Verify the Key Vault Certificate

After the operation completes:

- Confirm the certificate appears in the dashboard.
- Open the Key Vault and confirm the certificate has a current version.
- Check your deployment's Application Insights if the operation failed or stayed pending.
- Check the certificate's SANs, expiry, key type, and exportability against the consuming service's requirements.

## 7. Bind and Verify Your HTTPS Endpoint

Issuance does not configure a service's TLS binding. Follow the [Application Gateway](./integrations/application-gateway) or [Front Door](./integrations/front-door) walkthrough, or choose another service in [Azure Service Integration](./service-integration).

Configure the consuming service's Key Vault access, bind the certificate to the custom domain, and point the domain's DNS records to that service. Then open the public HTTPS URL and verify the certificate actually served: the hostname must match, the chain must be trusted, and its serial number or thumbprint must match the intended Key Vault version. The integration guides include OpenSSL checks.

A staging CA certificate is useful for testing issuance but is not publicly trusted; issue a production certificate before using it on a public endpoint. Front Door requires a supported publicly trusted chain.

## 8. Let Renewals Run

Acmebot automatically schedules renewal for enabled managed certificates. It uses the CA's suggested window when available and otherwise renews with 30% of the lifetime remaining by default. See [Scheduled renewal](./operations#scheduled-renewal) to adjust the fallback threshold.

Repeat the public endpoint check after renewal, allowing for the consuming service's synchronization delay. See [Operations](./operations) for monitoring and troubleshooting guidance.

## Next Steps

- Configure more providers in [DNS Providers](./dns-providers).
- Review CA-specific notes in [Certificate Authorities](./certificate-authorities).
- Learn dashboard operations in [Dashboard](./dashboard).
- Connect certificates to Azure services in [Azure Service Integration](./service-integration).
- Use [Troubleshooting](./troubleshooting) during first-issuance validation.
- Review every app setting in [Configuration](../reference/configuration).
