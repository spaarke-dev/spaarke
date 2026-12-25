# sprk_docketreminder (Docket Reminder)

> **Project**: spaarke-rules-engine-r1, task 306 (FR-22; design 8.3 and 15.1 M8)
> **Last Updated**: 2026-12-23
> **Status**: Specified and scripted. **Not live anywhere.** Task 700 applies it, with the owner's go.
> **Script**: `scripts/rules/Deploy-RulesReminderTable.ps1` (idempotent, additive; `-PlanOnly`, `-WhatIf`, `-Apply`, `-Verify`). Proof: `tests/scripts/Deploy-RulesReminderTable.Tests.ps1` (in-memory Dataverse, 23 tests).
> **Reader and writer**: `ReminderStore`, used by the reminder sweep and its delivery job (task 412, built, off by default). It runs only after task 700 has applied the table; without it a run fails with `reminder.table_missing`. A person's snooze, suppression or override is written through the same store by the routes below (#4473).

## Purpose

Reminders are **computed, not stored** (FR-22). The reminder sweep reads the open Tasks whose due date falls inside the reminder horizon, resolves each Task's reminder set (rule, then profile, then Task override), and computes every reminder from the due date. At 100,000+ open Tasks with 3 to 5 reminders each, one row per reminder would be the largest table in the system, and every moved due date would rewrite it.

A row exists in only four cases:

