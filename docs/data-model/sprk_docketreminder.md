# sprk_docketreminder (Docket Reminder)

> **Project**: spaarke-rules-engine-r1, task 306 (FR-22; design 8.3 and 15.1 M8)
> **Last Updated**: 2026-12-22
> **Status**: Specified and scripted. **Not live anywhere.** Task 700 applies it, with the owner's go.
> **Script**: `scripts/rules/Deploy-RulesReminderTable.ps1` (idempotent, additive; `-PlanOnly`, `-WhatIf`, `-Apply`, `-Verify`). Proof: `tests/scripts/Deploy-RulesReminderTable.Tests.ps1` (in-memory Dataverse, 20 tests).
> **Reader and writer**: the reminder dispatch sweep and its delivery job handler (task 412). Nothing reads or writes the table yet.

## Purpose

Reminders are **computed, not stored** (FR-22). The reminder sweep reads the open Tasks whose due date falls inside the reminder horizon, resolves each Task's reminder set (rule, then profile, then Task override), and computes every reminder from the due date. At 100,000+ open Tasks with 3 to 5 reminders each, one row per reminder would be the largest table in the system, and every moved due date would rewrite it.

A row exists in only four cases:

| Case | `sprk_kind` | What the row does |
|---|---|---|
| Override | Override | A reminder added or changed for this one Task, at `sprk_offset` |
| Snooze | Snooze | Deliver this reminder at `sprk_snoozeuntil`, not at its computed time |
| Suppress | Suppress | Do not deliver this reminder. A Mandatory rule's minimum reminders cannot be suppressed; the sweep refuses this independently of task 418's settings check |
| Delivery log | empty | The reminder was delivered (`sprk_deliveredon`, `sprk_deliveryjobid`, `sprk_channel`) |

An override, snooze or suppression row also carries the delivery columns once the reminder is delivered: it stays one row per key.

Delivery goes through the notification outbox (`OutboxService`), or the Daily Briefing digest for low-urgency reminders. This table only **records** that a delivery happened. Its unique key makes a second delivery impossible.

## Table type: standard (M8)

| Item | Value |
|---|---|
| Choice | **Standard table** |
| Decided by | **Owner ruling, 2026-12-22**, without measurement. M8 of task 016 (elastic or standard, design 15.1) needs the owner performance environment (A7), which is not available. Task 016 is also blocked on task 015's synthetic portfolio. |
| Numbers | **None measured.** Design 15.1 asks for them. The ruling settles the table type; M2, M3 and M6 stay with task 016. |
| Why standard | The unique alternate key on (task, offset, due date) is what makes delivery idempotent. On a standard table, the database enforces that key inside a transaction, so two concurrent sweeps cannot both record the same delivery. The rows are few: overrides, snoozes and one row per delivered reminder. That volume is far below the bulk-write volume an elastic table is built for. |
| Given up | An elastic table's time-to-live deletion of old delivery-log rows. Retention of the delivery log is left for a later decision. If it is ever needed, it is a scheduled cleanup job under ADR-036, not a schema change. |
| Revisit if | Task 016 later measures M8 on A7 and finds the delivery-log write rate exceeds what a standard table sustains. The table would then be recreated as elastic before go-live, which is possible because no data exists yet. |

## Fields

Every column is written only by the BFF (the server write path). Ids, codes and dates only, never client data (ADR-015).

