# Verified Niobium framework package adoption (December 2026)

This update aligns existing direct framework dependencies with the signed public
release graph. It does not enable a new authentication mode, change persisted
identities, or roll out optional token wire behavior.

| Existing reference | New version |
| --- | --- |
| Niobium.Identity | 5.0.142 |
| Niobium.Platform.StorageTable | 5.0.142 |
| Niobium.Platform.Identity | 5.0.142 |
| Niobium.Platform.Functions | 5.0.139 |

Framework releases:
- [5.0.139 source](https://github.com/niobium-nz/Niobium/commit/4ef057081d193c517f72366eaa18cc9fcaa4ae59)
- [5.0.142 source](https://github.com/niobium-nz/Niobium/commit/59ca77572d04ce58fc0ed1384420fce05dbbc494)
- [5.0.142 publishing run](https://github.com/niobium-nz/Niobium/actions/runs/51798242377)

Reviewed package contents used their exact repository commit and NuGet.org
repository signatures. The actual restore uses the official NuGet feed, not
synthetic package versions or source references. Platform.Identity 5.0.142
depends on Identity 5.0.142 and Platform 5.0.139; StorageTable 5.0.142 depends
on Database.StorageTable 5.0.142 and Platform.Identity 5.0.142. The existing
Notification.Contracts 2.0.26 transitive Messaging 4.2.66 is unchanged, with
no direct messaging API adoption here. Do not invent a redundant reference
solely to force a different transitive version.

Local cloud proof: .NET 10 Release solution build completed with zero warnings
or errors after official-package restore; 102/102 core tests passed (including
fresh loopback Azurite 3.35.0 table fixtures, no skipped tests). No connected
service or production data was used. The host's existing RFC 8693 error
configuration retains the default compatibility behavior. Any opt-in rollout
needs separately verified consumer compatibility and TEST acceptance.

Hosted build/security regression, TEST deployment and exact-head native and
independent reviews remain mandatory before merge and normal production delivery.
