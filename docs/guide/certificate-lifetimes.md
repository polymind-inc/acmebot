---
title: "Prepare for 47-Day TLS Certificates on Azure"
description: "See when TLS certificate lifetimes drop to 100 and 47 days, what changes for each ACME CA, and how to check that renewals reach your Azure services in time."
---

# Shorter Certificate Lifetimes

The maximum lifetime of publicly trusted TLS certificates drops to 100 days on March 15, 2027, and to 47 days on March 15, 2029. Certificates that were replaced once a year will need several replacements a year, whichever certificate authority (CA) issues them.

This page lists the dates and explains what to check on Azure. If Acmebot already manages your certificates, renewal timing adapts to shorter lifetimes without a configuration change. Check that each renewed certificate also reaches the service that uses it.

## Timeline

The CA/Browser Forum [Baseline Requirements](https://github.com/cabforum/servercert/blob/main/docs/BR.md#632-certificate-operational-periods-and-key-pair-usage-periods) set these limits for publicly trusted TLS certificates:

| Issued on or after | Maximum certificate lifetime | Maximum reuse of domain validation |
| --- | --- | --- |
| March 15, 2026 | 200 days | 200 days |
| March 15, 2027 | 100 days | 100 days |
| March 15, 2029 | 47 days | 10 days |

The limit that applies depends on the issue date. Certificates issued before a date keep their original expiry. Private CAs that are not publicly trusted are outside these requirements.

### CA Schedules

A CA can move earlier or issue shorter certificates than the maximum. Two of the [verified CAs](./certificate-authorities#verified-endpoints) have published these dates:

| CA | Date | Change |
| --- | --- | --- |
| Let's Encrypt | February 10, 2027 | The default `classic` profile changes from 90 to 64 days. |
| GlobalSign | March 10, 2027 | The maximum lifetime becomes 99 days. |
| Let's Encrypt | February 16, 2028 | The default `classic` profile changes to 45 days. |

See the [Let's Encrypt announcement](https://letsencrypt.org/2025/12/02/from-90-to-45) and the [GlobalSign advisory](https://support.globalsign.com/ssl/advisories/upcoming-changes-tls-validity-faqs). For other CAs, check the CA's own announcements.

## What Changes for Renewals

Acmebot decides when to renew each certificate separately:

- **With ACME Renewal Information (ARI):** the CA suggests a renewal window, and Acmebot renews inside it. The CA can move the window, for example when lifetimes change. As of December 2026, all of the verified CAs advertise ARI.
- **Without ARI:** Acmebot renews when 30% of the lifetime remains. The threshold is a percentage, so it follows the certificate lifetime.

The fallback threshold gives these results:

| Certificate lifetime | Renewed with about | Renewals per year |
| --- | --- | --- |
| 200 days | 60 days left | 3 |
| 100 days | 30 days left | 5 |
| 90 days | 27 days left | 6 |
| 64 days | 19 days left | 8 |
| 47 days | 14 days left | 11 |

With ARI, the CA's window determines the actual timing. See [Scheduled Renewal](./operations#scheduled-renewal) for check intervals, retries, and the `Acmebot__RenewBeforeExpiry` setting.

Shorter validation reuse also means that CAs check domain control more often. Keep the DNS provider credentials valid and the DNS permissions in place between renewals, not only during the first issuance.

## Check Your Azure Services

A renewed certificate in Key Vault does not protect an endpoint until the service picks it up. The time left for that depends on when the certificate was renewed. For example, a 47-day certificate renewed at the default fallback threshold has about 14 days left. With ARI, a different lifetime, or a custom threshold, use the CA's renewal window or your configured threshold instead.

| Service | Picks up a new version | Requirement |
| --- | --- | --- |
| Azure Web PubSub | Typically within an hour | Secret version left empty |
| Azure SignalR Service | Usually within an hour | Secret version left empty |
| Application Gateway v2 | Checks every four hours | Versionless secret identifier |
| Azure Container Apps | Within 12 hours | Certificate imported from Key Vault |
| App Service | Within 24 hours | Certificate imported from Key Vault |
| API Management | Within 1 to 2 days | Tier with an SLA and a Key Vault-backed custom domain |
| Azure Front Door Standard/Premium | Within 72 hours | Secret version set to `Latest` |
| Azure Event Grid Namespaces | No confirmed timing; check the endpoint after each renewal | Unversioned certificate URL |

Look for these cases, which do not update automatically:

- A PFX file uploaded directly to a service.
- A Key Vault reference that includes a version.
- A certificate copied to a virtual machine or another host by hand.

For virtual machines and other workloads, your own provisioning workflow controls the timing. See [Azure Service Integration](./service-integration) for the setup of each service.

## Prepare Before the Dates

1. **List your certificates.** Record the issuer, expiry date, consuming service, and how each certificate is renewed. Start with the ones renewed by hand.
2. **Choose how to automate each one.** If a service's native managed certificate covers your domains and CA requirements, it is usually simpler. Use Acmebot when you need a specific ACME CA, wildcard or shared certificates, or one renewal process across services. See [Key Vault Certificate Auto-Renewal](./key-vault-auto-renewal#choose-a-renewal-method) for a comparison.
3. **Remove fixed renewal intervals.** Replace scripts and calendar reminders that assume a 90-day or one-year certificate.
4. **Test a full rotation.** [Renew a certificate manually](./dashboard#renew-a-certificate), then confirm that the public endpoint serves the new one.
5. **Alert on failures.** Send `Failed` events to a [webhook](./operations#webhook-notifications) that your team watches, and monitor the expiry date served by each public endpoint.

### Try Shorter Certificates Now

If your CA offers a profile with a shorter lifetime, you can test one certificate before the default changes. For example, the Let's Encrypt `tlsserver` profile already issues 45-day certificates. Set the ACME profile in the dashboard's [advanced options](./dashboard#advanced-options) and use a low-risk domain. Compare the [Let's Encrypt profiles](https://letsencrypt.org/docs/profiles/) first, because they differ in more than lifetime.

## Next Steps

- New to Acmebot: follow [Getting Started](./getting-started).
- Choosing a CA: compare [Certificate Authorities](./certificate-authorities).
- Already running Acmebot: review [Operations](./operations) and your [service integrations](./service-integration).