| Case | `sprk_kind` | What the row does |
|---|---|---|
| Override | Override | A reminder added or changed for this one Task, at `sprk_offset`, to `sprk_recipientrole` (empty means the rule's own recipient) |
| Snooze | Snooze | **For one person**: deliver this reminder to them at `sprk_snoozeuntil`, not at its computed time |
| Suppress | Suppress | Do not deliver this reminder. A Mandatory rule's minimum reminders cannot be suppressed; the sweep refuses this independently of task 418's settings check |
| Delivery log | empty | The reminder was delivered (`sprk_deliveredon`, `sprk_deliveryjobid`, `sprk_channel`) |

The kinds never share a row: the recipient key separates them (see Fields).

Delivery goes through the notification outbox (`OutboxService`), and this table **records** the delivery. A low-urgency (digest) reminder sends nothing and writes no row: the Daily Briefing's existing due-soon list already shows the open Task (owner ruling 2026-12-22).

### Matching rules for the reminder sweep (task 412)

| Kind | Matches a computed reminder on | So, when the Task's due date moves |
|---|---|---|
| Override, Suppress | (Task, offset), **any** `sprk_duedate` | The row still applies: it belongs to the Task's reminder set (FR-22: rule, then profile, then Task override), not to one occurrence. If several match, the latest modified wins. These rows never carry delivery columns, so nothing is moved or cleared. |
| Snooze, delivery log | (Task, offset, due date, recipient key), the full key | A snooze or delivery for the old date no longer matches. The old reminder is not sent, and a fresh one is computed for the new date. |

A snoozed reminder is due when `sprk_snoozeuntil` has passed and `sprk_deliveredon` is empty **or earlier than** `sprk_snoozeuntil` (a snooze set after a delivery re-delivers once). It goes only to the person who snoozed it. Other recipients get the reminder at its normal time. Its ADR-004 delivery job key includes the person and `sprk_snoozeuntil`.

### Delivery and the log row (what makes a duplicate run deliver nothing twice)

The delivery job **sends first, then logs**:

1. Each recipient's notice is written with `OutboxService.WriteAsync`'s deterministic row id, derived from (Task, offset, due date, recipient), plus `sprk_snoozeuntil` for a snooze. A second write of the same notice is refused as a duplicate. **This is the guard.**
2. When every recipient has settled, the job creates the delivery-log row (recipient key `all`) with a create-only write. A duplicate-key refusal means another run already logged it. For a snooze, the job sets the delivery columns on the person's own row.

A job that crashes part way is retried under the same ADR-004 key and writes only the notices that are missing. Claiming the log row before sending would lose a notice if the job crashed between the two. An upsert by the alternate key is never a guard: it updates an existing row and refuses nothing.

### A person's requests (#4473)

`PUT /api/rules/tasks/{taskId}/reminders/{offset}/snooze`, `/suppress` and `/override`. Each writes the one row of its key: it creates it, or changes the row that holds the key, active or not. A changed row is active again and its delivery columns are cleared. Every change of an existing row is conditional on its version. For a person's request the last one wins (after three clashes: 409). When the delivery job settles a snooze that was set again meanwhile, it writes nothing, so the new snooze stays due.

| Request | Refused when |
|---|---|
| Any | The offset is not a canonical period (400); reminders are switched off, or the settings, the release or the table cannot be read (503); the Task is not an open engine Task with a due date from today on (422) |
| Snooze | The time has no UTC offset (400); it is past, before the reminder's own day, or less than two hours before the due date ends in the Task's office; the Task has no such reminder, or it is a digest reminder, which is never sent (422) |
| Suppress | It is a Mandatory rule's own reminder, or the Task has no such reminder (422) |
| Override | The role is not an assignee role or a mapped notice group, or it is the external assignee, who gets no rule notices; the offset is further ahead than both `dispatchHorizon` and the longest reminder in the applied release (422); on an assigned Task the role is one that fills its slots (it means the people assigned now, who are already told); the reminder is a digest one; its day has passed and a nearer reminder took its place (422); it was already sent for the current due date (409) |

An override with no role restores the rule's own reminder with its own recipients, which is how a suppression is taken back. That is accepted at any time, also after the delivery, because it holds for the next due date too. A person who may read the Task but is not a recipient of the reminder can snooze it. Nobody else's reminder changes, and nothing is sent to that person at the snoozed time, unless they are the Task's Assigned Paralegal 1: as the person a reminder falls back to, they are told at the snoozed time in any case.

**What an inactive Snooze row means:** the snooze is over without a delivery. The sweep ended it because that person could not be told at the snoozed time. The sweep ignores the row, and the person's next snooze makes it active again.

## Table type: standard (M8)

| Item | Value |
|---|---|
| Choice | **Standard table** |
| Decided by | **Owner ruling, 2026-12-22**, without measurement. M8 of task 016 (elastic or standard, design 15.1) needs the owner performance environment (A7), which is not available. Task 016 is also blocked on task 015's synthetic portfolio. |
| Numbers | **None measured.** Design 15.1 asks for them. The ruling settles the table type; M2, M3 and M6 stay with task 016. |
| Why standard | Delivery idempotency rests on create-only writes: the outbox row id, and this table's unique key for the log (see "Delivery and the log row"). A standard table enforces the key transactionally, so two concurrent runs cannot both log one reminder. The write rate is the reminder rate: one log row per delivered reminder (about 3 to 5 per Task over its life, design 8.3), plus a person's occasional override or snooze. That is a steady trickle, not the bulk import an elastic table is built for. |
| Given up | An elastic table's time-to-live deletion. The delivery log is **not small over time**: one row per delivered reminder, so 100,000+ open Tasks with 3 to 5 reminders each add hundreds of thousands of rows a year and millions over the life of a docket. A retention cleanup job (ADR-036) that deletes old delivery-log rows is needed before that matters; it is filed as #4431. |
| Revisit if | Task 016 later measures M8 on A7 and finds the delivery-log write rate exceeds what a standard table sustains. The table would then be recreated as elastic before go-live, which is possible because no data exists yet. |

## Fields

Every column is written only by the BFF (the server write path). Ids, codes and dates only, never client data (ADR-015).

| Display name | Logical name | Type | Description |
|---|---|---|---|
| Docket Reminder (primary key) | `sprk_docketreminderid` | Primary key | |
| Name | `sprk_name` | Text (200), primary name, application-required | Built from ids and codes: Task id, offset and due date. Never client data. |
| Task | `sprk_event` | Lookup -> `sprk_event`, **SystemRequired**, **key column** | The Task the reminder belongs to. |
| Offset | `sprk_offset` | Text (16), **SystemRequired**, **key column** | How long before the due date, as a canonical period (`P7D`, `P1M`), the `ParametersReminder.Before` value. |
| Due Date | `sprk_duedate` | Date only (format DateOnly, behaviour DateOnly), **SystemRequired**, **key column** | The Task due date the reminder was computed for (see the matching rules). A Task with no due date gets no reminder, so it never needs a row. |
| Recipient Key | `sprk_recipientkey` | Text (36), **SystemRequired**, **key column** | Whose row it is: the person's `systemuserid` (D form) on a Snooze; `task` on an Override or Suppress; `all` on a delivery-log row. Text, not a lookup, because a null lookup would escape the unique key. |
| Override Kind | `sprk_kind` | Choice (local) | Override 100000000, Snooze 100000001, Suppress 100000002. Empty on a plain delivery-log row. |
| Recipient Role | `sprk_recipientrole` | Text (64) | For an Override: the recipient role code (the `ParametersReminder.RecipientRole` value). Empty means the rule's own recipient. A code, never a name. |
| Snooze Until | `sprk_snoozeuntil` | Date and time (UserLocal, explicit) | When a snoozed reminder is due again. |
| Delivered On | `sprk_deliveredon` | Date and time (UserLocal, explicit) | Empty until the reminder is delivered. |
| Delivery Job Id | `sprk_deliveryjobid` | Text (36) | The ADR-004 delivery job id, a GUID in D form. |
| Channel | `sprk_channel` | Choice (local) | In app 100000000, Email 100000001, Digest 100000002, in the order of `Spaarke.Rules.Model.ParametersDelivery`. |
| Created By (Person) | `sprk_createdbyperson` | Lookup -> `systemuser`, **RemoveLink** | The person who last snoozed, suppressed or overrode the reminder, resolved server-side (`createdby` is the BFF application user). Empty when the sweep wrote the row: set only when a person started the chain (uac-r2 absent-record rule 2). |

The four key columns are created application-required (what a create body honours) and raised to **SystemRequired**, which Dataverse enforces on every write. A row with a null key column would escape the unique key. `-Verify` checks the level.

### Alternate key

| Key | Columns | Purpose |
|---|---|---|
| `sprk_docketreminder_event_offset_due_recipient` | `sprk_event`, `sprk_offset`, `sprk_duedate`, `sprk_recipientkey` | One row per reminder, due date and recipient key. The script waits for the key index to be **Active**. `-Verify` fails on any other status. One reminder set must not hold two reminders with the same offset (they would share a key); the content loader does not refuse that yet (#4430). |

### Relationships

| Relationship | Column | Delete | Assign / Share / Unshare / Reparent | Related menu |
|---|---|---|---|---|
| `sprk_docketreminder_event` | `sprk_event` | **Cascade**: the row means nothing without its Task | NoCascade | Hidden |
| `sprk_systemuser_sprk_docketreminder_createdbyperson` | `sprk_createdbyperson` | RemoveLink | NoCascade | Hidden |

The Task relationship is not parental: only delete cascades. The BFF sets the row's owner itself (see Security), so a Task reassign or share never cascades onto the reminder rows.

`statecode` and `statuscode` keep the platform values. The sweep reads **active** rows only. It makes a Snooze row inactive when that person may not be told at the snoozed time (no access, no longer a recipient), so the reminder itself judges them again and can fall back. An inactive row still holds its key, so the snooze route reactivates that row instead of creating a second one.

No form, view, ribbon, plugin, business rule, calculated or rollup column, or flow (ADR-002).

## Security (uac-r2 absent-record rules)

| Control | Setting | Where it is applied |
|---|---|---|
| Table privileges | Create, Write, Delete, Append and Assign: the BFF application user only. No person holds Read. **The owner team needs Read at Basic** (Dataverse refuses an owner without it, "Read Privilege Check For Owner failed"): add `sprk_docketreminder` to `config/restricted-content-owner-role.json` and to the Read-depth guards **with task 700, not before**. The control plane refuses a role that names a table a stamp does not have. | Task 700 |
| Owner | The customer's memberless restricted-content owner team, for every row (uac-r2 ruling 2026-12-22; it replaces "a child of its Task"). `RecordOwnershipContext.ForRulesReminder`, asked only by `ReminderStore`. When no owner resolves, nothing is written and the delivery job retries. | Task 412 (built) |
| Recipients | Every reminder and digest entry is built **per recipient after trimming** to the records that recipient can read (uac-r2 rule 1). This row stores no recipient list and no combined output. | Task 412 |
| Writer-only in code | `RecordTableRules` registers the table with `GenericCreateRefused` and all of its columns writer-only, so the generic create path and the client guard refuse it. | Task 412 |
| Field security | None. Nobody but the BFF holds Create or Write, so a column mask would add nothing. | n/a |
| Follow the Task | Not needed: no person reads the table, so a row does not move when its Task turns Secure or is re-owned. A notice is access-checked on the Task for each recipient when it is sent. Giving any person Read on this table reopens this ruling. | - |
| Person routes | Internal users only, then the caller's own access to the Task, asked as the caller before anything is read: **Read to snooze** (owner ruling 2026-12-23), **Write to suppress or override**. An unreadable Task answers exactly like an absent one (NFR-01). The snooze's recipient key and `sprk_createdbyperson` are the caller's `systemuserid`, resolved from their token, never taken from the request. | #4473 (built) |
| Team recipients | Trimmed per member at send time. A snooze is per person (owner ruling 2026-12-22): one member's snooze never defers the reminder for the others. | Task 412 |
| Delivery log content | Ids and codes only: no rendered content and no recipient names. | Task 412 |

## Hand-offs

| To | What |
|---|---|
| Task 412 (reminder dispatch sweep) | The entity set `sprk_docketreminders`, the key name and columns, the kind and channel values above, the owner resolution, the census entries and the `RecordTableRules` registration. A reminder's offset is the canonical period string. The due date is the Task's `sprk_duedate` (date only). |
| Task 700 (live apply) | Run `-PlanOnly`, then `-WhatIf`, then `-Apply` twice (the second run must create nothing), then `-Verify`. `-Verify` does **not** check the table type (standard), the descriptions, the security roles or the privileges: check those by hand. Turning the sweep on is a separate owner decision with its own conditions (`notes/task-412-design-decisions.md`). Grant the table privileges above. Each live step needs the owner's yes. |
| Task 016 | M8 is settled by the owner's ruling. Measure it only if the owner asks for the numbers. |
