# Authentication and profile integration

This is the canonical shared documentation for the owner-approved Niobium authentication redesign. Invoicing owns its MCP scopes, billing profile rules, OAuth clients and login branding. Identity treats its management groups like any other logical application.

## Start here

**Providers** should review the [workload policy](profile-authorization-implementation.md)
and [per-environment deployment](../identity-profile-environments.md).
**Consumers** should follow [the registration and Profile examples](../profile-applications.md)
and [key definitions](../model-contracts.md#registration-and-profile-keys).

The [application guide](../profile-applications.md#what-changes-when-an-application-is-added)
distinguishes adding an app from trusting a new backend. For older setup
instructions, see [retired settings](../identity-profile-environments.md#retired-settings).
Check [registration release evidence](rollout-and-acceptance.md#registration-release-evidence)
before inferring production readiness from TEST.

## Reading order

1. [Architecture and ownership](architecture.md): responsibilities, trust boundaries and a second integration.
2. [Authentication and assertion contract](authentication-contract.md): observed API behavior, target requirements and RFC 8693 exchange.
3. [Profile workload trust](profile-workload-trust.md) and [implemented authorization/activation](profile-authorization-implementation.md): separate workload authentication, caller and operation grants and required environment configuration.
4. [Rollout and acceptance](rollout-and-acceptance.md): package/service dependencies, outstanding work and verification.

The diagrams are Mermaid source embedded in Markdown for review and rendering by compatible repository viewers. The surrounding text explains each diagram without depending on a renderer.

## Historical review baselines

The design decisions come from the owner-supplied **Niobium authentication and MCP OAuth redesign review**, reviewed on 11 December 2026. These guides distinguish the published framework, the service implementation and actual deployment/activation evidence.

| Repository | Inspected reference | What it establishes |
| --- | --- | --- |
| Niobium.Identity | Main `e8766c4ff52102c45e9aef4dd436616b41db3005`; [Profile implementation PR #4](https://github.com/niobium-nz/Niobium.Identity/pull/4) | Historical authorization implementation |
| Niobium | [Merge `15f1f77`](https://github.com/niobium-nz/Niobium/commit/15f1f77b19f4880993d32459e706adbaa0ca22cc), published as [5.0.0](https://www.nuget.org/packages/Niobium.Platform.Identity/5.0.0) | Released RFC 8693 exchange, corrected RSA key lifetime and shared redirect protection |
| Niobium.Invoicing | Main `1771a4ba67b7b9c35f04e0f98a5cc15154ccd0e5` | Pre-OAuth service implementation with the patched cryptography dependency |

## Current implementation

Identity uses the [published 5.0.0 packages](../../src/Niobium.Identity.API.Core/Niobium.Identity.API.Core.csproj).
[Profile authorization](../../src/Niobium.Identity.API.Core/ProfileServiceAuthorizor.cs)
checks the trusted client, operation and optional role across all app partitions.
Empty workload policy denies all service callers. The service also supports
direct own-profile assertions. [Activation](profile-authorization-implementation.md)
requires checking each environment's actual grants. A green build alone
cannot verify a live workload call.

### Where application tokens are issued

```text
Portal -> Identity service /auth          -> signed assertion for one logical application
Portal -> integrating service /token      -> application access token (shared v5 exchange)
MCP client -> Invoicing /oauth/token      -> scoped MCP token (separate flow)
```

The first line is this **deployable microservice**. It is not the [Niobium.Identity NuGet project](https://github.com/niobium-nz/Niobium/tree/main/Niobium.Identity) of the same name, which provides wire contracts. The integrating service hosts the second endpoint. [Platform.Identity](https://github.com/niobium-nz/Niobium/tree/main/Niobium.Platform.Identity) implements its POST/form and JSON exchange; [Channel.Identity](https://github.com/niobium-nz/Niobium/tree/main/Niobium.Channel.Identity) supplies the client. The service's configured roles and [entitlement descriptors](https://github.com/niobium-nz/Niobium/blob/ae839114fbda52f938664608589fcafb6d101d24/Niobium.Identity/IEntitlementDescriptor.cs) describe resource permissions. Empty entitlements do not mean that issuance was refused. This central issuer neither assigns invoice permissions nor decides whether someone has completed biller registration.

**Historical duplicated path:** Invoicing formerly put a [service-local exchange handler](https://github.com/niobium-nz/Niobium.Invoicing/blob/0945e6dde08d4f247a236a0e3bd664c0a6591dcc/src/Niobium.Invoicing.Server/Program.cs#L21-L28) before the generic one. That was not a requirement or example to copy. [Framework #21](https://github.com/niobium-nz/Niobium/issues/21) and [Invoicing #109](https://github.com/niobium-nz/Niobium.Invoicing/issues/109) completed single-handler reuse while preserving registered-app selection, biller outcomes and separation from MCP. [Invoicing #119](https://github.com/niobium-nz/Niobium.Invoicing/pull/119) removes both duplicate middleware and role reader; Invoicing maps its existing registered applications and supplies only its existing biller-registration outcome to the shared handler. The existing entitlement descriptors supply resource permissions. [Framework PR #22](https://github.com/niobium-nz/Niobium/pull/22) merged at 0faf0b83fa3bdb4c96c41d90143189fc93875cd3 and published 5.0.120; the public package signatures and repository metadata were verified. The consumer adoption and proof are recorded in the [specific migration checklist](rollout-and-acceptance.md#shared-exchange-repair-24-december-2026). This service's upstream assertion and login contract stay unchanged. TEST integrations use TEST Identity, PROD uses PROD. The [Portal upgrade](https://github.com/niobium-nz/Niobium.Invoicing.Portal/issues/1) requires an actual locally served Release browser sign-in and renewal against matching TEST services, not a new Portal site or PROD registration. Track canonical documentation in [#25](https://github.com/niobium-nz/Niobium.Identity/issues/25).

See [the rollout checklist](rollout-and-acceptance.md) for sign-in,
registration, isolation and live verification. See [verified email](../email-registration.md) for account creation, TEST inspection and production delivery.
