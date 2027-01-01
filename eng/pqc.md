# Post-quantum cryptography compatibility

Acmebot cannot currently use [ML-DSA](https://csrc.nist.gov/pubs/fips/204/final) for ACME accounts or certificate keys. The two paths can evolve independently. An account key signs requests to the CA. A certificate key belongs to the TLS endpoint and is generated in Key Vault.

The [P-384 migration](../docs/guide/migration-p384.md) keeps both paths on classical cryptography. Assess the CA's signature, the certificate's subject public key and the [key exchange negotiated by TLS](https://www.rfc-editor.org/rfc/rfc8446.html#section-4.2.8) independently.

## Dependency matrix

The dates record reviews of specifications, vendor documentation and the versions used by Acmebot. **Unconfirmed** means the cited material does not establish support for that operation. No live CA, vault or deployment tests are implied.

| Dependency | ML-DSA status and remaining work | Reviewed |
| --- | --- | --- |
| [ACME JWS](https://www.rfc-editor.org/rfc/rfc8555.html#section-6.2) and [JOSE](https://www.rfc-editor.org/rfc/rfc9964.html) | Standardized. JOSE defines ML-DSA-44, ML-DSA-65 and ML-DSA-87 with the `AKP` key type. Acmebot's signer handles RSA and EC. Each directory must accept the selected algorithm. | 2027-01-01 |
| [.NET 10 cryptography](https://learn.microsoft.com/en-us/dotnet/standard/security/cross-platform-cryptography) | Provider-dependent. Check `MLDsa.IsSupported` on the target Functions host. Linux requires OpenSSL 3.5 or later. Test key import, signing and verification on each supported host image. | 2027-01-01 |
| [X.509 identifiers](https://datatracker.ietf.org/doc/rfc9881/) and [.NET CertificateRequest](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.x509certificates.certificaterequest.-ctor?view=net-10.0) | ML-DSA identifiers and CSR APIs exist. Acmebot currently recognizes RSA and named EC curves when inspecting the active certificate. Verify parsing and chain validation on the deployment platform. | 2027-01-01 |
| [Key Vault Certificates](https://learn.microsoft.com/en-us/rest/api/keyvault/certificates/create-certificate/create-certificate) | Blocked. Documented certificate policies offer RSA and EC, including HSM variants. The service must generate an ML-DSA key and CSR, merge the issued chain and renew the certificate. | 2027-01-01 |
| [Key Vault Keys](https://github.com/Azure/azure-rest-api-specs/blob/d3bcbfaa6d922b52f8e7a49268b234e3930c628b/specification/keyvault/data-plane/Keys/stable/2026-04-01/keys.json) | The `2026-04-01` GA API omits ML-DSA. The [preview specification](#key-vault-keys-preview) covers key creation, signing and verification. Availability by vault tier remains unconfirmed. | 2027-01-01 |
| Azure SDK for .NET [Certificates](https://learn.microsoft.com/en-us/dotnet/api/azure.security.keyvault.certificates) 4.10.0 and [Keys](https://learn.microsoft.com/en-us/dotnet/api/azure.security.keyvault.keys.keytype) 4.11.0 | The versions Acmebot uses expose no named `AKP` or `AKP-HSM` values on `CertificateKeyType` or `KeyType`. Verify SDK support and policy round trips before exposing a new key type. | 2027-01-01 |

## Key Vault Keys preview

The [Keys model](https://github.com/Azure/azure-rest-api-specs/blob/d3bcbfaa6d922b52f8e7a49268b234e3930c628b/specification/keyvault/data-plane/Keys/models.tsp#L268-L286) defines ML-DSA-44, ML-DSA-65 and ML-DSA-87. The [`2026-07-01-preview` examples](https://github.com/Azure/azure-rest-api-specs/tree/d3bcbfaa6d922b52f8e7a49268b234e3930c628b/specification/keyvault/data-plane/Keys/examples/2026-07-01-preview) show how to create an `AKP` key, sign a message and verify the signature.

Azure's [key protection rules](https://learn.microsoft.com/en-us/azure/key-vault/keys/about-keys) limit Standard vaults to software-protected keys. HSM-backed keys such as `AKP-HSM` require Premium in a vault. Managed HSM is a separate service for HSM-backed keys. Confirm ML-DSA availability for the target service and tier before testing.

Acmebot stores ACME account keys separately. For certificate issuance, the Certificates API still needs to support an ML-DSA policy, CSR generation, chain merge and renewal.

## ACME directories

These findings apply to the [listed public endpoints](../docs/guide/certificate-authorities.md#verified-endpoints). Review custom directories separately. External account binding credentials establish account eligibility and give no assurance about accepted JWS algorithms.

| Directory | ML-DSA account JWS | ML-DSA subject key and issuance | Reviewed |
| --- | --- | --- | --- |
| [Let's Encrypt](https://letsencrypt.org/2026/12/03/crypto-algorithms) | Unconfirmed | Merkle Tree Certificates (MTCs) are planned. Verify profile selection and landmark-relative certificate retrieval separately from the current PEM chain download and Key Vault merge. | 2027-01-01 |
| [GlobalSign](https://docs.globalsign.com/solutions/services/clm/acme) | Unconfirmed | Unconfirmed for the configured Atlas ACME profile. | 2027-01-01 |
| [Google Trust Services](https://docs.cloud.google.com/certificate-manager/docs/public-ca-tutorial) | Unconfirmed | Unconfirmed for Public CA. Evaluate private PKI offerings separately. | 2027-01-01 |
| [SSL.com ECC and RSA](https://www.ssl.com/guide/ssl-tls-certificate-issuance-and-revocation-with-acme/) | Unconfirmed for both | The documented examples use EC or RSA. Neither directory confirms an ML-DSA profile. | 2027-01-01 |
| [ZeroSSL](https://zerossl.com/documentation/acme) | Unconfirmed | Unconfirmed for the DV90 directory. | 2027-01-01 |

## Certificate consumers

ML-DSA deployment is unconfirmed across the following integrations. Use the [service matrix](../docs/guide/service-integration.md#service-matrix) to identify the actual import and refresh path.

| Consumer | What to verify before deployment | Reviewed |
| --- | --- | --- |
| [App Service and Functions](https://learn.microsoft.com/azure/app-service/configure-ssl-certificate) and [Container Apps](https://learn.microsoft.com/azure/container-apps/key-vault-certificates-manage) | Verify Key Vault import, domain binding and refresh. Container Apps already restricts some EC curves, so check each algorithm explicitly. | 2027-01-01 |
| [Application Gateway v2](https://learn.microsoft.com/azure/application-gateway/key-vault-certs) and [Front Door](https://learn.microsoft.com/azure/frontdoor/standard-premium/how-to-configure-https-custom-domain) | Verify the gateway can load the private key from PFX and that Front Door accepts the certificate for the intended TLS versions. | 2027-01-01 |
| [API Management](https://learn.microsoft.com/azure/api-management/configure-custom-domain), [Web PubSub](https://learn.microsoft.com/azure/azure-web-pubsub/howto-custom-domain), [Event Grid](https://learn.microsoft.com/azure/event-grid/assign-custom-domain-name) and [SignalR](https://learn.microsoft.com/azure/azure-signalr/howto-custom-domain) | Check custom domain validation, managed identity access to the new version and successful TLS termination after rotation for each service. | 2027-01-01 |
| [VM extensions and other workloads](https://learn.microsoft.com/azure/key-vault/certificates/how-to-export-certificate) | Check private key export, PFX or PEM decoding, application reload and signature support in the server and client TLS libraries. | 2027-01-01 |

## Adoption requirements

### Account signing

1. Verify provider availability and protect persisted keys across restarts. Preserve existing RSA and EC accounts and fail clearly when a host cannot load the saved key.
2. Implement public AKP serialization and [thumbprints](https://www.rfc-editor.org/rfc/rfc9964.html#section-6) using `alg`, `kty` and `pub`. Validate DNS challenge key authorizations and external account binding with the new public JWK.
3. Confirm account creation, lookup and authenticated orders against a CA test directory. Test both signatures in [key rollover](https://www.rfc-editor.org/rfc/rfc8555.html#section-7.3.5) and recovery after an interrupted change before offering migration.

### Certificate issuance and deployment

1. Confirm that the CA accepts an ML-DSA CSR and returns a format Key Vault can merge. Exercise initial issuance through the SDK and policy-preserving renewal through the Key Vault REST API (`2026-04-01`).
2. Verify the active subject key and parameter set after merge. Keep unknown keys readable in inventory and update API, dashboard and CLI validation together. Preserve existing renewal policies.
3. Stage a complete rotation. Confirm the consumer serves the new version, representative clients validate the chain and complete a handshake, and the previous working binding can be restored.

## Tracking

[Issue #1396](https://github.com/polymind-inc/acmebot/issues/1396) tracks offline .NET, JWS and CSR interoperability checks. Revisit the affected rows when a CA announces a profile, Key Vault changes its key types, a runtime or SDK is upgraded, or a consumer adds signature support. Update the source and review date together. Open a scoped integration issue once the relevant service offers a testable path.
