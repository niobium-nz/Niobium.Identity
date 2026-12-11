# Authentication and profile integration

This is the canonical shared documentation for the owner-approved Niobium authentication redesign. Invoicing-specific scopes, biller mappings, MCP clients and login branding belong in Niobium.Invoicing, not in Identity.

## Reading order

1. [Architecture and ownership](architecture.md): responsibilities, trust boundaries and a second integration.
2. [Authentication and assertion contract](authentication-contract.md): observed API behavior, target requirements and RFC 8693 exchange.
3. [Profile workload trust](profile-workload-trust.md) and [implemented authorization/activation](profile-authorization-implementation.md): separate workload authentication, caller/partition/operation grants and required environment configuration.
4. [Rollout and acceptance](rollout-and-acceptance.md): package/service dependencies, outstanding work and verification.

The diagrams are Mermaid source embedded in Markdown for review and rendering by compatible repository viewers. The surrounding text explains each diagram without depending on a renderer.

## Status and evidence

The design decisions come from the owner-supplied **Niobium authentication and MCP OAuth redesign review**, reviewed on 11 December 2026. These guides distinguish the published framework, the service implementation candidate and actual deployment/activation evidence.

| Repository | Inspected reference | What it establishes |
| --- | --- | --- |
| Niobium.Identity | Main `e8766c4ff52102c45e9aef4dd436616b41db3005`; [Profile implementation PR #4](https://github.com/niobium-nz/Niobium.Identity/pull/4) | Existing service and the new caller/partition/operation authorization implementation |
| Niobium | [Merge `15f1f77`](https://github.com/niobium-nz/Niobium/commit/15f1f77b19f4880993d32459e706adbaa0ca22cc), published as [5.0.0](https://www.nuget.org/packages/Niobium.Platform.Identity/5.0.0) | Released RFC 8693 exchange, corrected RSA key lifetime and shared redirect protection |
| Niobium.Invoicing | Main `1771a4ba67b7b9c35f04e0f98a5cc15154ccd0e5` | Pre-OAuth service implementation with the patched cryptography dependency |

The Profile implementation upgrades Identity's existing direct Niobium references together to **5.0.0**, without substituting source-project references. Profile authorization tests use signed synthetic tokens and an intercepted metadata transport. The current PR checks remain the authority for the latest head's build, tests and TEST deployment.

A successful pipeline does not supply the real `ProfileWorkloadClients` allowlist or prove that a live integrating service is authorized. Empty/default workload policy denies access. Complete the [activation checks](profile-authorization-implementation.md) before approving production rollout. The central email challenge-delivery implementation and Invoicing's own OAuth deployment are separate workstreams.
