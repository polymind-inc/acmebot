---
description: "Acmebot architecture: how the Function App coordinates ACME orders, DNS-01 validation, Key Vault operations, and ARI-aware scheduled renewal."
---

# Architecture

Acmebot is a Function App that coordinates ACME certificate orders, DNS-01 validation, Key Vault certificate operations, scheduled renewal, and optional notifications.

For replay compatibility, account locking, and other implementation details, see the [contributor notes](https://github.com/polymind-inc/acmebot/blob/master/eng/internals.md).

## Components

| Component | Responsibility |
| --- | --- |
| Dashboard | Web interface for certificate operations. |
| HTTP API | Authenticated endpoints for certificate and DNS operations. |
| Durable Functions | Long-running issuance and renewal orchestration. Revocation completes within its HTTP request. |
| DNS providers | Create and delete DNS-01 TXT records. |
| ACME client | Communicates with the configured ACME directory. |
| Key Vault certificate client | Creates certificate operations and merges issued certificate chains. |
| ACME state store | Stores ACME account and client state. |
| Webhook invoker | Sends operation notifications. |

## Issuance Flow

1. The dashboard posts a certificate policy to `POST /api/certificates`.
2. The HTTP function validates authentication, authorization, and request shape.
3. A Durable Functions orchestration starts.
4. Acmebot checks that requested DNS names map to configured DNS zones.
5. Acmebot creates an ACME order.
6. Acmebot creates DNS-01 TXT records through the selected provider.
7. Acmebot waits for provider-specific propagation.
8. Acmebot queries DNS for the expected TXT values.
9. Acmebot answers ACME challenges and waits for the order to become ready.
10. Key Vault creates the certificate operation and CSR.
11. Acmebot finalizes the ACME order with the Key Vault CSR.
12. Acmebot downloads the issued chain and merges it into Key Vault.
13. Acmebot stores metadata tags and sends a completion webhook.

Acmebot attempts to remove challenge records even when validation fails. If a provider fails to delete a record, Acmebot logs the failure and attempts to remove the remaining records. When validation and cleanup both fail, the operation reports the validation failure. Provider errors can leave records that require manual cleanup. See [DNS providers](../guide/dns-providers) for delegated apex handling.

When there are no authorization URLs or all authorizations are already valid, issuance skips DNS writes, propagation waits, TXT checks, challenge answers, and cleanup. It still waits for the order to become ready before finalization. Orders that are immediately ready still run the precondition check first.

REST API callers can opt into `usePrevalidatedAuthorization`. In that mode, issuance also skips the DNS precondition and requires no DNS provider. An order that is already ready proceeds to finalization; otherwise, the `CheckPrevalidatedAuthorizations` activity requires every authorization to be valid before polling for order readiness. Any other authorization state fails without challenge processing or DNS-01 fallback.

## Renewal Flow

The scheduled renewal timer runs daily at midnight UTC and ensures a Durable Functions renewal scheduler is running for each eligible certificate. Each scheduler wakes at its own next check time independently of the daily timer.

The renewal flow:

1. Lists certificates in the configured Key Vault.
2. Filters to enabled certificates tagged as Acmebot-managed.
3. Filters to the current ACME endpoint.
4. Maintains independent renewal state and next check time for each certificate.
5. Uses ACME Renewal Information (ARI) when available to select a renewal time within the CA's suggested window. The selection is stable for the same certificate identifier and window. The next check is the earlier of that time and the next ARI refresh, using `Retry-After` bounded to one minute through one day, or six hours when absent.
6. Renews when the selected time is reached, or falls back to `RenewBeforeExpiry` lifetime-percentage renewal when renewal information is unavailable for the certificate. If an ARI refresh changes the suggested window, it updates the selected renewal time.
7. Reissues each due certificate with its stored Key Vault policy and sends the previous certificate identifier as `replaces` when ARI is available.

The scheduler handles failures independently for each certificate. See [Renewal retries](../guide/operations#renewal-retries) for the timing of issuance retries and reevaluation.

## State Storage

Acmebot keeps ACME account state in one of two locations, depending on the environment:

| Environment | Store |
| --- | --- |
| Without Azure Files content share | Blob storage container `acmebot-state`. |
| With Azure Files content share | File system under `%HOME%/data/.acmebot/<endpoint-host>/`. |

The v5 deployment template creates the `acmebot-state` container. Both configurations require access to this container through `AzureWebJobsStorage` to create lock blobs and manage leases.

When several workers start at the same time, a lock scoped to the endpoint host lets one worker create the ACME account while the others wait and reuse it.

Versions using the previous account lock cannot coordinate with workers using shared Blob leases. During an [upgrade or rollback](../guide/deployment#updating-an-existing-deployment), let active operations finish and stop old workers before starting the replacement version.

The file system store uses fixed filenames directly under the endpoint directory. Limit write access to this directory, its contents, and its ancestors to trusted principals.

## Identity

Azure resource access uses managed identity. Acmebot is designed to run in Azure and does not fall back to developer credentials such as Azure CLI or Visual Studio sign-ins.

By default, this uses the Function App system-assigned managed identity. `Acmebot__ManagedIdentityClientId` selects the app-wide user-assigned managed identity for Key Vault certificate operations, Key Vault keys, Azure DNS providers that do not override it, Route 53 web identity federation when `RoleArn` is set, and Google Cloud DNS workload identity federation when `KeyFile64` is empty.

Providers can select their own user-assigned managed identity through provider-specific settings:

- `Acmebot__AzureDns__ManagedIdentityClientId`
- `Acmebot__AzurePrivateDns__ManagedIdentityClientId`
- `Acmebot__GoogleDns__ManagedIdentityClientId`
- `Acmebot__Route53__ManagedIdentityClientId`

When a provider-specific client ID is empty, that provider uses the app-wide managed identity from `Acmebot__ManagedIdentityClientId`. If the app-wide client ID is also empty, Azure SDK clients use the system-assigned managed identity. TransIP request signing uses the Key Vault identity because its private key is stored in Key Vault.

## Key Vault Metadata

Acmebot stores internal metadata in the `Acmebot` certificate tag as JSON. The metadata includes:

- ACME endpoint host.
- DNS provider name.
- Optional DNS alias.
- Optional per-certificate ACME profile. An unset profile allows the deployment default to apply on renewal.
- Whether issuance uses prevalidated authorization, restored for manual and automatic renewal (defaults to false for older certificates).
- ACME certificate identifier used for renewal information.

Older certificates with legacy tags are still read for compatibility.

## DNS Zone Matching

Acmebot asks each configured provider for zones, then finds the matching zone for each requested DNS name.

If a provider returns name servers, Acmebot checks that public DNS NS responses intersect with the provider's expected name servers. This catches common cases where a zone exists in the provider account but the domain is not delegated to it.

## Timers

| Function | Schedule | Purpose |
| --- | --- | --- |
| `RenewCertificates_Timer` | Daily at midnight UTC | Starts scheduled renewal. |
| `PurgeInstanceHistory_Timer` | Monthly on day 1 at midnight UTC | Purges completed and failed Durable Functions history older than one month. |

## Observability

The Function App uses OpenTelemetry and Azure Monitor export. The deployment template creates Application Insights connected to Log Analytics.

Monitor:

- Orchestration failures.
- ACME validation problem details.
- DNS provider HTTP failures.
- Key Vault request failures.
- Webhook delivery warnings.

## Security Boundaries

- The Function App HTTP triggers use anonymous trigger authorization but application code requires an authenticated user.
- Dashboard access should be enforced with App Service Authentication.
- Optional app roles can restrict issue, manual renewal, and revoke operations.
- Key Vault access is handled through Azure identity and RBAC.
- DNS provider secrets are app settings and should be scoped and rotated like other operational credentials.
