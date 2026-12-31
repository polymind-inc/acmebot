# DNS-PERSIST-01 implementation notes

Notes for contributors on upstream status and planned work. For what Acmebot supports today,
see the [DNS-PERSIST-01 guide](../docs/guide/dns-persist-01.md).

## Upstream status

Reviewed on **2026-10-21** against the latest published [draft revision `-02`](https://datatracker.ietf.org/doc/html/draft-ietf-acme-dns-persist-02). It remains an Internet-Draft, not an RFC.

- Revision `-02` requires hashed account URIs bound to the account key thumbprint. The raw account URI examples in the February Let's Encrypt announcement and earlier drafts are not the current record format. The upstream [client-computed binding issue #64](https://github.com/ietf-wg-acme/draft-ietf-acme-dns-persist/issues/64) and [privacy design issue #61](https://github.com/ietf-wg-acme/draft-ietf-acme-dns-persist/issues/61) are closed; do not treat those proposals as still undecided.
- The [key rollover discussion #69](https://github.com/ietf-wg-acme/draft-ietf-acme-dns-persist/issues/69) remains open. Revision `-02` permits previously provisioned records after rollover, including records not previously validated; the remaining discussion concerns security and implementation costs. Do not assume key rollover immediately invalidates persistent authorization.
- Neither the [Let's Encrypt production directory](https://acme-v02.api.letsencrypt.org/directory) nor its [staging directory](https://acme-staging-v02.api.letsencrypt.org/directory) advertised `issuerDomainNames` or `accountHashPrefix` at review time. The February announcement's rollout targets are not confirmation that the current draft is available.

The current implementation reports directory metadata and validates whether the inputs needed for pre-provisioning are present. This is separate from confirming an offered challenge or completing an issuance. Missing directory metadata does not prove that a CA will never offer an interactive DNS-PERSIST-01 challenge.

## Planned work

| Work | Timing and condition |
| --- | --- |
| Account and directory discovery in UI, CLI, and API | Available now; uses the existing draft `-02` metadata validation. |
| Hashed TXT generation and read-only DNS verification | Deferred until a target CA's staging environment supports the intended draft and provides interoperable examples or test vectors. Recheck the latest draft before implementation. |
| Wildcard scope and `persistUntil` reporting and warnings | Deferred with TXT generation and parsing; these must describe the actual published records. |
| Separate issuance mode without DNS write credentials | Deferred until the provisioning and verification path is tested against that CA. Then carry the mode through certificate policy, storage, renewal, UI, CLI, and API. |
| Automated account rollover or record migration | Deferred pending the applicable CA's behavior and the upstream rollover guidance. |

These are implementation gates for Acmebot, not claims that all deferred features lack draft definitions. DNS writes to `_validation-persist` remain outside Acmebot's scope in every phase.

## Record inputs

Draft revision `-02` introduces `issuerDomainNames`, `accountHashPrefix`, and an account URI hash using the account public key thumbprint. The account response exposes the directory inputs but does not compute the hash or expose the account key. Acmebot retains the account URL internally for ACME communication and future hash generation.
