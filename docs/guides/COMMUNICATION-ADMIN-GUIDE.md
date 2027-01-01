# Communication Account Administration Guide - Release 2

> **Last Updated**: March 12, 2026
> **Purpose**: Complete administrative guide for managing the Email Communication Service R2 in Dataverse — covering communication account management, send modes, inbound monitoring, document archival, verification, and troubleshooting.
> **Applies To**: Dev environment (`spaarkedev1.crm.dynamics.com`, `spe-api-dev-67e2xz.azurewebsites.net`)
> **Release**: R2 (replaces email activities, Server-Side Sync retirement)

---

## Table of Contents

- [Overview](#overview)
- [Key Concepts](#key-concepts)
- [How to Add a New Communication Account](#how-to-add-a-new-communication-account)
- [Account Types and Send Modes](#account-types-and-send-modes)
- [Field Reference - Complete Schema](#field-reference)
- [Inbound Monitoring Configuration](#inbound-monitoring-configuration)
- [Document Archival Configuration](#document-archival-configuration)
- [Daily Send Limits and Tracking](#daily-send-limits-and-tracking)
- [Association Resolution](#association-resolution)
- [Verification Status and Testing](#verification-status-and-testing)
- [Graph Subscription Lifecycle](#graph-subscription-lifecycle)
- [Security Configuration](#security-configuration)
- [Admin Views and Forms](#admin-views-and-forms)
- [Common Scenarios](#common-scenarios)
- [Troubleshooting](#troubleshooting)

---

## Overview

Communication accounts (`sprk_communicationaccount`) are the central configuration point for all email communication in Spaarke R2. Each account represents a mailbox that the BFF API can send from, receive to, or both. This replaces the previous fragmented approach (appsettings.json + Server-Side Sync) with a unified Graph-based system.

**Release 2 Highlights**:
- **Unified Configuration**: All mailbox settings in Dataverse — no code deployments needed
- **Graph-Based Inbound**: Webhook subscriptions + backup polling replace Server-Side Sync
- **Send Modes**: Shared mailbox (app-only) and Individual (OBO delegated)
- **Document Archival**: Email and attachments automatically archived as .eml + linked documents
- **Archival Control**: Opt-in/opt-out configuration for incoming and outgoing email
- **Admin Verification**: Test mailbox connectivity with one click

---

## Key Concepts

| Concept | Description |
|---------|------------|
| **Communication Account** | A mailbox configuration record in Dataverse (`sprk_communicationaccount`). Represents a shared mailbox, service account, or user account that the system can send from or monitor for incoming email. |
| **Send Mode** | How an email is sent. **Shared Mailbox** (app-only auth to shared mailbox, default) or **User** (delegated OBO auth to user's own mailbox). |
| **Account Type** | The authentication method: **Shared Account** or **Service Account** (both app-only, differ by licensing), or **User Account** (OBO delegated). Determines which send modes are available. |
| **Receive-Enabled** | When Yes, the BFF API monitors this mailbox for incoming email via Graph webhooks + backup polling. Creates `sprk_communication` records automatically. |
| **Archive Opt-In/Out** | When both defaults are Yes, incoming and outgoing email are automatically archived as .eml files to SharePoint Embedded + linked as documents. Can be toggled per direction. |
| **Verification** | Admin-initiated test that confirms the BFF API has send and/or read permissions on the mailbox. Updates `sprk_verificationstatus` and `sprk_lastverified`. |
| **Graph Subscription** | A webhook subscription created by the BFF's `GraphSubscriptionManager` service. Notifies the system when new email arrives. Expires every 3 days and is auto-renewed. |
| **Backup Polling** | A fallback service (`InboundPollingBackupService`) that queries for missed messages every 5 minutes if webhooks fail. Ensures no email is lost. |
| **Association Resolution** | Automatic linking of incoming emails to matters, contacts, accounts, or other Dataverse entities based on email thread, sender, subject, or mailbox context. |

---

## How to Add a New Communication Account

### Step 1: Create the Account Record in Dataverse

Navigate to the **Communication Accounts** entity in the model-driven app and create a new record.

**Required Fields**:

| Field | Logical Name | What to Enter |
|-------|-------------|---------------|
| Name | `sprk_name` | Human-readable name (e.g., "Central Mailbox", "Billing Department") |
| Email Address | `sprk_emailaddress` | Mailbox email address (e.g., `mailbox-central@spaarke.com`) |
| Display Name | `sprk_displayname` | From header display name (e.g., "Spaarke Legal") |
| Account Type | `sprk_accounttype` | Select: Shared Account, Service Account, or User Account |

**Send Configuration**:

| Field | Logical Name | Notes |
|-------|-------------|-------|
| Send Enabled | `sprk_sendenabled` | Set to **Yes** to allow outbound sending. **No** (the default of a new account) means the application sends nothing from this mailbox, status emails included, also when the account is inactive (unless the same address has an active account set to Yes); a change takes up to 5 minutes. A person's own send from their own mailbox does not depend on it. |
| Is Default Sender | `sprk_isdefaultsender` | Set to **Yes** if this is the fallback sender. Only ONE account should be the default. |

**Receive Configuration**:

| Field | Logical Name | Notes |
|-------|-------------|-------|
| Receive Enabled | `sprk_receiveenabled` | Set to **Yes** to monitor this mailbox for incoming email |
| Monitor Folder | `sprk_monitorfolder` | Folder to watch (default: "Inbox"). Leave blank for Inbox. |
| Auto Create Records | `sprk_autocreaterecords` | Set to **Yes** to auto-create `sprk_communication` records for incoming messages |

**Security Configuration**:

| Field | Logical Name | Notes |
|-------|-------------|-------|
| Security Group Id | `sprk_securitygroupid` | Azure AD security group GUID that scopes Exchange access for this mailbox |
| Security Group Name | `sprk_securitygroupname` | Display name of the security group (informational) |

Save the record.

### Step 2: Configure Exchange Application Access Policy

If this is a new mailbox that the BFF API has not previously been granted access to, you must add it to the Exchange Application Access Policy security group.

> **Skip this step** if the mailbox is already a member of the "SDAP Mailbox Access" security group.

```powershell
# Connect to Exchange Online
Connect-ExchangeOnline

# Add mailbox to the security group
Add-DistributionGroupMember -Identity "SDAP Mailbox Access" -Member "new-mailbox@spaarke.com"

# Verify membership
Get-DistributionGroupMember -Identity "SDAP Mailbox Access" | Format-Table DisplayName, PrimarySmtpAddress

# Disconnect
Disconnect-ExchangeOnline -Confirm:$false
```

**Wait at least 30 minutes** for Exchange Online policy propagation before proceeding.

For full Exchange Application Access Policy setup instructions (including creating the security group and policy from scratch), see [COMMUNICATION-DEPLOYMENT-GUIDE.md](COMMUNICATION-DEPLOYMENT-GUIDE.md#exchange-online-application-access-policy-setup).

### Step 3: Run Mailbox Verification

After the Exchange policy has propagated, verify the account's connectivity:

```bash
# Run verification via BFF API
curl -X POST \
  "https://spe-api-dev-67e2xz.azurewebsites.net/api/communications/accounts/{account-id}/verify" \
  -H "Authorization: Bearer {token}" \
  -H "Content-Type: application/json"
```

Replace `{account-id}` with the `sprk_communicationaccountid` GUID from the Dataverse record.

**What verification tests**:
- If send-enabled: sends a test email from the mailbox
- If receive-enabled: reads recent messages from the mailbox

The endpoint updates the following fields on the account record:
- `sprk_verificationstatus` — Verified (100000000), Failed (100000001), or Pending (100000002)
- `sprk_lastverified` — Timestamp of last verification attempt

You can also click the **Verify** button on the Communication Account form in Dataverse.

### Step 4: Monitor Subscription Status (Receive-Enabled Only)

For receive-enabled accounts, the `GraphSubscriptionManager` background service automatically:
- Creates a Graph webhook subscription on startup
- Renews subscriptions every 30 minutes (when expiry < 24 hours)
- Recreates subscriptions that fail or expire

The following fields are auto-populated by the system:

| Field | Logical Name | Description |
|-------|-------------|-------------|
| Subscription Id | `sprk_subscriptionid` | Graph webhook subscription GUID (system-managed) |
| Subscription Expiry | `sprk_subscriptionexpiry` | When the subscription needs renewal (system-managed) |

**No manual action is required** for subscription management. If a subscription fails, the `InboundPollingBackupService` polls every 5 minutes as a fallback.

---

## Account Types and Send Modes

### Account Types

| Type | Value | Auth Method | Licensing | Send Modes | Receive | When to Use |
|------|-------|-------------|-----------|-----------|---------|------------|
| **Shared Account** | 100000000 | App-only | No license required | Shared Mailbox only | Yes | Firm-wide outbound and inbound monitoring. Most common. |
| **Service Account** | 100000001 | App-only | Has own license | Shared Mailbox only | Yes | Department-specific mailbox (e.g., "Finance Notifications") with its own license. |
| **User Account** | 100000002 | OBO Delegated | User's own license | User (send as self) only | No (out of scope) | Individual user sending via "Send as me" mode. |

### Send Modes

| Mode | Requires Account Type | Auth Method | From Address | Use Case |
|------|----------------------|------------|--------------|----------|
| **Shared Mailbox** (default) | Shared Account or Service Account | App-only (`Mail.Send` Application permission) | Mailbox address from `sprk_communicationaccount.sprk_emailaddress` | Firm-wide email, system notifications, shared mailbox correspondence |
| **User** (OBO) | User Account | Delegated OBO (`Mail.Send` Delegated permission) | Signed-in user's mailbox address | "Send as me" — individual follow-ups sent from user's own mailbox |

### Choosing the Right Configuration

| Need | Account Type | Send Mode | Setup |
|------|--------------|-----------|-------|
| Send from firm-wide mailbox (e.g., legal@domain.com) | Shared Account | Shared Mailbox | Create account, add to Exchange security group, set `sprk_sendenabled = Yes` |
| Monitor shared mailbox for incoming email | Shared Account | (N/A — monitoring separate from send mode) | Create account, set `sprk_receiveenabled = Yes`, wait for subscription |
| Allow user to send from their own mailbox | User Account | User | Create account with user's email, user must consent to app, user selects "Send as me" on form |
| Department-specific mailbox (Finance, HR, etc.) | Service Account | Shared Mailbox | Create account for dept mailbox, add to security group, set `sprk_sendenabled = Yes` |

---

## Inbound Monitoring Configuration

When `sprk_receiveenabled = Yes` on a communication account, the BFF API automatically monitors that mailbox for incoming email via two complementary mechanisms:

### 1. Graph Webhook Subscriptions (Primary)

The `GraphSubscriptionManager` background service:
- Creates a Graph webhook subscription on startup and every 30 minutes
- Automatically renews subscriptions before they expire (within 24 hours of the 3-day max lifetime)
- Recreates subscriptions that fail or expire

**What you need to do**: Just set `sprk_receiveenabled = Yes` on the account. The system handles the rest.

**Fields auto-populated by the system** (read-only):
- `sprk_subscriptionid` — The Graph webhook subscription GUID
- `sprk_subscriptionexpiry` — When the subscription must be renewed (within 3 days)
- `sprk_subscriptionstatus` — Active, Failed, or Pending

### 2. Backup Polling Service (Safety Net)

The `InboundPollingBackupService` scheduled job (`inbound-polling-backup`) runs every 5 minutes as a fallback, once per tick across all BFF instances:
- Queries Graph for messages since the last poll
- Skips messages already processed (checks `sprk_graphmessageid` on existing records)
- Enqueues any missed messages for processing

This ensures no incoming email is lost even if the webhook subscription temporarily fails.

### Configuration Fields

| Field | Logical Name | Value | Purpose |
|-------|-------------|-------|---------|
| Receive Enabled | `sprk_receiveenabled` | Yes/No | Enable/disable inbound monitoring for this mailbox |
| Monitor Folder | `sprk_monitorfolder` | Inbox, Sent, Drafts, etc. | Which folder to watch (default: Inbox) |
| Auto Create Records | `sprk_autocreaterecords` | Yes/No | Auto-create `sprk_communication` records when email arrives |
| Processing Rules | `sprk_processingrules` | JSON object | Filter rules for which messages to process (optional) |

**Example Folder Values**:
- Leave blank for **Inbox** (default)
- `"Sent"` to monitor sent emails
- `"Drafts"` to monitor draft folder (uncommon)
- Any custom folder name created in Outlook

### Shared "Spaarke" intake folder (FR-B1) — configuration, not code

A shared **"drop anything here and Spaarke files it"** intake folder is delivered entirely by the existing
receive-enabled-account mechanism above — **no additional feature or config surface is required** (email-communication-intelligence-r2, task 041, 2026-08-05). To stand one up:

1. Provision a shared mailbox (e.g. `intake@yourfirm.com`) and, in Outlook/Exchange, create the intake folder (e.g. **`Spaarke`**).
2. Create a `sprk_communicationaccount` record for that mailbox (see "How to Add a New Communication Account") with:
   - `sprk_receiveenabled = Yes`
   - `sprk_monitorfolder = "Spaarke"` (the intake folder name)
   - `sprk_autocreaterecords = Yes`
3. Add the mailbox to the Exchange Application Access Policy security group (Step 2) so the BFF managed identity may read it.

Any email placed in that folder is picked up by `GraphSubscriptionManager` → the webhook → `IncomingCommunicationProcessor`, and receives the **full** Association Engine output (association + triage + provenance) — identical to a mailbox-captured email, and deduped on the same keys. This is the same monitored-folder path documented above; the "intake folder" is just a chosen folder name, not a distinct code path.

> **Add-in drag target (the second FR-B1 mechanism)**: routing an add-in-dropped email through the *same* Association Engine pipeline (so a dragged email yields identical engine output) is tracked separately as **task 043 — "Unify user-upload with capture (engine + dedup)"**, which depends on the Pillar C dedup foundation (tasks 021/024). Today the add-in save (`/api/office/save`) creates a `sprk_document` on the document-centric path and does not yet run the Association Engine.

### Intake mailbox (the email door)

An **intake mailbox** turns each email it receives into an intake request with a review run (spaarke-intake-pipeline-r1 task 040). The email is
filed as usual first; the request comes last and never stops the filing.

**To set one up** (after `scripts/Add-IntakeMailboxColumns.ps1` has run on the environment):

1. Set up the mailbox for receiving as above (`sprk_receiveenabled = Yes`).
2. Set **Is Intake Mailbox** (`sprk_isintakemailbox`) to Yes and choose **Intake Default Request Type** (`sprk_intakedefaultrequesttype`).
   Left blank, the run classifies the email's files itself.
3. Check the **business unit of the mailbox record**: its default team owns the requests. The people who should work on them must be in that team.
4. Turn the door on: App Service setting `IntakePipeline__Doors__Email=true`. It is off by default. Run the script first: with the door on and
   the columns missing, every inbound email is retried and ends in the dead-letter queue (it is still filed). At least one administrator must be
   named in `Communication:OwnershipHoldAlertUserIds`: without one the door takes nothing, and the email is retried and dead-lettered.

**What happens to an email:**

| Email | Result |
|---|---|
| New email, any sender | One request (channel Email) with its own copies of the files, and one run |
| Reply to an email of that request (one it received, or a status email we sent) | A further run on the same request. While a review is still open the run is held (`intake.reply_waits_for_open_review`); re-drive it once the review has ended (before that the re-drive answers `INTAKE_RUN_REVIEW_OPEN`). The re-drive asks the door's questions again: `INTAKE_REQUEST_ENDED` when the request is closed, returned or inactive, `INTAKE_RUN_EMAIL_REFUSED` when the email may not be used as it is filed now. A run held with `intake.email_not_taken` was made, but its email was refused before it was sent: correct the filing, then re-drive it |
| Reply to an email about a request from another door | Filed only, with a Warning |
| Reply to an email that is still being processed ("I forgot the file") | Waits up to about 15 minutes for that email's request and joins it; without one by then it gets its own request |
| Email that only quotes a request number, or shares a thread | Never joins that request: only a real reply does |
| No usable file | One request, sent to manual triage |
| Automatic reply, out-of-office, bounce, bulk or mailing-list mail (`Precedence`, `List-Id`) | Filed only. Mail that reaches the mailbox through a mailing list is such mail |
| Sender over the daily cap | Filed only, with a Warning and the metric `Intake.SenderCapExceeded`. The cap is `IntakePipeline__Email__PerSenderDailyCap` (default 20 runs per sender per UTC day). Logs name the sender by a hash, never by address |
| Email received more than 3 days ago (a new mailbox hands in its whole Inbox) | Filed only, with a Warning |
| Email that needs a person (below) | Filed only: no review starts. The administrators are told to create its request by hand, once per sender per day (counted apart for each record to repair, below), and always when files of it are missing, a part of it may be on a request already or it has no sender; every such email is logged as an Error (query below) |
| Our own email (stored as outgoing, or sent from one of our mailboxes) | Filed only |

**An email needs a person when:**

- it, or a stored email it answers, is filed under a secure or restricted record, or may belong to one, or its filing could not be decided
  completely (an email filed before this version counts as such);
- it, a stored email it answers, or a record that one of them is filed under or may belong to (its thread too) has a regarding record type but no
  regarding record (`RegardingWithoutRecord`). The alert names that record, once per sender and record per day: complete or clear its regarding,
  then create the email's request by hand. A run already held for that reason finishes when it is re-driven after the repair. When one of the other records is restricted, the email counts as the first case;
- it has more than 20 files, or an attachment that is not a file (an attached email, a link to a file);
- it is a reply whose sender was not From, To or Cc of the email it answers;
- it is a reply on a request that is closed, returned or inactive. An email never reopens a request.

When the alert names a request, a part of the email may have been copied to it before: withdraw what does not belong there.

All emails that need a person, whether or not somebody was alerted (Log Analytics of the BFF; the ids open the emails):

```kusto
AppTraces
| where Message has "the email door does not take it" or Message contains "unfinished (IntakeRefused"
| project TimeGenerated, Message
| order by TimeGenerated desc
```

The request names a requester only when exactly one active contact has the sender's address. Without one, no status emails are sent.

**A run held at Record** (`intake.retries_exhausted` with `intake.status_email_unavailable`): its report was placed and the request shows Returned;
only the requester's email is missing. Re-drive the run to send it. When the request was closed, deactivated, changed or given a newer run since, the re-drive
completes the run without an email. A completed run with nothing to return that lists any `intake.status_email_…` code for the stage Returned: the
email may not have gone out and is not sent again. Look in the mailbox's Sent Items and, when it is not there, write to the requester yourself.

If the administrators get **"Inbound email filed without its intake request"**, the email is filed but its request could not be completed.
Fix the cause (usually the mailbox's business unit or its container) and send the message again (`POST /api/admin/communications/held/{sequenceNumber}/send-again`, see
"Held inbound e-mails" in `MONITORING-AND-ALERTING-GUIDE.md`); it
continues where it stopped and never makes a second request, also after more than 3 days (for up to 14 days).

The same holds after any **other** alert about an email at an intake mailbox, when the email was read from the mailbox within 3 days of its
receipt. One that never could be read in that time ("not processed" while the mailbox was unreachable) is only filed when it is resubmitted
later: create its request by hand.

**Know before you turn it on:** the sender's address is not proof of who sent an email. See the list "Before the door is
switched on" in `projects/spaarke-intake-pipeline-r1/notes/040-intake-mailbox.md`.

---

## Document Archival Configuration

Incoming and outgoing emails can be automatically archived as .eml (RFC 2822) files to SharePoint Embedded + linked as Dataverse documents. This replaces the old server-side sync attachment pipeline.

### Archival Options

| Option | Field Name | Default | Purpose |
|--------|-----------|---------|---------|
| Archive Incoming | `sprk_ArchiveIncomingOptIn` | Yes | Archive incoming email to mailbox as .eml + linked document |
| Archive Outgoing | `sprk_ArchiveOutgoingOptIn` | Yes | Archive outgoing email sent from this mailbox as .eml + linked document |

**Both default to Yes** — set to No to skip archival for that direction.

### What Gets Archived

#### Incoming Email
1. Email as `.eml` file → SharePoint Embedded
2. `sprk_document` record created with:
   - `sprk_communication` lookup pointing to the incoming `sprk_communication` record
   - Email metadata (subject, from, to, cc, date, message ID)
   - Child `sprk_document` records for each attachment
3. Attachments filtered per `AttachmentFilterService` rules (e.g., no .exe files)
4. AI analysis enqueued for the document

#### Outgoing Email
1. Email as `.eml` file → SharePoint Embedded
2. `sprk_document` record created with:
   - `sprk_communication` lookup pointing to the sent `sprk_communication` record
   - Email metadata
   - Child `sprk_document` records for each attachment
3. Attachments filtered and archived as child documents
4. AI analysis enqueued

### File Paths in SharePoint Embedded

| Type | Path Pattern |
|------|-------------|
| Email .eml | `/communications/{communicationId}/{filename}.eml` |
| Attachment | `/communications/attachments/{documentId}/{filename}` |

### Troubleshooting Archival

| Symptom | Cause | Fix |
|---------|-------|-----|
| Documents created but no .eml file in SPE | Archive container ID not configured | Set `Communication__ArchiveContainerId` in BFF App Service settings |
| Archival not happening at all | `sprk_ArchiveIncomingOptIn` or `sprk_ArchiveOutgoingOptIn` = No | Toggle to Yes on account record |
| Error "Failed to archive document" | SPE container quota exceeded or permissions issue | Check BFF API logs; verify `SpeFileStore` facade has write access |

---

## Daily Send Limits and Tracking

Each communication account can have a daily send limit to prevent spam or runaway processes.

### Configuration

| Field | Logical Name | Type | Purpose |
|-------|-------------|------|---------|
| Daily Send Limit | `sprk_dailysendlimit` | Integer | Maximum emails to send from this account per day. Blank/0 = unlimited. |
| Sends Today | `sprk_sendstoday` | Integer | Current count of emails sent today (auto-updated by system, read-only) |

### How It Works

- **Increment**: Each time `CommunicationService.SendAsync()` completes successfully, `sprk_sendstoday` increments by 1
- **Reset**: Resets to 0 at midnight UTC
- **Enforcement**: If `sprk_sendstoday >= sprk_dailysendlimit`, send is rejected with error message
- **Logging**: Send limit exceeded errors logged for admin monitoring

### Example Configuration

| Mailbox | Limit | Reason |
|---------|-------|--------|
| mailbox-central@spaarke.com | Blank (unlimited) | Primary firm mailbox; no restriction |
| noreply@spaarke.com | 5,000 | Notification mailbox; prevent runaway batch jobs |
| billing-notifications@spaarke.com | 500 | Department notifications; conservative limit |

### Admin Monitoring

Check the **My Communications** view (activity-based) or create a custom view to see:
- `sprk_sendstoday` (current daily count)
- `sprk_dailysendlimit` (configured limit)
- Alerts if approaching limit

---

## Association Resolution

When incoming email arrives, the BFF API automatically attempts to link it to relevant Dataverse entities (matters, contacts, accounts, etc.) using a priority cascade:

### Resolution Cascade (3-Level Priority)

1. **Thread Match** — If `In-Reply-To` header references an existing `sprk_internetmessageid` (or fallback `sprk_graphmessageid`), copy the parent record's associations
2. **Sender Match** — Query `contact` by sender email; query `account` by sender domain (skips common providers like gmail.com, outlook.com)
3. **Subject Pattern** — Regex match against subject line for matter reference numbers (e.g., `MAT-123`, `Matter #123`, `SPRK-456`, `[MATTER:789]`)

**No default-matter fallback**: Shared mailboxes are not matter-specific. Unassociated emails remain with `sprk_associationstatus = Pending Review` for manual triage.

### What Gets Linked

The system populates association fields on the incoming `sprk_communication` record:
- `sprk_regarding{entity}` — Entity-specific lookup fields (8 supported entity types)
- `sprk_regardingrecordname` — Denormalized display name of primary association
- `sprk_regardingrecordid` — Denormalized GUID of primary association
- `sprk_regardingrecordurl` — Denormalized URL for primary association
- `sprk_associationstatus` — Resolved (100000000) or Pending Review (100000001)

### Limitations & Scope

- **Out of Scope in R2**: Complex rule-based assignment (coming in Phase D+)
- **Best Effort**: Resolution is based on available data; manual linking is easy if auto-resolution fails
- **Privacy**: Only processes email headers; does not read message body for sensitive data

### Admin Configuration

Currently, association resolution uses the built-in cascade. To customize:

1. Open the account record
2. Note which entities are most commonly associated with email to this mailbox
3. Communicate with development team to adjust cascade priorities if needed

---

## Field Reference - Complete Schema

### Complete `sprk_communicationaccount` Field List

**Core Identity**:

| Display Name | Logical Name | Type | Required |
|-------------|-------------|------|----------|
| Name | `sprk_name` | Text (850) | Yes |
| Email Address | `sprk_emailaddress` | Text (100) | Yes |
| Display Name | `sprk_displayname` | Text (100) | Yes |
| Account Type | `sprk_accounttype` | Choice | Yes |

**Outbound Configuration**:

| Display Name | Logical Name | Type | Default |
|-------------|-------------|------|---------|
| Send Enabled | `sprk_sendenabled` | Yes/No | No |
| Is Default Sender | `sprk_isdefaultsender` | Yes/No | No |

**Inbound Configuration**:

| Display Name | Logical Name | Type | Default |
|-------------|-------------|------|---------|
| Receive Enabled | `sprk_receiveenabled` | Yes/No | No |
| Monitor Folder | `sprk_monitorfolder` | Text (100) | (blank = Inbox) |
| Auto Create Records | `sprk_autocreaterecords` | Yes/No | No |
| Processing Rules | `sprk_processingrules` | Text (max) | (blank = no filtering) |
| Is Intake Mailbox | `sprk_isintakemailbox` | Yes/No | No |
| Intake Default Request Type | `sprk_intakedefaultrequesttype` | Choice | (blank = the run classifies) |

**Archival Configuration**:

| Display Name | Logical Name | Type | Default |
|-------------|-------------|------|---------|
| Archive Outgoing Opt In | `sprk_ArchiveOutgoingOptIn` | Yes/No | Yes |
| Archive Incoming Opt In | `sprk_ArchiveIncomingOptIn` | Yes/No | Yes |

**Daily Send Limits**:

| Display Name | Logical Name | Type | Default |
|-------------|-------------|------|---------|
| Daily Send Limit | `sprk_dailysendlimit` | Integer | Blank (unlimited) |
| Sends Today | `sprk_sendstoday` | Integer (read-only) | 0 |

**Graph Integration (System-Managed — Do Not Edit)**:

| Display Name | Logical Name | Type |
|-------------|-------------|------|
| Subscription Id | `sprk_subscriptionid` | Text (100) |
| Subscription Expiry | `sprk_subscriptionexpiry` | DateTime |
| Subscription Status | `sprk_subscriptionstatus` | Choice |

**Security**:

| Display Name | Logical Name | Type |
|-------------|-------------|------|
| Security Group Id | `sprk_securitygroupid` | Text (100) |
| Security Group Name | `sprk_securitygroupname` | Text (100) |

**Verification (System-Managed)**:

| Display Name | Logical Name | Type |
|-------------|-------------|------|
| Verification Status | `sprk_verificationstatus` | Choice |
| Verification Message | `sprk_verificationmessage` | Text |
| Last Verified | `sprk_lastverified` | DateTime |

---

## Verification Status and Testing

### How Verification Works

The **Verify** action (either via button on the form or `POST /api/communications/accounts/{id}/verify` endpoint):
1. Tests **send access** if `sprk_sendenabled = Yes` (sends a test email from the mailbox)
2. Tests **read access** if `sprk_receiveenabled = Yes` (reads recent messages from the mailbox)
3. Updates the account record with results

### Verification Statuses

| Value | Label | Meaning | Next Action |
|-------|-------|---------|------------|
| 100000000 | Verified | Send and/or read access confirmed | None — account is ready to use |
| 100000001 | Failed | Verification failed — see error message | Fix the issue (see troubleshooting) and re-run verify |
| 100000002 | Pending | Verification in progress or not yet attempted | Run verify action |

### Verification Result Fields

| Field | Meaning |
|-------|---------|
| `sprk_verificationstatus` | Pass/Fail status |
| `sprk_verificationmessage` | Detailed error message if failed (e.g., "Access Denied — mailbox not in security group") |
| `sprk_lastverified` | Timestamp of last verification attempt |

### When to Verify

- **After creating a new account** — to confirm basic connectivity
- **After adding to Exchange security group** — to confirm policy propagation (wait 30 minutes first)
- **After changing Graph API permissions** — to confirm permissions are effective
- **If subscription is failing** — to confirm read access is working
- **Periodically** — as part of routine health checks (monthly recommended)
- **After mailbox is moved or reconfigured** — to confirm new configuration is working

### How to Verify

**Option 1: Via Dataverse Form**
1. Open the Communication Account record
2. Click the **Verify** button in the command bar
3. Wait for the action to complete (10-30 seconds)
4. Check `sprk_verificationstatus` and `sprk_verificationmessage`

**Option 2: Via API**
```bash
curl -X POST \
  "https://spe-api-dev-67e2xz.azurewebsites.net/api/communications/accounts/{account-id}/verify" \
  -H "Authorization: Bearer {token}" \
  -H "Content-Type: application/json"
```

Replace `{account-id}` with the `sprk_communicationaccountid` GUID.

---

## Graph Subscription Lifecycle

### How Subscriptions Are Managed

The `GraphSubscriptionManager` background service automatically handles the complete lifecycle:

1. **On BFF Startup**: Waits 10 seconds for dependencies to warm up, then runs the first cycle
2. **Every 30 Minutes**: Runs two phases:
   - **Phase 1 — Orphan Cleanup**: Lists ALL Graph subscriptions, identifies any whose `NotificationUrl` matches the configured webhook URL but are NOT tracked in any Dataverse account record, and deletes them. This prevents duplicate webhook notifications from accumulated orphan subscriptions.
   - **Phase 2 — Per-Account Lifecycle**: For each receive-enabled account:
     - Creates new subscriptions for accounts without one
     - Renews subscriptions when expiry < 24 hours away
     - Recreates subscriptions that failed or expired (404 on renewal → delete + recreate)
3. **On Notification**: When an email arrives, Graph sends a change notification to `POST /api/communications/incoming-webhook`
4. **Processing**: The webhook enqueues the message for processing (< 3 seconds response time required)

### Diagnostic Endpoint

To check the current state of Graph subscriptions, use the diagnostic endpoint:

```bash
curl "https://spe-api-dev-67e2xz.azurewebsites.net/api/diagnostics/graph-subscriptions" \
  -H "Authorization: Bearer {token}"
```

This lists all active Graph subscriptions including their `NotificationUrl`, `Resource`, and `ExpirationDateTime`. Use this to verify orphan cleanup is working correctly — you should see exactly one subscription per receive-enabled account.

### Subscription Lifetime

| Property | Value |
|----------|-------|
| Max lifetime (Graph API limit) | 3 days |
| Renewal threshold | < 24 hours remaining |
| Renewal interval (automatic) | Every 30 minutes via `GraphSubscriptionManager` |
| Polling backup interval | Every 5 minutes via `InboundPollingBackupService` |

### Checking Subscription Health

Open a Communication Account record where `sprk_receiveenabled = Yes` and check:

| Field | Expected Value | What It Means |
|-------|----------------|---------------|
| `sprk_subscriptionid` | A GUID (e.g., `1a2b3c4d-5e6f-...`) | Subscription is created and active |
| `sprk_subscriptionexpiry` | Future date/time within 3 days | Subscription is valid; system will renew before expiry |
| `sprk_subscriptionstatus` | Active | Subscription is healthy and receiving notifications |

**Troubleshooting**:
- If `sprk_subscriptionid` is blank for a receive-enabled account, wait up to 30 minutes for the `GraphSubscriptionManager` to cycle
- If `sprk_subscriptionstatus` = Failed, check BFF API logs for subscription creation errors
- If `sprk_subscriptionexpiry` is more than 3 days in the future, it's incorrect; the manager will fix it on next cycle

### Backup Polling (Safety Net)

If for any reason the webhook subscription is down or delayed, the `InboundPollingBackupService`:
1. Runs every 5 minutes for each receive-enabled account
2. Queries Graph for messages received since the last poll
3. Deduplicates using `sprk_graphmessageid` (skips already-processed messages)
4. Enqueues any missed messages for processing

**Result**: No incoming email is lost even if webhooks are temporarily unavailable.

---

## Security Configuration

### Per-Account Security Groups

Each communication account can reference its own Exchange security group via:
- `sprk_securitygroupid` — The Azure AD group GUID
- `sprk_securitygroupname` — Display name (informational only)

This allows different accounts to be scoped to different security groups if needed. However, the most common pattern is a single "SDAP Mailbox Access" security group containing all mailboxes.

### Graph API Permissions Required

| Permission | Type | Purpose | Required When |
|------------|------|---------|---------------|
| `Mail.Send` | Application | Send email from shared/service mailboxes | Account has `sprk_sendenabled = Yes` and type is Shared or Service |
| `Mail.Read` | Application | Monitor mailbox for incoming email | Account has `sprk_receiveenabled = Yes` |
| `Mail.Send` | Delegated | Send email as the authenticated user | Account type is User Account (OBO flow) |

### Exchange Application Access Policy

The Application Access Policy restricts which mailboxes the BFF API app registration can access. Without this policy, application-level permissions (`Mail.Send`, `Mail.Read`) grant access to ALL mailboxes in the tenant.

See [COMMUNICATION-DEPLOYMENT-GUIDE.md](COMMUNICATION-DEPLOYMENT-GUIDE.md#exchange-online-application-access-policy-setup) for complete setup instructions.

---

## Admin Views and Forms

### Available Views

| View Name | Entity | Purpose | Shows |
|-----------|--------|---------|-------|
| **Active Communications Accounts** | Communication Account | All enabled accounts | All accounts with `statecode = Active` |
| **Inactive Accounts** | Communication Account | Decommissioned accounts | Accounts with `statecode = Inactive` (for archival) |
| **Send-Enabled Accounts** | Communication Account | Accounts for sending | Filter: `sprk_sendenabled = Yes` |
| **Receive-Enabled Accounts** | Communication Account | Accounts for inbound | Filter: `sprk_receiveenabled = Yes` |
| **Subscriptions Due for Renewal** | Communication Account | Maintenance view | Filter: `sprk_subscriptionexpiry < TODAY() + 1 day` |
| **Active Communications** | Communication | User's outgoing email | Direction = Outgoing, user is sender |
| **My Communications** | Communication | User's communications | User is involved (sent or received) |
| **Pending Review** | Communication | Requires attention | Direction = Incoming, unlinked to entities |
| **Failed Sends** | Communication | Error tracking | Status = Failed, with error message |

### Administration Form

The **Communication Account** form includes the following sections:

#### Summary Section
- Account Name
- Email Address
- Display Name
- Account Type dropdown
- Current verification status
- **Verify** button

#### Send Configuration Section
- Send Enabled toggle
- Is Default Sender toggle
- Daily Send Limit (integer)
- Sends Today (read-only counter)

#### Receive Configuration Section
- Receive Enabled toggle
- Monitor Folder text (leave blank for Inbox)
- Auto Create Records toggle
- Processing Rules (JSON, advanced users only)

#### Archival Settings Section
- Archive Outgoing Opt In (default Yes)
- Archive Incoming Opt In (default Yes)

#### Graph Integration Section (Read-Only)
- Subscription ID
- Subscription Expiry
- Subscription Status

#### Security Section
- Security Group ID
- Security Group Name
- (Optional) Auth Method

#### Verification History Section (Read-Only)
- Last Verified timestamp
- Verification Status
- Verification Message (if failed)

### Creating a New Account — Form Walkthrough

1. **Navigate**: Communications → Communication Accounts → New
2. **Summary Section**:
   - Fill **Name** (e.g., "Central Mailbox")
   - Fill **Email Address** (e.g., `mailbox-central@spaarke.com`)
   - Fill **Display Name** (e.g., "Spaarke Legal")
   - Select **Account Type** (Shared, Service, or User)
3. **Send Configuration** (if outbound):
   - Toggle **Send Enabled** to Yes
   - Toggle **Is Default Sender** to Yes (if this is the fallback account) — only ONE account should be default
   - Set **Daily Send Limit** (optional, e.g., 5000 for unlimited, 500 for restricted)
4. **Receive Configuration** (if inbound):
   - Toggle **Receive Enabled** to Yes
   - Leave **Monitor Folder** blank for Inbox, or enter folder name
   - Toggle **Auto Create Records** to Yes to auto-create `sprk_communication` records
5. **Archival Settings**:
   - Both default to Yes — email and attachments are archived automatically
   - Toggle either to No to skip archival for that direction
6. **Security Section**:
   - After account is created, admin will populate **Security Group ID** and **Security Group Name** (Exchange configuration)
7. **Save** and **Verify**:
   - Save the record
   - Click **Verify** to test connectivity
   - If Verify succeeds, account is ready to use

---

## Common Scenarios

### Scenario 1: Add a New Shared Mailbox for Outbound Only

1. Create Exchange shared mailbox in Azure AD (or use existing)
2. Add mailbox to "SDAP Mailbox Access" security group
3. Wait 30 minutes for Exchange policy propagation
4. Create `sprk_communicationaccount` record:
   - Account Type: Shared Account (100000000)
   - `sprk_sendenabled`: Yes
   - `sprk_receiveenabled`: No
   - `sprk_isdefaultsender`: No (unless replacing the default)
5. Run verification: `POST /api/communications/accounts/{id}/verify`

### Scenario 2: Enable Inbound Monitoring on an Existing Account

1. Open the existing `sprk_communicationaccount` record
2. Set `sprk_receiveenabled` to Yes
3. Set `sprk_autocreaterecords` to Yes
4. Optionally set `sprk_monitorfolder` (default: Inbox)
5. Save the record
6. Wait for the next `GraphSubscriptionManager` cycle (up to 30 minutes)
7. Verify `sprk_subscriptionid` is populated on the record
8. Run verification: `POST /api/communications/accounts/{id}/verify`

### Scenario 3: Configure Individual User Send (OBO)

1. Ensure `Mail.Send` delegated permission is configured on the app registration
2. User must have consented to the application (admin consent or individual consent)
3. Create `sprk_communicationaccount` record:
   - Account Type: User Account (100000002)
   - `sprk_sendenabled`: Yes
   - `sprk_receiveenabled`: No (individual inbound is out of scope)
   - `sprk_isdefaultsender`: No
4. User selects "My Mailbox" send mode on the Communication form
5. BFF uses OBO token to send via `/me/sendMail`

### Scenario 4: Decommission a Communication Account

1. Open the `sprk_communicationaccount` record
2. Set `sprk_sendenabled` to No
3. Set `sprk_receiveenabled` to No
4. The `GraphSubscriptionManager` will stop renewing the webhook subscription
5. Subscription will expire naturally after up to 3 days
6. Optionally deactivate the record (set `statecode` to Inactive)
7. Remove mailbox from "SDAP Mailbox Access" security group if no longer needed

---

## Troubleshooting

### Subscription Not Creating

**Symptom**: `sprk_subscriptionid` remains empty for a receive-enabled account.

**Possible Causes and Fixes**:

| Cause | Fix |
|-------|-----|
| Missing `Mail.Read` application permission | Grant `Mail.Read` application permission on the app registration + admin consent |
| Exchange Application Access Policy blocking read access | Add mailbox to security group; wait 30 minutes |
| BFF API not running or unhealthy | Check `GET /healthz`; review App Service logs |
| Webhook URL not configured | Set `WebhookNotificationUrl` in `appsettings.json` or App Service config |
| `sprk_receiveenabled` not set to Yes | Update the account record |

### Verification Failing

**Symptom**: `sprk_verificationstatus` = Failed (100000001) after running verify.

**Possible Causes and Fixes**:

| Cause | Fix |
|-------|-----|
| Mailbox not in Exchange security group | Add to "SDAP Mailbox Access" group; wait 30 minutes |
| Exchange policy not yet propagated | Wait 30 minutes; re-run verification |
| Mailbox does not exist in Azure AD | Verify mailbox exists: `Get-Mailbox -Identity "address@domain.com"` |
| App registration missing permissions | Check `Mail.Send` (Application) and `Mail.Read` (Application) in Azure AD |

### Duplicate Emails Being Processed

**Symptom**: The same incoming email creates multiple `sprk_communication` records.

**Possible Causes and Fixes**:

| Cause | Fix |
|-------|-----|
| Orphan Graph subscriptions | Check diagnostic endpoint — should see exactly 1 subscription per account. If more, orphan cleanup will handle it on next 30-min cycle. Force by restarting the BFF API. |
| Service Bus deduplication window expired | Default dedup window is set on the queue. Messages received outside the window are treated as new. |
| Multiple BFF instances racing | The dedup key `msg:{messageId}:{changeType}` + Service Bus `MessageId` should prevent this. Check if IdempotencyKey is being set correctly. |

### Backup Polling Not Running

**Symptom**: Incoming emails not being processed even when webhook subscription is down.

**Possible Causes and Fixes**:

| Cause | Fix |
|-------|-----|
| The `inbound-polling-backup` scheduled job is not running | `GET /api/admin/jobs/inbound-polling-backup/status` (SystemAdmin) shows its last runs and next fire; logs carry one `[INBOUND-POLL] heartbeat` line per run. Non-production slots run no scheduled jobs (`Scheduling__RunScheduledJobs=false`). |
| A run keeps failing | The job status shows `Success=false` with a message; a failed mailbox is logged per account with its Graph error code, keeps its watermark and is retried on the next run (every 5 minutes). |
| Account not receive-enabled | Set `sprk_receiveenabled` to Yes |
| Communication account cache stale | Do not clear Redis. To refresh the account list, delete only the `comm:accounts:*` keys; the service re-queries Dataverse on the next run. The `comm:inbound-poll-watermark:*` keys must survive: they hold each mailbox's poll position, and losing one makes the backup poll start from the default 15-minute lookback, which can skip older unread mail. |
| Redis is down | The backup poll stops while Redis is unavailable, because the scheduler cannot take its lease. Polling resumes from the saved position when Redis returns; the webhook and delta-reconciliation paths keep running meanwhile. |

### BackgroundService Not Running (Silent Death)

**Symptom**: Subscriptions not being renewed, polling not running, send counts not resetting — but `/healthz` returns healthy.

**Possible Causes and Fixes**:

| Cause | Fix |
|-------|-----|
| Unhandled exception in `ExecuteAsync` | .NET 8 default `BackgroundServiceExceptionBehavior.StopHost` stops the host on unhandled exceptions. All communication services now wrap initial execution in try-catch, but check for exceptions in startup logs. |
| Dependency not available at startup | Services have startup delays (10s for GraphSubscriptionManager) to allow dependencies to initialize; the inbound polling job has no startup run (its first run is the next 5-minute boundary). If Dataverse or Graph is slow, the first cycle may fail but the service will retry on next tick. |
| App Service recycled | Check App Service logs for recycling events. Services auto-restart with the host. |

### OBO Token Errors (Individual User Send)

**Symptom**: "Send as me" fails with 401/403 from Graph API.

**Possible Causes and Fixes**:

| Cause | Fix |
|-------|-----|
| User has not consented to the application | Trigger consent flow or use admin consent |
| Delegated `Mail.Send` permission not configured | Add to app registration; ensure admin consent |
| Token expired or cache miss | Token cache TTL is 55 minutes; user may need to re-authenticate |
| Account type not set to User Account | Verify `sprk_accounttype` = 100000002 (User Account) |

### Send Failing for Shared Mailbox

**Symptom**: Outbound send returns 403 or error for a shared/service account.

**Possible Causes and Fixes**:

| Cause | Fix |
|-------|-----|
| Missing `Mail.Send` application permission | Grant permission + admin consent |
| Mailbox not in Exchange security group | Add to "SDAP Mailbox Access" group; wait 30 minutes |
| `sprk_sendenabled` is No (`MAILBOX_SEND_DISABLED`) | Set it to Yes on the account record; it takes up to 5 minutes |
| Approved sender configuration not found | Ensure account record is active and `sprk_sendenabled = Yes` |
| BFF Redis cache stale (5-min TTL) | Wait for cache expiry or restart API |

---

*Admin guide for Communication Account management. See also: [Deployment Guide](COMMUNICATION-DEPLOYMENT-GUIDE.md) | [User Guide](communication-user-guide.md) | [Data Schema](../data-model/sprk_communication.md)*