| Display name | Logical name | Type | Description |
|---|---|---|---|
| Docket Reminder (primary key) | `sprk_docketreminderid` | Primary key | |
| Name | `sprk_name` | Text (200), primary name, application-required | Built from ids and codes: Task id, offset and due date. Never client data. |
| Task | `sprk_event` | Lookup -> `sprk_event`, application-required, **key column** | The Task the reminder belongs to. |
| Offset | `sprk_offset` | Text (16), application-required, **key column** | How long before the due date, as a canonical period (`P7D`, `P1M`), the `ParametersReminder.Before` value. |
| Due Date | `sprk_duedate` | Date only, application-required, **key column** | The Task due date the reminder was computed for. When the due date moves, an existing row no longer matches the new date. Fresh reminders are computed and the old row is never sent. |
| Override Kind | `sprk_kind` | Choice (local) | Override 100000000, Snooze 100000001, Suppress 100000002. Empty on a plain delivery-log row. |
| Snooze Until | `sprk_snoozeuntil` | Date and time (UserLocal, explicit) | When a snoozed reminder is due again. |
| Delivered On | `sprk_deliveredon` | Date and time (UserLocal, explicit) | Empty until the reminder is delivered. |
| Delivery Job Id | `sprk_deliveryjobid` | Text (36) | The ADR-004 delivery job id, a GUID in D form. |
| Channel | `sprk_channel` | Choice (local) | In app 100000000, Email 100000001, Digest 100000002, in the order of `Spaarke.Rules.Model.ParametersDelivery`. |
| Created By (Person) | `sprk_createdbyperson` | Lookup -> `systemuser`, **RemoveLink** | The person who snoozed, suppressed or overrode the reminder, resolved server-side (`createdby` is the BFF application user). Empty when the sweep wrote the row: set only when a person started the chain (uac-r2 absent-record rule 2). |

"Application-required" is enforced on forms only, not on API writes. The BFF always writes the three key columns.

### Alternate key

| Key | Columns | Purpose |
|---|---|---|
| `sprk_docketreminder_event_offset_duedate` | `sprk_event`, `sprk_offset`, `sprk_duedate` | One row per reminder per due date. The delivery job upserts by this key, so a duplicate run or a retried job delivers nothing twice (ADR-004 idempotency). The script waits for the key index to be **Active**. `-Verify` fails on any other status. |

### Relationships

| Relationship | Column | Delete | Assign / Share / Unshare / Reparent | Related menu |
|---|---|---|---|---|
| `sprk_docketreminder_event` | `sprk_event` | **Cascade**: the row means nothing without its Task | NoCascade | Hidden |
| `sprk_systemuser_sprk_docketreminder_createdbyperson` | `sprk_createdbyperson` | RemoveLink | NoCascade | Hidden |

The Task relationship is not parental: only delete cascades. The BFF sets the row's owner itself (see Security), so a Task reassign or share never cascades onto the reminder rows.

`statecode` and `statuscode` keep the platform defaults and carry no reminder meaning.

No form, view, ribbon, plugin, business rule, calculated or rollup column, or flow (ADR-002).

## Security (uac-r2 absent-record rules)

| Control | Setting | Where it is applied |
|---|---|---|
| Table privileges | Create, Write, Delete, Append and Assign: the BFF application user only. No user role is granted Read; the sweep and the delivery handler read with the application identity. | Task 700 (live apply, owner's go). The exact role entries are decided with uac-r2 at the 412 review. |
| Owner | **A child of its Task** (uac-r2 rule 2, "stored outputs inherit the source record's access"). Owned through `IRecordOwnershipResolver` from the Task, which means the Secure Record team when the Task's matter is secure. | Task 412 (the writer). The table must also enter the owner census (`ChildTables`, `SecureChildLineage`) in the same change. |
| Recipients | Every reminder and digest entry is built **per recipient after trimming** to the records that recipient can read (uac-r2 rule 1). This row stores no recipient list and no combined output. | Task 412 |
| Writer-only in code | `RecordTableRules` registers the table with `GenericCreateRefused` and all of its columns writer-only, so the generic create path and the client guard refuse it. | Task 412 |
| Field security | None. Nobody but the BFF holds Create or Write, so a column mask would add nothing. | n/a |

## Hand-offs

| To | What |
|---|---|
| Task 412 (reminder dispatch sweep) | The entity set `sprk_docketreminders`, the key name and columns, the kind and channel values above, the owner resolution, the census entries and the `RecordTableRules` registration. A reminder's offset is the canonical period string. The due date is the Task's `sprk_duedate` (date only). |
| Task 700 (live apply) | Run `-PlanOnly`, then `-WhatIf`, then `-Apply` twice (the second run must create nothing), then `-Verify`. Grant the table privileges above. Each live step needs the owner's yes. |
| Task 016 | M8 is settled by the owner's ruling. Measure it only if the owner asks for the numbers. |
