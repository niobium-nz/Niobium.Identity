# Applications, accounts and profiles in Niobium.Identity

Niobium.Identity is a centralized authentication and Profile service.
An **App ID** identifies one logical application registered with Identity.
Several applications can run on one host. The hostname locates a service.
It does not decide which application owns a login or a profile.

Invoicing uses this model to serve multiple management groups. It registers
each group as a separate Identity application and uses the group's GUID as
the App ID. For group A1, **management group ID, Identity App ID, expected
Identity assertion audience and Profile partition all equal A1**. A second
group A2 on the same host uses A2 throughout. Identity treats A1 and A2 as
generic applications. Invoicing gives them their business meaning.

This guide records the [provider and consumer design](https://github.com/niobium-nz/Niobium.Identity/issues/12)
and [storage contract](https://github.com/niobium-nz/Niobium.Identity/issues/13)
clarified on 16 December 2026 NZDT. See [deployment status](#deployment-status)
before configuring an environment.

## How Identity stores registrations

The following examples use A1, A2, U1, C1 and W1 as short labels for GUIDs.
Use actual GUIDs in API calls.

| Table | Partition key | Row key | Meaning |
| --- | --- | --- | --- |
| `Login` | `<authentication kind>\|<App ID>` | Trimmed login identity | The `User` column points to the account GUID. |
| `User` | First eight hexadecimal characters of the user GUID | Full user GUID | The account. Its partition prefix comes from its ID. |
| `Profile` | App ID | Consumer-selected Profile ID | Optional data for an entity the app identifies. |

### A registered user without a profile

1. A user registers under A1 using the synthetic address `person@example.invalid`.
   [Email has authentication kind 60](https://github.com/niobium-nz/Niobium/blob/15f1f77b19f4880993d32459e706adbaa0ca22cc/Niobium.Identity/AuthenticationKind.cs#L23-L29).
   The Login partition is `60|A1`. Splitting on `|` gives the numeric kind
   first and the app selected at registration second. The login identity
   is the row key. Other kinds can use a username or phone number.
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
change where Invoicing currently stores its own customer records.

## How Identity authorizes Profile access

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
  checks the verified caller client ID, requested App ID, operation and any
  required role. The consumer authorizes the end user's business action.
  An authorized service can work with C1 without requiring C1 to sign in.

### Reading and creating a Profile

Use HTTPS and a bearer credential. A missing or malformed bearer header
returns 401. Identity returns 403 for a denied operation. Stop on either.

| Request | Result |
| --- | --- |
| GET | 200 returns the row and ETag. Only an authorized lookup that finds no row returns 404 with `Niobium-Profile: missing`. |
| PUT with `If-None-Match: *` | 201 creates the row. An existing row, concurrent winner or retry returns 412 and leaves the row intact. |
| PUT without a creation condition | 200 merges supplied properties into an existing row. Include the current `ETag` in the JSON object for optimistic concurrency. A stale ETag returns 412. An absent row returns 404. |

For example, an authorized workload can create a customer with no login.

```http
PUT /profile/aaaa1111-1111-4111-8111-111111111111/cccc1111-1111-4111-8111-111111111111 HTTP/1.1
Authorization: Bearer <workload-token>
Content-Type: application/json
If-None-Match: *

{"Name":"Example customer","Active":true}
```

Use a JSON object containing Table-compatible scalar properties. The server
takes both keys from the authorized route and ignores keys and timestamps
in the body. Null fields are omitted. Empty data, nested objects, conflicting
preconditions and an ETag on create return 400. Check HTTP status explicitly.
After 412 or an uncertain response, read the same authorized pair and validate
the existing data against the consumer's schema before proceeding. Never
retry registration as an unconditional merge. A missing table returns 503 without the missing marker. Treat an unmarked 404, denied
access, malformed response or outage as a failed lookup. The SDK's shared
merge helper does not enforce create-only semantics.

### Workload grants

| Setting | Purpose |
| --- | --- |
| `PROFILE_APP_CLIENT_ID` | Client ID of the Azure managed identity the application uses for service calls. |
| `PROFILE_APP_ID` | One logical App GUID or several comma-separated GUIDs for this workload. |
| Read and write permissions | Grant GET and PUT independently. A required role adds a condition to the grant. |

Authorize complete pairs. For example, a host serving A1 and A2 can use
workload W with `PROFILE_APP_ID` set to the GUIDs for A1 and A2. The
default grants permit GET and PUT on both apps. Access to A3 remains denied.
Registration is open on every registered app, including read-only consumers.
The user need not have any Profile. Removing A1 must preserve A2.
A different workload needs its own registrations. Sharing a host never grants
access by itself.

Invoicing sets `IDENTITY_APPLICATION_ID` to its default management group
GUID. For a single group, use that same GUID for `PROFILE_APP_ID` in
Identity. The two repositories deploy separately. Keep the Azure workload
client GUID in `PROFILE_APP_CLIENT_ID` separate from the group GUID.
See [how to look up the client and compare the two environments](#matching-invoicing-to-identity).

## Integrating a consumer

1. Identify the logical applications you serve. Register each with Identity.
   Select the appropriate application for registration and sign-in. For
   Invoicing, use the intended management group's registered GUID.
2. Validate the signed assertion against that expected application. Verify
   issuer, signature, lifetime, audience and matching application claim.
   Reject a token for A1 in an A2 transaction. Enforce the user's authority
   over the requested business records separately.
3. Register the workload client ID and allowed App IDs and operations for
   each environment. Obtain an app-only token for the Profile API. The SDK's
   [`ProfileOptions.ProfileAppID`](https://github.com/niobium-nz/Niobium/blob/15f1f77b19f4880993d32459e706adbaa0ca22cc/Niobium.Platform.Profile/ServicePrincipalProfileService.cs#L41-L47)
   selects the Entra resource receiving that token. It serves a different
   purpose from the logical App ID, the directory tenant, a deployment
   principal or an OAuth client.
4. Send the authorized App ID and Profile ID to the
   [same-environment endpoint](identity-profile-environments.md).
   The [shared client](https://github.com/niobium-nz/Niobium/blob/15f1f77b19f4880993d32459e706adbaa0ca22cc/Niobium.Profile/GenericProfileService.cs#L20-L32)
   places both arguments directly in the route. Invoicing uses
   `(managementGroupId, billerId)` for a biller profile.
5. In TEST verify authorized reads, rejected operations, cross-app
   isolation and missing rows. Keep credentials and profile data out of
   logs. Never try a different partition or environment to recover a
   missing record.

### Matching Invoicing to Identity

This is a [consumer example](https://github.com/niobium-nz/Niobium.Invoicing/pull/79).
Configure `PROFILE_APP_CLIENT_ID` and `PROFILE_APP_ID` in Identity for this integration. In Azure, open the
**user-assigned managed identity attached to the Invoicing Function App**.
Copy its **Client ID** into `PROFILE_APP_CLIENT_ID` in the matching Identity
environment. These read-only commands return that field in the selected Azure subscription.

```sh
az identity show -g rg-niobium-invoicing-test -n niobiuminvoicing-id-test --query clientId -o tsv
az identity show -g rg-niobium-invoicing-prod -n niobiuminvoicing-id-prod --query clientId -o tsv
```

The principal/object ID identifies the service principal for Azure RBAC.
The GitHub Actions client deploys code. The ChatGPT client initiates OAuth.
None of those values belongs in `PROFILE_APP_CLIENT_ID`. The Profile API's
Entra resource and directory remain `IdentityAPIOptions.ApplicationID` and `TenantID`.

For a single group, use **one existing management group GUID in two repositories**.
GitHub scopes environment variables to a repository. Each deployment needs
its own copy of the same logical App ID.

| Repository | Setting | What the service does with it |
| --- | --- | --- |
| Niobium.Invoicing | `IDENTITY_APPLICATION_ID` | Selects the default registered app for sign-in and validates the signed assertion audience. |
| Niobium.Identity | `PROFILE_APP_ID` | Registers the apps the calling workload can access. Each App ID selects a Profile partition. |

Check the GUID against the **intended environment's** existing group, the
app segment of the `Login` partition and, when present, the `Profile`
partition. Changing a setting does not move records. A new GUID can make
existing accounts or profiles appear missing. See [storage keys](#how-identity-stores-registrations).

**For one group leave `IDENTITY_ADDITIONAL_APPLICATION_IDS` unset.**
The [Invoicing pilot workflow](https://github.com/niobium-nz/Niobium.Invoicing/blob/55398edb29d8f17b9ccdfe5abb3d6bf0ec451887/.github/workflows/azure-deploy.yml)
uses one application and separate fixed account and group bindings.
Changing an App ID neither enables public onboarding nor replaces those bindings.

Only after the [multi-group Invoicing rollout](https://github.com/niobium-nz/Niobium.Invoicing/issues/95)
has deployed both the new workflow and service in this environment, add a
second group if needed. Keep the same client and default app. Include both
GUIDs in `PROFILE_APP_ID` and add the second GUID to
`IDENTITY_ADDITIONAL_APPLICATION_IDS` in Invoicing. Verify both groups in TEST.
Identity accepts [email sign-up](email-registration.md) automatically for
each registered app. A user may have no Profile. Biller registration needs
both GET and PUT.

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

The [planned registration Web API and page](https://github.com/niobium-nz/Niobium.Invoicing/issues/98)
complete the MCP OAuth sign-in journey.

1. Invoicing verifies the user's Identity assertion and uses GetProfile
   with the verified group and user IDs. Returning billers continue the
   original OAuth flow. Only a confirmed missing billing profile leads
   to registration. A failed or denied lookup is an error.
2. A first-time biller enters business and billing details. The Invoicing
   server validates the form, derives both keys from the authenticated
   context and calls Identity SetProfile to create `(A1, U1)`.
3. After confirming the save, Invoicing resumes the original authorization
   transaction. Later invoice issuance uses the saved billing information.

### A trusted website issues invoices without a user

An operator manually creates a website's billing profile directly in
Identity's Profile table at `(A1, W1)`. The website needs no Login or
User row and bypasses the interactive registration page.

An authorized backend uses its Azure Service Bus send permission to submit
an invoice command to the private `issueinvoicecommand` queue with
`Tenant = A1` and `BillerID = W1`. Invoicing trusts the RBAC-authorized
producer for that identity, validates the command and calls GetProfile for
`(A1, W1)` when issuing a new invoice. This trust applies only to the
private queue. A browser user cannot claim W1 by supplying its ID.

## Deployment status

The Invoicing sign-in and biller flow above describes the intended consumer
behavior. The [single-account pilot at `55398ed`](https://github.com/niobium-nz/Niobium.Invoicing/blob/55398edb29d8f17b9ccdfe5abb3d6bf0ec451887/docs/identity-business-binding.md)
uses fixed bindings. Verify the active Invoicing release separately
before relying on public registration or additional groups.

The [runtime policy](../src/Niobium.Identity.API.Core/IdentityAPIOptions.cs)
supports different rights per client and application. The
[deployment guide](identity-profile-environments.md#profile-grants)
explains per-environment grants and how to remove a single pair. See [environment naming](https://github.com/niobium-nz/Niobium.Identity/issues/10)
and [multi-application provisioning](https://github.com/niobium-nz/Niobium.Identity/issues/11).

Invoicing biller registration requires both GET and PUT in the selected
application. Email sign-up is open to every registered app. [Create-only SetProfile](https://github.com/niobium-nz/Niobium.Identity/issues/14)
does not grant write access by itself.

For Invoicing, see [public onboarding](https://github.com/niobium-nz/Niobium.Invoicing/issues/94),
[validation across groups](https://github.com/niobium-nz/Niobium.Invoicing/issues/95)
and the [consumer documentation task](https://github.com/niobium-nz/Niobium.Invoicing/issues/97).
