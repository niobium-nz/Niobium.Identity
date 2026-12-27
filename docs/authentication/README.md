# Authentication and profile integration

Identity owns sign-in, signed assertions and the Profile API. The consumer
owns its login UI, business authorization and service tokens. For example,
Invoicing interprets a logical application as a management group and decides
who can issue invoices. [All Identity tasks](../README.md)

## Start here

| Role | First checks |
| --- | --- |
| Consumer | [Choose an application](../profile-applications.md#what-changes-when-an-application-is-added), [verify email](../email-registration.md) and [choose Profile keys](../model-contracts.md#registration-and-profile-keys). |
| Identity operator | Verify the [workload policy](profile-authorization-implementation.md), [same-tier routing](../identity-profile-environments.md), [retired settings](../identity-profile-environments.md#retired-settings) and [production email setup](../production-email-setup.md). |
| Maintainer | Trace the [host and packages](../development/build-and-test.md), then check [rollout criteria](rollout-and-acceptance.md) for each affected service. |

## Reading order

1. [Architecture and ownership](architecture.md) maps the four trust boundaries.
2. [Authentication and assertions](authentication-contract.md) describes the HTTP responses, claim checks and service-hosted RFC 8693 exchange.
3. [Profile workload trust](profile-workload-trust.md) follows the request from a backend. [Provider authorization](profile-authorization-implementation.md) explains the checks on arrival.
4. [Rollout and acceptance](rollout-and-acceptance.md) separates release checks from [dated registration evidence](rollout-and-acceptance.md#registration-release-evidence).

The guides include editable Mermaid diagrams and describe each flow in text.

## Current implementation

The [Core project](../../src/Niobium.Identity.API.Core/Niobium.Identity.API.Core.csproj)
references the published Identity and StorageTable platform packages.
See the [project inventory](../development/project-inventory.md) for exact versions.
[Profile authorization](../../src/Niobium.Identity.API.Core/ProfileServiceAuthorizor.cs)
checks the trusted client, operation and optional role across all app partitions.
An empty workload policy denies all service callers. Direct own-profile
assertions have separate checks. Verify actual grants in each environment.

### Where application tokens are issued

| Request | Result |
| --- | --- |
| Portal to Identity `/auth` | Signed assertion for one logical application in the response header |
| Portal to the integrating service `/token` | Application access token in an OAuth JSON response |
| MCP client to Invoicing `/oauth/token` | Scoped MCP token for the Invoicing resource |

This repository deploys the first service. The [Niobium.Identity package](https://github.com/niobium-nz/Niobium/tree/main/Niobium.Identity)
provides wire contracts. [Platform.Identity](https://github.com/niobium-nz/Niobium/tree/main/Niobium.Platform.Identity)
implements the consumer's form POST and JSON exchange.
[Channel.Identity](https://github.com/niobium-nz/Niobium/tree/main/Niobium.Channel.Identity)
supplies the client. Roles and [entitlement descriptors](https://github.com/niobium-nz/Niobium/blob/59ca77572d04ce58fc0ed1384420fce05dbbc494/Niobium.Identity/IEntitlementDescriptor.cs)
supply resource permissions. A service can issue a token with no entitlements.

## Historical review baselines

The owner supplied the Niobium authentication and MCP OAuth redesign reviewed
on 11 December 2026. These references record specific milestones.

| Repository | Inspected reference | What it establishes |
| --- | --- | --- |
| Niobium.Identity | Main `e8766c4ff52102c45e9aef4dd436616b41db3005` and [Profile implementation PR #4](https://github.com/niobium-nz/Niobium.Identity/pull/4) | Historical authorization implementation |
| Niobium | [Merge `15f1f77`](https://github.com/niobium-nz/Niobium/commit/15f1f77b19f4880993d32459e706adbaa0ca22cc), published as [5.0.0](https://www.nuget.org/packages/Niobium.Platform.Identity/5.0.0) | Released RFC 8693 exchange, corrected RSA key lifetime and shared redirect protection |
| Niobium.Invoicing | Main `1771a4ba67b7b9c35f04e0f98a5cc15154ccd0e5` | Pre-OAuth implementation with the patched cryptography dependency |

Invoicing previously ran a [local exchange handler](https://github.com/niobium-nz/Niobium.Invoicing/blob/0945e6dde08d4f247a236a0e3bd664c0a6591dcc/src/Niobium.Invoicing.Server/Program.cs#L21-L28).
[Framework #21](https://github.com/niobium-nz/Niobium/issues/21) and
[Invoicing #109](https://github.com/niobium-nz/Niobium.Invoicing/issues/109)
tracked the move to a single shared handler.
[Framework #22](https://github.com/niobium-nz/Niobium/pull/22) published 5.0.120.
[Invoicing #119](https://github.com/niobium-nz/Niobium.Invoicing/pull/119)
removed the duplicate middleware and role reader. See the
[Portal upgrade](https://github.com/niobium-nz/Niobium.Invoicing.Portal/issues/1),
[recorded verification](rollout-and-acceptance.md#shared-exchange-repair-24-december-2026)
and [documentation issue](https://github.com/niobium-nz/Niobium.Identity/issues/25).
