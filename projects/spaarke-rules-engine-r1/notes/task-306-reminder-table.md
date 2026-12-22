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
| `scripts/rules/Deploy-RulesReminderTable.ps1` | Idempotent, additive. Modes: `-PlanOnly` (no connection), `-WhatIf` (read-only dry run), `-Apply` (DEV only), `-Verify`. Table `sprk_docketreminder` (user-owned, primary `sprk_name` 200), 10 columns, the alternate key `sprk_docketreminder_event_offset_duedate` on (`sprk_event`, `sprk_offset`, `sprk_duedate`). `-Apply` waits for the key index to be Active. The publish is entity-scoped. Helpers come from `scripts/ebilling/EbillingSchema.psm1` (`Add-AlternateKey`, `Add-Lookup -Cascade`). |
| `tests/scripts/Deploy-RulesReminderTable.Tests.ps1` | 23 Pester tests against an in-memory Dataverse (the task 303 fake plus alternate keys). They cover: -PlanOnly makes no request; -WhatIf lists the table, every column and the key, and writes nothing; -Apply creates them, and a second run creates nothing; a Failed key index stops the run; conflicts exit 2 (ownership, column type, offset length, choice options, Task delete behaviour, a key of this name on other columns, a key of another name on the key columns); -Verify names the gaps (key missing or not Active, delete behaviour) and writes nothing. |
| `docs/data-model/sprk_docketreminder.md` | Purpose, the M8 ruling, fields, key, relationships, security (uac-r2 absent-record rules), hand-offs to 412 and 700. |

## Design decisions (for review)

- **The four row cases share one key.** The cases are Override, Snooze, Suppress and the plain delivery log (empty kind). A snoozed or overridden reminder records its delivery on the same row.
- **Offset is text 16, as a canonical period** (`P7D`), the `ParametersReminder.Before` value. It is not a day count, because periods in months are not a fixed number of days.
- **Due date is a date-only key column**, copied from the Task's `sprk_duedate` (DateOnly). A moved due date never matches an old row, so stale reminders are never sent and fresh ones are computed (design 8.3).
- **The Task lookup cascades delete only.** Assign, share, unshare and reparent do not cascade, because the BFF sets the owner from the Task through `IRecordOwnershipResolver` (uac-r2 rule 2). Making the relationship parental would let a Task reassign silently re-own the rows, and a table can have only one parental relationship anyway.
- **The three key columns are created ApplicationRequired and raised to SystemRequired** (review fix 5): a null key column would escape the unique key.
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

## Step 9.5 review (one adversarial pass, Opus) and fixes

The review found 6 in-scope F2 findings and no F1; all are fixed:

1. **"The key makes a second delivery impossible" was wrong.** An upsert by the key never refuses. The doc now gives the delivery claim:
   - a create-only write (`If-None-Match: *`) for a new key;
   - an `If-Match` update for an existing Override or Snooze row;
   - per-recipient outbox row ids for the notices themselves.
2. **A snooze after delivery had no defined outcome.** The rule is now: due when snooze-until has passed and delivered-on is empty or earlier than snooze-until. The job key includes snooze-until.
3. **Overrides and suppressions were lost when a due date moved.** They now match on (Task, offset) whatever the due date, and are carried to the new date. Snooze and delivery rows match on the full key.
4. **An Override could not name its recipient.** Added `sprk_recipientrole` (text 64).
5. **Key columns were ApplicationRequired.** They are now raised to SystemRequired (EbillingSchema DEF-009). `DateTime` was added to the shared `Set-ColumnRequiredLevel` ValidateSet; this is an additive change to the ebilling module.
6. **The pre-flight and -Verify compared only the delete behaviour.** They now compare all six cascade actions, the date format and behaviour, and the key-column required levels. New must-fire tests cover a parental Task relationship, a UserLocal due date and a non-SystemRequired key column.
7. **The doc understated volume** (also F2). Corrected, and retention is filed as #4431.

Out of scope, filed:
- #4430: `ParametersLoader.ReadReminderSet` accepts two reminders with the same offset in one set, and they would collapse onto one key.

Known limits:
- K4: the fake accepts any cascade payload. Task 080's delete-only cascade is the live precedent.
- K4: the overlap with outbox row-id de-duplication is justified because the table also covers the Email and Digest channels.

**Owner questions (before 412):** a row holds one kind (an overridden reminder that is then snoozed keeps only its recipient role); and a snooze or suppression is per reminder, not per person. One team member's snooze defers the reminder for the whole team. Per-person snooze would need a person column in the key.

## Verification

- Pester: 23 passed, 0 failed (`Invoke-Pester tests/scripts/Deploy-RulesReminderTable.Tests.ps1`, Pester 5.7.1).
- The sibling suites that use the shared module (`Deploy-RulesSimulationTable.Tests.ps1`, `Deploy-RulesEventSchema.Tests.ps1`): 70 passed.
- No C# was changed, so there is no BFF build, publish-size delta or CVE scan.

Scoped re-check (Sonnet) of c3af28bb63: no F-class finding in the script. Two doc F2s were fixed: the carry-over now clears the delivery columns and handles a taken key, and the stale notes lines were corrected. K2/K3 (not defects on a real path): the deferred list for a SystemRequired raise is not printed, because a new table holds no null rows and -Verify catches it; the fake count is always 0; -WhatIf prints no WOULD SET for an absent table.

uac-r2: AGREE at fa1f3f11f0 (2026-12-22). Its five binding conditions for 412 and 700 are now in the doc Security section (follow-up commit): owner Read at Basic (Secure Record Owners team for Secure; team vs Task owner decided in 412), follow-the-parent reconciler child set, person routes check caller access as caller, team recipients trimmed per member, ids-only delivery log. Merge after #4427 lands and the owner gives the go.
