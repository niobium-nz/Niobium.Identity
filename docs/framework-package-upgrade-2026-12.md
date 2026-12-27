# Verified Niobium framework package adoption (December 2026)

This historical record covers the December dependency update. See the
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
