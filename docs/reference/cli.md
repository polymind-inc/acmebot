---
description: "Acmebot CLI reference: the acmebot .NET tool that wraps the HTTP API for scriptable certificate automation in CI and runbooks."
---

# CLI Reference

The Acmebot CLI is a .NET tool named `acmebot` that wraps the authenticated HTTP API for automation. Use it from local shells, CI jobs, or runbooks when you want scriptable certificate operations without calling the API directly.

## Installation

Install or update the packaged .NET tool:

```bash
dotnet tool install --global Acmebot.Cli
dotnet tool update --global Acmebot.Cli
```

Confirm the command is available:

```bash
acmebot --help
```

## Syntax

```text
acmebot [global-options] <command> <subcommand> [arguments] [command-options]
```

Save the Acmebot endpoint once:

```bash
acmebot config set --endpoint https://my-acmebot.azurewebsites.net
```

When App Service Authentication uses a custom Microsoft Entra application ID URI, save it with the endpoint:

```bash
acmebot config set --endpoint https://my-acmebot.azurewebsites.net --audience api://<application-client-id>
```

Then run commands without repeating endpoint options:

```bash
acmebot certificate list
acmebot dns-zone list
acmebot certificate issue --dns-name "*.example.com" --dns-provider "Azure DNS"
acmebot certificate renew wildcard-example-com
acmebot certificate revoke wildcard-example-com
```

## Authentication

All commands call the Acmebot API with a Microsoft Entra ID bearer token. By default, the CLI uses `DefaultAzureCredential` from Azure Identity, resolving credentials from `az login`, managed identity, Visual Studio, Azure PowerShell, or Azure Identity environment variables, depending on the host environment.

Set the Acmebot application URL with saved configuration, `ACMEBOT_ENDPOINT`, or `--endpoint`:

```bash
acmebot config set --endpoint https://my-acmebot.azurewebsites.net
```

When App Service Authentication protects the API with a custom Microsoft Entra application ID URI, set the application ID URI with saved configuration, `ACMEBOT_AUDIENCE`, or `--audience`:

```bash
acmebot config set --audience api://<application-client-id>
```

The audience value must be an application ID URI or endpoint origin. Do not pass a token scope such as `user_impersonation` or `.default`; the CLI appends `/.default` internally.

The endpoint must be an absolute HTTPS URL without embedded user credentials. This applies to command-line options, environment variables, and saved configuration. Operation status URLs must also use HTTPS and match the endpoint's host and port. The CLI rejects other destinations before attaching an access token.

When using `az login` or Azure CLI-backed credentials against an application ID URI such as `api://<application-client-id>`, the application registration used by App Service Authentication must allow the Microsoft Azure CLI public client. In the application registration, open **Expose an API**, add an authorized client application with client ID `04b07795-8ddb-461a-bbee-02f9e1bf7b46`, and select the `user_impersonation` scope.

## Global Options

| Option | Environment | Description |
| --- | --- | --- |
| `--endpoint <url>` | `ACMEBOT_ENDPOINT` | Acmebot application URL. Overrides saved configuration. Required unless saved configuration or the environment variable is set. |
| `--audience <audience>` | `ACMEBOT_AUDIENCE` | Microsoft Entra application ID URI or endpoint origin. Overrides saved configuration. Defaults to the endpoint origin. |
| `--config <path>` | `ACMEBOT_CONFIG` | CLI configuration file path. |
| `--tenant-id <id>` | `AZURE_TENANT_ID` | Microsoft Entra tenant ID. Required with explicit service principal authentication. |
| `--client-id <id>` | `AZURE_CLIENT_ID` | Service principal client ID. Required with explicit service principal authentication. |
| `--client-secret <secret>` | `AZURE_CLIENT_SECRET` | Service principal client secret. Cannot be combined with `--client-certificate-path`. |
| `--client-certificate-path <path>` | `AZURE_CLIENT_CERTIFICATE_PATH` | Service principal certificate path. Cannot be combined with `--client-secret`. |
| `--client-certificate-password <value>` | `AZURE_CLIENT_CERTIFICATE_PASSWORD` | PFX certificate password. Requires `--client-certificate-path` or `AZURE_CLIENT_CERTIFICATE_PATH`. |
| `--managed-identity-client-id <id>` | `ACMEBOT_MANAGED_IDENTITY_CLIENT_ID` | User-assigned managed identity client ID for `DefaultAzureCredential`. |
| `--format <format>` | `ACMEBOT_FORMAT` | Output format. Valid values are `table` and `json`. Defaults to `table`. |
| `--json` | | Shortcut for `--format json`. |
| `--poll-interval <seconds>` | | Operation polling interval. Defaults to `5`. |
| `--timeout <seconds>` | | Operation wait timeout. Defaults to `1800`. |
| `--help` | | Show usage information. |

