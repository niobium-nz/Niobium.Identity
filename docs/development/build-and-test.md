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

## Upgrade framework dependencies

Follow [reuse-first design review](agent-guidance.md#rule-reuse-design) and [repository contracts](repository-contracts.md) for consumer adoption; a newer guide is not evidence of a resolved package. Keep published PackageReferences and vulnerability auditing. Match each resolved
version to its source and inspect transitive dependencies before relying on
package behavior. For a changed protocol, verify the consumer separately in
[rollout checks](../authentication/rollout-and-acceptance.md). The
[December package record](../framework-package-upgrade-2026-12.md) shows the
evidence for that upgrade. Verify current results on the proposed head.
