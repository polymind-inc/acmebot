# Implementation details

Notes for contributors that go beyond the [architecture reference](../docs/reference/architecture.md).
For the checks to apply when changing these flows, see [behavioral constraints](invariants.md).

## DNS validation

The precondition check enumerates DNS zones once, before creating the ACME order. It passes only the relevant `DnsZone` objects to authorization and cleanup activities, including more specific `_acme-challenge` zones. `DnsZone` contains only the zone identifier, name, and name servers, so it can be serialized directly without provider clients or credentials. Both activities reuse this snapshot and select the configured provider by name instead of enumerating zones again.

Each DNS propagation check queries each distinct TXT record name once, ignoring differences in name casing, and verifies every expected challenge value against that response. Checks do not reuse responses across retries, so later attempts can observe newly propagated records.

## Renewal evaluation

For certificates due for renewal, the evaluation activity includes the policy from the certificate it already fetched. Issuance uses this snapshot without reading the certificate again, so changes or deletion after evaluation are not rechecked before issuance starts. Evaluations that do not require renewal omit the policy. Older persisted evaluation results have no policy; the scheduler retains the separate policy retrieval activity for those histories to preserve their call sequence during replay.

## Distributed locks

Both state stores use the same Blob lease provider through `AzureWebJobsStorage`. The provider creates a blob under `acmebot-state/locks/<name>` and reuses it across acquisitions. Each lease lasts 60 seconds and renews every 20 seconds. Callers pass the handle's cancellation token to protected operations so a failed or timed-out renewal cancels the work.

## ACME account state

The provider measures each acquisition attempt from before sending the request. If the response takes 20 seconds or longer, it releases the lease and fails the attempt to leave room for the first renewal interval and its timeout.

Each successful acquisition or renewal starts a conservative 60-second lifetime measured from the start of its request. The worker stops protected work if the next renewal tick misses that deadline. Each renewal request has at most 20 seconds and must finish within the remaining lease lifetime.

When account state is incomplete, workers acquire the `accounts/<endpoint-host>` lock and reread state before creating an account. They hold the lock until initialization finishes, so concurrent workers reuse the same account and key. Workers loading a complete account and cached clients do not acquire the lock.

Initialization saves a new account key before registering it with the certificate authority. Key persistence is create-only: the Blob store uses `If-None-Match: *`, and the file system store moves a completed temporary file without overwriting the destination. If another worker has already persisted a key, initialization stops before registration; a retry loads the winning state. This prevents an expired lease owner from overwriting a newer worker's key even if lease-loss cancellation is delayed. If registration or saving account details fails, the next attempt reuses the persisted key to create or recover the same account. Losing or failing to renew a Blob lease cancels initialization. The lock coordinates participating workers; it does not make writes to the separate state files transactional.
