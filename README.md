# Niobium.Identity

Niobium.Identity authenticates users and stores optional profiles. Consumers
provide the login UI, select a logical application and authorize business
actions. The same host can serve several applications.

[Task index](docs/README.md) · [Integration architecture](docs/authentication/README.md) · [Local checks](docs/development/build-and-test.md) · [Contributor instructions](AGENTS.md)

<a id="onboarding"></a>
<a id="authentication"></a>

## Choose an integration path

| Goal | Start here |
| --- | --- |
| Add an application or integrate a service | [Choose IDs](docs/profile-applications.md#what-changes-when-an-application-is-added) and [integrate a consumer](docs/profile-applications.md#integrating-a-consumer). Verified email accepts every nonempty App GUID. |
| Sign in | [Request an email challenge](docs/email-registration.md) and [validate the assertion](docs/authentication/authentication-contract.md). Use the [explicit delivery configuration](docs/email-registration.md#configured-delivery-and-consumer-presentation). The consumer hosts its own token exchange. |
| Read or create a Profile | Check [Profile authorization](docs/authentication/profile-authorization-implementation.md), [storage keys](docs/model-contracts.md#registration-and-profile-keys) and [conditional writes](docs/profile-applications.md#reading-and-creating-a-profile). |
| Configure a backend | A [trusted workload](docs/authentication/profile-workload-trust.md) can use its granted operations across **all apps** in one tier. Verify [environment isolation](docs/identity-profile-environments.md) and [retired settings](docs/identity-profile-environments.md#retired-settings). |
| Check readiness | Review [production mail prerequisites](docs/production-email-setup.md), [release checks](docs/authentication/rollout-and-acceptance.md) and [dated registration evidence](docs/authentication/rollout-and-acceptance.md#registration-release-evidence) separately. |

## Source layout and development

The [solution](Niobium.Identity.API.slnx) contains contracts, Core handlers
and domains, Azure Functions and MSTest tests. Use the [project inventory](docs/development/project-inventory.md)
for package references. Follow [AGENTS.md](AGENTS.md) before changes.

Even a documentation PR can deploy to shared TEST. A merge can deploy to
both tiers. Follow the [independent review process](docs/pr-approval-handoff.md).
Keep signing keys, bearer tokens, codes and personal data out of examples.

## Model conventions

Read [model contracts](docs/model-contracts.md) before changing a model
or example. Keep business names and preserve existing key and wire formats.
