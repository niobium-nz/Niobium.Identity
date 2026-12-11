# Niobium.Identity

Niobium.Identity is the central authentication and profile service used by Niobium integrations. The approved architecture keeps it headless: an integrating service owns its login experience, business authorization and, where needed, its OAuth authorization server.

## Authentication redesign

Start with the [authentication documentation](docs/authentication/README.md). It contains the shared architecture, editable Mermaid diagrams, the observed authentication assertion contract, RFC 8693 integration guidance, Profile workload trust and a coordinated rollout checklist.

**Status:** this documentation describes the approved target and identifies gaps in the inspected source. It does not deliver or certify the completed redesign. The framework implementation is tracked in [Niobium PR #10](https://github.com/niobium-nz/Niobium/pull/10); Identity service changes and Invoicing's authorization server require their own implementation and verification.

| Guide | Purpose |
| --- | --- |
| [Architecture and ownership](docs/authentication/architecture.md) | Headless Identity, multiple integrations, service-owned OAuth and trust boundaries |
| [Authentication and assertion contract](docs/authentication/authentication-contract.md) | Current API behavior, challenge limitations, token semantics and exchange contract |
| [Profile workload trust](docs/authentication/profile-workload-trust.md) | Service authorization without forwarding end-user tokens |
| [Rollout and acceptance](docs/authentication/rollout-and-acceptance.md) | Repository dependencies, configuration ownership and evidence required before cutover |

## Source layout and development

`src/Niobium.Identity.API.Abstractions` defines authentication contracts. `src/Niobium.Identity.API.Core` implements handlers, domains and Profile authorization. `src/Niobium.Identity.API.Server` exposes Azure Functions. `src/Niobium.Identity.API.Core.Tests` contains the MSTest project. See the solution and `global.json` for the supported SDK.

Read [AGENTS.md](AGENTS.md) before making changes. Use feature branches and inspect workflow triggers: documentation changes are not a guarantee of a deployment-free pull request. Do not copy signing keys, bearer tokens or operational credentials into examples.

## Model conventions

Read [model names and contract ownership](docs/model-contracts.md) before adding models or examples. The framework owns storage mapping; models own their data formats and domains own business rules.
