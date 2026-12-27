# Repository Instructions

Follow [CONTRIBUTING.md](CONTRIBUTING.md) for contribution and validation guidance.

## Before editing

Read the relevant section of the [architecture reference](docs/reference/architecture.md),
[implementation details](eng/internals.md) and [behavioral constraints](eng/invariants.md).
Trace the changed path through its callers and existing tests. For a bug, reproduce
the failure in a focused test.

| Change | Where to check |
| --- | --- |
| ACME protocol, signing, CA metadata | `src/Acmebot.Acme` and `tests/Acmebot.Acme.Tests` |
| Issuance, renewal, DNS, account state | `src/Acmebot.App` and `tests/Acmebot.App.Tests` |
| HTTP contracts | [API reference](docs/reference/api.md), Dashboard under `src/Acmebot.App/ClientApp`, and `src/Acmebot.Cli` |
| CLI options, output, exit codes | [CLI reference](docs/reference/cli.md) and `tests/Acmebot.Cli.Tests` |
| Deployment and upgrades | `deploy/`, `deploy/update/`, `deploy/migrate/` and the [migration guide](docs/guide/migration-v5.md) |

## Before submitting

Run `pwsh -File ./eng/validate.ps1` for local changes. Check the selected scopes
against the PR diff and the submission checklist in CONTRIBUTING.md. Report
checks run, failures and skipped checks. Regenerate ARM templates from Bicep
when needed. Keep local credentials, certificates and settings out of fixtures.

## Branch naming

Follow [Branch Naming](CONTRIBUTING.md#branch-naming) when creating a branch.

## Commit and pull request writing

When generating commit messages, pull request titles, or pull request descriptions,
follow the **Commit and Pull Request Writing Style** section in CONTRIBUTING.md.
Use English imperative sentences for commit subjects and pull request titles, and
use [.github/pull_request_template.md](.github/pull_request_template.md) for pull
request descriptions.
