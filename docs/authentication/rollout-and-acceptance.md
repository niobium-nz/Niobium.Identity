# Coordinated rollout and acceptance

[Documentation index](README.md) | [Architecture](architecture.md)

Use this checklist for a coordinated authentication cutover. For a routine
Identity PR, follow the [review and delivery process](../pr-approval-handoff.md).
The [registration checks](#registration-release-evidence) and
[shared exchange migration](#shared-exchange-repair-24-december-2026)
are historical evidence for specific releases.

## Repository work and current gaps

| Repository | Contract owner | What to verify for this release |
| --- | --- | --- |
| Niobium | Shared-package APIs, transport behavior, package graph and migration notes | Check the published artifact and the resolved versions in each consumer. |
| Niobium.Identity | Authentication, assertions, challenges and Profile grants | Compare the [current project references](../development/project-inventory.md) with the [December update](../framework-package-upgrade-2026-12.md). Verify signing and matching verifier configuration, email readiness and effective permissions per tier. See the [key-cutover decision](../development/key-cutover-impact.md); rotation and migration of existing data are out of scope. |
| Niobium.Invoicing | Service issuer, MCP registration, scopes, login transaction and biller policy | Verify [group selection and biller registration](https://github.com/niobium-nz/Niobium.Invoicing/blob/main/docs/identity-business-binding.md), MCP OAuth with PKCE and the separate application exchange. Confirm enabled clients and scopes against current consumer policy. |

## Configuration inventory

Keep actual values in the approved environment configuration.

| Owner | Required configuration or decision |
| --- | --- |
| Identity | Authentication methods, signing-key storage and matching verifier configuration, effective issuer, assertion lifetime and delivered-code key. Any nonempty logical App GUID can use verified email. |
| Notification | [Check the Identity queue assignment, production sender and per-app template](../production-email-setup.md). The historical TEST inspection mechanism is retired by the owner. Both configured tiers use the same ordinary [shared delivery composition](../development/messaging-reuse.md); deployed TEST verifies notification trigger/handoff only. |
| Identity Profile | Entra directory and API resource, trusted managed identity client GUIDs and shared read/write policy with an optional role. The policy applies across every app partition in that tier. |
| Each integrating service | Supported App IDs, expected audience, issuer and public key, service token issuer/resource, signing material, exchange clients, business registration and data ownership rules. |
| Invoicing OAuth | Real static client IDs, public/confidential authentication policy, exact callback URIs, allowed resources/scopes, transaction/code persistence and expiry, service-owned login integration point |
| Client applications | Compatible Channel/Blazor packages, configured service endpoints and public client identifiers. Keep confidential credentials on the server. |

Check the [deployed workload policy](../identity-profile-environments.md#scope-and-verification)
and consumer settings in each environment. Identity does not maintain a
catalog of consumer App IDs, business tenants or MCP clients. Verify actual
callbacks and deployed origins before enabling the client.

## Required evidence before cutover

<a id="rule-rollout"></a>

<!-- rule:rollout -->
Record the exact revision, resolved packages, tier and scope of each check. Deployed TEST verifies notification trigger/handoff only, with no email/code retrieval, redemption, receipt or login completion. Full code verification and service-owned consumer outcomes belong to isolated synthetic tests. Separate local behavior, live grants and delivery readiness. Use read-only production checks. Historical results apply only to the recorded release.
<!-- /rule -->

**Current acceptance scope (owner decisions, 1–2 January 2027 NZDT).**
Email-only positive acceptance remains the scope of this refactoring; new
password enrollment/reset and positive deployed username/password proof are
explicitly deferred under [#77](https://github.com/niobium-nz/Niobium.Identity/issues/77).
The [2 January trigger-only decision](https://github.com/niobium-nz/Niobium.Identity/issues/43#issuecomment-8296636122)
supersedes earlier deployed code inspection, redemption and independent
mailbox receipt. CI integration verifies one actual configured TEST request
through notification trigger/handoff, not delivery receipt or completed
login. Full owning code verification, assertion issuance and service-owned
consumer behavior (including registration, exchange, session and permission
outcomes) must pass isolated tests with in-memory mocks or captured synthetic
broker input. Coordinate the reviewed consumer/route/fixture migration and
preserve unrelated legitimate deployed checks. Existing-path email suites
alone cannot certify the new source or actual handoff.

### Identity and framework

1. Record the source revisions and resolved direct and transitive versions.
   Publish affected dependent packages in a breaking release. Test consumers
   against those packages. Preserve vulnerability auditing.
2. Verify CI, exhaustive independent code review and separate security
   review on every pushed head and changed integration comparison.
   Include repeated assertion validation with one key, host and client
   redirect settings and malformed exchange requests.
3. Verify the current reviewed typed TEST deployment and matching queue,
   sender and per-app template without sending during readiness. Then use
   the [one exact protected TEST request](../development/messaging-reuse.md#request-one-test-login-email-from-ci)
   and verify its notification trigger/handoff only. Never read/retrieve or
   redeem a deployed code, inspect the Login store or mailbox, or claim
   provider receipt or completed login. In isolated synthetic tests exercise
   actual owning code consumption, clearing, replay denial and resulting
   app-bound assertion, with captured or mocked broker data. Check production
   mail prerequisites separately without smoke sends.
4. Exercise two apps on one host, the same row GUID in both, an unlisted
   client, create-only retries and revocation across apps. Confirm the
   consumer never forwards a user credential to Profile. Verify matching
   signing material and isolation of cached resources and credentials.
   Test the reviewed fresh-key configuration and its sign-in consequences
   with synthetic fixtures, not an ongoing rotation procedure or migration
   of existing rows.

### Invoicing and client acceptance

1. Verify registered clients, callbacks, PKCE, protected login transaction,
   one-time codes, concurrent redemption, scopes, resource binding, business
   ownership and issuer metadata. A read token must fail on draft writes.
2. In isolated registered-client tests verify first enrollment, returning
   sign-in and denial of another biller's data using the real local owning
   and service-owned login/registration/exchange boundaries with synthetic
   captured or mocked inputs. No deployed code redemption is part of CI.
   Preserve Entra workload authentication, the Profile API resource and
   Azure deployment identity independently of interactive sign-in.
3. For the coordinated Portal scenario, serve the actual Release browser
   artifact locally with matching isolated synthetic/intercepted service
   fixtures and a synthetic biller. Test owned reads, remembered and
   nonremembered sessions and renewal. Record browser/build/API versions and
   distinguish simulated expiry from elapsed server-token expiry. Earlier
   deployed browser evidence is historical; no new deployed login, site or
   production Portal client activation is implied.

Record PR links, test results including skips, independent code and
security review receipts, formal current-head approval, deployed revisions
and tier-specific gaps. Native reviews are supplementary. Resolve any
findings under the [review policy](../pr-approval-handoff.md#current-head-review).

## Security test matrix

| Boundary | Cases to exercise |
| --- | --- |
| RFC 8693 parser/client | Wrong method/media type, duplicate or malformed parameters, wrong subject type, unsupported grant, invalid target, unauthorized client, redirects and unexpected response headers/body |
| Identity assertion | Wrong or multiple audience, wrong issuer/signature/algorithm, expired/not-yet-valid assertion, invalid subject/application claims, repeat validation with the same signing key |
| MCP authorization | Unknown client, callback mismatch, missing/plain PKCE, wrong verifier, expired/replayed code, concurrent redemption, tampered login transaction, mismatched issuer |
| Invoicing permissions | Cross-biller and cross-management-group access, wrong resource token, scope escalation, read-only draft-write attempt, old Entra end-user token after cutover |
| Profile trust | Wrong tenant/resource/caller, delegated token on workload-only path, unlisted client, disallowed operation, direct user in another app, inbound user-token forwarding, rollover and cache-isolation failures |

## Historical evidence

Each record describes the checks performed for the named revision. Recheck
the [deployment triggers](../pr-approval-handoff.md#deployment-triggers) and
consumer workflows for any later rollout.

<a id="signing-and-delivered-code-configuration-31-december-2026"></a>

## Signing and delivered-code configuration · 31 December 2026

The owner approved independent fresh signing material for each tier and the
same encrypted RSA private-key/passphrase and ordinary public-key
configuration shape in TEST and PROD. The [key impact handoff](../development/key-cutover-impact.md)
requires neither previous-key continuity, rotation machinery nor existing-row
migration. This dated release qualified configuration and the existing
consumer path, not the held new login protocol.

| Evidence | Exact revision and result |
| --- | --- |
| Identity source and reviewed deployment | [PR #75](https://github.com/niobium-nz/Niobium.Identity/pull/75), [fresh formal approval](https://github.com/niobium-nz/Niobium.Identity/pull/75#pullrequestreview-6569326083), merge `796ed51a676b051c80bae7268b777487b3265b75`. [Native verification](https://github.com/niobium-nz/Niobium.Identity/actions/runs/52871458058) and PR TEST passed. [Reviewed main deployment, attempt 2](https://github.com/niobium-nz/Niobium.Identity/actions/runs/52886813572/attempts/2): TEST and PROD publication and Notification sender assignment passed. |
| Invoicing actual TEST | [Deployment 52877462645](https://github.com/niobium-nz/Niobium.Invoicing/actions/runs/52877462645), exact candidate `92b74e7a29977108f5bd7349d05b15fee19602b5`: candidate and independent main `6041b35a94384bb2188c74906f1fd3b59f67b300` suites each passed 143/143 (0 failures or skips), and protected Test deployment verified status succeeded. Those historical suites obtained a fresh synthetic email proof using the former path; do not repeat that deployed procedure. |
| Invoicing reviewed production | [PR #196](https://github.com/niobium-nz/Niobium.Invoicing/pull/196), [formal approval](https://github.com/niobium-nz/Niobium.Invoicing/pull/196#pullrequestreview-6569319576), squash merge `a936e3479476f553fab318302412f002d9ddbad9`. [PROD publish and the five designated read-only checks](https://github.com/niobium-nz/Niobium.Invoicing/actions/runs/52892797035) succeeded. |
| Current reviewed-main read-only cross-service diagnostic | [TEST 52892878284](https://github.com/niobium-nz/Niobium.Invoicing/actions/runs/52892878284) and [PROD 52893603452](https://github.com/niobium-nz/Niobium.Invoicing/actions/runs/52893603452) both passed on reviewed diagnostic main `a936e3479476f553fab318302412f002d9ddbad9`, observing TEST candidate `92b74e7a` and production `a936e347`. Both reported matching direct public verifier/issuer and resolved Identity Key Vault references. The PROD check also passed the selected Notification sender and existing EmailVerification template. |

The [initial PROD attempt](https://github.com/niobium-nz/Niobium.Identity/actions/runs/52886813572/attempts/1)
stopped after provisioning, before the first managed vault write, because
the upstream Function App module retained the obsolete delivered-code
setting. A failed deployment cannot establish the absence of setting changes.
The operator followed the [documented initial-cutover procedure](../email-registration.md#delivered-code-key-migration)
and retired only that Function binding. The unchanged reviewed retry
succeeded. The old Invoicing diagnostic separately expected a TEST-only
public-key vault reference; #196 removed that obsolete distinction,
required both private-key and passphrase references in each tier, and
checked equal direct public verifiers. Each corrected live diagnostic runs
from reviewed main. The release order was Identity first, then the
reviewed Invoicing consumer; source hashes and the exact candidate
deployment were rechecked before merge.

**Limits.** No production sign-in, real production message, inspection of
protected key values or existing-data migration was used for this check.
Readiness metadata does not prove the actual PROD token caller when its
managed identity selector is absent, the version used by every running
worker, or successful interactive PROD authentication. Both native TEST
suites verified the existing email proof, not a positive deployed
synthetic username/password login. The deployment-configuration scope of
[#34](https://github.com/niobium-nz/Niobium.Identity/issues/34) is complete.
No supported fresh password provisioning/reset path has been established;
the owner subsequently deferred that capability and positive deployed
password proof under [#77](https://github.com/niobium-nz/Niobium.Identity/issues/77).
Email-only acceptance is the current scope, not a successful password
test. The separate [#49 TOTP configuration migration](https://github.com/niobium-nz/Niobium.Identity/issues/49)
is complete. [#43](https://github.com/niobium-nz/Niobium.Identity/issues/43)
and [#45](https://github.com/niobium-nz/Niobium.Identity/issues/45)–[#48](https://github.com/niobium-nz/Niobium.Identity/issues/48)
required further coordinated consumer/route work. The formerly required
independent TEST inbox receipt has been superseded by the 2 January
trigger-only decision; current acceptance is defined above, with full
isolated lifecycle coverage. This dated evidence does not authorize
additional credential changes or certify later releases.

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

Before customer launch the owner accepted a coordinated breaking change
without parallel operation of the old sign-in. This diagram records the
original dependencies. A documentation merge alone cannot establish
package availability or completion of a runtime migration.

## Test and delivery status

The framework PR resolved the RSA validation and redirect findings and passed 51 platform tests. The main Publish run released 37 framework packages at 5.0.0 from `15f1f77b19f4880993d32459e706adbaa0ca22cc`. [Framework PR #10](https://github.com/niobium-nz/Niobium/pull/10) · [Publish run](https://github.com/niobium-nz/Niobium/actions/runs/48729157829)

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

## Shared exchange repair (24 December 2026)

The consumer repair replaced the duplicate application-token handler and
incompatible Portal client. The standalone Identity issuer, `/auth` assertion
and Profile workload behavior remained unchanged.

```mermaid
flowchart TD
    F["Publish reusable Framework 5.0.120"]
    S["Stage reviewed main TEST verifier for both exact signed token formats"]
    P["Portal local Release adopts published shared Channel/Blazor"]
    V["Invoicing consumes shared middleware and retires duplicate code"]
    T["Candidate and reviewed-main deployed TEST suites and local browser"]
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
token lifetime. MCP requires its own scope grant.

**Recorded verification**

- [Framework #21 release record](https://github.com/niobium-nz/Niobium/issues/21#issuecomment-8010046239) confirms that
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
  the local artifact to loopback and HTTP requests to exact TEST targets.
  No public Portal hosting or production registration was performed.
- [Invoicing #118](https://github.com/niobium-nz/Niobium.Invoicing/pull/118)
  staged only the trusted TEST signed-token verifier. Exact candidate and
  independently reviewed-main integration suites both passed 86/86 with no
  skips in [51438033833](https://github.com/niobium-nz/Niobium.Invoicing/actions/runs/51438033833).
  Its normal [production read-only run](https://github.com/niobium-nz/Niobium.Invoicing/actions/runs/51447586430)
  succeeded on merge `e222ae4`. This did not replace the service handler.
- Portal #2 merged as `420440a51c27e69fb7cdacc95d0bb0e4f5a726e8`,
  with [main build-only verification 51447853582](https://github.com/niobium-nz/Niobium.Invoicing.Portal/actions/runs/51447853582).
  The actual shared Invoicing TEST candidate `3bc5ffe9fd8dd874bd8c644d500828724da39a54`
  ran [51447637729](https://github.com/niobium-nz/Niobium.Invoicing/actions/runs/51447637729). The
  publisher and all 397 Core / 363 Integration local hosted tests passed.
  The [actual candidate deployed TEST suite](https://github.com/niobium-nz/Niobium.Invoicing/actions/runs/51447637729/job/158986391617)
  passed all 86 tests with zero failures or skips, including the new
  shared signed marker, standard claims, expected personalized Table
  entitlements and real own/foreign resource signature verification.
  The [independent trusted deployed suite](https://github.com/niobium-nz/Niobium.Invoicing/actions/runs/51447637729/job/158996945395),
  pinned to reviewed staging main `e222ae4`, also passed 86/86 with zero
  failures or skips. The candidate workflow completed successfully.
  The [repeat of the actual local Release browser against the shared server](https://github.com/niobium-nz/Niobium.Invoicing/issues/109#issuecomment-8010721372)
  verified the exact candidate before and after the test, synthetic challenge and
  verified assertion, registration-required then successful token exchange,
  remembered renewal and clean returning same-biller sign-in, five real
  resource signatures and corresponding own-partition table reads across
  both journeys, and no nonempty credentials retained for the nonremembered
  one. These are the browser-observed operations. Deployed test suites
  separately verified signed token contents and cross-owner denial. No
  elapsed-server-expiry claim, production test account or hosting was created.
- [Invoicing #109](https://github.com/niobium-nz/Niobium.Invoicing/issues/109#issuecomment-8012062519)
  completed after [protected PR #119](https://github.com/niobium-nz/Niobium.Invoicing/pull/119)
  merged at `51b60a37295a87505c4002063db8b1a51f783789` (tree identical to
  tested candidate, both native reviews completed and exact 5he11 approval).
  The normal [production deployment and read-only smoke 51456959659](https://github.com/niobium-nz/Niobium.Invoicing/actions/runs/51456959659)
  succeeded. Independent public production health returned ready on that
  exact merged commit. The [actual Contracts publication](https://github.com/niobium-nz/Niobium.Invoicing/actions/runs/51456959595)
  released [Niobium.Invoicing.Contracts 2.0.118](https://www.nuget.org/packages/Niobium.Invoicing.Contracts/2.0.118).
  Public download, repository signature and nuspec metadata matched the
  merge and Niobium.Profile 5.0.120. The previously tested Portal used
  Contracts 2.0.113 with the resolved shared Framework 5.0.120 graph. The
  Contracts change aligned dependencies and preserved the DTO and wire format.
  The browser result applies only to TEST. No production registration,
  business data mutation or scope expansion was performed.
