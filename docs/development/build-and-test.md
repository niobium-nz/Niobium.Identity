# Build and test Niobium.Identity

**Coordinated source candidate, not deployed.** The current candidate registers the typed app-scoped POST, the shared ordinary Notification broker and the existing Profile routes. The legacy deployed evidence below refers to immutable historical source. The owner-approved [trigger-only acceptance](https://github.com/niobium-nz/Niobium.Identity/issues/43#issuecomment-8296636122) retires deployed code inspection/redemption, with full isolated verification tests. Package/fixture and protected rollout are separately required; no actual new route or provider receipt is claimed.

Use the [solution](../../Niobium.Identity.API.slnx), [SDK selection](../../global.json)
and [project inventory](project-inventory.md) for the current package graph.

## Follow a request

The [Functions worker](../../src/Niobium.Identity.API.Server/Program.cs)
calls [AddIdentityAPI and UseIdentityAPI](../../src/Niobium.Identity.API.Server/DependencyModule.cs).
It wires the standard Functions middleware, Core and the selected email
delivery adapter. Module registration is scoped to each builder. The
[composition tests](../../src/Niobium.Identity.API.Core.Tests/EmailDeliveryCompositionTests.cs)
build and dispose the Functions host in isolated processes with fictional
settings under an unfamiliar site name. They check the real Table factory,
separate SDK clients for reads and single-attempt mutations, middleware and
the legacy packaged sender without sending data. Both existing modes work
without Notification queue settings. A third process explicitly adds the
[app login composition](messaging-reuse.md#app-login-registration) to
check ordinary Functions configuration and dependency resolution. The
[typed repository tests](../../src/Niobium.Identity.API.Core.Tests/RepositoryFailureAdoptionTests.cs)
exercise the shared failure boundary. Follow the
[caller inventory](repository-contracts.md#active-caller-preparation-before-semantic-mode-adoption)
when adding a handler.

| Boundary | Inspect | Preserve |
| --- | --- | --- |
| Login | [Contracts](../../src/Niobium.Identity.API.Abstractions/ILoginRequestHandler.cs), [Core registration](../../src/Niobium.Identity.API.Core/DependencyModule.cs), [authenticator](../../src/Niobium.Identity.API.Core/Authenticator.cs) | Exactly one handler per supported credential. Test both password and email. Abstract provider tests alone cannot establish an enabled login method. |
| Storage | [Table configuration](../identity-profile-environments.md#runtime-settings-and-packaged-delivery), [model contracts](../model-contracts.md), [Profile repository](../../src/Niobium.Identity.API.Core/ProfileRepository.cs) | Validate the data endpoint and client settings at startup. Use the existing adapters and exact keys. Check [repository and failure contracts](repository-contracts.md) before changing persistence. |
| HTTP | [Host settings](../../src/Niobium.Identity.API.Server/host.json), [Profile](../../src/Niobium.Identity.API.Server/Profile.cs), [email challenges](https://github.com/niobium-nz/Niobium.Identity/blob/04e9f0ec40531630882e95dc320708cbb774e8ce/src/Niobium.Identity.API.Server/EmailChallenges.cs) | The route prefix is empty. Review each anonymous trigger's own input and authorization checks. Verify status, headers and persistence together. |

## Reproduce verification locally

<a id="rule-build"></a>

<!-- rule:build -->
Use .NET 10 and Microsoft.Testing.Platform. Restore published packages with auditing, build Release and run Python and Core checks. Set IDENTITY_AZURITE=true with loopback Table storage for integration cases. Report skips and distinguish local results from deployment evidence.
<!-- /rule -->

Use the .NET 10 SDK, Python 3.10 or newer, Bash, PowerShell (`pwsh`) and
a disposable Azurite Table service on loopback port 10002. Without `pwsh`,
the [Profile settings test](../../scripts/test_profile_grants.py) and
the [vault hook cases](../../scripts/test_deployment_settings.py) skip.
Run the commands from the repository root. The [verify workflow](../../.github/workflows/verify.yml)
uses Azurite 3.35.0. If Docker is available, start a temporary instance in
a separate terminal and stop it with Ctrl+C after testing.

```sh
docker run --rm -p 127.0.0.1:10002:10002 mcr.microsoft.com/azure-storage/azurite:3.35.0
```

```sh
python3 -m unittest discover -s scripts -p 'test_*.py'
dotnet restore Niobium.Identity.API.slnx --nologo
dotnet build Niobium.Identity.API.slnx --configuration Release --no-restore --nologo
IDENTITY_AZURITE=true dotnet run --project src/Niobium.Identity.API.Core.Tests --configuration Release --no-build -- --report-trx --results-directory artifacts/identity-tests
git diff --check
```

The [typed email](../../src/Niobium.Identity.API.Core.Tests/InteractiveAppLoginTests.cs)
and [Profile](../../src/Niobium.Identity.API.Core.Tests/ProfileEndpointTests.cs)
storage cases use local development storage and disposable tables. Without
`IDENTITY_AZURITE=true` these cases can be inconclusive. Inspect the results
for skips. Report build, tests and any gaps separately. The local v2 [azd prepackage hook](../../azure.yaml) runs the solution tests without setting this flag; it no longer projects a tier-specific descriptor. The [PR checks](../pr-approval-handoff.md)
include the full verify job.

## Selected package verification - #38

Under [the approved #38 startup/package design](https://github.com/niobium-nz/Niobium.Identity/issues/38#issuecomment-8143557478),
inspect the artifact actually selected for deployment. The
[Server project](../../src/Niobium.Identity.API.Server/Niobium.Identity.API.Server.csproj)
publishes with the .NET SDK alone. The [PR verification job](../../.github/workflows/verify.yml)
runs a clean Release publish without deployment settings, then checks the generated
assembly, worker index, root prefix and three exact HTTP trigger contracts. To reproduce it, publish the server project into a new directory and run `python3 scripts/verify_identity_publish.py --unconfigured-publish <directory>`. This unconfigured check rejects a retired descriptor or alias at the publish root; the selected ZIP check rejects them at any member path. Neither the directory check nor local SDK output starts a Functions host, sends a message or qualifies a native deployment.

The [Azure workflow](../../.github/workflows/azure-deploy.yml) has used a separate exact selected ZIP in each tier since #56. In the local v2 candidate, prepackage runs solution tests; predeploy checks ordinary effective Table/Notification workload and resources. [Package evidence](../../scripts/identity_selected_package.py) uses explicit v2 context, verifies the same selected ZIP at every phase and rejects a retired descriptor or legacy mode. Keep all deployment, review and consumer gates mandatory. Historical release evidence below describes the then-current v1 targets, not the local v2 candidate. The local source candidate also removes the inactive legacy Core writer; coordinated protected consumer acceptance remains required before declaring the full cutover. The reviewed owning Identity deployment and trigger-only handoff precede that consumer acceptance in the staged prelaunch sequence.

The historical #53 merged-main [native TEST packaging evidence](https://github.com/niobium-nz/Niobium.Identity/actions/runs/52360544298)
records successful installation using `Azure/setup-azd@v2` with `latest`.
The explicit package command published and compressed the .NET service;
the subsequent deploy command reported a second .NET publish and second
compression before uploading. In the native TEST job 161951075259 this
occurred at 18:42:43/18:43:04 and 18:43:34/18:43:39 UTC respectively on
28 December 2026. This is an observed second packaging phase, not proof
of either ZIP's identity or a missing Publish check. The logged setup
action build version is not the installed CLI semantic version. The
actual historical installed azd version, either ZIP path/hash/layout and
the upload's exact source file remain unverified.

### Actual #54 normal main release

The owner-approved [main release](https://github.com/niobium-nz/Niobium.Identity/actions/runs/52409464985)
at exact merged main `e5d89c3bb01d124d621269afd73fd2729f54ad7b`
completed with both TEST and PROD jobs successful on attempt 1. In TEST,
actual job 162117617483 verified the 1.41.0 build and flags, observed one
.NET publish/compression and one upload, and selected a 12,745,543-byte
ZIP SHA256 `5bd966a193a280fe3906eb385b5fd151c2855df4fefa989076d4c27f3e3b4177`.
The workflow checkpoint and post-command complete confirmed the same
package and selection receipt
`5dcca6260109b04553b60c4fb1ae87ecbf04c28708489e5393afcf8a0baca21f`.
Exact complete code requires positive matching prior ordered project/service
records; their separate raw stdout/marker files were not collected.
No provider-side package digest is asserted. TEST route readiness passed
without issuing a code.

PROD job 162117616918 used the existing legacy route, actually reporting
a second .NET publish and compression during deploy before its one
successful upload. No selected PROD package receipt is claimed. Both tiers
used ordinary inherited provisioning, verified configured Profile clients
and permissions and resolved the existing email verification key; PROD
also verified the directly scoped Notification sender assignment. The
native azd target-scope role-assignment permissions warning occurred in
both tiers. Successful provisioning and these specific checks are not
an independent complete effective-grant audit or evidence of actual email
delivery. Existing Server.csproj mandatory Python/descriptor checks,
service prepackage tests, project predeploy checks, and provisioning
detector remain. This release establishes TEST selected-artifact
qualification and ordinary deployed success only, not environment-neutral
cross-tier package reuse, whole-host semantic adoption, broader credential
or authority migration, or removal of the existing mandatory checks.

### Actual #55 normal main release

The independently reviewed [main release 52419067777](https://github.com/niobium-nz/Niobium.Identity/actions/runs/52419067777)
on then-current main `52089d84c60426e39d77cf5a4bfd9c55501bfd3a` succeeded
in both TEST and PROD on its first attempt. It delivered the unregistered
lifecycle groundwork without changing active login, authority, semantic
mode or the deployment workflow. Both tiers explicitly skipped
infrastructure provision (no forced provision or workflow/infra change),
verified the existing trusted Profile permissions and resolved email
verification key. This differs from #54's inherited provisioning.

TEST job 162150076803 positively qualified the existing selected route:
same installed official 1.41.0 build/flags, one .NET publish/compression,
one upload and a 12,858,430-byte selected ZIP SHA256
`348d7a215b0859ff5b4e301c740df239e22d692f1d90a120e1d442f67ddd849a`.
The workflow-predeploy and complete receipts match selection
`a62bb4aece7b4347b9dcaee94bcf57abfa68c547e97d741ba2af6a6addf3d38c`.
The complete implementation requires matching prior ordered project/service
records; no separate raw hook marker/stdout or provider-side digest is
asserted. TEST no-code route readiness passed.

PROD job 162150076077 retained its ordinary legacy package/deploy path,
including the second publish/compression before one upload; the existing
direct Notification sender assignment check passed. No corresponding
native selected PROD ZIP, actual email delivery or broader authority
acceptance is asserted for #55. Its unchanged workflow still used the
legacy PROD route; #56 separately delivered the both-tier change below.

### Actual #56 both-tier selected-package release

The approved [#56 PR](https://github.com/niobium-nz/Niobium.Identity/pull/56)
merged as `8a298722bf1b92374adb0e6fd494d70de78c6474`.
The [normal main Azure release 52422471514](https://github.com/niobium-nz/Niobium.Identity/actions/runs/52422471514)
succeeded in both tiers on attempt 1 on 29 December 2026 (UTC).
Each job verified the installed 1.41.0 executable and flags, performed one
.NET publish/compression and one upload, and recorded the same selected
artifact and selection receipt at selection, workflow-predeploy and complete.

| Tier | Native job | ZIP bytes | ZIP SHA256 | Selection receipt SHA256 |
| --- | --- | ---: | --- | --- |
| TEST | 162161557045 | 12858448 | `6d2bf84ffff91ab24f8b2838afd62830f063607cba87790e1182e0e6c599d6ac` | `0f3e6e507d660309aeac8a2dcb5b890709f88f622e63892e12be5676deede0b7` |
| PROD | 162161557577 | 12858456 | `6965fc07709455ebc28ecfbb6a6e7ae96a867645dc791eb0c97eee96505fd932` | `6952a5ca404fe5fb2fc6be98be84fb372e6b6f2661954053485f0886e4a690f2` |

The workflow change triggered normal inherited provisioning in both tiers;
the logged target-scope role-assignment permission warning remained. The
existing configured Profile permission and key-readiness checks passed, as
did the TEST no-code readiness and PROD sender assignment checks. No actual
email delivery or complete effective-grant audit is asserted. Source,
run/attempt, tier and receipt are separately bound in both jobs. Successful
completion requires positive matching ordered project/service hook records
in the current helper; the separate raw hook files and stdout were not
collected here. No provider-side ZIP digest is asserted.

### Actual subsequent releases through #59

Later ordinary main Azure releases after [#57](https://github.com/niobium-nz/Niobium.Identity/actions/runs/52485980368)
and [#58](https://github.com/niobium-nz/Niobium.Identity/actions/runs/52495385851)
also completed TEST and PROD successfully on attempt 1. At the audited
[#59 main release 52509004495](https://github.com/niobium-nz/Niobium.Identity/actions/runs/52509004495),
source `0f5657264a4900fbae5ffc5a5df6160178d70f5d`, both native jobs
succeeded on attempt 1 without provisioning. Each recorded one package,
one publish/compression and one upload, with matching selection,
workflow-predeploy and complete receipts:

| Tier | Native job | ZIP bytes | ZIP SHA256 | Selection receipt SHA256 |
| --- | --- | ---: | --- | --- |
| TEST | 162449683596 | 12927431 | `615d5cbcbefd9515fc5393670eb2b58a9d08b5032604b88241fcffc03322a054` | `fe137d12afb6e6fbe8e54428660cc2092fa86f787aa406c52cab7ce7e252113a` |
| PROD | 162449683044 | 12927439 | `1d64403202724ddaa5829c61a9342fe1044fd849185f11de7c48b202379e0506` | `fbeead16fa63c74d3d8d183105c0ab2b49c317dc4a72bd754283eb9a14dca0fa` |

The normal existing configured Profile permissions, key resolution and
tier-specific readiness checks passed. The package and selection receipts
are separate for the two tiers; the evidence is not that one artifact is
environment-neutral or that either provider attested the uploaded digest.
These native checkpoints are packaging/ordinary release evidence, not
positive proof of changed credentials, login, authority or repository
failure-reporting mode. They do not accept runtime startup retirement
or removal of mandatory Python validation.

The [official azd command reference](https://learn.microsoft.com/en-us/azure/developer/azure-developer-cli/reference)
documents the named service argument, explicit package file output and
deploy from a selected zipped package. The [hook contract](https://learn.microsoft.com/en-us/azure/developer/azure-developer-cli/azd-extensibility)
and [schema](https://learn.microsoft.com/en-us/azure/developer/azure-developer-cli/azd-schema)
distinguish project command hooks and service lifecycle hooks.
The official [CLI 1.41.0 release source](https://github.com/Azure/azure-dev/releases/tag/azure-dev-cli_1.41.0)
(20a390287411ee0d807f006915abce1cbe540e6f) is a reference, not evidence
of the installed historical CLI. Its
[package command](https://github.com/Azure/azure-dev/blob/20a390287411ee0d807f006915abce1cbe540e6f/cli/azd/cmd/package.go#L258-L268)
supports a service-specific `.zip` output. Its
[service manager](https://github.com/Azure/azure-dev/blob/20a390287411ee0d807f006915abce1cbe540e6f/cli/azd/pkg/project/service_manager.go#L415-L516)
moves the completed file to that location **after** the package event;
a service postpackage hook alone does not prove the exported output file.
The reviewed [deploy graph](https://github.com/Azure/azure-dev/blob/20a390287411ee0d807f006915abce1cbe540e6f/cli/azd/internal/cmd/service_graph.go#L404-L439)
uses the supplied package artifact without invoking the packager.
The [Function target](https://github.com/Azure/azure-dev/blob/20a390287411ee0d807f006915abce1cbe540e6f/cli/azd/pkg/project/service_target_functionapp.go#L327-L405)
opens that local archive for normal ZIP deployment. This source and the
documented flags support the single-artifact workflow per job; #54
established the actual installed executable and selected route in TEST,
and #56 separately qualified the corresponding route in PROD. Each exact
new native comparison must independently qualify the installed flags, hook
order and outcome.

The local v2 source candidate [publish verifier](../../scripts/verify_identity_publish.py) retains bounded worker, host and assembly checks and requires the exact closed three HTTP triggers. It rejects the retired delivery descriptor and aliases. The SDK directory-only check remains unconfigured metadata evidence, not deployment proof. The explicit v2 mode accepts one selected ZIP and the SHA256 recorded at selection; the old v1 descriptor-dependent interface is not a fallback.

```text
python3 scripts/verify_identity_publish.py --package-v2-with-marker <selected-zip> <expected-sha256> <independently-expected-marker>
```

It uses ordinary held regular files, nonblocking open on POSIX and
before/after file identity checks, and verifies the complete digest before
and after metadata inspection, no retired descriptor, an indexed nonempty assembly (assembly content is not decoded),
and bounded host/worker/function metadata. The conservative indexed ZIP contract rejects ambiguous or duplicate
paths, special/encrypted entries, unsupported archive forms, unexpected
layout or retired descriptor, and mismatched or malformed manifests. It
checks the local-record layout, including ordinary streaming descriptors,
and requires the stdlib directory start to agree with the exact prechecked
central offset. The three inspected metadata entries must be
exact complete stored or DEFLATE streams, with matching expanded size and
CRC; it does not extract or invoke the assembly, contact a host or decode
unrelated payloads. Its fixed input bounds (512 MiB archive, 1 GiB indexed
expanded size, 8 MiB central directory, 10,000 entries, 512 UTF-8 bytes per
path, 255 per component and 16 components, 64 KiB metadata, and at most twice that limit for
the compressed bytes of each inspected entry) are verifier limits. They and the ordinary
ZIP layout must be qualified against the actual selected native package;
there is no claim that a historical artifact has this exact size or shape.
The digest is evidence of the same inspected bytes, not a code signature,
all-content security scan, host indexing, or provider/deployment acceptance.

The [invented selected archive tests](../../scripts/test_selected_identity_package.py),
[metadata tests](../../scripts/test_functions_metadata.py) and
[existing directory tests](../../scripts/test_verify_identity_publish.py)
exercise ordinary and streaming synthetic ZIPs, exact digest and retired-descriptor rejection, missing/malformed routes, bounded inputs, file/path ambiguity,
and fixed refusal/receipt output. They perform no actual deployment or
provider operation.

The separate, local build-only qualification of unchanged then-current source
`b4b80779c963bdb65c7f06ab43a8b95b529a88c0` used SDK 10.0.405,
41 exact native build-input blobs, an invented non-secret projection and
the normal then-current Publish target. The then-current mandatory Python check and
the held corrected directory check both passed the actual generated four
required HTTP trigger entries, host and worker metadata and identical
119-byte descriptor with mode 0644. The ordinary local output has 96
files (26,967,698 bytes); it was not run and no ZIP was made from it.
The actual resolved four-project graph, including the Worker SDK's
generated extension project, used 378 independently signature-verified
public package archives (repository trust required, offline revocation);
selected dependency assets matched the archives. This establishes
compatibility with actual local generated metadata, not the historical
or next selected native package.

### Local A4a immutable release marker (not deployed)

The reviewed candidate embeds an opaque source/run/attempt/tier/service
marker in the exact selected Server package. It is not a credential,
authorization assertion or package attestation by itself. Both ordinary
tiers use the same optional non-authentication response header. Hosted
selected packages require the expected exact root marker, with missing,
changed, nested or alias copies refused; ordinary unconfigured developer
publishes remain unqualified and contain no marker. A complete TEST
package sequence and the existing address-free route and sender checks
must precede the bounded nonsecret deployment receipt export in the
same held source/ZIP workflow; no recipient or private context uploaded.
The separate native handoff reader and same-revision response check are
still local A4b work; do not deploy or request a notification on this
incremental source alone.

### Current corresponding both-tier selected-package qualification

1. In the existing reviewed Publish job, record the actual installed
   executable identity before read-only version and help probes; require
   the official Linux AMD64 1.41.0 stable build, its full build commit
   `d277f37ccfe19749cae4b21bd72fc0fbf19c4f5c` and exact executable
   SHA256 `47280b59b6d3b34436f42b426ab1001e65244cca216be3f48248fba2013310ce`.
   The first feature TEST [run 52403970826](https://github.com/niobium-nz/Niobium.Identity/actions/runs/52403970826)
   correctly refused the earlier mistaken release-tag-as-build-ID
   assumption after ordinary Azure/azd login, before any package,
   provision or deploy command. The official
   [1.41.0 release](https://github.com/Azure/azure-dev/releases/tag/azure-dev-cli_1.41.0)
   tag `20a390287411ee0d807f006915abce1cbe540e6f` is exactly one
   [unrelated extension-only commit](https://github.com/Azure/azure-dev/compare/d277f37ccfe19749cae4b21bd72fc0fbf19c4f5c...20a390287411ee0d807f006915abce1cbe540e6f)
   ahead of the actual 1.41.0 release preparation build ID; all nine
   reviewed version/package/deploy/service source blobs are identical.
   Independently verified the official Linux AMD64 archive's published
   21,381,568-byte SHA256
   `fe64f8862ddc63516ab4a85df13c9fcbead36bbf09acb239291915434a725d55`,
   then the indexed 68,620,588-byte executable member's SHA256 matched
   the actual runner exactly, without extraction or invocation. This
   is official published digest and identity evidence, not a separately
   verified binary signature. The setup action is unchanged.
   The preflight also requires positive named-service usage and typed
   flags in the actual executable's read-only help. Retain canonical
   path, SHA256 and file identity across every phase; refuse an unknown
   digest before version/help probing. Record only bounded canonical
   observed numeric semantic version, full commit and fixed channel;
   report prerelease/build suffix presence without its contents.
   Malformed/unparsed output is not emitted. Missing named usage or
   required flags reports a fixed category, never raw help or environment.
   Refuse other installed releases, flags or drift before packaging;
   do not infer the installed version from setup or substitute a tool.
   Both first Verify runs (52403916009 and 52403970845) ran 98 Python
   tests with three pre-existing source-shape assertions incompatible
   with the new explicit shell case and multiline hook. Retain their
   behavioral checks on both branches and execute the actual mocked
   projection/resource fixtures. The corrected #54 Verify passed 99
   Python and 165 Core tests in both native Verify runs; its actual TEST
   and historical merged-main TEST/PROD results are recorded above.
   #56 subsequently qualified the corresponding PROD route using its own
   native evidence; do not extrapolate from the TEST runner to another
   job or release.
2. The current service is `niobiumidentity` (non-container Function).
   Create one fresh private per-run/attempt directory and choose one
   ordinary, absent absolute path ending in `.zip`. The intended
   documented selection is `azd package niobiumidentity --output-path <explicit-zip> --no-prompt`.
   Preserve the service prepackage solution tests. The candidate is descriptor-free. Require the exact newly created file, not a glob, staging directory, postpackage temporary path or second publish. Bind size, ordinary file identity and SHA256 to the source, service, job, tier, run, attempt and explicit v2 contract. Check the exact same selected bytes at every phase. Keep deployment-owned resource/workload verification independent and mandatory before upload. Retain fixed receipt metadata, not the raw deployment package.
3. Preserve the existing package-before-provision ordering, optional
   provisioning decision, grant reconciliation/verification, current
   registration readiness checks and project predeploy ordinary workload and
   resource verification. The current **Detect infra changes** steps for
   both TEST and PROD explicitly include the Azure workflow path, so
   #56 workflow change selected the existing provisioning and grant
   reconciliation branch in both normal jobs. Preserve that detector and
   all existing readiness/authorization gates. The #54 and #55 normal
   PROD releases used legacy packaging; #56's corresponding selected PROD
   route had a separate exact normal release-impact decision. TEST
   package qualification alone is not consent for a changed PROD operation. If the current
   selected bytes or configured workload no longer match after the existing checks,
   refuse this candidate rather than silently rebuilding or renewing
   the selected artifact.
4. The intended ordinary consumption is
   `azd deploy niobiumidentity --from-package <same-explicit-zip> --no-prompt`.
   The reviewed workflow enforces explicit package-evidence mode for
   that invocation with the exact private path and digests bound by the
   [current evidence helper](../../scripts/identity_selected_package.py).
   Its workflow gate, existing project predeploy commands followed by
   a project evidence gate, and service predeploy gate require positive
   same-run/source/attempt/job/tier records in that exact order.
   TEST requires `test-v2-required`, its test environment and job; PROD
   requires `prod-v2-required`, its prod environment and job and an exact
   main ref. The same shared shell has one named package/deploy route
   for each of these modes and no legacy fallback. Neither context can
   be relabelled as the other, even with identical selected bytes or
   checkout. The private checkout marker and GitHub run-context check
   prevent an unexpectedly dropped hook mode from silently taking the
   unqualified developer path. Only direct local developer hooks
   without the marker, selected state or GitHub run context remain
   unqualified. Confirm the installed CLI actually invokes
   both hook scopes and records in order. An observed refusal at a
   pre-upload gate blocks that gate; if the installed CLI unexpectedly
   skips a hook, the missing positive record may be detected only by
   the post-command check after an upload has already occurred. That
   refuses qualification, not proof of no deployment effect. Read the
   actual native terminal/effect evidence before any further action;
   do not retry, rebuild or use an implicit fallback.
   Require native fixed receipts for the successful first package,
   existing checks, final same artifact and independent ordinary workload verification, absence
   of a second packaging phase, successful normal ZIP upload and post-command same file
   identity/digest. The CLI opens the file by path, not the verifier's
   held file handle: private per-job custody, no intervening writer,
   before/after identity checks and actual native hook qualification
   are necessary. Do not claim continuous adversarial exclusion,
   provider-side ZIP digest attestation, or acceptance from local SHA
   alone.
5. If the installed flags, exported file, ordinary ZIP shape, bounded
   metadata, hook ordering, custody or native outcome fail, retain the
   refusal and diagnose the actual evidence; do not use an implicit
   package/deploy fallback. Independently qualify both ordinary native
   selected-artifact paths for every new material comparison. The selected ZIP check now
   owns deployment validation. The local source candidate retires descriptor projection while preserving authorization and readiness. Its explicit v2 contract requires native exact per-tier evidence; identical source does not prove one reusable cross-tier artifact. Coordinate #36/#37/#43 with #45 consumer acceptance before publication.

The [evidence tests](../../scripts/test_identity_selected_package.py)
use only invented CLI output, files and package metadata. They exercise
exact phase ordering and tier/source/attempt binding, independent
v2-contract and retired-descriptor refusal, cross-tier refusal, missing/legacy/unknown
mode refusal and local developer context. The actual common Publish
shell is also evaluated with private inert command stubs for each
tier's provision/verify branch and preflight refusal: one named package,
one same-path deploy, existing grant/registration order and cleanup,
no implicit fallback. Neither these stubs nor the existing fictional
resource-binding tests invoke the actual azd or a provider. They
retain the source checks for mandatory project/service hooks. The prepared private state directory remains on the
ephemeral hosted runner; cleanup removes only the matching checkout
marker, not an arbitrary path or unrelated file. No raw package contents are uploaded.

Historically deployed #56 (v1) preserved the existing Server.csproj mandatory
Python check, service prepackage tests/projection, project predeploy
resource/descriptor checks, workflow-change provisioning detector,
registration/grant ordering and distinct TEST no-code and PROD sender
readiness. The historical evidence above establishes separate selected
ZIPs, installed CLI/flags and ordinary successful native releases in both
tiers. Do not infer provider-side digest attestation, actual email
delivery, effective per-instance runtime mode or broader credential and
authority acceptance. Those releases predate the startup and Publish changes above.
The separate local v2 candidate and the remaining consumer protected gate require independent current native acceptance; no v1 descriptor or reader can be used as fallback.

## Upgrade framework dependencies

Follow [reuse-first design review](agent-guidance.md#rule-reuse-design) and [repository contracts](repository-contracts.md) for consumer adoption; a newer guide is not evidence of a resolved package. Keep published PackageReferences and vulnerability auditing. Match each resolved
version to its source and inspect transitive dependencies before relying on
package behavior. For a changed protocol, verify the consumer separately in
[rollout checks](../authentication/rollout-and-acceptance.md). The
[December package record](../framework-package-upgrade-2026-12.md) shows the
evidence for that upgrade. Verify current results on the proposed head.
