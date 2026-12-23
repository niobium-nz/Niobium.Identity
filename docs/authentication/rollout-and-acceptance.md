# Coordinated rollout and acceptance

[Documentation index](README.md) | [Architecture](architecture.md)

## Original redesign dependency order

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

Documentation PRs can be reviewed in parallel. Runtime deployment must not treat a document merge as package availability or a completed service migration. Before customer launch the owner accepted a coordinated breaking change without parallel operation of the old customer sign-in. Review and verify each release using the supported protocol.

## Shared exchange repair (24 December 2026)

This consumer repair supersedes only the historical duplicate application-token
handler and incompatible Portal client. The existing standalone Identity
issuer, `/auth` assertion and Profile workload behavior do not need a runtime
change or a new Identity package adoption for this work.

```mermaid
flowchart TD
    F["Publish reusable Framework 5.0.120"]
    S["Stage reviewed main TEST verifier for both exact signed token formats"]
    P["Portal local Release adopts published shared Channel/Blazor"]
    V["Invoicing consumes shared middleware; remove duplicate exchange/Role reader"]
    T["Candidate and reviewed-main deployed TEST suites; real local Portal browser"]
    C["Reviewed Invoicing merge and ordinary read-only production smoke"]
    D["Record verified source/package/consumer adoption in this documentation"]
    F --> P
    S --> V
    F --> V
    P --> T
    V --> T
    T --> C
    C --> D
```

The test-only verifier transition is separate from the service change. Both
formats identify the verified subject/app using the standard claims, exactly
one supported signed resource marker and the internal TEST audience. Invoicing
keeps the legacy application-token marker rejected at MCP throughout the old
token lifetime; no exchange-token grant is a scoped MCP authorization grant.

**Recorded verification**

