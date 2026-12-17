# Niobium.Identity

Niobium.Identity is the central authentication and profile service used by Niobium integrations. The approved architecture keeps it headless: an integrating service owns its login experience, business authorization and, where needed, its OAuth authorization server.

A consumer chooses its logical App IDs. Several can share a deployment.
Identity uses the selected GUID to scope the login, assertion and Profile
partition. Verified email is open to every nonempty App GUID. Each trusted
backend in `PROFILE_APP_CLIENT_IDS` can perform its permitted Profile
operations across **all** app partitions in that environment.

[Choose the right IDs](docs/profile-applications.md#what-changes-when-an-application-is-added) · [Update older settings](docs/identity-profile-environments.md#retired-settings) · [Check deployment evidence](docs/authentication/rollout-and-acceptance.md#registration-release-evidence)

## Onboarding

- **Service operators** can follow the [Profile authorization guide](docs/authentication/profile-authorization-implementation.md) and [environment checks](docs/identity-profile-environments.md).
- **Application developers** can start with [applications, accounts and profiles](docs/profile-applications.md), [the integration steps](docs/profile-applications.md#integrating-a-consumer) and [storage keys](docs/model-contracts.md#registration-and-profile-keys).

## Authentication

Start with the [authentication documentation](docs/authentication/README.md). It contains the shared architecture, editable Mermaid diagrams, the observed authentication assertion contract, RFC 8693 integration guidance, Profile workload trust and a coordinated rollout checklist.

Identity uses Niobium 5.0.0. Invoicing owns its token exchange and MCP authorization server. Check each environment for actual activation. [Rollout guide](docs/authentication/rollout-and-acceptance.md) · [Niobium PR #10](https://github.com/niobium-nz/Niobium/pull/10)

| Guide | Purpose |
| --- | --- |
| [Architecture and ownership](docs/authentication/architecture.md) | Headless Identity, multiple integrations, service-owned OAuth and trust boundaries |
| [Authentication and assertion contract](docs/authentication/authentication-contract.md) | Current API behavior, challenge limitations, token semantics and exchange contract |
| [Verified email](docs/email-registration.md) | Consumer sign-up, TEST Login inspection and production delivery through Notification |
| [Production email checks](docs/production-email-setup.md) | Identify the sender workload, verify queue access and check the app template and Resend domain |
| [Profile workload trust](docs/authentication/profile-workload-trust.md) | Service authorization without forwarding end-user tokens |
| [Rollout and acceptance](docs/authentication/rollout-and-acceptance.md) | Repository dependencies, configuration ownership and evidence required before cutover |

## Source layout and development

`src/Niobium.Identity.API.Abstractions` defines authentication contracts. `src/Niobium.Identity.API.Core` implements handlers, domains and Profile authorization. `src/Niobium.Identity.API.Server` exposes Azure Functions. `src/Niobium.Identity.API.Core.Tests` contains the MSTest project. See the solution and `global.json` for the supported SDK.

Read [AGENTS.md](AGENTS.md) before making changes. Use `feature/` branches. Even a documentation PR can deploy to TEST and a merge can deploy to both tiers. Do not copy signing keys, bearer tokens or operational credentials into examples.

## Model conventions

Read [model names and contract ownership](docs/model-contracts.md) before adding models or examples. The framework owns storage mapping; models own their data formats and domains own business rules.

[Identity Profile environment isolation](docs/identity-profile-environments.md) maps the TEST and production hosts, authorization boundaries and backing accounts, and explains the deployment and runtime checks.
