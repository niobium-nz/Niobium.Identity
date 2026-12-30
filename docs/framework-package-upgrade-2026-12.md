# Verified Niobium framework package adoption (December 2026)

This record distinguishes the earlier December dependency update and the
subsequent compatibility-only baseline. See the
[current project inventory](development/project-inventory.md) and
[upgrade checks](development/build-and-test.md#upgrade-framework-dependencies)
for later changes. This update preserved the existing authentication modes,
stored identities and default protocol options.

| Existing reference | New version |
| --- | --- |
| Niobium.Identity | 5.0.142 |
| Niobium.Platform.StorageTable | 5.0.142 |
| Niobium.Platform.Identity | 5.0.142 |
| Niobium.Platform.Functions | 5.0.139 |

## Published sources and recorded checks

- [5.0.139 source](https://github.com/niobium-nz/Niobium/commit/4ef057081d193c517f72366eaa18cc9fcaa4ae59)
- [5.0.142 source](https://github.com/niobium-nz/Niobium/commit/59ca77572d04ce58fc0ed1384420fce05dbbc494)
- [5.0.142 publishing run](https://github.com/niobium-nz/Niobium/actions/runs/51798242377)

Reviewed package contents used their exact repository commit and NuGet.org
repository signatures. The recorded restore used the official NuGet feed. Platform.Identity 5.0.142
depends on Identity 5.0.142 and Platform 5.0.139. StorageTable 5.0.142 depends
on Database.StorageTable 5.0.142 and Platform.Identity 5.0.142. The existing
Notification.Contracts 2.0.26 transitive Messaging 4.2.66 is unchanged, with
no direct messaging API adoption here. Do not invent a redundant reference
solely to force a different transitive version.

The recorded local .NET 10 Release solution build completed with zero
warnings or errors. All 102 Core tests passed with fresh loopback Azurite
3.35.0 fixtures and no skips. The checks used no connected service or
production data.

This service issues assertions. [Consumers host the RFC 8693 exchange](authentication/architecture.md#rule-exchange).
The package update alone cannot verify a consumer's error behavior.
Check compatibility in TEST before any opt-in. Hosted build, independent
review and deployment evidence belong to each [PR](pr-approval-handoff.md).

## Compatibility-only package baseline

The following existing project declarations move to the verified published
floor. This is a dependency compatibility change, not semantic failure
adoption.

| Existing reference | Compatibility version |
| --- | --- |
| Niobium.Identity | 5.0.178 |
| Niobium.Platform.Identity | 5.0.178 |
| Niobium.Platform.Functions | 5.0.178 |
| Niobium.Platform.StorageTable | 5.0.182 |

The signed package [handoff evidence](https://github.com/niobium-nz/Niobium/issues/61#issuecomment-8153261696)
identifies the repository-signed NuGet.org archives. The 5.0.178 Abstractions,
Helper, Identity, Platform, Platform.Identity and Platform.Functions packages
come from [the exact 5.0.178 source](https://github.com/niobium-nz/Niobium/commit/152ec113e6c434f7e16af75e2411b016dd0d979f).
Database.StorageTable and Platform.StorageTable 5.0.182 come from
[the exact retrieval release](https://github.com/niobium-nz/Niobium/commit/398a6c511eaf6dfcf256d30ff4d2c5cb75c51fb5).
The latter resolves Database.StorageTable 5.0.182 and Platform.Identity 5.0.178;
Database.StorageTable resolves Helper and Identity 5.0.178 and
Azure.Data.Tables 12.12.0. The resolved graph, not just the requesting project
reference, governs behavior.

A separate local offline fixture restoring all four listed direct Niobium
references resolved the eight exact signed framework archives and 54 libraries.
The installed archives and their extracted assemblies matched the verified
package bytes. Its Release build had zero warnings or errors. The actual
registered shared StorageTable factory had semantic failures and single-attempt
mutation semantics disabled, without starting a host or invoking a client.
This is a package/DI compatibility check, not a full Identity solution test or
a deployed-host observation. Full local solution restore was unavailable:
the offline feed lacked some unchanged exact external dependencies and
official package retrieval failed at DNS resolution. No full local suite
result is inferred from the fixture.

The existing isolated real Functions bootstrap test now asserts both
registered factory flags remain false for its two fictional tiers. Full
solution restore, Release build, the existing Core suite (including the
loopback Table and host-bootstrap cases), and normal TEST verification are
required on the exact reviewed head. Do not substitute the isolated package
fixture for these gates. The baseline changes no application implementation
of repository operations, stored keys, login, authorization, credential
selection or deployment configuration. Native verification remains necessary
to establish compatibility of the changed package binaries.

The first native feature and PR Verify runs restored and built the solution,
but seven existing EmailRegistration cases failed because their strict Moq
Table factory did not declare the new shared mode getter. The real package
checks that getter even for the legacy read and write paths. The fixture now
explicitly returns false, remains strict, and does not declare the
single-attempt capability. The separate no-storage authorization fixture is
unchanged. A local reproduction using the exact signed package, Moq and an
invented SDK transport confirms the original strict-getter failures and
corrected legacy read/write behavior; full native integration tests are still
required on the corrected head.

This compatibility release retained the Profile exact-key query and
legacy factory settings. The subsequent [strict retrieval adoption](development/repository-contracts.md#strict-profile-retrieval-in-identity)
requires the semantic host setting, active caller migration and the
conditional write checks together. [Identity #40](https://github.com/niobium-nz/Niobium.Identity/issues/40)
and the shared [consumer handoff #61](https://github.com/niobium-nz/Niobium/issues/61)
require separate verification of the integrated revision.
