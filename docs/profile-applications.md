# Applications, accounts and profiles in Niobium.Identity

Niobium.Identity is a centralized authentication and Profile service.
An **App ID** identifies one logical application selected by a consumer.
Several applications can run on one host. The hostname locates a service.
It does not decide which application owns a login or a profile.

Invoicing uses this model to serve multiple management groups. It treats
each group as a separate logical application and uses the group's GUID as
the App ID. For group A1, **management group ID, Identity App ID, expected
Identity assertion audience and Profile partition all equal A1**. A second
group A2 on the same host uses A2 throughout. Identity treats A1 and A2 as
generic applications. Invoicing gives them their business meaning.

This guide records the [provider and consumer design](https://github.com/niobium-nz/Niobium.Identity/issues/12)
and [storage contract](https://github.com/niobium-nz/Niobium.Identity/issues/13)
clarified on 16 December 2026 NZDT. See [deployment status](#deployment-status)
before configuring an environment.

## How Identity stores registrations

<a id="rule-applications"></a>

<!-- rule:applications -->
The consumer chooses the App ID for Login, assertion audience and Profile partition. A Login points to an account. Matching email text across apps never links accounts automatically. A Profile can exist independently and needs a unique row GUID within its app.
<!-- /rule -->

The examples use A1 and A2 for applications, U1 for a user, C1 for a customer and W1 for a website. Each label represents a GUID.
Use actual GUIDs in API calls.

| Table | Partition key | Row key | Meaning |
| --- | --- | --- | --- |
| `Login` | `<authentication kind>\|<App ID>` | Trimmed login identity | The `User` column points to the account GUID. |
| `User` | First eight hexadecimal characters of the user GUID | Full user GUID | The account. Its partition prefix comes from its ID. |
| `Profile` | App ID | Consumer-selected Profile ID | Optional data for an entity the app identifies. |

### A registered user without a profile

1. A user registers under A1 using the synthetic address `person@example.invalid`.
   [Email has authentication kind 60](https://github.com/niobium-nz/Niobium/blob/59ca77572d04ce58fc0ed1384420fce05dbbc494/Niobium.Identity/AuthenticationKind.cs#L23-L29).
   The Login partition is `60|A1`. Splitting on `|` gives the numeric kind
   first and the app selected at registration second. The login identity
   is the row key. A username or phone number can identify other kinds of
   login. A password is a credential. The [registered handlers](../src/Niobium.Identity.API.Core/DependencyModule.cs)
   currently support verified email and existing password accounts.
2. Suppose the account GUID U1 is `1a2b3c4d-1111-4000-8000-000000000001`.
   The User partition is `1a2b3c4d`, the User row key is the complete GUID
   and the Login record's `User` field contains that same GUID.
3. [Email registration](email-registration.md) starts with a pending Login and creates the User after verification. It does not require or create a Profile.
   [Authentication](../src/Niobium.Identity.API.Core/Authenticator.cs)
   follows the account reference. The [assertion issuer](../src/Niobium.Identity.API.Core/AuthenticationDomain.cs)
   uses the selected app for the application claim and audience and the
   authenticated user for the subject.

Use the existing [Login](../src/Niobium.Identity.API.Core/Login.cs) and
[User](../src/Niobium.Identity.API.Core/User.cs) key builders. Login lookup
includes the app and authentication kind. The same login text under A2
does not establish a link to U1. Check each deployment separately for
the sign-up and challenge methods it supports.

### Existing account links across applications

`User` is global within the selected environment, but a `Login` is scoped
to the chosen logical application. The same email address under two apps
can have two different completed User references. Successful email
verification proves control of that mailbox in the selected challenge.
It does not automatically select or merge a Login in another app.
A completed Login can refer to the same active User as another Login.
The Authenticator resolves the linked User and signs the chosen app as
the assertion audience/group regardless of the other Login keys.

Any operator-directed linkage correction must verify the person owns both
accounts, the intended active User exists, and the Login is completed.
A change to the User reference does not migrate Profile rows or application
business data and does not replace existing service access/refresh grants.
Consumers must check their own application-specific Profile and data ownership.
For Invoicing, a signed-in service user is the biller. The invoice recipient
is the billee. See the [Invoicing account-binding guide](https://github.com/niobium-nz/Niobium.Invoicing/blob/main/docs/identity-business-binding.md#existing-account-under-another-logical-application).

### A profile without an account

The consumer chooses a meaningful, unique GUID for each Profile row in its
application. A Profile ID has no general foreign key to the User table.
A consumer may store tenant, business, user or customer data. It owns the
meaning of each row and must avoid reusing an ID for unrelated entities
in the same partition.

| Key pair | Example |
| --- | --- |
| `(A1, U1)` | An optional user profile. The consumer chose the user GUID as the Profile ID. |
| `(A1, C1)` | A customer profile keyed by the consumer's customer GUID. The customer can have no Login and no User row. |
| `(A2, C1)` | A separate profile in A2, even with the same row GUID. |

Creating a profile grants no login, management-group membership or invoice
permissions. The customer example illustrates a storage option. It does not
change where Invoicing currently stores its own billee records.

## How Identity authorizes Profile access

The response rules below describe the status-only GET contract in the corresponding server source, following the [approved #42 decision](https://github.com/niobium-nz/Niobium.Identity/issues/42#issuecomment-8143522130). See the [distinct repository and HTTP boundaries](development/repository-contracts.md#public-profile-http-contract-is-a-separate-boundary). Marker removal changes neither access nor conditional writes; actual deployment and acceptance still require the exact native release evidence.

The [Profile API](../src/Niobium.Identity.API.Server/Profile.cs) uses
`/profile/{tenant}/{user}` for GET and PUT. Read the historical parameter
names as `/profile/{appId}/{profileId}`. Both must be nonempty GUIDs.
The [repository](../src/Niobium.Identity.API.Core/DependencyModule.cs)
uses the physical table `Profile`. The selected environment determines
the storage account before lookup.

[Identity checks authorization](../src/Niobium.Identity.API.Core/ProfileServiceAuthorizor.cs)
before accessing a row.

- **Direct own-profile access** uses a validated Identity assertion for the
  route's App ID and requires the subject to equal the Profile ID. This
  path supports an own-profile request such as U1 reading `(A1, U1)`.
- **Service access** uses an app-only token for the Profile API. Identity
  checks the trusted client ID, operation and optional role. The consumer
  authorizes the requested app, row and end user's business action.
  An authorized service can work with C1 without requiring C1 to sign in.

### Reading and creating a Profile

<a id="rule-profile"></a>

<!-- rule:profile -->
Authorize before storage. A received Profile GET 404 means absence under #42, without a custom marker. Create only after the normal business and authorization checks, with If-None-Match: *. Reject duplicate logical names ignoring case before dropping nulls or metadata. Preserve stored spelling. Every merge must use the exact ETag observed internally, even without a caller ETag. Reject wildcards. Refuse ambiguous rows with 409. After 412 or an uncertain write, verify the same row through an authorized read before retrying.
<!-- /rule -->

Use HTTPS and a bearer credential. A missing, unparseable or wrong-scheme
header or a blank token returns 401. A presented bearer credential that
fails authorization returns 403. Stop on either.

The [#42 public GET contract](https://github.com/niobium-nz/Niobium.Identity/issues/42#issuecomment-8143522130)
treats any *received* Profile GET 404 as absence, including a route-generated
404. There is no response-marker, body, cache-header or retry requirement for
that decision. Missing storage, denial, conflict and failure without an HTTP
response remain distinct. A 404 grants no access and never initiates a write.
Keep route health in deployment verification.

The signed shared Profile 5.0.186 release is available from
[Niobium PR #64](https://github.com/niobium-nz/Niobium/pull/64).
The rollout must qualify the consumer against the still-marked service
**before** deploying the server marker-removal change. Preserve consumer
authorization, membership, conditional creation and exact read-back. The
old server stays unchanged until that downstream evidence is accepted.

The client-first gate was satisfied by [Niobium.Invoicing PR #193](https://github.com/niobium-nz/Niobium.Invoicing/pull/193), merged as `d5e3f987ef7a0ab2ab1da6bf6ee4d07f79d1c411`.
The [candidate and trusted deployed TEST checks](https://github.com/niobium-nz/Niobium.Invoicing/actions/runs/52342969680)
passed 143/143 each against the old marked server, including the updated ordinary Profile response path. The normal [PROD read-only release verification](https://github.com/niobium-nz/Niobium.Invoicing/actions/runs/52355679336) passed 5/5.
[Contracts 2.0.157](https://www.nuget.org/packages/Niobium.Invoicing.Contracts/2.0.157) was published from that same merge with Profile 5.0.186. The [original package run](https://github.com/niobium-nz/Niobium.Invoicing/actions/runs/52355679331) retained its indexing-verification failure after a successful push; subsequent independent read-only verification on natural index appearance established the package signature and SHA-256 `2a320404a48b2588c419b871068fe23389f47013dc7f97a69aee26946ba9f04b`. No republish was required. The [consumer release evidence](https://github.com/niobium-nz/Niobium.Invoicing/pull/193#issuecomment-8160110084) records the exact receipts. This downstream evidence qualifies the migration order, not deployment of this server change; the server's own exact native checks and release remain required.

| Request | Result |
| --- | --- |
| GET | 200 returns the row and ETag. A successful empty lookup returns ordinary 404. An ambiguous stored row returns ordinary 409. Responses remain non-cacheable; no custom Profile marker is required. |
| PUT with `If-None-Match: *` | 201 creates the row. An existing row, concurrent winner or retry returns 412 and leaves the row intact. |
| PUT without a creation condition | 200 merges into an existing row. An absent row returns 404. Ambiguous stored fields return 409. A stale ETag or a concurrent update can return 412. |

For example, an authorized workload can create a customer with no login.

```http
PUT /profile/aaaa1111-1111-4111-8111-111111111111/cccc1111-1111-4111-8111-111111111111 HTTP/1.1
Authorization: Bearer <workload-token>
Content-Type: application/json
If-None-Match: *

{"Name":"Example customer","Active":true}
```

Use a JSON object with at least one Table-compatible business scalar.
Identity takes both keys from the authorized route. It checks names
case-insensitively **before** ignoring null fields, body keys and timestamps.
For example, `{"Name":"Example","name":null}` returns 400. Duplicate
metadata, reserved annotations, blank names, nested values, conflicting
preconditions and a non-null ETag on create also return 400.

#### Conditional updates and field casing

To protect a value read earlier, send the exact `ETag` from GET in the
JSON body. The server rejects the `If-Match` header and wildcard JSON ETags.
If the JSON ETag is missing, null or blank, the server still conditions
the merge on the version it reads during PUT. That protects the interval
between the server's lookup and write. Only a caller-supplied version
can detect changes since the caller's earlier GET.

A request with `legalName` updates an existing `LegalName` under its
original spelling. If both spellings already exist, stop on 409. Never
choose a winner or migrate the row automatically. See the
[provider rules for stored fields](authentication/profile-authorization-implementation.md#durable-field-identity).

After 412 or an uncertain response, have a caller with GET permission read
the same authorized pair. Validate the current contents against the consumer's
schema before proceeding. Never switch a registration retry to a merge.
A failed storage lookup or missing stored ETag during a merge returns 503.
A confirmed absent row on the merge pre-read returns 404. If the row
disappears during the write, the [repository contract](development/repository-contracts.md#strict-profile-retrieval-in-identity)
cannot distinguish a missing row from missing infrastructure at that point.
The shared handler returns 503 for this ambiguity and for any potentially
committed write failure. Treat a received Profile GET 404 as Missing for that observation,
not as proof that an earlier uncertain write definitely failed or may be repeated.
A PUT 404 is a failure of that requested write; conflict, unavailable
dependency, denial and malformed responses remain distinct. Check HTTP status
explicitly and preserve the existing authorized recovery and conditional-write rules. The [shared client](authentication/profile-workload-trust.md#consumer-adapter-checks)
does not enforce create-only semantics. See the
[endpoint regressions](../src/Niobium.Identity.API.Core.Tests/ProfileEndpointTests.cs).

### Workload grants

Set `PROFILE_APP_CLIENT_IDS` in each Identity environment to the comma-separated
managed identity client GUIDs of the **backends trusted for all apps** there.
Each listed client can perform its approved operations across A1, A2 and any
other logical app, even when no user has signed in there. The default is GET
and PUT. A valid Entra token for an unlisted client grants no access.
Removing one managed identity client revokes its workload grant for all apps and leaves the other listed clients in place. No Profile grant
is required to sign up. See [the settings guide](identity-profile-environments.md#profile-grants).

## What changes when an application is added

A logical app is the consumer's namespace for logins, assertions and profiles.
“Register an app” here means the **consumer** chooses and accepts that GUID.
Identity requires no catalog of the consumer's product names or groups.

| Change | Who changes what |
| --- | --- |
| A backend already trusted for Profile operations starts serving A2 alongside A1 | The consumer adds A2, binds each request to one supported app and checks the signed audience and application claim. Keep the same backend client. No new Identity setting, partition grant or deployment is needed. |
| A2 needs production sign-up emails | Prepare the [Notification sender and verification template](email-registration.md#production-delivery) for A2. An accepted challenge cannot establish that the mailbox received it. |
| A different backend needs Profile access | Confirm it can be trusted across **every** app in that tier. Add its managed identity client GUID to the same [client list](identity-profile-environments.md#profile-grants) and verify the deployed policy. |
| A user registers under A2 | For email sign-up, Identity prepares a pending login and confirms the account after verification. A user needs no Profile to authenticate. Each consumer decides whether to create a Profile later. |
| A customer or website needs a Profile without a login | The consumer chooses a unique row GUID in A2. Creating the Profile creates neither a login nor a user. |

This is an environment-wide trust decision for each backend. It supersedes
the earlier proposal to pair each client with a partition. App IDs organize
data and constrain **user assertions**. They do not isolate a trusted
workload from other apps. A workload that needs only A1 cannot safely be
added under this contract. Keep enforcement of end-user access in the
consumer, even on a host serving only one app.

## Integrating a consumer

1. Choose the logical application GUIDs your own service supports.
   Select the appropriate application for registration and sign-in. For
   Invoicing, use the intended management group's GUID.
2. Validate the signed assertion against that expected application. Verify
   issuer, signature, lifetime, audience and matching application claim.
   Reject a token for A1 in an A2 transaction. Enforce the user's authority
   over the requested business records separately.
3. Register the workload client ID only if it can be trusted across all
   apps in that environment. Obtain an app-only token for the Profile API. The SDK's
   [`ProfileOptions.ProfileAppID`](https://github.com/niobium-nz/Niobium/blob/59ca77572d04ce58fc0ed1384420fce05dbbc494/Niobium.Platform.Profile/ServicePrincipalProfileService.cs#L41-L47)
   selects the Entra resource receiving that token. It serves a different
   purpose from the logical App ID, the directory tenant, a deployment
   principal or an OAuth client.
4. Send the authorized App ID and Profile ID to the
   [same-environment endpoint](identity-profile-environments.md).
   The [shared client](https://github.com/niobium-nz/Niobium/blob/59ca77572d04ce58fc0ed1384420fce05dbbc494/Niobium.Profile/GenericProfileService.cs#L20-L32)
   places both arguments directly in the route. Invoicing uses
   `(managementGroupId, billerId)` for a biller profile.
5. In TEST verify authorized reads, rejected operations, direct user
   isolation across apps and missing rows. Keep credentials and profile data out of
   logs. Never try a different partition or environment to recover a
   missing record.

### Matching Invoicing to Identity

This is a [consumer example](https://github.com/niobium-nz/Niobium.Invoicing/blob/main/docs/identity-profile-environments.md).
In Azure, open the
**user-assigned managed identity attached to the Invoicing Function App**.
Include its **Client ID** in `PROFILE_APP_CLIENT_IDS` in the matching Identity
environment. These read-only commands return that field in the selected Azure subscription.

```sh
az identity show -g rg-niobium-invoicing-test -n niobiuminvoicing-id-test --query clientId -o tsv
az identity show -g rg-niobium-invoicing-prod -n niobiuminvoicing-id-prod --query clientId -o tsv
```

The principal/object ID identifies the service principal for Azure RBAC.
The GitHub Actions client deploys code. The ChatGPT client initiates OAuth.
None of those values belongs in `PROFILE_APP_CLIENT_IDS`. The Profile API's
Entra resource and directory remain `IdentityAPIOptions.ApplicationID` and `TenantID`.

Configure `IDENTITY_APPLICATION_ID` **in Invoicing only**. The logical GUID
must match the intended management group, the App ID segment of the Login
partition and its Profile partition, when one exists. Changing the GUID
does not migrate accounts or data. See [storage keys](#how-identity-stores-registrations).

One Invoicing group needs only the primary application GUID. Leave
`IDENTITY_ADDITIONAL_APPLICATION_IDS` unset. When another group shares
the host, add its GUID in Invoicing. The user chooses a group in the
browser and the first attempt binds it to that OAuth transaction. For
multiple groups the API requires `X-Invoicing-Application` on registration
and application exchange. Invoicing checks that selection against its own
list and the verified assertion. All groups share a single managed identity
in the tier for both GetProfile and SetProfile. Each production group
needs its own [verification email setup](email-registration.md#production-delivery).
Changing the primary GUID cannot migrate the old pilot account or assign its invoices.

## How Invoicing establishes a biller

Invoicing uses one billing profile per biller. The following two paths
use the same Profile API keys. The relationship to a user account is an
Invoicing rule. Identity keeps Profile IDs generic for other consumers.

### A user registers as a biller

The [public onboarding design](https://github.com/niobium-nz/Niobium.Invoicing/issues/94)
lets anyone with a valid Identity ID token for A1 register their own biller
in Invoicing for free. No operator assignment or separate permission grant
is needed. Identity account creation and Invoicing biller registration
are separate steps.

For this path, **Login.User = User.ID = biller ID = billing Profile row key**.
If several login methods point to U1, all of them lead to the same biller
and profile at `(A1, U1)`. A user can act for only that biller.

[Invoicing implements a registration API and browser form](https://github.com/niobium-nz/Niobium.Invoicing/blob/main/docs/identity-business-binding.md#register-a-biller).
They share the same registration rules in TEST and PROD. A new user can
start with verified email. An existing password account can still sign in.

1. Invoicing verifies the user's Identity assertion and uses GetProfile
   with the verified group and user IDs. Returning billers continue the
   original OAuth flow. An actually received Profile GET 404 can lead to
   the ordinary missing-Profile registration path; a denial, conflict or
   timeout is not absence. Apply the existing business and authorization
   rules. The read itself grants no access and initiates no write.
2. A first-time biller enters business and billing details. The Invoicing
   server validates the form, derives both keys from the authenticated
   context and calls Identity SetProfile with `If-None-Match: *` to create
   `(A1, U1)`. A conflict or uncertain response requires a read of the same
   keys. Never overwrite another submission to finish registration.
3. After confirming the save, Invoicing resumes the original authorization
   transaction. Later invoice issuance uses the saved billing information.

Invoicing owns the one-user, one-biller, one-group rule. Before establishing a new `BillerHome` reservation, it checks other
configured groups for an existing Profile for the same user. Conflicting profiles require investigation.
Identity itself can store the same row GUID independently under A1 and A2.

The browser submits `POST /oauth/register` to Invoicing before an MCP
authorization code can be issued. An API client submits `POST /biller/registration`
with its Identity assertion and can then retry `POST /token`. All three
routes belong to the consumer. Identity receives Profile calls from the
consumer's workload. Keep application tokens and MCP grants separate.

### A trusted website issues invoices without a user

This [Invoicing integration](https://github.com/niobium-nz/Niobium.Invoicing/blob/main/docs/identity-business-binding.md#trusted-website-biller)
assumes an operator-provisioned billing Profile at `(A1, W1)`.
It gives no authority to create production rows during verification. The website needs no Login or
User row and bypasses the interactive registration page.

An authorized backend uses its Azure Service Bus send permission to submit
an invoice command to the private `issueinvoicecommand` queue with
`Tenant = A1` and `BillerID = W1`. Invoicing trusts the RBAC-authorized
producer for that identity, validates the command and calls GetProfile for
`(A1, W1)` when issuing a new invoice. This trust applies only to the
private queue. A browser user cannot claim W1 by supplying its ID.

## Deployment status

[Invoicing #104](https://github.com/niobium-nz/Niobium.Invoicing/pull/104)
implemented public biller registration and superseded the single-account
pilot. The [release evidence](authentication/rollout-and-acceptance.md#registration-release-evidence)
distinguishes deployed TEST registration from production deployment,
real email delivery and a live ChatGPT session. Verify the running release
before relying on an enabled feature.

The [deployment guide](identity-profile-environments.md#profile-grants)
covers trusted client IDs, operation permissions, removal and verification.

Invoicing biller registration requires both GET and PUT in the selected
application. Email sign-up is open to every nonempty App ID. [Create-only SetProfile](https://github.com/niobium-nz/Niobium.Identity/issues/14)
does not grant write access by itself.

For Invoicing, see [public onboarding](https://github.com/niobium-nz/Niobium.Invoicing/issues/94),
[validation across groups](https://github.com/niobium-nz/Niobium.Invoicing/issues/95)
and the [consumer documentation task](https://github.com/niobium-nz/Niobium.Invoicing/issues/97).
