# Coordinated rollout and acceptance

[Documentation index](README.md) | [Architecture](architecture.md)

## Dependency order

```mermaid
flowchart TD
    F["Niobium framework implementation and regression tests"]
    R["Independent review and breaking package release"]
    I["Identity package adoption and service hardening"]
    V["Invoicing OAuth implementation and package adoption"]
    T["Two-integration isolation and Profile tests"]
    M["Real MCP client verification in TEST"]
    C["Coordinated production cutover"]
    F --> R
    R --> I
    I --> V
    V --> T
    T --> M
    M --> C
```

Documentation PRs can be reviewed in parallel. Runtime deployment must not treat a document merge as package availability or a completed service migration. The owner waived backward compatibility; this permits a coordinated breaking release, not mixed old/new protocols or an unreviewed immediate cutover.

## Repository work and current gaps

| Repository | Documentation owner | Implementation still required or unverified |
| --- | --- | --- |
| Niobium | Shared-package APIs, transport behavior, package graph and migration notes | Framework 5.0.0 is published. Verify resolved package versions when each consumer adopts it. |
| Niobium.Identity | Canonical authentication/assertion/challenge/Profile contracts | Uses 5.0.0 and enforces Profile grants. Verify each logical application, signing and rotation, actual challenge delivery and effective permissions per environment. |
| Niobium.Invoicing | Service issuer/resource, static MCP clients, scopes, login transaction, biller policy and cutover | Implements MCP OAuth with PKCE and a separate application exchange. Track [multi-group validation](https://github.com/niobium-nz/Niobium.Invoicing/issues/95) and [first-time biller registration](https://github.com/niobium-nz/Niobium.Invoicing/issues/98). Verify client activation separately. |

## Configuration inventory

Keep actual values in the approved environment configuration, not in this document.

| Owner | Required configuration or decision |
| --- | --- |
| Identity | Approved integration/application identifiers and allowed authentication methods; assertion issuer and accepted audience contract; signing-key storage/distribution/rotation; assertion lifetime/reuse policy |
| Identity Profile | Entra tenant/resource, trusted workload client IDs for all apps in this tier, read/write policy and any additional role per grant |
| Each integrating service | Exact trusted Identity issuer/audience/key configuration; own token issuer/resource and signing material; authorized exchange clients, registration and business ownership rules |
| Invoicing OAuth | Real static client IDs, public/confidential authentication policy, exact callback URIs, allowed resources/scopes, transaction/code persistence and expiry, service-owned login integration point |
| Client applications | Compatible Channel/Blazor packages, configured service endpoints and public client identifiers; no embedded confidential credentials |

The existing option names are not a completed new registry schema. Operator-supplied client IDs/callbacks and canonical deployed issuer/resource identifiers have not been established by the source review. Missing values must fail closed and remain a release blocker, not be replaced with guessed production settings.

## Required evidence before cutover

1. Record each source HEAD and the exact resolved direct/transitive package versions. Publish affected dependent packages in the breaking release; do not substitute ProjectReferences as proof that published consumers work.
2. Complete framework CI and code/security review at the current head, including repeated assertion validation with one key, host-wide/client-specific redirect-policy composition and malformed exchange cases. Do not suppress package vulnerability auditing to obtain a green result.
3. Verify Identity authentication/challenge delivery with approved test data, correct integration-bound assertions, invalid issuer/audience/algorithm/signature/lifetime rejection and explicit replay semantics. Prove second-integration isolation.
4. Verify Profile workload caller authorization and that no incoming service user token is forwarded to Identity. Test two applications on one host, the same row GUID in both, an unrelated client, create-only retries and revocation of one client across all apps. Exercise key rotation and configuration/cache isolation.
5. Verify Invoicing's exact static clients/callbacks, PKCE, protected browser transaction, one-time codes including concurrent redemption, scopes, resource binding, business ownership and issuer metadata. A read token must not perform draft writes.
6. Exercise a real MCP client with operator-supplied registration data in TEST. Only then coordinate service/client upgrades and remove customer-facing Entra OAuth configuration. Preserve Entra workload authentication and Azure infrastructure identity.

## Security test matrix

| Boundary | Negative cases |
| --- | --- |
| RFC 8693 parser/client | Wrong method/media type, duplicate or malformed parameters, wrong subject type, unsupported grant, invalid target, unauthorized client, redirects and unexpected response headers/body |
| Identity assertion | Wrong or multiple audience, wrong issuer/signature/algorithm, expired/not-yet-valid assertion, invalid subject/application claims, repeated valid requests with same signing key |
| MCP authorization | Unknown client, callback mismatch, missing/plain PKCE, wrong verifier, expired/replayed code, concurrent redemption, tampered login transaction, mismatched issuer |
| Invoicing permissions | Cross-biller and cross-management-group access, wrong resource token, scope escalation, read-only draft-write attempt, old Entra end-user token after cutover |
| Profile trust | Wrong tenant/resource/caller, delegated token on workload-only path, unauthorized integration, inbound user-token forwarding, rollover and cache-isolation failures |

## Test and delivery status

The framework PR resolved the RSA validation and redirect findings and passed 51 platform tests. The main Publish run released 37 framework packages at 5.0.0 from `15f1f77b19f4880993d32459e706adbaa0ca22cc`. [Framework PR #10](https://github.com/niobium-nz/Niobium/pull/10) · [Publish run](https://github.com/niobium-nz/Niobium/actions/runs/48729157829)

Identity's Azure Deployment workflow deploys PRs to TEST and enables its production job on `main`. Invoicing's feature pushes run its TEST pipeline. The environments each require their own evidence for service adoption and the coordinated cutover.

Record actual current-head CI URLs, test counts, deployed versions, native review receipts, independent approval and test/production results in the implementation PRs. A pending review, skipped test, local mock or documentation diagram is not evidence of a completed authentication rollout.
