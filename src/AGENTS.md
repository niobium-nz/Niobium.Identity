# Identity source and tests

Apply the [root instructions](../AGENTS.md) first. Include the planned source and
test paths in the context lookup. Trace the change through the [host registrations](../docs/development/build-and-test.md#follow-a-request)
and test it at the boundary that enforces the rule.

- For login, check [registered handlers and assertion headers](../docs/authentication/authentication-contract.md) and [email verification](../docs/email-registration.md). Preserve the password handler and account-link safety. For the coordinated [key cutover](../docs/development/key-cutover-impact.md), existing password verifiers need not survive a changed hash key; document the reset/sign-in impact without migrating existing data.
- For Profile, check [authorization](../docs/authentication/profile-authorization-implementation.md) before [reads or writes](../docs/profile-applications.md#reading-and-creating-a-profile). Test denial before storage, [field spelling and concurrent merges](../docs/profile-applications.md#conditional-updates-and-field-casing). Every merge checks the exact observed row ETag.
- For Table changes, check [key compatibility](../docs/model-contracts.md) and exercise existing rows, concurrency and retries against loopback Azurite. Report inconclusive tests explicitly.