`--poll-interval` and `--timeout` must be positive whole seconds.

## Configuration

Use `config set` to save CLI defaults:

```bash
acmebot config set --endpoint https://my-acmebot.azurewebsites.net
acmebot config set --audience api://<application-client-id>
```

The default configuration file is stored under the current user's profile in `.acmebot/config.json`. To use a different file, pass `--config <path>` or set `ACMEBOT_CONFIG`.

Show the saved values:

```bash
acmebot config show
```

Clear the saved values:

```bash
acmebot config clear
```

Configuration precedence is:

1. Command-line options.
2. Environment variables.
3. Saved CLI configuration.
4. Built-in defaults.

## Commands

### `account show`

See [Migrating to P-384](../guide/migration-p384) for a workflow covering account and certificate keys.

Shows the configured directory URL, CAA identities, and DNS-PERSIST-01 discovery metadata from `GET /api/account`. It accepts the global options and requires authentication, with no app role.

```bash
acmebot account show
acmebot account show --format json
acmebot account show --json | jq '.dnsPersist01'
```

The default table format prints each field on its own line and joins CAA identities and DNS-PERSIST-01 issuer domain names with commas. If the CA advertises none, it shows `<none>`. It also reports whether the directory provides valid pre-provisioning metadata and shows the account hash prefix. This status does not enable DNS-PERSIST-01 issuance or record generation. If the Acmebot deployment does not return this metadata, the status is **Unknown** and the JSON value is `null`.

On a deployment with no ACME account, the first successful call registers one and saves its state. Configure contact and required external account binding settings first. The command does not generate or publish DNS records, and issuance through DNS-PERSIST-01 is not supported yet.

The account URL is not included in table or JSON output.

`account show` reports the signing algorithm, CA key change support and your rollover permission. Older servers may show **Unknown**.

If rollover is pending, preserve all account files and retry `acmebot account rollover --confirm` to check whether the CA accepted the candidate.

### `account rollover`

