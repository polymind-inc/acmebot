---
description: "Inventory P-256 and P-256K keys, plan certificate renewal or reissuance, roll over the ACME account key and verify the certificate served by each endpoint."
---

# Migrating to P-384

Upgrading Acmebot leaves existing keys in place. Check the **ACME account** once per shared account and check **each certificate** separately. An ES384 account can issue a P-256 certificate, and an RSA certificate can belong to an ES256 account.

## Inventory the deployment

[Update the deployment](./deployment#updating-an-existing-deployment) and [configure the CLI](../reference/cli) for the same Function App as the dashboard. Repeat the inventory for each deployment. Opening **Account** or running `account show` registers an account if none exists. If you expected an existing account, check the configured endpoint and storage first.

```bash
acmebot account show --json
acmebot certificate list --json
```

| Dashboard | CLI JSON | Decision |
| --- | --- | --- |
| **Account → Signing key** | `signingAlgorithm`, `rolloverPending` | Resume any interrupted rollover first. For ES256, plan an [account rollover](#roll-over-the-account-key). |
| Certificate **Key** | `activeKey.keyCurveName` | P-256 or P-256K means the issued certificate still uses a deprecated curve. If unknown, inspect the public certificate in Key Vault. |
| **Next renewal** or **Policy** | `keyType`, `keyCurveName` | Check the future policy even when the active key is already P-384. A P-256 policy can bring the old curve back on renewal. |
| Certificate details → **Key reuse** | `reuseKey` | If enabled, [reissue with a new key](#reissue-with-a-new-key) to change the active curve. If unknown, check the Key Vault policy first. |

For example, to find certificates with a deprecated active key **or** policy, use [jq](https://jqlang.org/):

```bash
acmebot certificate list --json | jq '
  def deprecated: . == "P-256" or . == "P-256K";
  .[] | select((.activeKey.keyCurveName | deprecated) or (.keyCurveName | deprecated))
  | {name, activeKey, keyType, keyCurveName, reuseKey, isIssuedByAcmebot, isSameEndpoint}'
```

Review entries with missing key information separately. Only change certificates managed by this Acmebot deployment. If `isIssuedByAcmebot` or `isSameEndpoint` is false, involve the owning issuer or deployment.

## Check compatibility before changing a policy

1. Confirm the CA accepts P-384 certificate requests for the selected profile. Check support for ES384 account signatures separately.
2. List every service, gateway and client that uses the certificate. Check ECDSA support, accepted curves, certificate chain trust, key or certificate pins, and how each binding picks up a new Key Vault version. For example, [Azure Container Apps](https://learn.microsoft.com/azure/container-apps/key-vault-certificates-manage) does not support P-384 or P-521 certificates. Choose a supported alternative such as RSA for that consumer.
3. Record the current Key Vault name, version, DNS names, key policy and bindings. Test one low-risk hostname with representative clients before changing a shared certificate. Allow time for [downstream synchronization](./service-integration#service-matrix) before expiry.

## Change the next renewal

For a managed certificate with key reuse disabled, open its details, select the pencil beside **Key**, choose **EC** and **P-384**, then **Save**. Keep the existing HSM protection. The equivalent CLI command is:

```bash
acmebot certificate update-policy api-example-com --key-type EC --key-curve P-384
```

For an HSM-backed EC key, use `--key-type EC-HSM`. If app roles are enforced, policy updates, issuance and manual renewal require `Acmebot.IssueCertificate`. For a conflict, check ownership, key reuse and [pending Key Vault operations](./troubleshooting#pending-key-vault-operation-blocks-a-policy-update) before retrying.

**EC P-256** with **Next renewal: EC P-384** means the policy is already staged. Saving a policy leaves the current certificate and schedule unchanged. Wait for [scheduled renewal](./operations#scheduled-renewal), or select **Renew** or run the following command if you need an earlier cutover:

```bash
acmebot certificate renew api-example-com
```

## Reissue with a new key

Key reuse keeps the same key on renewal. Acmebot blocks policy edits in this mode. If only the policy is flagged and the active key is already acceptable, review the policy before changing reuse. A warning alone does not require reissuance.

For a deprecated active key, issue a replacement under a **new Key Vault certificate name** so you can test it before moving traffic. Keep the original binding available for recovery.

- **Dashboard** — Select **Issue Certificate**, reproduce the validation method and all DNS names, and open **Advanced options**. Set **Certificate Name** to a new name, choose **EC** and **P-384**, and set **Reuse key on renewal** to **No**. Restore the intended profile and custom tags, then issue.
- **CLI** — Specify every DNS name and the correct provider. Include any required `--dns-alias`, `--profile` and `--tag` options. Use `EC-HSM` for HSM protection. The example uses Azure DNS and a single hostname.

```bash
acmebot certificate issue --name api-example-com-p384 \
  --dns-name api.example.com --dns-provider "Azure DNS" \
  --key-type EC --key-curve P-384 --reuse-key=false
```

A new name requires updating each consumer's certificate reference, even when it follows the latest version. After verifying the cutover, retire the old certificate according to your retention policy. Leaving both certificates enabled and managed can result in both renewing.

## Verify the certificate in use

1. Refresh the dashboard or run `acmebot certificate list`. Verify **Active key** and **Key policy** both show the intended curve. Confirm the new version, validity dates and DNS names in Key Vault.
2. Check each TLS listener with the correct hostname. For example, inspect the leaf certificate served for `api.example.com`:

   ```bash
   openssl s_client -connect api.example.com:443 -servername api.example.com </dev/null 2>/dev/null \
     | openssl x509 -noout -serial -dates -ext subjectAltName -text
   ```

   Look for `secp384r1` or `P-384` under **Subject Public Key Info**. The issuer's signature algorithm describes the CA signature. Compare the leaf serial number with the expected certificate and test a trusted connection from each supported client.
3. If the [endpoint still serves the old version](./troubleshooting#certificate-issued-but-endpoint-still-uses-the-old-certificate), check the binding, permissions and sync interval. If clients fail, restore the previous binding where supported while its certificate is valid and investigate before proceeding. Changing the renewal policy back cannot restore a deployed certificate.

## Roll over the account key

Schedule this separately from certificate migration. The change affects **every worker sharing the account**. It preserves the account URL and issued certificates.

1. Upgrade all workers, let active orders and DNS challenges finish, and protect a backup of the account state. Review [DNS-PERSIST-01 bindings](./dns-persist-01#protect-the-acme-account-key) with the CA. Acmebot does not change DNS records during rollover.
2. Check `keyChangeSupported` and `canRollover` in `acmebot account show --json`. A new rollover requires CA support for `keyChange` and ES384. The operator always needs [`Acmebot.ManageAccount`](../reference/security#app-roles). If the CA lacks support, retain the existing state and contact the CA.
3. In **Account**, expand **Switch to P-384** and select **Confirm switch to P-384**, or use the CLI:

   ```bash
   acmebot account rollover --confirm
   acmebot account show --json
   ```

4. Reopen **Account** or check that `signingAlgorithm` is `ES384` and `rolloverPending` is `false`. Make a new protected backup of `account.json`, `account_key.json` and `account_key_rollover.json` together after a successful migration.

::: warning Interrupted rollover
The CA may already have switched keys. Keep all state files together. Never restore a pre-rollover backup over them or delete the candidate. Reopen **Account → Resume key rollover → Confirm recovery** or repeat `acmebot account rollover --confirm`. Recovery can check the saved candidate even if the CA stops advertising `keyChange`. While pending, normal operations require the CA to accept the old key. If the account URL or keys disagree, stop and investigate with the CA. See [rollover precautions](./dashboard#account-key-rollover).
:::

## Plan post-quantum migration separately

The [US government joint statement](https://www.nsa.gov/Press-Room/Press-Releases-Statements/Press-Release-View/Article/4687735/usg-follow-up-joint-statement-on-post-quantum-cryptography/) prioritizes migration away from several classical algorithms, including P-256. P-384 remains classical elliptic-curve cryptography. Moving to P-384 does not provide post-quantum protection.

Acmebot manages ACME signing and certificate issuance. The TLS endpoint and its clients negotiate [TLS 1.3 key exchange](https://www.rfc-editor.org/rfc/rfc8446.html#section-4.2.8) separately. A service can present a P-384 certificate and still negotiate a different group. Ask the team operating each gateway, CDN or application to review supported groups, verify actual handshakes and plan for post-quantum key establishment such as [ML-KEM](https://csrc.nist.gov/pubs/fips/203/final). Track support for [post-quantum signatures](https://csrc.nist.gov/pubs/fips/204/final) separately with the CA, key store and certificate consumers.