- [Framework #21 release record](https://github.com/niobium-nz/Niobium/issues/21#issuecomment-8010046239):
  [PR #22](https://github.com/niobium-nz/Niobium/pull/22) merged at
  `0faf0b83fa3bdb4c96c41d90143189fc93875cd3`. Hosted checks passed 238 tests
  and 22 workflow assertions. [Publish 51443227425](https://github.com/niobium-nz/Niobium/actions/runs/51443227425)
  released 18 affected packages at 5.0.120. Each was downloaded from public
  NuGet, signature-verified and matched that repository commit.
- [Portal #2](https://github.com/niobium-nz/Niobium.Invoicing.Portal/pull/2)
  Release code and resolved locks at `b9f142f` consumed official 5.0.120
  packages and ran local Chrome 155 against the existing TEST deployment
  `cd1c1cf452339a8ab470c0af544301ae4c9053cd` of Invoicing. The
  verified synthetic email challenge was redeemed, first-time registration
  returned 201, a returning biller reached the requested Invoices route,
  remembered renewal used form POST/OAuth JSON, and verified own-partition
  Billee/Invoice queries via resource signatures returned 200. Nonremembered
  session left no nonempty token/signature cache. A separate controlled
  browser fixture exercised simulated expiry and legacy cache cleanup.
  Real-server elapsed expiry was **not** claimed. The final fixture restricted
  the local artifact to loopback and HTTP requests to exact TEST targets;
  no public Portal hosting or production registration was performed.
- [Invoicing #118](https://github.com/niobium-nz/Niobium.Invoicing/pull/118)
  staged only the trusted TEST signed-token verifier. Exact candidate and
  independently reviewed-main integration suites both passed 86/86 with no
  skips in [51438033833](https://github.com/niobium-nz/Niobium.Invoicing/actions/runs/51438033833);
  its normal [production read-only run](https://github.com/niobium-nz/Niobium.Invoicing/actions/runs/51447586430)
  succeeded on merge `e222ae4`. This did not replace the service handler.
- Portal #2 merged as `420440a51c27e69fb7cdacc95d0bb0e4f5a726e8`,
  with [main build-only verification 51447853582](https://github.com/niobium-nz/Niobium.Invoicing.Portal/actions/runs/51447853582).
  The actual shared Invoicing TEST candidate `3bc5ffe9fd8dd874bd8c644d500828724da39a54`
  ran [51447637729](https://github.com/niobium-nz/Niobium.Invoicing/actions/runs/51447637729);
  publisher and all 397 Core / 363 Integration local hosted tests passed.
  The [actual candidate deployed TEST suite](https://github.com/niobium-nz/Niobium.Invoicing/actions/runs/51447637729/job/158986391617)
  passed all 86 tests with zero failures or skips, including the new
  shared signed marker, standard claims, expected personalized Table
  entitlements and real own/foreign resource signature verification.
  The [independent trusted deployed suite](https://github.com/niobium-nz/Niobium.Invoicing/actions/runs/51447637729/job/158996945395),
  pinned to reviewed staging main `e222ae4`, also passed 86/86 with zero
  failures or skips. The candidate workflow completed successfully.
  The [repeat of the actual local Release browser against the shared server](https://github.com/niobium-nz/Niobium.Invoicing/issues/109#issuecomment-8010721372)
  passed: TEST health exact candidate before/after, synthetic challenge and
  verified assertion, registration-required then successful token exchange,
  remembered renewal and clean returning same-biller sign-in, five real
  resource signatures and corresponding own-partition table reads across
  both journeys, and no nonempty credentials retained for the nonremembered
  one. These are the browser-observed operations; deployed test suites
  separately verify signed token contents and cross-owner denial. No
  elapsed-server-expiry claim, production test account or hosting was created.
- [Invoicing #109](https://github.com/niobium-nz/Niobium.Invoicing/issues/109#issuecomment-8012062519)
  completed after [protected PR #119](https://github.com/niobium-nz/Niobium.Invoicing/pull/119)
  merged at `51b60a37295a87505c4002063db8b1a51f783789` (tree identical to
  tested candidate, both native reviews completed and exact 5he11 approval).
  The normal [production deployment and read-only smoke 51456959659](https://github.com/niobium-nz/Niobium.Invoicing/actions/runs/51456959659)
  succeeded; independent public production health returned ready on that
  exact merged commit. The [actual Contracts publication](https://github.com/niobium-nz/Niobium.Invoicing/actions/runs/51456959595)
  released [Niobium.Invoicing.Contracts 2.0.118](https://www.nuget.org/packages/Niobium.Invoicing.Contracts/2.0.118).
  Public download, repository signature and nuspec metadata matched the
  merge and Niobium.Profile 5.0.120. The previously tested Portal uses
  Contracts 2.0.113 with the resolved shared Framework 5.0.120 graph; the
  Contracts change was dependency alignment, not a new DTO or wire format.
  The repeat browser result above is actual shared-server TEST evidence,
  not a claim of production Portal operation. No production registration,
  business data mutation or scope expansion was performed.

## Repository work and current gaps

| Repository | Documentation owner | Implementation still required or unverified |
| --- | --- | --- |
| Niobium | Shared-package APIs, transport behavior, package graph and migration notes | Framework 5.0.0 is the historic initial release; 5.0.120 is the verified shared server/client repair. Verify resolved versions in each consumer. |
| Niobium.Identity | Canonical authentication/assertion/challenge/Profile contracts | Uses 5.0.0 and enforces Profile grants. Verify each logical application, signing and rotation, actual challenge delivery and effective permissions per environment. |
| Niobium.Invoicing | Service issuer/resource, static MCP clients, scopes, login transaction, biller policy and activation | Implements [group selection and biller registration](https://github.com/niobium-nz/Niobium.Invoicing/blob/main/docs/identity-business-binding.md), MCP OAuth with PKCE and a separate application exchange. Shared single-handler adoption and the exact deployed TEST and production read-only smoke are verified above. A live production Portal site/client or expanded MCP scope activation is not part of this repair. |

## Configuration inventory

Keep actual values in the approved environment configuration, not in this document.

| Owner | Required configuration or decision |
| --- | --- |
| Identity | Authentication methods, signing-key storage and rotation, effective issuer, assertion lifetime and verification key. Any nonempty logical App GUID can use verified email. |
| Notification | [Check the Identity queue assignment, production sender and per-app template](../production-email-setup.md). TEST uses [private Login inspection](../email-registration.md#test-inspection). |
| Identity Profile | Entra directory and API resource, trusted managed identity client GUIDs and shared read/write policy with an optional role. The policy applies across every app partition in that tier. |
| Each integrating service | Supported App IDs, expected audience, issuer and public key, service token issuer/resource, signing material, exchange clients, business registration and data ownership rules. |
| Invoicing OAuth | Real static client IDs, public/confidential authentication policy, exact callback URIs, allowed resources/scopes, transaction/code persistence and expiry, service-owned login integration point |
| Client applications | Compatible Channel/Blazor packages, configured service endpoints and public client identifiers; no embedded confidential credentials |

Check the [deployed workload policy](../identity-profile-environments.md#scope-and-verification)
and consumer settings in each environment. Identity does not maintain a
catalog of consumer App IDs, business tenants or MCP clients. Verify actual
callbacks and deployed origins before enabling the client.

## Required evidence before cutover

1. Record each source HEAD and the exact resolved direct/transitive package versions. Publish affected dependent packages in the breaking release; do not substitute ProjectReferences as proof that published consumers work.
2. Complete framework CI and code/security review at the current head, including repeated assertion validation with one key, host-wide/client-specific redirect-policy composition and malformed exchange cases. Do not suppress package vulnerability auditing to obtain a green result.
3. Request and redeem a TEST email challenge using a synthetic Login row. Check that the code is cleared. Validate the resulting app-bound assertion and exercise wrong issuer, audience, algorithm, signature, lifetime and replay cases. Verify actual production mail readiness separately without production smoke sends.
4. Verify Profile workload caller authorization and that no incoming service user token is forwarded to Identity. Test two applications on one host, the same row GUID in both, an unrelated client, create-only retries and revocation of one client across all apps. Exercise key rotation and configuration/cache isolation.
5. Verify Invoicing's exact static clients/callbacks, PKCE, protected browser transaction, one-time codes including concurrent redemption, scopes, resource binding, business ownership and issuer metadata. A read token must not perform draft writes.
6. Exercise the registered ChatGPT client in TEST, including first-time enrollment, returning sign-in and denial of another biller's data. Invoicing retired customer Entra authentication. Preserve Entra workload authentication, the Profile API resource and Azure deployment identity.
7. Separately exercise the Portal's real Release browser build using compatible shared Channel/Blazor packages. The owner confirmed the Portal is **local development only**; use its actual locally served Release origin against the matching deployed TEST services, a synthetic biller, an owned resource read, a remembered and a nonremembered session, and the renewal path. Record browser, artifact source and API versions and distinguish controlled client expiry/cached reload from elapsed server-token expiry. Do not infer Portal hosting or PROD Portal access from a backend deployment; neither a new site nor PROD exchange-client activation is part of the local-only repair.

## Security test matrix

| Boundary | Negative cases |
| --- | --- |
| RFC 8693 parser/client | Wrong method/media type, duplicate or malformed parameters, wrong subject type, unsupported grant, invalid target, unauthorized client, redirects and unexpected response headers/body |
| Identity assertion | Wrong or multiple audience, wrong issuer/signature/algorithm, expired/not-yet-valid assertion, invalid subject/application claims, repeated valid requests with same signing key |
| MCP authorization | Unknown client, callback mismatch, missing/plain PKCE, wrong verifier, expired/replayed code, concurrent redemption, tampered login transaction, mismatched issuer |
| Invoicing permissions | Cross-biller and cross-management-group access, wrong resource token, scope escalation, read-only draft-write attempt, old Entra end-user token after cutover |
| Profile trust | Wrong tenant/resource/caller, delegated token on workload-only path, unlisted client, disallowed operation, direct user in another app, inbound user-token forwarding, rollover and cache-isolation failures |

## Test and delivery status

The framework PR resolved the RSA validation and redirect findings and passed 51 platform tests. The main Publish run released 37 framework packages at 5.0.0 from `15f1f77b19f4880993d32459e706adbaa0ca22cc`. [Framework PR #10](https://github.com/niobium-nz/Niobium/pull/10) · [Publish run](https://github.com/niobium-nz/Niobium/actions/runs/48729157829)

Identity's Azure Deployment workflow deploys PRs to TEST and enables its production job on `main`. Invoicing's feature pushes run its TEST pipeline. The environments each require their own evidence for service adoption and the coordinated cutover.

### Registration release evidence

As of **17 December 2026 NZDT**, the following checks had completed.

- [Identity #22](https://github.com/niobium-nz/Niobium.Identity/pull/22)
  replaced partition-specific workload grants with the client list.
  [Verification](https://github.com/niobium-nz/Niobium.Identity/actions/runs/49795104332)
  passed 102 .NET tests and 17 deployment-script tests.
  [Azure Deployment](https://github.com/niobium-nz/Niobium.Identity/actions/runs/49803230580)
  succeeded in TEST and PROD on `917794a`. The provider's TEST route check
  deliberately uses invalid requests. It sends no code.
- [Invoicing #104](https://github.com/niobium-nz/Niobium.Invoicing/pull/104)
  used the real Identity TEST service for [two deployed suites](https://github.com/niobium-nz/Niobium.Invoicing/actions/runs/49857851480)
  on `73106a6`. Each passed 86 tests with no skips. The suites redeemed codes
  from synthetic Login rows, checked two unrelated users in one app, created
  billing profiles, retried registration and checked access on return.
  Multi-app cases used local tests. Interactive MCP OAuth was disabled.
- Production email delivery, Invoicing production deployment and ChatGPT
  connectivity are separate checks. Verify the [Notification prerequisites](../email-registration.md#production-delivery)
  and follow [Identity #17](https://github.com/niobium-nz/Niobium.Identity/issues/17)
  and the [consumer rollout](https://github.com/niobium-nz/Niobium.Invoicing/blob/main/docs/implementation-progress.md#b10-invoicing-owned-mcp-oauth).
  No production registration or Profile mutation is part of these smoke tests.

Record actual current-head CI URLs, test counts, deployed versions, native review receipts, independent approval and test/production results in the implementation PRs. A pending review, skipped test, local mock or documentation diagram is not evidence of a completed authentication rollout.
