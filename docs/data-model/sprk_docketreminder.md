# sprk_docketreminder (Docket Reminder)

> **Project**: spaarke-rules-engine-r1, task 306 (FR-22; design 8.3 and 15.1 M8)
> **Last Updated**: 2026-12-22
> **Status**: Specified and scripted. **Not live anywhere.** Task 700 applies it, with the owner's go.
> **Script**: `scripts/rules/Deploy-RulesReminderTable.ps1` (idempotent, additive; `-PlanOnly`, `-WhatIf`, `-Apply`, `-Verify`). Proof: `tests/scripts/Deploy-RulesReminderTable.Tests.ps1` (in-memory Dataverse, 23 tests).
> **Reader and writer**: the reminder dispatch sweep and its delivery job handler (task 412). Nothing reads or writes the table yet.

## Purpose

Reminders are **computed, not stored** (FR-22). The reminder sweep reads the open Tasks whose due date falls inside the reminder horizon, resolves each Task's reminder set (rule, then profile, then Task override), and computes every reminder from the due date. At 100,000+ open Tasks with 3 to 5 reminders each, one row per reminder would be the largest table in the system, and every moved due date would rewrite it.

A row exists in only four cases:

| Case | `sprk_kind` | What the row does |
|---|---|---|
| Override | Override | A reminder added or changed for this one Task, at `sprk_offset`, to `sprk_recipientrole` (empty means the rule's own recipient) |
| Snooze | Snooze | Deliver this reminder at `sprk_snoozeuntil`, not at its computed time |
| Suppress | Suppress | Do not deliver this reminder. A Mandatory rule's minimum reminders cannot be suppressed; the sweep refuses this independently of task 418's settings check |
| Delivery log | empty | The reminder was delivered (`sprk_deliveredon`, `sprk_deliveryjobid`, `sprk_channel`) |

An override, snooze or suppression row also carries the delivery columns once the reminder is delivered: it stays one row per key.

Delivery goes through the notification outbox (`OutboxService`), or the Daily Briefing digest for low-urgency reminders. This table **records** the delivery; the claim below is what prevents a second one.

### Matching rules for the reminder sweep (task 412)

| Kind | Matches a computed reminder on | So, when the Task's due date moves |
|---|---|---|
| Override, Suppress | (Task, offset), **any** `sprk_duedate` | The override or suppression carries to the new date: it belongs to the Task's reminder set (FR-22: rule, then profile, then Task override), not to one occurrence. The sweep carries the row to the new date with one conditional update (`If-Match`): it sets `sprk_duedate` to the new date and **clears** `sprk_deliveredon`, `sprk_deliveryjobid` and `sprk_channel`, so the reminder for the new date is still due. If a row already holds the new key (Task, offset, new date), the update is refused by the key: the sweep keeps the existing row, copies the kind and recipient role onto it (an Override or Suppress outranks a plain delivery-log row), and deletes the old one. |
| Snooze, delivery log | (Task, offset, due date), the full key | A snooze or delivery for the old date no longer matches. The old reminder is not sent, and a fresh one is computed for the new date. |

A snoozed reminder is due when `sprk_snoozeuntil` has passed and `sprk_deliveredon` is empty **or earlier than** `sprk_snoozeuntil` (a snooze set after the first delivery re-delivers once). Its ADR-004 delivery job key includes `sprk_snoozeuntil`. The second delivery overwrites `sprk_deliveredon` and `sprk_deliveryjobid`: the row keeps the latest delivery, which is all the claim needs.

### Delivery claim (what makes a duplicate run deliver nothing twice)

An upsert by the alternate key is **not** a guard: it updates an existing row and never refuses. The delivery job instead claims the row **before** it sends:

- **No row yet:** a create-only write at the key (`If-None-Match: *`). A 412 Precondition Failed response, or a duplicate-key refusal, means another run already claimed it, so the job sends nothing.
- **An existing Override or Snooze row:** a conditional update (`If-Match: <etag>`) of a read in which the reminder is still due by the rules above. A 412 response means another run won.
- **Per recipient:** one reminder can go to several people. Each recipient's notice is written with `OutboxService.WriteAsync`'s deterministic row id (task 407a), derived from (Task, offset, due date, recipient). A job that claimed the row and crashed part way is retried under the same ADR-004 key, and re-writes only the notices that are missing.

**Open question for the owner:** one row per key means a snooze or suppression applies to every recipient of the reminder. When the recipient role resolves to a team, one member's snooze defers the reminder for all of them. Per-person snooze would need a person column in the key. Also, a row holds one kind: an overridden reminder that is then snoozed becomes a Snooze row, and the override (recipient role) is kept only through `sprk_recipientrole`. Decide both before task 412.

## Table type: standard (M8)

| Item | Value |
|---|---|
| Choice | **Standard table** |
| Decided by | **Owner ruling, 2026-12-22**, without measurement. M8 of task 016 (elastic or standard, design 15.1) needs the owner performance environment (A7), which is not available. Task 016 is also blocked on task 015's synthetic portfolio. |
| Numbers | **None measured.** Design 15.1 asks for them. The ruling settles the table type; M2, M3 and M6 stay with task 016. |
| Why standard | Delivery idempotency rests on a create-only or conditional write against the unique key (see "Delivery claim"). A standard table enforces the key and the etag transactionally, so two concurrent runs cannot both claim one reminder. The write rate is the reminder rate: one claim per delivered reminder (about 3 to 5 per Task over its life, design 8.3), plus a person's occasional override or snooze. That is a steady trickle, not the bulk import an elastic table is built for. |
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
| Override Kind | `sprk_kind` | Choice (local) | Override 100000000, Snooze 100000001, Suppress 100000002. Empty on a plain delivery-log row. |
| Recipient Role | `sprk_recipientrole` | Text (64) | For an Override: the recipient role code (the `ParametersReminder.RecipientRole` value). Empty means the rule's own recipient. A code, never a name. |
| Snooze Until | `sprk_snoozeuntil` | Date and time (UserLocal, explicit) | When a snoozed reminder is due again. |
| Delivered On | `sprk_deliveredon` | Date and time (UserLocal, explicit) | Empty until the reminder is delivered. |
| Delivery Job Id | `sprk_deliveryjobid` | Text (36) | The ADR-004 delivery job id, a GUID in D form. |
| Channel | `sprk_channel` | Choice (local) | In app 100000000, Email 100000001, Digest 100000002, in the order of `Spaarke.Rules.Model.ParametersDelivery`. |
| Created By (Person) | `sprk_createdbyperson` | Lookup -> `systemuser`, **RemoveLink** | The person who snoozed, suppressed or overrode the reminder, resolved server-side (`createdby` is the BFF application user). Empty when the sweep wrote the row: set only when a person started the chain (uac-r2 absent-record rule 2). |

The three key columns are created application-required (what a create body honours) and raised to **SystemRequired**, which Dataverse enforces on every write. A row with a null key column would escape the unique key. `-Verify` checks the level.

### Alternate key

| Key | Columns | Purpose |
|---|---|---|
| `sprk_docketreminder_event_offset_duedate` | `sprk_event`, `sprk_offset`, `sprk_duedate` | One row per reminder per due date: the target of the delivery claim. The script waits for the key index to be **Active**. `-Verify` fails on any other status. One reminder set must not hold two reminders with the same offset (they would share a key); the content loader does not refuse that yet (#4430). |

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
| Table privileges | Create, Write, Delete, Append and Assign: the BFF application user only. **The owning principal needs Read at Basic** (Dataverse refuses an owner without it, "Read Privilege Check For Owner failed"; uac-r2 2026-12-22). Owners: a Task on a Secure matter -> the Secure Record Owners team (add the table to `config/secure-record-owner-role.json`); an ordinary Task -> either the Task's owner (then Read at Basic through a user role) or the customer's restricted-content owner team through a named context (the ProcedureTableSet / RulesChangeSetTables precedent; uac-r2 leans to the team, so no user role needs Read). Decided in 412 with uac-r2. No role gets Read above Basic. | Task 412 (owner choice), task 700 (grants, and a DEV create probe of each owner, with the owner's go in uac-r2's session). |
| Owner | **A child of its Task** (uac-r2 rule 2, "stored outputs inherit the source record's access"). Owned through `IRecordOwnershipResolver` from the Task, which means the Secure Record team when the Task's matter is secure. | Task 412 (the writer). The table must also enter the owner census (`ChildTables`, `SecureChildLineage`) in the same change. |
| Recipients | Every reminder and digest entry is built **per recipient after trimming** to the records that recipient can read (uac-r2 rule 1). This row stores no recipient list and no combined output. | Task 412 |
| Writer-only in code | `RecordTableRules` registers the table with `GenericCreateRefused` and all of its columns writer-only, so the generic create path and the client guard refuse it. | Task 412 |
| Field security | None. Nobody but the BFF holds Create or Write, so a column mask would add nothing. | n/a |
| Follow the parent | Assign, Share and Reparent do not cascade, so when the Task's matter turns Secure or the Task is re-owned, the reminder rows must move with it: the table joins the ownership reconciler's child set, with must-fire tests for Secure-ing and for re-owning. | Task 412 |
| Person routes | Snooze, suppress and override routes check the caller's own access to the Task, as the caller, before writing (Write, unless the owner rules Read). An unreadable Task answers exactly like an absent one (NFR-01). `sprk_createdbyperson` is the WhoAmI of the OBO token, never taken from the request body. | Task 412 |
| Team recipients | Trimmed per member at send time. One member's snooze affects the others only if the owner rules a snooze is shared (open owner question); if it is per person, the person joins the key. | Task 412 |
| Delivery log content | Ids and codes only: no rendered content and no recipient names. | Task 412 |

## Hand-offs

| To | What |
|---|---|
| Task 412 (reminder dispatch sweep) | The entity set `sprk_docketreminders`, the key name and columns, the kind and channel values above, the owner resolution, the census entries and the `RecordTableRules` registration. A reminder's offset is the canonical period string. The due date is the Task's `sprk_duedate` (date only). |
| Task 700 (live apply) | Run `-PlanOnly`, then `-WhatIf`, then `-Apply` twice (the second run must create nothing), then `-Verify`. Grant the table privileges above. Each live step needs the owner's yes. |
| Task 016 | M8 is settled by the owner's ruling. Measure it only if the owner asks for the numbers. |
