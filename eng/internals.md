# Implementation details

Notes for contributors that go beyond the [architecture reference](../docs/reference/architecture.md).
For the checks to apply when changing these flows, see [behavioral constraints](invariants.md).
For ML-DSA dependencies and adoption requirements, see [post-quantum cryptography compatibility](pqc.md).

## DNS validation

The precondition check enumerates DNS zones once, before creating the ACME order. It passes only the relevant `DnsZone` objects to authorization and cleanup activities, including more specific `_acme-challenge` zones. `DnsZone` contains only the zone identifier, name, and name servers, so it can be serialized directly without provider clients or credentials. Both activities reuse this snapshot and select the configured provider by name instead of enumerating zones again.

Each DNS propagation check queries each distinct TXT record name once, ignoring differences in name casing, and verifies every expected challenge value against that response. Checks do not reuse responses across retries, so later attempts can observe newly propagated records.

## Renewal evaluation

For certificates due for renewal, the evaluation activity includes the policy from the certificate it already fetched. Issuance uses this snapshot without reading the certificate again, so changes or deletion after evaluation are not rechecked before issuance starts. Evaluations that do not require renewal omit the policy. Older persisted evaluation results have no policy; the scheduler retains the separate policy retrieval activity for those histories to preserve their call sequence during replay.

## Certificate policy updates and renewals

Policy updates send only key properties. Key Vault retains an omitted key size, so Acmebot sends the matching size alongside an EC curve. An in-progress certificate operation blocks edits.

Manual and scheduled renewals set `isRenewal` on the existing policy snapshot. After checking ownership, `FinalizeOrder` requests a new CSR through the Key Vault REST API with tags and `preserveCertOrder`, omitting `policy` entirely. Key Vault uses its stored policy. The .NET SDK requires a policy and an empty object fails validation. A pending operation can be reused on conflict.

Explicit issuance clears `isRenewal` and supplies the requested policy through the SDK. Older persisted inputs without the flag retain their original behavior. The Durable activity sequence is unchanged.

## ACME account state

Each state store provides an exclusive initialization lock scoped to the endpoint host. The Blob store uses a 60-second lease on `account.lock`, renewed every 20 seconds. The file system store holds `account.lock` open with exclusive sharing on the shared file system. When account state is incomplete, workers acquire the lock and reread state before creating an account. They hold the lock until initialization finishes, so concurrent workers reuse the same account and key. Workers loading a complete account skip the initialization lock. Rollover coordination is described below.

Initialization saves a new account key before registering it with the certificate authority. Key persistence is create-only: the Blob store uses `If-None-Match: *`, and the file system store moves a completed temporary file without overwriting the destination. If another worker has already persisted a key, initialization stops before registration; a retry loads the winning state. This prevents an expired lease owner from overwriting a newer worker's key even if lease-loss cancellation is delayed. If registration or saving account details fails, the next attempt reuses the persisted key to create or recover the same account. Losing or failing to renew a Blob lease cancels initialization. The lock coordinates participating workers; it does not make writes to the separate state files transactional.

Explicit ES384 migration takes the same host lock. A create-only `account_key_rollover.json` binds a single candidate to the original account URL and signer thumbprint. All competing writers can only promote that candidate. After an ambiguous failure a retry uses `onlyReturnExisting` with the candidate and checks the account URL before promotion. Only `accountDoesNotExist` permits retrying `keyChange`. The candidate stays in protected storage for this one-way migration.

`AccountKeySnapshot` derives `Legacy` (old key only), `Pending` (old key and matching candidate) or `Completed` (ES384 with a matching candidate or an account created directly with ES384). The state is never written separately. Invalid bindings fail validation. The factory reuses the validated snapshot to refresh the cached client and report pending recovery without reopening the candidate file.

Before handing out a legacy signer, including on first use, the factory checks for the create-only candidate using file attributes or Blob metadata. Each caller makes its own check outside the local lock. Absence means the operation can proceed at that point. A rollover starting later can overlap that operation, so stop new work and let running orders finish before switching keys.

When a legacy worker finds a candidate, it reads the account, active key and candidate under the same host lock as the writer. The account URL and previous signer thumbprint must match the cached account. Before publishing an ES384 signer, the worker also verifies that its public key thumbprint matches the candidate. On startup and on repeated rollover requests, an existing ES384 key must match the saved candidate and account URL if a candidate exists. Accounts created directly with ES384 have no candidate.

A candidate with the old active key can indicate an interrupted migration. While holding the host lock, the factory verifies that the CA accepts a signed account read with the previous key and returns a valid account before lending that key for ordinary operations. A failed check blocks the operation. Account information remains available without this check so administrators can inspect and resume the migration. Only an explicit rollover request can change or promote the key.

The factory retains the old context until disposal for outstanding borrowers. Once a worker has validated and cached ES384 it skips further checks.

Once the CA accepts the candidate or confirms its account URL, promotion uses a separate 15-second timeout so request or lease cancellation cannot interrupt the local save.

File system locking depends on the operating system and mount configuration. The exclusive file handle has been tested on local Windows storage; exclusion across hosts on mounted Azure Files has not been verified. On Linux, `FileShare.None` uses advisory locking, whose propagation across SMB mounts depends on the kernel and mount options. The file system store currently uses file locking rather than Blob leases.
