# Behavioral constraints

Use these checks when changing an existing flow. Test names refer to
[Acmebot.App.Tests](../tests/Acmebot.App.Tests).

## Choosing a test boundary

- For protocol changes, use the [ACME recording handler](../tests/Acmebot.Acme.Tests/AcmeTestSupport.cs)
  and check the signed requests across calls. The [prevalidated order test](../tests/Acmebot.Acme.Tests/AcmeClientTests.cs)
  exercises the client with scripted responses. CA interoperability still
  requires separate staging evidence.
- For Dashboard logic, add a Vitest case beside the utility in
  [ClientApp](../src/Acmebot.App/ClientApp/src/utils). Freeze the clock for
  expiry boundaries and restore real timers after the test.
- For persisted state, start with a literal legacy tag set or JSON sample in
  [CertificateExtensionsTests](../tests/Acmebot.App.Tests/CertificateExtensionsTests.cs).
  Building the fixture with today's serializer can hide incompatibilities.

## Issuance and renewal

- Durable Functions can replay work started before deployment. Compare the
  activity names, order, inputs and results for both old and new histories.
  Keep the legacy policy lookup when an evaluation lacks a policy snapshot.
  Exercise both paths in [CertificateRenewalSchedulerOrchestratorTests](../tests/Acmebot.App.Tests/CertificateRenewalSchedulerOrchestratorTests.cs).
  A simulated replay flag alone cannot prove compatibility with stored histories.
- For prevalidated orders, a failed precondition must never trigger DNS writes
  or finalization. Check [CertificateIssuanceOrchestratorTests](../tests/Acmebot.App.Tests/CertificateIssuanceOrchestratorTests.cs)
  and [#1329](https://github.com/polymind-inc/acmebot/pull/1329).
- Respect the CA's suggested renewal window when usable. Keep selection stable
  per certificate and spread across certificates. A future renewal must still
  allow an earlier ARI refresh. Test fixed UTC boundaries and the fallback when
  ARI is unavailable in [CertificateRenewalScheduleEvaluatorTests](../tests/Acmebot.App.Tests/CertificateRenewalScheduleEvaluatorTests.cs).
  See [#1346](https://github.com/polymind-inc/acmebot/issues/1346).
- Preserve custom tags and DNS aliases on migration. Exercise missing and blank
  provider names on legacy DNS-01 certificates and verify actionable recovery
  guidance before calling a provider. See [#1334](https://github.com/polymind-inc/acmebot/pull/1334)
  and the [migration guide](../docs/guide/migration-v5.md).

## DNS changes

- Test partial success, lost responses and cleanup on a different worker.
  Keep the prepared zones available for cleanup. Exercise providers with and
  without protected apex support in [DnsChallengeActivitiesTests](../tests/Acmebot.App.Tests/DnsChallengeActivitiesTests.cs).
- For Azure DNS delegated apex TXT records, create conditionally and use the
  current ETag for updates and deletes. On conflict, reread and merge within
  the retry limit. Preserve unrelated values, multi-segment records, TTL and
  metadata. Only delete an empty set created by Acmebot. Verify HTTP headers
  and payloads in [AzureDnsProviderTests](../tests/Acmebot.App.Tests/AzureDnsProviderTests.cs)
  as well as the in-memory merge. See [#1336](https://github.com/polymind-inc/acmebot/pull/1336).

## ACME account state

Serialize initialization across workers. When a lease is lost, cancel protected
work before logging. A late renewal response cannot undo a timeout. Observe
the outstanding request before release and preserve failures from both work
and cleanup. Exercise both orders of timeout and disposal using controlled
time and completion signals in [BlobDistributedLockTests](../tests/Acmebot.App.Tests/BlobDistributedLockTests.cs)
and [AcmeClientFactoryTests](../tests/Acmebot.App.Tests/AcmeClientFactoryTests.cs).
See [#1343](https://github.com/polymind-inc/acmebot/pull/1343).
