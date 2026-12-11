# Authentication and profile integration

This is the canonical shared documentation for the owner-approved Niobium authentication redesign. Invoicing-specific scopes, biller mappings, MCP clients and login branding belong in Niobium.Invoicing, not in Identity.

## Reading order

1. [Architecture and ownership](architecture.md): responsibilities, trust boundaries and a second integration.
2. [Authentication and assertion contract](authentication-contract.md): observed API behavior, target requirements and RFC 8693 exchange.
3. [Profile workload trust](profile-workload-trust.md): server-to-server authorization independent of user authentication.
4. [Rollout and acceptance](rollout-and-acceptance.md): package/service dependencies, outstanding work and verification.

The diagrams are Mermaid source embedded in Markdown for review and rendering by compatible repository viewers. The surrounding text explains each diagram without depending on a renderer.

## Status and evidence

The design decisions come from the owner-supplied **Niobium authentication and MCP OAuth redesign review**, reviewed on 11 December 2026. These guides describe the current service source, the published framework release and the target service design.

| Repository | Inspected reference | What it establishes |
| --- | --- | --- |
| Niobium.Identity | `1b9ca0103e583fa0a667f0bdb38251b85820dcf6` | Existing authentication handlers, Profile routes and service composition |
| Niobium | [Merge `15f1f77`](https://github.com/niobium-nz/Niobium/commit/15f1f77b19f4880993d32459e706adbaa0ca22cc), published as [5.0.0](https://www.nuget.org/packages/Niobium.Platform.Identity/5.0.0) | Released shared RFC 8693 exchange |
| Niobium.Invoicing | `9b1a661f5fa9decb1bf5833265adac10d73cf8f2` | Existing service composition, MCP token paths and Entra configuration |

Identity Core currently references `Niobium.Platform.Identity` **4.0.61** and `Niobium.Platform.StorageTable` **4.0.60** in its [project file](../../src/Niobium.Identity.API.Core/Niobium.Identity.API.Core.csproj). Invoicing Server references Platform.Identity **4.2.80**. A current framework checkout is not evidence of the code in those resolved packages. The rollout must verify package metadata and the actual restored dependency graph.

The [rollout guide](rollout-and-acceptance.md) lists the evidence required before adopting the new exchange in each service.
