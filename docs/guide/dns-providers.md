---
title: "ACME DNS-01 Providers for Azure: Cloudflare, Route 53 and More"
description: "Automate ACME DNS-01 validation from Azure with Azure DNS, Cloudflare, Route 53, Google Cloud DNS, GoDaddy, and other supported DNS providers."
---

# DNS Providers

Acmebot uses ACME DNS-01 validation. When the CA requires validation, Acmebot creates one or more `_acme-challenge` TXT records, waits for propagation, asks the ACME server to validate them, and then removes the records when the provider supports deletion.

For DNS-01 validation, configure at least one DNS provider under the `Acmebot` configuration section. No provider is needed if every certificate uses [prevalidated authorization](../reference/api#using-prevalidated-authorization).

## Provider Selection

For direct DNS integrations, Acmebot finds the most specific zone that covers each challenge record. If you want to keep your primary DNS credentials outside Acmebot, you have two other options.

- Use [acme-dns](#acme-dns) to delegate individual challenge records with CNAMEs. Acmebot updates only the registrations you configure.
- Use [Custom DNS](#custom-dns) to let your own HTTP service list zones and manage TXT records.

Every DNS-01 certificate request must specify `dnsProviderName`. Choose the provider explicitly in the dashboard or pass it with `--dns-provider` when using the CLI.

## Credential Storage

External DNS provider credentials are Function App app settings. Treat every API key, secret, token, and private key reference as production secret material.

Recommended practices:

- Use provider API tokens instead of account-wide credentials when the provider supports scoped tokens.
- Scope credentials to the exact zones Acmebot manages.
- Store secret values in Key Vault and use App Service Key Vault references when your operations model supports it.
- Restart the Function App after rotating provider credentials.
- For providers that query a zone API, reload zones in the dashboard after rotating credentials. For acme-dns, the dashboard lists local mappings, so verify the new credentials with a test issuance.

Reference: [Use Key Vault references in App Service and Azure Functions](https://learn.microsoft.com/azure/app-service/app-service-key-vault-references)

## Supported Providers

The following providers support direct updates to your DNS zones. For acme-dns and Custom DNS, see [Other DNS Integrations](#other-dns-integrations).

| Provider | App setting section | Required settings | Propagation delay |
| --- | --- | --- | --- |
| [Akamai Edge DNS](#akamai-edge-dns) | `Acmebot__Akamai` | `Host`, `ClientToken`, `ClientSecret`, `AccessToken` | 120 seconds |
| [Azure DNS](#azure-dns) | `Acmebot__AzureDns` | `SubscriptionId` | 10 seconds |
| [Azure Private DNS](#azure-private-dns) | `Acmebot__AzurePrivateDns` | `SubscriptionId` | 10 seconds |
| [Cloudflare](#cloudflare) | `Acmebot__Cloudflare` | `ApiToken` | 10 seconds |
| [DNS Made Easy](#dns-made-easy) | `Acmebot__DnsMadeEasy` | `ApiKey`, `SecretKey` | 30 seconds |
| [Gandi LiveDNS](#gandi-livedns) | `Acmebot__GandiLiveDns` | `ApiKey` | 300 seconds |
| [GoDaddy](#godaddy) | `Acmebot__GoDaddy` | `ApiKey`, `ApiSecret` | 600 seconds |
| [Google Cloud DNS](#google-cloud-dns) | `Acmebot__GoogleDns` | `KeyFile64` or `ProjectId`, `PoolProvider`, `ServiceAccount` | 60 seconds |
| [IONOS DNS](#ionos-dns) | `Acmebot__IonosDns` | `ApiKey` | 120 seconds |
| [OVH](#ovh) | `Acmebot__Ovh` | `ApplicationKey`, `ApplicationSecret`, `ConsumerKey` | 60 seconds |
| [PowerDNS](#powerdns) | `Acmebot__PowerDns` | `Endpoint`, `ApiKey` | 30 seconds |
| [Regfish](#regfish) | `Acmebot__Regfish` | `ApiKey` | 30 seconds |
| [Amazon Route 53](#amazon-route-53) | `Acmebot__Route53` | `RoleArn` or `AccessKey`, `SecretKey` | 10 seconds |
| [TransIP DNS](#transip-dns) | `Acmebot__TransIp` | `CustomerName`, `PrivateKeyName` | 360 seconds |
| [UnitedDomains](#uniteddomains) | `Acmebot__UnitedDomains` | `ApiKey` | 60 seconds |

Propagation delay is the initial wait before Acmebot begins querying DNS for the expected TXT record. After that wait, Acmebot checks up to 12 times with [increasing delays](./troubleshooting#operation-remains-pending) and fails the operation if the record is still not visible.

## Akamai Edge DNS

Use Akamai EdgeGrid credentials that can list primary DNS zones and manage DNS records.

See [Akamai Edge DNS settings](../reference/configuration#akamai-edge-dns) for each value.

```text
Acmebot__Akamai__Host=akab-xxxxxxxxxxxxxxxx-xxxxxxxxxxxxxxxx.luna.akamaiapis.net
Acmebot__Akamai__ClientToken=<client-token>
Acmebot__Akamai__ClientSecret=<client-secret>
Acmebot__Akamai__AccessToken=<access-token>
```

## Azure DNS

Azure DNS uses the app-wide managed identity by default. For manual app setting configuration, set `ManagedIdentityClientId` to use a provider-specific identity.

See [Azure DNS settings](../reference/configuration#azure-dns) for each value.

```text
Acmebot__AzureDns__SubscriptionId=<subscription-id>
Acmebot__AzureDns__ManagedIdentityClientId=<user-assigned-client-id>
```

Assign the identity a role that can list DNS zones and manage TXT records, such as `DNS Zone Contributor`, on the DNS zone or a tightly scoped resource group.

If the DNS zone is in a different subscription than the Function App, set `SubscriptionId` to the DNS zone subscription and assign the identity in that subscription.

### NS-delegated Azure DNS challenge zones

You can issue a certificate without managing its parent DNS zone when its `_acme-challenge` name is delegated with **NS records** to a separate public Azure DNS zone. For example:

- The certificate identifiers are `example.org`, `*.example.org`, or both.
- The parent `example.org` zone is managed externally.
- The DNS administrator delegates `_acme-challenge.example.org` to the Azure DNS zone's authoritative name servers.
- The Azure DNS zone is named `_acme-challenge.example.org`; its ACME TXT challenge lives at the zone apex (`@`).

Issue the certificate through the dashboard, CLI, or HTTP API. Do not set a DNS alias for NS delegation.

**CLI issuance:** Pass the full DNS identifiers and select `Azure DNS` as the provider:

```bash
acmebot certificate issue --name wildcard-example-org \
  --dns-name example.org --dns-name "*.example.org" \
  --dns-provider "Azure DNS"
```

**API issuance:** Send `dnsNames`, `certificateName`, and `dnsProviderName: "Azure DNS"` to `POST /api/certificates`, without `dnsAlias`.

Acmebot selects the most specific zone for each `_acme-challenge` record, checks the zone's name servers when available, and writes TXT records at the Azure DNS apex (`@`).

**Dashboard issuance:** In the Issue Certificate form, choose **TXT record** and select the Azure DNS zone named `_acme-challenge.<domain>`. When the DNS name list is empty, the dashboard adds the corresponding parent domain and wildcard. Remove either name if you do not need it. Names already in the list are kept when you change zones.

Acmebot preserves other TXT values at the delegated zone's apex:

- It adds its challenge values to the existing record set and keeps the existing values, TTL, and metadata.
- It uses conditional updates, and reads the record set again and retries if something else changed it.
- During cleanup, it removes only its own challenge values. It deletes an empty record set only if Acmebot created it.

::: warning
Other certificate clients that use the same apex must also preserve existing TXT values. Acmebot cannot prevent another client from overwriting the record set. A failed operation can leave challenge values that you need to remove manually.
:::

A delegated `_acme-challenge.example.org` zone covers the certificate identifiers `example.org` and `*.example.org`. Other identifiers require their own corresponding challenge-zone delegation.

## Azure Private DNS

Azure Private DNS also uses the app-wide managed identity by default. For manual app setting configuration, set `ManagedIdentityClientId` to use a provider-specific identity.

See [Azure Private DNS settings](../reference/configuration#azure-private-dns) for each value.

```text
Acmebot__AzurePrivateDns__SubscriptionId=<subscription-id>
Acmebot__AzurePrivateDns__ManagedIdentityClientId=<user-assigned-client-id>
```

Assign `Private DNS Zone Contributor` on the private DNS zone or a tightly scoped resource group.

Private DNS validation only works when the certificate authority can resolve the delegated validation name as required by your DNS design. For public certificates, prefer public DNS validation unless you intentionally delegate `_acme-challenge` to a public validation zone.

## Cloudflare

Use a Cloudflare API token with `Zone:Read` and `DNS:Edit` permissions for the target zones.

See [Cloudflare settings](../reference/configuration#cloudflare) for each value.

```text
Acmebot__Cloudflare__ApiToken=<api-token>
```

Scope the token to the exact zones Acmebot manages.

## DNS Made Easy

Use DNS Made Easy API credentials that can list managed domains and edit TXT records.

See [DNS Made Easy settings](../reference/configuration#dns-made-easy) for each value.

```text
Acmebot__DnsMadeEasy__ApiKey=<api-key>
Acmebot__DnsMadeEasy__SecretKey=<secret-key>
```

## Gandi LiveDNS

Use a Gandi LiveDNS API key with access to the domains Acmebot should manage.

See [Gandi LiveDNS settings](../reference/configuration#gandi-livedns) for each value.

```text
Acmebot__GandiLiveDns__ApiKey=<api-key>
```

Acmebot lists zones from `GET /v5/livedns/domains` and merges them with the registrar listing (`GET /v5/domain/domains`), keeping the registrar domains whose live nameservers are set to LiveDNS. The LiveDNS listing only returns zones attached to the token's own organization: with a reseller token, zones owned by customer (resellee) organizations are missing from it, and some organization-scoped Personal Access Tokens receive an empty list. The registrar listing covers those zones, so the token should also have Domain API access.

## GoDaddy

Use GoDaddy production API credentials that can list domains and manage DNS records.

See [GoDaddy settings](../reference/configuration#godaddy) for each value.

```text
Acmebot__GoDaddy__ApiKey=<api-key>
Acmebot__GoDaddy__ApiSecret=<api-secret>
```

GoDaddy propagation can be slower than many other providers, so Acmebot waits 600 seconds before DNS verification starts.

Some GoDaddy accounts are not entitled to production API access even when credentials can be created. If zone listing or record updates fail despite valid-looking settings, confirm API availability for the account with GoDaddy.

## Google Cloud DNS

Google Cloud DNS can use either a base64-encoded service account JSON key file or Google Cloud workload identity federation with the Function App managed identity. When `KeyFile64` is set, Acmebot uses the service account key path.

See [Google Cloud DNS settings](../reference/configuration#google-cloud-dns) for each value.

For a service account key:

```text
Acmebot__GoogleDns__KeyFile64=<base64-encoded-service-account-json>
```

Acmebot decodes the value at startup and creates a Google DNS client with the `ndev.clouddns.readwrite` scope.

Service account key setup checklist:

1. Create a Google service account in the project that owns the managed zone.
2. Grant Cloud DNS permissions that allow managed zone listing and DNS record changes.
3. Download a JSON key file for the service account.
4. Base64-encode the full JSON file contents.
5. Store the encoded value in `Acmebot__GoogleDns__KeyFile64`.

For workload identity federation:

```text
Acmebot__GoogleDns__ProjectId=<gcp-project-id>
Acmebot__GoogleDns__PoolProvider=projects/123456789/locations/global/workloadIdentityPools/acmebot/providers/azure
Acmebot__GoogleDns__ServiceAccount=acmebot-dns@<gcp-project-id>.iam.gserviceaccount.com
Acmebot__GoogleDns__ManagedIdentityClientId=
```

Workload identity federation setup checklist:

1. Configure a Google workload identity pool provider that trusts the Function App managed identity token.
2. Allow the workload identity principal to impersonate the Google service account.
3. Grant the Google service account Cloud DNS permissions that allow managed zone listing and DNS record changes.
4. Set `PoolProvider` to the provider resource name without `//iam.googleapis.com/`; Acmebot adds that prefix when building the Google STS audience.
5. Leave `ManagedIdentityClientId` empty to use `Acmebot__ManagedIdentityClientId`, or set it to a user-assigned managed identity client ID assigned to the Function App.

Acmebot requests the Azure managed identity token for `https://management.azure.com/` and uses that token as the subject token for Google STS.

The OAuth scope used by Acmebot is:

```text
https://www.googleapis.com/auth/ndev.clouddns.readwrite
```

## IONOS DNS

Create an API key as described in the [IONOS API getting started guide](https://developer.hosting.ionos.com/docs/getstarted). The value consists of the public prefix and secret joined by a period. Acmebot uses the [IONOS DNS API](https://developer.hosting.ionos.com/docs/dns) to list zones and manage DNS records.

See [IONOS DNS settings](../reference/configuration#ionos-dns) for each value.

```text
Acmebot__IonosDns__ApiKey=<public-prefix>.<secret>
```

## OVH

OVH uses signed API requests with an application key, application secret, and consumer key. The consumer key must be authorized for DNS zone record operations.

See [OVH settings](../reference/configuration#ovh) for each value.

```text
Acmebot__Ovh__Endpoint=https://eu.api.ovh.com/1.0/
Acmebot__Ovh__ApplicationKey=<application-key>
Acmebot__Ovh__ApplicationSecret=<application-secret>
Acmebot__Ovh__ConsumerKey=<consumer-key>
```

Acmebot refreshes the OVH zone after record mutations so changes are published.

## PowerDNS

Use PowerDNS when you operate an authoritative PowerDNS server with its HTTP API enabled.

See [PowerDNS settings](../reference/configuration#powerdns) for each value.

```text
Acmebot__PowerDns__Endpoint=https://pdns.example.com/api/v1/
Acmebot__PowerDns__ApiKey=<api-key>
Acmebot__PowerDns__ServerId=localhost
```

## Regfish

Use a Regfish API key that can list DNS zones and manage DNS records.

See [Regfish settings](../reference/configuration#regfish) for each value.

```text
Acmebot__Regfish__ApiKey=<api-key>
```

Regfish can return transient server errors when listing records for otherwise usable zones. Acmebot handles known empty-list cases, but persistent failures should be investigated in Application Insights.

## Amazon Route 53

Route 53 can use either an AWS IAM role assumed with the Function App managed identity or static AWS access key credentials. When `RoleArn` is set, Acmebot uses STS `AssumeRoleWithWebIdentity` and ignores `AccessKey` and `SecretKey`.

See [Amazon Route 53 settings](../reference/configuration#amazon-route-53) for each value.

```text
Acmebot__Route53__RoleArn=arn:aws:iam::123456789012:role/acmebot-route53
Acmebot__Route53__ManagedIdentityClientId=
```

For static AWS credentials instead:

```text
Acmebot__Route53__AccessKey=<access-key>
Acmebot__Route53__SecretKey=<secret-key>
```

Acmebot lists public hosted zones and creates TXT records in the matching hosted zone.

The IAM role or access key requires these minimum permissions:

- `route53:ListHostedZones`
- `route53:ListResourceRecordSets`
- `route53:ChangeResourceRecordSets`

Example IAM policy scoped to one hosted zone:

```json
{
  "Version": "2012-10-17",
  "Statement": [
    {
      "Sid": "AllowZoneRecordChanges",
      "Effect": "Allow",
      "Action": [
        "route53:ChangeResourceRecordSets",
        "route53:ListResourceRecordSets"
      ],
      "Resource": "arn:aws:route53:::hostedzone/YOUR_ZONE_ID"
    },
    {
      "Sid": "AllowHostedZoneListing",
      "Effect": "Allow",
      "Action": "route53:ListHostedZones",
      "Resource": "*"
    }
  ]
}
```

## TransIP DNS

TransIP uses a customer name and a private key stored as a key in the Key Vault specified by `Acmebot__VaultBaseUrl`.

See [TransIP DNS settings](../reference/configuration#transip-dns) for each value.

```text
Acmebot__TransIp__CustomerName=<customer-name>
Acmebot__TransIp__PrivateKeyName=<key-name>
```

::: warning
The app-wide managed identity must be allowed to read the Key Vault key and sign with it. The deployment template assigns only `Key Vault Certificates Officer`, which does not include key operations. For a vault that uses Azure RBAC, also assign `Key Vault Crypto User` on the key or vault. For a vault that uses access policies, grant the **Get** and **Sign** key permissions.
:::

## UnitedDomains

Use a UnitedDomains API key that can list zones and manage DNS records.

See [UnitedDomains settings](../reference/configuration#uniteddomains) for each value.

```text
Acmebot__UnitedDomains__ApiKey=<api-key>
```

## Other DNS Integrations

| Provider | App setting section | Required settings | Propagation delay |
| --- | --- | --- | --- |
| [acme-dns](#acme-dns) | `Acmebot__AcmeDns` | `Endpoint`, `Zones` (domain mappings and registration credentials) | 30 seconds (configurable via `PropagationSeconds`) |
| [Custom DNS](#custom-dns) | `Acmebot__CustomDns` | `Endpoint`, `ApiKey` | 180 seconds (configurable via `PropagationSeconds`) |

### acme-dns

Use [acme-dns](https://github.com/acme-dns/acme-dns) for CNAME-based DNS-01 delegation. Register with your acme-dns server first, then create a CNAME from `_acme-challenge.example.com` to the registration response's `fulldomain`. Acmebot does not register accounts or create these CNAME records.

Use an HTTPS endpoint and configure each delegated domain with its own registration credentials. See [acme-dns settings](../reference/configuration#acme-dns) for each value.

```text
Acmebot__AcmeDns__Endpoint=https://auth.example.net/
Acmebot__AcmeDns__PropagationSeconds=30
Acmebot__AcmeDns__Zones__0__Name=example.com
Acmebot__AcmeDns__Zones__0__Subdomain=<registration-subdomain>
Acmebot__AcmeDns__Zones__0__Username=<registration-username>
Acmebot__AcmeDns__Zones__0__Password=<registration-password>
```

In the dashboard, choose **TXT record** and select the mapped domain under **acme-dns**. The **CNAME alias** mode generates a new alias, so it excludes acme-dns. With the CLI, use `--dns-provider acme-dns` and omit `--dns-alias` for this setup.

`Name` is the domain being validated, without `_acme-challenge` or a wildcard prefix. Acmebot accepts Unicode and punycode and treats equivalent names as duplicates regardless of case. For `Subdomain`, use the registration response's `subdomain` field.

Add further mappings at `Zones__1`, `Zones__2`, and so on. For a child domain such as `www.example.com`, configure its own mapping and `_acme-challenge.www.example.com` CNAME. Each mapping requires a separate acme-dns registration with a unique `Subdomain`. Acmebot checks for an exact mapping before creating an ACME order. A domain and its wildcard use the same mapping.

If you explicitly set `dnsAlias` through the API or `--dns-alias` through the CLI, the alias must match a configured mapping. All names then share one registration. Acmebot accepts at most two distinct certificate DNS names in that case, even when the CA could reuse valid authorizations.

acme-dns retains two rotating TXT values, so a domain and its wildcard can be validated together. Acmebot waits one second before writing a pair so an immediate retry can update both records. Acmebot rejects more than two distinct TXT values in one update operation before writing any values. Avoid concurrent certificate operations sharing a registration, because later updates can replace values still needed by another operation.

The acme-dns API does not support deletion. Each subsequent update replaces the oldest TXT value.

### Custom DNS

Use Custom DNS when your DNS platform is not directly supported or when you want Acmebot to call an internal DNS automation service.

See [Custom DNS settings](../reference/configuration#custom-dns) for each value.

```text
Acmebot__CustomDns__Endpoint=https://dns-api.example.com/
Acmebot__CustomDns__ApiKey=<api-key>
Acmebot__CustomDns__ApiKeyHeaderName=X-Api-Key
Acmebot__CustomDns__PropagationSeconds=180
```

Acmebot sends `ApiKey` in the header named by `ApiKeyHeaderName` with every request. The endpoint must implement this contract:

| Method | Path | Purpose |
| --- | --- | --- |
| `GET` | `/zones` | Return zones Acmebot can manage. |
| `PUT` | `/zones/{zoneId}/records/{recordName}` | Create or replace a TXT record. |
| `DELETE` | `/zones/{zoneId}/records/{recordName}` | Delete the TXT record. |

`GET /zones` returns an array. Acmebot uses `id` as `{zoneId}` in record requests. `nameServers` is optional; when present, Acmebot checks that the zone is delegated to those name servers.

```json
[
  {
    "id": "example.com",
    "name": "example.com",
    "nameServers": ["ns1.example.net", "ns2.example.net"]
  }
]
```

`{recordName}` is the fully qualified record name without a trailing dot, such as `_acme-challenge.www.example.com`. `PUT` receives:

```json
{
  "type": "TXT",
  "ttl": 60,
  "values": ["challenge-value-1", "challenge-value-2"]
}
```

Implement record requests as follows:

- Publish every item in `values` as a separate TXT value under the same name. A certificate for both `example.com` and `*.example.com` needs two values.
- Return a `2xx` status only after the change is accepted. Acmebot ignores the response body, does not follow redirects, and treats any other status as a failure.
- Accept `DELETE` for a record that does not exist. Acmebot sends `DELETE` before each `PUT` to clear old values, and accepts either a `2xx` or `404` response.

## Troubleshooting

See [DNS Validation Fails](./troubleshooting#dns-validation-fails).
