# Verified email registration and sign-in

Niobium.Identity verifies control of an email address for one registered
application. The consumer owns the browser, account selection, OAuth
transaction and any later business registration. Invoicing uses its selected
management group as the App ID. A valid Identity account can exist without a
Profile. See [examples](profile-applications.md) and
[the owner decision](https://github.com/niobium-nz/Niobium.Identity/issues/17).

## Consumer contract

1. Resolve a registered application in the same environment. Bind it to the
   original browser session and its request proof. Send
   `POST /applications/{app-guid}/email-challenges` over HTTPS with
   `Content-Type: application/json` and one field,
   `{"email":"person@example.invalid"}`. The example is synthetic. Never
   send client credentials, a profile ID, a user ID or a delivery override.
   Use a bare ASCII mailbox. The current Notification destination limit is
   50 characters. Keep the address spelling unchanged through redemption.
   When an existing Login matches that spelling, Identity uses its original
   row and User ID. Otherwise it looks up or creates the address with the
   local part unchanged and the domain in lowercase.
2. HTTP 202 contains only `{"challengeId":"<guid>"}`. This confirms the request
   was accepted. It says nothing about account existence or mailbox delivery.
   Keep the ID, application and address bound to the same transaction.
   An invalid request returns 400, a disabled app returns 404, throttling
   returns 429 and a failed dependency can return 503. Do not issue access
   after any of these failures. Restart an expired flow with a new request.
3. Prompt for exactly eight digits, retaining leading zeros. For a successful
   TEST request use the operator procedure below. In production the person
   receives the code through Niobium.Notification. Submit `POST /auth` with
   the existing Basic envelope. Base64-encode the UTF-8 representation of
   `<app-guid>|<email>:EMAIL:<challenge-as-32-hex-digits>:<eight-digit-code>`.
   Use TLS, send no query parameters, reject redirects and never log headers,
   form values or assertions. The separate `PIN:` method is still available
   for existing password users. The previous unverified email challenge stub
   and its legacy codes cannot establish an email session.
4. Require HTTP 200 and exactly one bearer assertion from the Authorization
   response header. Validate its signature, issuer, lifetime, subject and
   selected audience/application. Deny an unknown or switched app. A consumer
   must not automatically link an email to a similarly named password login.
   Reuse the signed user GUID when different login methods already point to it.
5. A first sign-in creates the Identity user. The consumer can now ask for
   its own registration details. Invoicing checks the billing profile using
   `(App ID, verified User ID)` and can create it using its authorized
   workload. A website biller or customer without an account never needs
   to enter this sign-in flow.

## Operator setup

| Setting or resource | Scope and purpose |
| --- | --- |
| `EMAIL_REGISTRATION_APP_IDS` | GitHub environment variable with comma-separated, nonempty, distinct registered App GUIDs. Empty disables the feature. Configure only approved apps. An app's Profile workload grant does not opt it into registration. |
| `EMAIL-VERIFICATION-KEY` | Independent random 32-byte secret encoded in Base64 in each Identity Key Vault. The deployment projects only a Key Vault reference. Never reuse an assertion, OAuth, storage or password key. |
| `Login` and `User` | The existing Identity tables for this tier. No consumer application needs direct Table permissions. |
| Production Notification | The production Identity managed identity needs sender access to the production `notifycommand` queue. Provision the template described below for every participating app before activation. |

Use [the approved environment map](identity-profile-environments.md). Prepare
the key privately, check Key Vault resolution and deploy the corresponding
consumer. When changing the allowlist, run the deployment with
`force_provision`. The [settings check](../scripts/email_registration.py)
rejects stale registrations, extra indexes and incorrect vault references.
An unavailable or unresolved verification key disables challenges for that
app. Rotating it invalidates outstanding codes.

### TEST inspection

After publishing, the [TEST route check](../scripts/email_registration.py)
sends only JSON `null` or `{}` to the TEST host. It checks rejection of bad
input, an unregistered application and the `no-store` response. Each enabled
application must reach address validation, which also requires a working
verification key. These requests cannot issue a code or create an account.
A pass with zero enabled applications establishes route availability only.
Production does not run this check.

The approved TEST host uses the same verification and identity rules.
It never invokes Notification or Resend for sign-up. The operator retrieves
only the requested row in `niobiumidentitystdtest`, table `Login`, partition
`60|<app-guid>`. For an ordinary email, check the original spelling first.
If that row does not exist, use the address with the domain in lowercase.
For reserved generated addresses use only `synthetic|<email>`.
Read `TestEmailCode` privately and enter it in the original UI. The code
cannot be obtained through a public HTTP response. The runtime determines this mode from the approved
host identity. A request or a setting called `TEST_ENVIRONMENT` cannot switch
production into inspection mode.

Invoicing's separate TEST runners can use short-lived, read-only, HTTPS Table
service SAS credentials. Scope each to the exact email partition of one test
application. Only for generated TEST addresses of the exact form
`<three lowercase ASCII letters>-<32 lowercase hex digits>@test.invalid`,
Identity stores a Login row key of `synthetic|<email>`. The separator is
forbidden in an ordinary email login. Normal addresses, even those beginning
with the same letters, stay outside the reserved ranges. Domain casing
cannot move a reserved TEST login into an ordinary row. Production uses
ordinary email keys. The browser always submits the email alone.

Issue readers only after the provider enforces this separation. Use
`synthetic|ivc-` through `synthetic|ivc-~` for candidate tests and
`synthetic|ivt-` through `synthetic|ivt-~` for the independent test suite.
A credential can read that suite's synthetic range within one application.
It is not tied to one run. The test requests only its own fresh row. Never
grant access to unprefixed email keys, other Login rows, Users or Profiles.
Before giving a reader to a runner, verify Azure TEST accepts an in-range
point read and denies reads outside the range. Use random unused keys and
select only `PartitionKey` for this check. Azurite allowed an out-of-range
read in a local check, so it cannot establish Azure access boundaries.
The consumer's runner secret is `TEST_IDENTITY_LOGIN_READ_SAS`. Review
retention of synthetic accounts and profiles with both service owners.
Ordinary invoice email delivery is a separate test.

### Production delivery

The approved production Identity host uses its managed identity to send
`NotifyCommand` to `niobiumnotify-sb-prod.servicebus.windows.net`, queue
`notifycommand`. The template tenant is the enabled logical App GUID. The
channel is `EmailVerification`. Configure a verified sender, the application
name and a template with `{{VERIFICATIONCODE}}` and `{{VALIDITYMINUTES}}`
in the body. Use a subject such as “Verify your email”. Keep codes out of
subject lines, telemetry and delivery identifiers. Example body follows.

> Enter {{VERIFICATIONCODE}} in the sign-in window you opened. The code
> expires in {{VALIDITYMINUTES}} minutes. If you did not request this code,
> ignore this message.

The message ID is derived from the challenge GUID and has a ten-minute
queue lifetime. Restrict broker, delivery record and provider access because
the message body necessarily includes a short-lived credential. An enqueue
acknowledgement does not confirm final delivery. Production smoke testing
must not send live codes or create test users.

## Storage, limits and recovery

### Existing email accounts

Older Login keys preserved domain casing. For example, when the submitted
address is `person@EXAMPLE.COM`, both challenge operations check that
exact row before `person@example.com` within the same app. If the first row
exists it wins, even if the account is disabled or the proof is invalid.
Neither operation merges accounts, moves rows or retries another record
after authentication fails. New ordinary accounts use the lowercase domain
and share a resend limit across domain spellings. An older mixed-case row
requires the original spelling. These are bounded key lookups. There is
no case-insensitive partition scan or automatic migration.

### Challenge lifetime and recovery

The [Login model](../src/Niobium.Identity.API.Core/Login.Email.cs) stores
one active challenge per app and address. The code is random and verification
uses an HMAC bound to the app, address and challenge. A pending new Login
has an empty User ID until verification. A fresh code supersedes the previous
one. Each code expires in ten minutes. Five failed attempts exhaust it.
Resending an outstanding code requires a minute. A successfully consumed
challenge allows a new sign-in immediately. Five sends per hour per address
and app are allowed. The deployment also limits requests to 30 per minute
per worker process. Account for scale-out when setting upstream abuse limits.

Each attempt updates the exact ETag before Identity can resolve a user.
Success or exhaustion clears the verification proof and the TEST code.
An untouched expired value cannot authenticate and is replaced at the next
request. Production Login stores no readable verification code. A partial
write can be completed after another verified request for the same app and
mailbox. Create-only inserts and a matching registration ID prevent overwrites.
Missing or disabled users fail closed. See the [storage tests](../src/Niobium.Identity.API.Core.Tests/EmailRegistrationTests.cs)
and [email handler tests](../src/Niobium.Identity.API.Core.Tests/EmailLoginRequestHandlerTests.cs).

## Local verification

With Azurite Tables available on loopback, run the Identity test project
from the repository root using the .NET 10 SDK.

```sh
IDENTITY_AZURITE=true dotnet run --project src/Niobium.Identity.API.Core.Tests -c Release -- --filter "FullyQualifiedName~EmailRegistrationTests"
```

The [registration tests](../src/Niobium.Identity.API.Core.Tests/EmailRegistrationTests.cs)
call both HTTP handlers in process. They request a code, read the generated
Login key directly, redeem the code and validate the signed assertion with
an ephemeral key. The same address under two apps produces two users.
Returning to either app preserves its user. A mismatched app or replay
cannot obtain an assertion. The test checks that the code is cleared and
no message is sent. It creates and removes isolated local tables. Deployed
host routing, Azure permissions and production delivery require separate
verification.
