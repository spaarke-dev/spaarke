# Task 306 — reminder override, snooze and delivery-log table (`sprk_docketreminder`)

> 2026-12-22. STANDARD rigor. Schema script, Pester proof and doc only. **No live change.**

## Owner ruling: M8 settled without measurement

- **The question:** task 016's M8 (design 15.1) decides elastic or standard for the reminder delivery log. 016 cannot run because it needs:
  - the owner performance environment (A7), which is not designated;
  - the owner's OK to load data;
  - task 015's synthetic portfolio, which is blocked on the onboarding 002 generator.
- **The ruling (owner, 2026-12-22, in this session): a standard table**, decided without measuring.
- **What this changes elsewhere:**
  - 306's escalation trigger ("If M8 is inconclusive, STOP and escalate") is answered by the ruling.
  - The doc records the choice and its reasons, but no measured numbers: there are none. That is the one deviation from the POML's acceptance criterion "records the M8 choice with its numbers".
  - M2, M3 and M6 stay with 016.
- **Why standard:**
  - The unique alternate key is enforced transactionally.
  - The rows are low volume: overrides, snoozes and one row per delivered reminder.
  - The elastic table's time-to-live deletion is given up. If delivery-log retention is ever needed, it becomes an ADR-036 cleanup job.

## What was built

| File | What |
|---|---|
| `scripts/rules/Deploy-RulesReminderTable.ps1` | Idempotent, additive. Modes: `-PlanOnly` (no connection), `-WhatIf` (read-only dry run), `-Apply` (DEV only), `-Verify`. Table `sprk_docketreminder` (user-owned, primary `sprk_name` 200), 9 columns, the alternate key `sprk_docketreminder_event_offset_duedate` on (`sprk_event`, `sprk_offset`, `sprk_duedate`). `-Apply` waits for the key index to be Active. The publish is entity-scoped. Helpers come from `scripts/ebilling/EbillingSchema.psm1` (`Add-AlternateKey`, `Add-Lookup -Cascade`). |
| `tests/scripts/Deploy-RulesReminderTable.Tests.ps1` | 20 Pester tests against an in-memory Dataverse (the task 303 fake plus alternate keys). They cover: -PlanOnly makes no request; -WhatIf lists the table, every column and the key, and writes nothing; -Apply creates them, and a second run creates nothing; a Failed key index stops the run; conflicts exit 2 (ownership, column type, offset length, choice options, Task delete behaviour, a key of this name on other columns, a key of another name on the key columns); -Verify names the gaps (key missing or not Active, delete behaviour) and writes nothing. |
| `docs/data-model/sprk_docketreminder.md` | Purpose, the M8 ruling, fields, key, relationships, security (uac-r2 absent-record rules), hand-offs to 412 and 700. |

## Design decisions (for review)

- **The four row cases share one key.** The cases are Override, Snooze, Suppress and the plain delivery log (empty kind). A snoozed or overridden reminder records its delivery on the same row.
- **Offset is text 16, as a canonical period** (`P7D`), the `ParametersReminder.Before` value. It is not a day count, because periods in months are not a fixed number of days.
- **Due date is a date-only key column**, copied from the Task's `sprk_duedate` (DateOnly). A moved due date never matches an old row, so stale reminders are never sent and fresh ones are computed (design 8.3).
- **The Task lookup cascades delete only.** Assign, share, unshare and reparent do not cascade, because the BFF sets the owner from the Task through `IRecordOwnershipResolver` (uac-r2 rule 2). Making the relationship parental would let a Task reassign silently re-own the rows, and a table can have only one parental relationship anyway.
- **The three key columns are ApplicationRequired.** That is enforced on forms only; the BFF always writes them.
- **`sprk_deliveryjobid` is text 36, not a lookup:** ADR-004 jobs have no Dataverse row.
- **`sprk_createdbyperson`** is set only when a person snoozed, suppressed or overrode the reminder.

## Hand-offs

- **Task 412** owns the owner resolution, the owner-census entries (`ChildTables`, `SecureChildLineage`) and the `RecordTableRules` writer-only registration. These are code, not schema. uac-r2 reviews them at 412.
- **Task 700** runs `-PlanOnly`, `-WhatIf`, `-Apply` twice and `-Verify`, and grants the table privileges, on the owner's go.

## 412 remains blocked: the Daily Briefing digest seam

412's POML says: "If the Daily Briefing has no digest input seam, STOP and escalate." There is none:
- `DailyBriefingCollector` reads tables per caller.
- `OutboxService` has no digest channel.

Options for the owner:
- **(a) Recommended:** a low-urgency reminder is not sent individually. The briefing's existing due-soon listing of sprk_event Tasks is the digest route. The delivery-log row records channel Digest.
- **(b)** Add a digest seam, such as an outbox channel that the briefing reads. That is new surface and needs a §11 justification.

## Verification

- Pester: 20 passed, 0 failed (`Invoke-Pester tests/scripts/Deploy-RulesReminderTable.Tests.ps1`, Pester 5.7.1).
- No C# was changed, so there is no BFF build, publish-size delta or CVE scan.
