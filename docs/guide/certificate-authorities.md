---
title: "ACME Certificate Authorities for Azure: Let's Encrypt, ZeroSSL, GlobalSign and More"
description: "Configure Let's Encrypt, ZeroSSL, Google Trust Services, GlobalSign, or SSL.com as the ACME CA for Azure Key Vault certificates, including endpoints and EAB."
---

# Certificate Authorities

Acmebot works with ACME v2 certificate authorities (CAs). Configure the ACME directory endpoint with `Acmebot__Endpoint`.

## Verified Endpoints

| CA | Endpoint | Notes |
| --- | --- | --- |
| Let's Encrypt | `https://acme-v02.api.letsencrypt.org/directory` | No EAB required. See the [Let's Encrypt documentation](https://letsencrypt.org/docs/) to get started. |
| GlobalSign | `https://emea.acme.atlas.globalsign.com/directory` | Requires a GlobalSign account with ACME enabled. See the [GlobalSign ACME documentation](https://docs.globalsign.com/solutions/services/clm/acme) for account setup. |
| Google Trust Services | `https://dv.acme-v02.api.pki.goog/directory` | EAB credentials are required. See the [Google Public CA documentation](https://cloud.google.com/certificate-manager/docs/public-ca-tutorial) for account setup. |
| SSL.com ECC | `https://acme.ssl.com/sslcom-dv-ecc` | Use when issuing ECC certificates through SSL.com. EAB credentials are required. |
| SSL.com RSA | `https://acme.ssl.com/sslcom-dv-rsa` | Use when issuing RSA certificates through SSL.com. EAB credentials are required. See the [SSL.com ACME guide](https://www.ssl.com/guide/ssl-tls-certificate-issuance-and-revocation-with-acme/) for credential setup. |
| ZeroSSL | `https://acme.zerossl.com/v2/DV90` | EAB credentials are required. See the [ZeroSSL ACME documentation](https://zerossl.com/documentation/acme) for credential setup. |

You can also enter a custom ACME directory endpoint in the deployment form. Before registering a new account, verify that the CA accepts ECDSA P-384 (ES384) account signatures. This requirement applies even when you request RSA certificates. Existing accounts keep their current keys.

If the CA rejects ES384 during registration, it may return `badSignatureAlgorithm` or `malformed` with a message that the JWS algorithm is unsupported. Set `Acmebot__Endpoint` to a directory that supports ES384. Acmebot reuses the saved account key on retries. Deleting it would only generate another P-384 key.

If you switch to a different endpoint host, Acmebot skips certificates from the previous host during scheduled renewal. After switching, manually renew each affected Acmebot-managed certificate to move it to the new endpoint and resume scheduled renewal.

## CSR Compatibility Limitations

Acmebot uses Azure Key Vault to generate private keys and certificate signing requests (CSRs). Key Vault-generated CSRs include the X.509 Basic Constraints extension (`2.5.29.19`), and Key Vault does not currently expose a setting to omit it.

ACME endpoints that reject this extension are not supported. This includes AWS ACME endpoints that reject Key Vault-generated CSRs with `Disallowed extension: 2.5.29.19`, as reported in [issue #1292](https://github.com/polymind-inc/acmebot/issues/1292). Issuance fails during order finalization, even if DNS validation succeeds. Changing the certificate key type does not remove this extension.

Acmebot has no configuration workaround for this limitation. Use a compatible CA, such as one of the verified endpoints above. Supporting endpoints that reject Basic Constraints requires a change to Key Vault CSR generation or to the CA's CSR acceptance policy.

## Contact Email

Set the account contact email address:

```text
Acmebot__Contacts=admin@example.com
```

Enter the email address without the `mailto:` scheme. Acmebot adds it when calling the ACME API. Use a monitored address because some CAs send expiration or account notices there.

## External Account Binding

Some CAs require external account binding (EAB). Configure EAB before the first successful ACME account registration for that endpoint.

Treat the EAB key ID and HMAC key as CA-issued secrets. Do not configure EAB unless the selected ACME CA explicitly requires it.

Configure the EAB key ID, HMAC key, and algorithm:

```text
Acmebot__ExternalAccountBinding__KeyId=<key-id>
Acmebot__ExternalAccountBinding__HmacKey=<base64url-hmac-key>
Acmebot__ExternalAccountBinding__Algorithm=HS256
```

Supported algorithms depend on the CA. The deployment form supports `HS256`, `HS384`, and `HS512`.

Common EAB scenarios:

| CA | EAB guidance |
| --- | --- |
| Let's Encrypt | Not required for standard public ACME accounts. |
| GlobalSign | Required for an ACME-enabled GlobalSign account. |
| Google Trust Services | Required for ACME account registration. |
| SSL.com | Required for ACME account registration. |
| ZeroSSL | Required for ACME account registration. |

## Preferred Chain

If the ACME server offers alternate certificate chains, use `PreferredChain` to select the chain whose root or issuer name matches your environment.

```text
Acmebot__PreferredChain=<issuer-or-root-name>
```

If no matching alternate chain is found, Acmebot uses the default chain returned by the CA.

## Preferred Profile

If the ACME server advertises certificate profiles, use `PreferredProfile` to request one by default.

```text
Acmebot__PreferredProfile=<profile-name>
```

You can override the deployment default for a single certificate by setting an ACME profile in the dashboard advanced options, passing `--profile <profile-name>` to `acmebot certificate issue`, or sending the `profile` field to `POST /api/certificates`.

Acmebot sends the requested profile to the CA when creating the order. If the CA does not recognize the profile, it rejects the order and issuance fails. Per-certificate profiles are saved in Acmebot metadata and reused during manual and scheduled renewal.

## Staging and Production

Use a staging endpoint first when one is available. Staging validates DNS permissions, dashboard authentication, webhook delivery, and Key Vault access without consuming production issuance limits.

For Let's Encrypt, use the [staging environment](https://letsencrypt.org/docs/staging-environment/):

```text
Acmebot__Endpoint=https://acme-staging-v02.api.letsencrypt.org/directory
```

::: info
Staging certificates are not publicly trusted. For other CAs, check whether they provide a test endpoint.
:::

To move to production:

1. Change `Acmebot__Endpoint` to the production directory URL.
2. Restart the Function App.
3. Issue a new certificate.

Acmebot tags each certificate with the endpoint that issued it. Scheduled renewal covers only certificates issued through the currently configured endpoint, so staging certificates are not renewed automatically after the change. Manual renewal is still available for them and issues the new version from the current endpoint.

## Renewal Behavior

During scheduled renewal, Acmebot checks each enabled managed certificate in Key Vault. When the ACME directory supports ACME Renewal Information (ARI), each certificate follows the server-provided `suggestedWindow` and `Retry-After` timing. Renewal orders include the previous certificate identifier as `replaces` when the CA advertises ARI support. When ARI is unavailable for a certificate, Acmebot renews that certificate when the remaining certificate lifetime is no more than `Acmebot__RenewBeforeExpiry` percent. See [Operations](./operations) for the full renewal schedule. For upcoming lifetime reductions, see [Shorter Certificate Lifetimes](./certificate-lifetimes).

## CA Selection Guidance

- Use Let's Encrypt when you want a default path without EAB.
- Use a commercial CA when you need a specific trust provider, account workflow, compliance requirement, or support model.
- Match the CA's RSA or ECC endpoint to the key type you plan to issue.
- Keep EAB credentials in app settings and rotate them according to your CA's guidance.
