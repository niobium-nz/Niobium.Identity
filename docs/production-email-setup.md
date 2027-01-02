# Verify production sign-up email

**Coordinated source candidate, not deployed.** The current candidate registers the typed app-scoped POST, the shared ordinary Notification broker and the existing Profile routes. The legacy deployed evidence below refers to immutable historical source. The owner-approved [trigger-only acceptance](https://github.com/niobium-nz/Niobium.Identity/issues/43#issuecomment-8296636122) retires deployed code inspection/redemption, with full isolated verification tests. Package/fixture and protected rollout are separately required; no actual new route or provider receipt is claimed.

This operator guide verifies the current production delivery implementation read-only. For new design and replacement of the custom Identity sender, use [shared messaging reuse](development/messaging-reuse.md), not the current custom configuration as a new infrastructure pattern.

Identity submits a command to Service Bus. Notification reads the app's
template, renders the message and calls Resend. These checks need no sign-up,
test email or production data change. Use an authorized operator account
and keep credentials, addresses, codes and production IDs private.

Use existing authorized read access for verification. Treat provisioning,
role assignments, template edits and DNS changes as separate operator work.
If access is missing, report the gap without widening permissions.

## 1. Identify the workload and its queue permission

<a id="rule-notification"></a>

<!-- rule:notification -->
For the current production delivery, verify the existing configured workload, queue grant, App ID template, placeholders and sending domain privately. Never send codes in production smoke checks. The historical TEST inspection mechanism is retired. Both configured tiers use the same ordinary composition in the local candidate. Deployed TEST acceptance is notification trigger/handoff only, never inbox or code retrieval/redemption.
<!-- /rule -->

1. In [Azure](https://portal.azure.com/), select the production subscription.
   Open resource group `rg-niobium-identity-prod`, Function App
   `niobiumidentity-func-prod`, then **Identity → User assigned**.
2. Open `niobiumidentity-id-prod`. Record its **Object (principal) ID**
   privately for the comparison below. Azure RBAC assigns roles to that
   principal. The [Function](https://github.com/niobium-nz/Niobium.Identity/blob/04e9f0ec40531630882e95dc320708cbb774e8ce/src/Niobium.Identity.API.Server/NotificationEmailCodeSender.cs)
   selects this identity using its **Client ID**, checked against the retained
   `AzureWebJobsStorage__clientId` and [packaged delivery descriptor](email-registration.md#configured-delivery-and-consumer-presentation).
   The GitHub Actions login deploys resources. The Invoicing workload calls
   Profile. Neither is the sender of registration commands.
3. Open `rg-niobium-notify-prod` → Service Bus namespace
   `niobiumnotify-sb-prod` → **Queues → notifycommand → Access control (IAM)**.
   Open **Role assignments**, filter by **Azure Service Bus Data Sender** and
   locate the managed identity. Match its principal ID and confirm the scope
   is **This resource**, ending in `/queues/notifycommand`. Check the queue
   accepts sends. **Check access** shows inherited permissions and applicable
   deny assignments when investigating effective access.
4. The production [Azure Deployment](../.github/workflows/azure-deploy.yml)
   runs [a metadata check](../scripts/check_notification_sender.py) after
   publication. An operator signed in to Azure CLI in the same subscription
   can repeat it from this repository with `python3 scripts/check_notification_sender.py`.
   It checks attachment and the direct, unconditional queue role without
   sending anything. It cannot prove delivery or rule out an Azure deny
   assignment or network restriction.

[Bicep](../infra/main.bicep) passes the Function identity's principal ID
to the [sender module](../infra/notification-sender.bicep) for the matching
[TEST or PROD queue](development/messaging-reuse.md#verify-access-to-the-existing-notification-queue).
The existing TEST login fixture still sends no email.
The deployment principal needs deployment and role assignment
permissions at the relevant scopes in the Notification resource group.
The module uses the existing queue. It grants no receive, queue management,
storage or namespace-wide access. No additional GitHub setting is needed.
Allow [up to five minutes for propagation](https://learn.microsoft.com/en-us/azure/service-bus-messaging/service-bus-managed-service-identity).
If Azure reports a duplicate assignment, inspect the existing scope, role
and principal before reconciling it. Do not add a second manual grant.

## 2. Find the correct template and body

1. Use the logical App ID for the production registration. For Invoicing,
   open [GitHub environments](https://github.com/niobium-nz/Niobium.Invoicing/settings/environments)
   → **prod → Environment variables → IDENTITY_APPLICATION_ID**.
   Use the standard lowercase GUID with hyphens. Repeat for any additional
   participating app. A biller ID selects a different invoice template.
2. In Azure Storage Explorer, sign in with your authorized Microsoft Entra
   account. Choose the production subscription and **Storage Accounts →
   niobiumnotifystdprod → Tables → Template**. Filter on both keys, replacing
   the angle-bracketed text with the actual app GUID.

   ```text
   PartitionKey eq '<app-guid>' and RowKey eq 'EmailVerification'
   ```

3. Inspect the matching row. A permission error leaves its existence unknown.
   An authorized read that returns no match means the app needs a template.
   A Notification operator can use these fields for setup. Preserve a working row.

   | String field | What to check |
   | --- | --- |
   | `From` | Bare address at the verified sending domain from step 3 |
   | `FromName` | Application display name, for example `Niobium Invoicing` |
   | `Subject` | A nonempty subject such as “Verify your email”. Keep codes out of it. |
   | `Blob` | File path relative to the app directory, for example `EmailVerification.html` |

4. On the same account open **Blob Containers → templates** and select
   the directory named for the app GUID.
   Follow the exact, case-sensitive path in `Blob`. Read the body privately.
   With the example above, the full path is
   `templates/<app-guid>/EmailVerification.html`. The body must include
   both uppercase placeholders exactly. A minimal body looks like this.

   ```html
   <p>Enter {{VERIFICATIONCODE}} to verify your email.</p>
   <p>This code expires {{VALIDITYMINUTES}} minutes after we issued it.</p>
   <p>If you did not request this code, ignore this message.</p>
   ```

   Keep the code as text so leading zeros survive. `{{VALIDITYMINUTES}}`
   gives the full lifetime from issuance. Queue delays and delivery retries
   use part of that time. Check that the stored body does not promise a
   fresh ten minutes from receipt.

5. Table and blob access are separate. An operator can use **Storage Table
   Data Reader** on the table and **Storage Blob Data Reader** on the container.
   If access is denied, use the Notification operator's existing authorized
   access. Avoid sharing storage keys or expanding the Actions runner's access.

## 3. Check the Resend sending domain

1. Take the exact part after `@` in the template's `From` address. For
   `signups@mail.example.com`, check `mail.example.com`. Resend verifies
   [each sending domain or subdomain separately](https://resend.com/docs/add-a-domain).
   A verified parent, a return-path hostname or the Function's API domain
   does not establish this subdomain's status.
2. Open [Resend Domains](https://resend.com/domains) in the team that owns
   the key used by **production Notification**. Select that domain. Look
   for **Verified** with sending enabled. For a [partial status](https://resend.com/docs/dashboard/domains/manage-domains),
   inspect the **Records** tab and confirm the sending capability specifically.
   Receiving mail is optional. Record any outstanding sending or fallback
   record separately. Pending or failed sending verification needs follow-up.
3. For separately authorized setup, the domain owner can choose **Add Domain**, enter the exact
   domain and select a region. In **Records**, copy the precise sending DNS
   records shown by Resend to the DNS provider. These can include DKIM,
   SPF and return-path MX or provider-specific CNAME records. Preserve
   existing inbound mail routing. Choose **Verify DNS Records** and allow
   DNS changes to propagate. [Resend's setup steps](https://resend.com/docs/add-a-domain)
4. In [API Keys](https://resend.com/api-keys), have the operator confirm the
   production key permits sending for this domain. Check any domain restriction
   on the active key using [key metadata](https://resend.com/docs/dashboard/api-keys/introduction).
   Notification uses a domain-specific key when configured, otherwise its
   global key. Never reveal or rotate the key for this check. Resend requires
   [no separate sender mailbox registration](https://resend.com/docs/knowledge-base/how-do-I-create-an-email-address-or-sender-in-resend).

Report the queue assignment, template row, body placeholders, sending status
and key scope as verified, missing or inaccessible. This establishes
configuration readiness. A broker acknowledgement or a successful audit
cannot prove inbox delivery. The historical [TEST inspection](email-registration.md#test-inspection) route is retired and must not be used. The owner-approved [current TEST trigger-only design](development/messaging-reuse.md) uses the ordinary configured same-tier Notification handoff; verify initiation only, never inbox/code retrieval or redemption. It is not a production smoke send.
