# Build and test Niobium.Identity

Use the [solution](../../Niobium.Identity.API.slnx), [SDK selection](../../global.json)
and [project inventory](project-inventory.md) for the current package graph.

## Follow a request

The [Functions worker](../../src/Niobium.Identity.API.Server/Program.cs)
calls [AddIdentityAPI and UseIdentityAPI](../../src/Niobium.Identity.API.Server/DependencyModule.cs).
It wires the platform, Core and the selected email delivery adapter. Core and
server service registration retain the same host authority per builder;
repeated registration must match. The existing Functions middleware use flag
remains process-wide. Test multiple host registrations separately. The
[email composition tests](../../src/Niobium.Identity.API.Core.Tests/EmailDeliveryCompositionTests.cs)
also execute the real Functions startup builder in two fresh credential-free
fixture processes, with fictional matching selectors and a parsed descriptor;
they build and dispose the host without running an endpoint or sending data.
The fixture verifies the actual registered Table factory remains in legacy
mode and the shared Functions error adaptor is present. The independent
[typed repository fixtures](../../src/Niobium.Identity.API.Core.Tests/RepositoryFailureAdoptionTests.cs)
exercise the shared boundary without running a host or selecting a real
provider. See [the staged caller inventory](repository-contracts.md#active-caller-preparation-before-semantic-mode-adoption).

| Boundary | Inspect | Preserve |
| --- | --- | --- |
| Login | [Contracts](../../src/Niobium.Identity.API.Abstractions/ILoginRequestHandler.cs), [Core registration](../../src/Niobium.Identity.API.Core/DependencyModule.cs), [authenticator](../../src/Niobium.Identity.API.Core/Authenticator.cs) | Exactly one handler per supported credential. Test both password and email. Abstract provider tests alone cannot establish an enabled login method. |
| Storage | [Environment guard](../../src/Niobium.Identity.API.Core/ProfileEnvironmentBoundary.cs), [model contracts](../model-contracts.md), [Profile repository](../../src/Niobium.Identity.API.Core/ProfileRepository.cs) | Validate the Table route before repository registration. Use the existing adapters and exact keys. Check [repository and failure contracts](repository-contracts.md) before changing persistence. |
| HTTP | [Host settings](../../src/Niobium.Identity.API.Server/host.json), [Profile](../../src/Niobium.Identity.API.Server/Profile.cs), [email challenges](../../src/Niobium.Identity.API.Server/EmailChallenges.cs) | The route prefix is empty. Review each anonymous trigger's own input and authorization checks. Verify status, headers and persistence together. |

## Reproduce verification locally

<a id="rule-build"></a>

<!-- rule:build -->
Use .NET 10 and Microsoft.Testing.Platform. Restore published packages with auditing, build Release and run Python and Core checks. Set IDENTITY_AZURITE=true with loopback Table storage for integration cases. Report skips and distinguish local results from deployment evidence.
<!-- /rule -->

Use the .NET 10 SDK, Python 3.10 or newer, Bash, PowerShell (`pwsh`) and
a disposable Azurite Table service on loopback port 10002. Without `pwsh`,
the [settings projection test](../../scripts/test_profile_grants.py) skips.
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

The [email](../../src/Niobium.Identity.API.Core.Tests/EmailRegistrationTests.cs)
and [Profile](../../src/Niobium.Identity.API.Core.Tests/ProfileEndpointTests.cs)
storage cases use local development storage and disposable tables. Without
`IDENTITY_AZURITE=true` these cases can be inconclusive. Inspect the results
for skips. Report build, tests and any gaps separately. The [azd prepackage hook](../../azure.yaml)
projects the explicit delivery descriptor for the selected existing hosted tier
before running a solution test command without setting this flag. The [PR checks](../pr-approval-handoff.md)
include the full verify job.

## Selected package verification - #38

Under [the approved #38 startup/package design](https://github.com/niobium-nz/Niobium.Identity/issues/38#issuecomment-8143557478),
inspect the artifact actually selected for deployment, not a different
publish directory or a second build. The current
[Server project](../../src/Niobium.Identity.API.Server/Niobium.Identity.API.Server.csproj)
still validates the publish descriptor existence and hash and runs the
existing Python directory verifier at Publish. The
[ordinary Azure workflow](../../.github/workflows/azure-deploy.yml) on
current main after #54 and #55 uses the explicit selected ZIP path in TEST and the
legacy package/deploy sequence in PROD. Its [service hooks](../../azure.yaml)
still project the non-secret descriptor, execute tests and perform mandatory
deployment resource/descriptor checks. The proposed successor below extends
the explicit path to the separate PROD job while retaining all current
mandatory checks. It is held source only, not an active change.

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
on current main `52089d84c60426e39d77cf5a4bfd9c55501bfd3a` succeeded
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
acceptance is asserted. The proposed both-tier packaging change below is
still held and would change the current workflow, selecting the existing
provision/reconcile detector in a later normal main release.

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
documented flags support the proposed single-artifact workflow; TEST
has now established the actual installed executable and selected route.
The current proposed PROD route and each exact new native comparison must
independently qualify actual installed flags, hook order and outcome.

The current [publish verifier](../../scripts/verify_identity_publish.py)
retains the ordinary one-directory interface and all its current descriptor,
worker, host and assembly checks. The shared
[current function metadata validation](../../scripts/verify_functions_metadata.py)
checks the actual declared fields of all four existing required HTTP
triggers, rejecting competing case spellings of interpreted fields,
including case-equivalent required function names. Extra unrelated function
entries remain compatible; this is not a closed inventory of all routes or the future #45 route contract.

The explicit offline mode accepts one selected ZIP, the exact already
established non-secret projection file, and the package SHA256 recorded
at selection. For a local invented fixture only:

```text
python3 scripts/verify_identity_publish.py --package <selected-zip> <expected-projection-file> <expected-sha256>
```

It uses ordinary held regular files, nonblocking open on POSIX and
before/after file identity checks, and verifies the complete digest before
and after metadata inspection, the exact projection bytes and worker-readable
descriptor mode, an indexed nonempty assembly (assembly content is not decoded),
and bounded host/worker/function metadata. The conservative indexed ZIP contract rejects ambiguous or duplicate
paths, special/encrypted entries, unsupported archive forms, unexpected
layout/descriptor metadata, and mismatched or malformed manifests. It
checks the local-record layout, including ordinary streaming descriptors,
and requires the stdlib directory start to agree with the exact prechecked
central offset. The four inspected metadata/descriptor entries must be
exact complete stored or DEFLATE streams, with matching expanded size and
CRC; it does not extract or invoke the assembly, contact a host or decode
unrelated payloads. Its fixed input bounds (512 MiB archive, 1 GiB indexed
expanded size, 8 MiB central directory, 10,000 entries, 512 UTF-8 bytes per
path, 255 per component and 16 components, 64 KiB metadata, 1 KiB
non-secret descriptor, and at most twice those respective limits for
the compressed bytes of each inspected entry) are held verifier limits. They and the ordinary
ZIP layout must be qualified against the actual selected native package;
there is no claim that a historical artifact has this exact size or shape.
The digest is evidence of the same inspected bytes, not a code signature,
all-content security scan, host indexing, or provider/deployment acceptance.

The [invented selected archive tests](../../scripts/test_selected_identity_package.py),
[metadata tests](../../scripts/test_functions_metadata.py) and
[existing directory tests](../../scripts/test_verify_identity_publish.py)
exercise ordinary and streaming synthetic ZIPs, exact digest/descriptor
binding, missing/malformed routes, bounded inputs, file/path ambiguity,
and fixed refusal/receipt output. They perform no actual deployment or
provider operation.

The separate, local build-only qualification of unchanged current source
`b4b80779c963bdb65c7f06ab43a8b95b529a88c0` used SDK 10.0.405,
41 exact native build-input blobs, an invented non-secret projection and
the normal current Publish target. The current mandatory Python check and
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

### Held corresponding both-tier selected-package qualification (not active)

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
   and later merged-main TEST/PROD results are recorded above. The
   corresponding new PROD native selected-artifact gates remain
   outstanding; do not extrapolate from the TEST runner.
2. The current service is `niobiumidentity` (non-container Function).
   Create one fresh private per-run/attempt directory and choose one
   ordinary, absent absolute path ending in `.zip`. The intended
   documented selection is `azd package niobiumidentity --output-path <explicit-zip> --no-prompt`.
   Preserve the service prepackage projection and solution tests and
   the existing mandatory Server.csproj Publish check. When the package
   command returns successfully, require that exact newly created file,
   not a glob, staging directory, postpackage temporary path or second
   publish. Bind its size, ordinary file identity and SHA256 to the
   exact source revision, service, job, tier, run and attempt, and the
   SHA256 of the existing generated non-secret projection. Require its
   exact existing canonical stage field to match that tier at every
   selection/gate without duplicating the deployment-owned projection's
   full resource/workload schema. Run the selected-package verifier
   against that same physical file/projection/digest. Retain
   fixed receipt metadata, not descriptor contents or a raw deployment
   package.
3. Preserve the existing package-before-provision ordering, optional
   provisioning decision, grant reconciliation/verification, current
   registration readiness checks and project predeploy descriptor and
   resource verification. The current **Detect infra changes** steps for
   both TEST and PROD explicitly include the Azure workflow path, so
   this workflow change can select the existing provisioning and grant
   reconciliation branch in a normal release, including both tiers for
   this proposed workflow change. Preserve that detector and all
   existing readiness/authorization gates. The already approved #54
   normal PROD release used legacy packaging; this new selected PROD
   path requires its own exact normal release-impact decision. TEST
   package qualification is not consent for the changed PROD operation. If the current
   selected descriptor no longer matches after the existing checks,
   refuse this candidate rather than silently rebuilding or renewing
   the selected artifact.
4. The intended ordinary consumption is
   `azd deploy niobiumidentity --from-package <same-explicit-zip> --no-prompt`.
   The future reviewed workflow must enforce explicit package-evidence
   mode for that invocation: supply the exact private path and digests
   to the [held evidence helper](../../scripts/identity_selected_package.py).
   Its workflow gate, existing project predeploy commands followed by
   a project evidence gate, and service predeploy gate require positive
   same-run/source/attempt/job/tier records in that exact order.
   TEST requires `test-required`, its test environment and job; PROD
   requires `prod-required`, its prod environment and job and an exact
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
   existing checks, final same artifact/projection verification, absence
   of a second packaging phase, successful normal ZIP upload and post-command same file
   identity/digest. The CLI opens the file by path, not the verifier's
   retained descriptor: private per-job custody, no intervening writer,
   before/after identity checks and actual native hook qualification
   are necessary. Do not claim continuous adversarial exclusion,
   provider-side ZIP digest attestation, or acceptance from local SHA
   alone.
5. If the installed flags, exported file, ordinary ZIP shape, bounded
   metadata, hook ordering, custody or native outcome fail, retain the
   refusal and diagnose the actual evidence; do not use an implicit
   package/deploy fallback. Independently qualify both ordinary native
   selected-artifact paths before considering relocation of the existing
   Publish-time Python validation; the mandatory check stays in this
   source. Coordinate the descriptor/startup retirement and eventual
   environment-neutral artifact with #36/#37/#43 and route changes
   with #45, preserving existing authorization and readiness. Two exact
   per-tier selected ZIPs are not yet one reusable cross-tier package.

The [held evidence tests](../../scripts/test_identity_selected_package.py)
use only invented CLI output, files and package metadata. They exercise
exact phase ordering and tier/source/attempt binding, independent
projection-stage matching, cross-tier refusal, missing/legacy/unknown
mode refusal and local developer context. The actual common Publish
shell is also evaluated with private inert command stubs for each
tier's provision/verify branch and preflight refusal: one named package,
one same-path deploy, existing grant/registration order and cleanup,
no implicit fallback. Neither these stubs nor the existing fictional
resource/projection tests invoke the actual azd or a provider. They
retain the source checks for mandatory project/service hooks. The prepared private state directory remains on the
ephemeral hosted runner; cleanup removes only the matching checkout
marker, not an arbitrary path or unrelated file. No raw package or
descriptor contents are uploaded.

This successor remains a held source candidate, not an active workflow
change. Current released #55 (after #54) TEST uses the selected ZIP; PROD still
uses the previous path until a separately reviewed normal release.
The candidate preserves the existing Server.csproj mandatory Python
check, service prepackage tests/projection, project predeploy
resource/descriptor checks, workflow-change provisioning detector,
registration/grant ordering and distinct TEST no-code and PROD sender
readiness. Its future normal main release still requires exact
TEST/PROD effects and ordinary acceptance review. No native PROD
selected ZIP, actual installed PROD CLI/flags or hook order, provider
digest, changed deployment, broader credential/authority or actual
runtime acceptance is established by the held implementation or its
invented tests.

## Upgrade framework dependencies

Follow [reuse-first design review](agent-guidance.md#rule-reuse-design) and [repository contracts](repository-contracts.md) for consumer adoption; a newer guide is not evidence of a resolved package. Keep published PackageReferences and vulnerability auditing. Match each resolved
version to its source and inspect transitive dependencies before relying on
package behavior. For a changed protocol, verify the consumer separately in
[rollout checks](../authentication/rollout-and-acceptance.md). The
[December package record](../framework-package-upgrade-2026-12.md) shows the
evidence for that upgrade. Verify current results on the proposed head.
