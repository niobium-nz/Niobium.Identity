# Niobium.Identity task index

For a new integration, start with [authentication and Profile ownership](authentication/README.md)
and [the application examples](profile-applications.md). Contributors should
read [AGENTS.md](../AGENTS.md) and [how to look up guidance](development/agent-guidance.md)
before designing a change. Start substantive replacements with [reuse-first design review](development/agent-guidance.md#rule-reuse-design).

## Find a rule and its regression checks

Run from the repository root with a short description, planned paths or both.

```sh
python3 scripts/doc_context.py --task 'retry a Profile create' src/Niobium.Identity.API.Server/Profile.cs
```

<!-- tasks -->
| Task | Rule | First check |
| --- | --- | --- |
| [Request and redeem an email challenge](email-registration.md#rule-email) | `email` | [TOTPKeyOptionsTests.cs](../src/Niobium.Identity.API.Core.Tests/TOTPKeyOptionsTests.cs) |
| [Check production verification email delivery](production-email-setup.md#rule-notification) | `notification` | [test_notification_sender.py](../scripts/test_notification_sender.py) |
| [Change login handlers and signed assertions](authentication/authentication-contract.md#rule-login) | `login` | [PasswordLoginRequestHandlerTests.cs](../src/Niobium.Identity.API.Core.Tests/PasswordLoginRequestHandlerTests.cs) |
| [Separate Identity assertions from service token exchange](authentication/architecture.md#rule-exchange) | `exchange` | [ProfileAuthorizationTests.cs](../src/Niobium.Identity.API.Core.Tests/ProfileAuthorizationTests.cs) |
| [Choose application IDs and account links](profile-applications.md#rule-applications) | `applications` | [ProfileAuthorizationTests.cs](../src/Niobium.Identity.API.Core.Tests/ProfileAuthorizationTests.cs) |
| [Read, create and merge Profile rows](profile-applications.md#rule-profile) | `profile` | [ProfileEndpointTests.cs](../src/Niobium.Identity.API.Core.Tests/ProfileEndpointTests.cs) |
| [Authorize direct users and trusted Profile clients](authentication/profile-authorization-implementation.md#rule-grants) | `grants` | [ProfileAuthorizationTests.cs](../src/Niobium.Identity.API.Core.Tests/ProfileAuthorizationTests.cs) |
| [Call Profile from a backend](authentication/profile-workload-trust.md#rule-workload) | `workload` | [ProfileAuthorizationTests.cs](../src/Niobium.Identity.API.Core.Tests/ProfileAuthorizationTests.cs) |
| [Keep Identity deployment and data in one environment](identity-profile-environments.md#rule-environment) | `environment` | [ProfileEnvironmentTests.cs](../src/Niobium.Identity.API.Core.Tests/ProfileEnvironmentTests.cs) |
| [Preserve stored keys and public contracts](model-contracts.md#rule-models) | `models` | [ProfileEndpointTests.cs](../src/Niobium.Identity.API.Core.Tests/ProfileEndpointTests.cs) |
| [Build, test and update dependencies](development/build-and-test.md#rule-build) | `build` | [Niobium.Identity.API.Core.Tests.csproj](../src/Niobium.Identity.API.Core.Tests/Niobium.Identity.API.Core.Tests.csproj) |
| [Verify release readiness across services](authentication/rollout-and-acceptance.md#rule-rollout) | `rollout` | [test_identity_environment.py](../scripts/test_identity_environment.py) |
| [Hand off independent PR approval and delivery](pr-approval-handoff.md#rule-review) | `review` | [test_identity_environment.py](../scripts/test_identity_environment.py) |
| [Update guidance and automatic reminders](development/agent-guidance.md#rule-documentation) | `documentation` | [test_documentation.py](../scripts/test_documentation.py) |
| [Reuse generic deployment settings and vault references](development/deployment-settings.md#rule-deployment-settings) | `deployment-settings` | [test_deployment_settings.py](../scripts/test_deployment_settings.py) |
| [Document key cutover and existing-data impact](development/key-cutover-impact.md#rule-key-cutover) | `key-cutover` | [test_documentation.py](../scripts/test_documentation.py) |
| [Reuse repository operations and failure contracts](development/repository-contracts.md#rule-repository-reuse) | `repository-reuse` | [ProfileEndpointTests.cs](../src/Niobium.Identity.API.Core.Tests/ProfileEndpointTests.cs) |
| [Reuse Notification typed broker and delivery responsibilities](development/messaging-reuse.md#rule-messaging-reuse) | `messaging-reuse` | [test_documentation.py](../scripts/test_documentation.py) |
| [Review original design and shared reuse before replacement](development/agent-guidance.md#rule-reuse-design) | `reuse-design` | [test_documentation.py](../scripts/test_documentation.py) |
<!-- /tasks -->

## Choose a guide

| Question | Guide |
| --- | --- |
| Who owns login, exchange and service permissions? | [Architecture](authentication/architecture.md) and [assertion and token contracts](authentication/authentication-contract.md) |
| How do I verify a mailbox? | [Challenge, redemption and recovery](email-registration.md) and [production queue and template checks](production-email-setup.md) |
| Which IDs belong in routes and Table keys? | [Applications, accounts and profiles](profile-applications.md) and [model contracts](model-contracts.md) |
| How does a service call Profile? | [Workload flow](authentication/profile-workload-trust.md), [provider checks](authentication/profile-authorization-implementation.md) and [environment-specific settings](identity-profile-environments.md) |
| How do I reuse the deployment setting convention? | [Shared deployment settings and current Identity gap](development/deployment-settings.md) |
| Which repository method and error contract should I use? | [Repository reuse and adoption](development/repository-contracts.md) |
| How do I reuse Notification delivery? | [Typed messaging and delivery design](development/messaging-reuse.md) |
| What runs locally and in CI? | [Build and tests](development/build-and-test.md) and [project inventory](development/project-inventory.md) |
| How do we deliver? | [PR approval handoff](pr-approval-handoff.md) and [rollout and acceptance](authentication/rollout-and-acceptance.md) |

## Interpret the evidence

The task guides record decisions. Check current source, dependencies and tests
for implemented behavior. Check the actual deployment and tier for activation.
The [December package adoption](framework-package-upgrade-2026-12.md),
[exchange migration](authentication/rollout-and-acceptance.md#shared-exchange-repair-24-december-2026)
and [registration checks](authentication/rollout-and-acceptance.md#registration-release-evidence)
describe specific revisions. A prior run cannot establish current readiness.
Report discrepancies with the relevant source and guide before changing behavior.