Switch an existing ACME account to P-384 (ES384) while keeping its account URL. Requires `Acmebot.ManageAccount` even when certificate roles are optional. Review [rollover precautions and recovery](/guide/dashboard#account-key-rollover) before confirming.

```sh
acmebot account rollover --confirm
acmebot account show
```

Without `--confirm`, the CLI returns a usage error before sending the request. With `--json`, success prints `{"signingAlgorithm":"ES384"}`. Retry the same command after an interruption. An ES384 account keeps its existing key.

### `certificate list`

Lists Key Vault certificates visible to Acmebot.

```bash
acmebot certificate list
```

Compare **Active key** (the issued certificate) with **Key policy** (the next renewal). Only the policy shows HSM protection. The table displays **Unknown** if active key information is unavailable, including on older servers.

With `--json`, compare `activeKey` with the top-level `keyType`, `keySize` and `keyCurveName` fields. See [List Certificates](./api#list-certificates).

### `certificate issue`

Starts certificate issuance.

```bash
acmebot certificate issue --dns-name "*.example.com" --dns-provider "Azure DNS"
```

| Option | Description |
| --- | --- |
| `--dns-name <value>` | DNS name to include in the certificate. Required and repeatable. Duplicate names are removed case-insensitively. |
| `--name <value>` | Key Vault certificate name. If omitted, the CLI derives the name from the first DNS name before calling the API. Only letters, numbers, and hyphens are allowed. |
| `--dns-provider <value>` | DNS provider display name, such as `Azure DNS` or `Cloudflare`. Required. When `--dns-alias` is set, this provider must manage the DNS alias zone. |
| `--key-type <type>` | Certificate key type. Valid values are `RSA`, `RSA-HSM`, `EC`, and `EC-HSM`. The `-HSM` variants require a Premium-tier Key Vault and are available only through the CLI and API. The dashboard's Issue Certificate form does not offer them, but it displays certificates that use them. Defaults to `RSA`. |
| `--key-size <size>` | RSA/RSA-HSM key size. Valid values are `2048`, `3072`, and `4096`. Defaults to `2048`. Valid only with `--key-type RSA` or `--key-type RSA-HSM`. |
| `--key-curve <curve>` | EC/EC-HSM key curve. Valid values are `P-256`, `P-384`, `P-521`, and `P-256K`. Defaults to `P-384`. Valid only with `--key-type EC` or `--key-type EC-HSM`. |
| `--reuse-key` | Reuse the existing Key Vault certificate key. |
| `--dns-alias <value>` | DNS-01 validation alias. Omit the `_acme-challenge` prefix. |
| `--profile <value>` | ACME profile to request for this certificate. If omitted, Acmebot uses the deployment-level preferred profile when configured. |
| `--tag <name=value>` | Key Vault certificate tag. Repeatable. The `Acmebot` tag name is reserved. |
| `--replace-existing` | Replace an existing Key Vault certificate with the same name that Acmebot does not manage. Without this option, the CLI fails instead of replacing it. |
| `--no-wait` | Return after the operation is accepted instead of polling until completion. |

If your issuance scripts depend on P-256, pass `--key-curve P-256` explicitly. Renewals use the existing certificate's key policy.

Acmebot warns about P-256 and P-256K in `certificate list`, `certificate issue`, and `certificate update-policy`. If the list reports a pending migration, verify the key after renewal. Otherwise, use `certificate update-policy` to select P-384 for an editable EC policy. Account and certificate warnings go to standard error, including with `--json`. They leave standard output and exit codes unchanged.

By default, `certificate issue` waits for the Durable Functions operation to complete and prints the operation instance ID. Use `--no-wait` for asynchronous scripts.

To switch a certificate imported from another certificate authority to an ACME certificate, issue a certificate with the same `--name` and `--replace-existing`. The ACME certificate is added as a new version of the existing Key Vault certificate.

For **CNAME-delegated** DNS-01 validation, pass full certificate DNS names with `--dns-name`, pass a unique alias record with `--dns-alias`, and create CNAME records from `_acme-challenge.<dns-name>` to `_acme-challenge.<dns-alias>` before issuing.

For **NS-delegated Azure DNS** validation, delegate `_acme-challenge.example.org` from the externally managed parent zone to a public Azure DNS zone of that exact name. Do **not** pass `--dns-alias`:

```bash
acmebot certificate issue --name wildcard-example-org \
  --dns-name example.org --dns-name "*.example.org" \
  --dns-provider "Azure DNS"
```

You can also issue these certificates from the dashboard with the **TXT record** validation method. See [DNS Providers](../guide/dns-providers.md#ns-delegated-azure-dns-challenge-zones) for the required delegation and TXT record handling.

### `certificate update-policy`

Updates the [Key Vault key policy](./api#update-certificate-policy) for future renewals. The command completes when Acmebot saves the policy. It leaves the current certificate and renewal schedule unchanged.

```bash
acmebot certificate update-policy wildcard-example-com --key-type EC --key-curve P-384
acmebot certificate update-policy api-example-com --key-type RSA --key-size 3072 --json
```

Specify `--key-type` and exactly one matching parameter. The issuance defaults do not apply.

| Key type | Required option | Values |
| --- | --- | --- |
| `RSA`, `RSA-HSM` | `--key-size` | `2048`, `3072`, `4096` |
| `EC`, `EC-HSM` | `--key-curve` | `P-256`, `P-384`, `P-521`, `P-256K` |

Use `acmebot certificate list --json` to inspect `keyType` and `reuseKey`. Keep the existing HSM protection. The API rejects updates when key reuse is enabled or the certificate is outside the current Acmebot endpoint (HTTP 409, exit code 3). The command cannot change key reuse. When app roles are enforced, the caller needs `Acmebot.IssueCertificate`.

### `certificate renew`

Starts manual renewal for an existing Key Vault certificate managed by Acmebot. To switch a certificate that Acmebot does not manage, use `certificate issue --replace-existing` instead.

```bash
acmebot certificate renew wildcard-example-com
```

Use `--no-wait` to return after Acmebot accepts the renewal operation.

### `certificate revoke`

Revokes an existing certificate through the configured ACME certificate authority and disables the current Key Vault certificate version. Only certificates that Acmebot issued through the configured ACME endpoint can be revoked.

```bash
acmebot certificate revoke wildcard-example-com
```

### `dns-zone list`

Lists DNS zones discovered from the configured DNS providers.

```bash
acmebot dns-zone list
```

Table output includes DNS provider and zone name. JSON output returns grouped DNS provider results.

### `operation wait`

Waits for a previously accepted issuance or renewal operation to complete.

```bash
acmebot operation wait <instance-id>
```

Pass only the operation instance ID returned by `certificate issue --no-wait` or `certificate renew --no-wait`. Operation URLs and `/api/operations/...` paths are rejected.

## Output

Use table output for interactive use:

```bash
acmebot certificate list
```

Use JSON output for automation:

```bash
acmebot certificate list --json
acmebot dns-zone list --format json
```

Operation commands return an operation status and instance ID. With `--no-wait`, the status is `accepted`; after waiting, the status is `completed`.

## Exit Codes

| Code | Meaning |
| --- | --- |
| `0` | Success. |
| `2` | Usage error, such as an unknown option or missing required argument. |
| `3` | API error or operation timeout. |
| `4` | Authentication failed. |
| `5` | Network request failed. |
| `130` | Canceled. |
