# Task 411-pre: the office time zone column (`sprk_officetimezone`)

> 2026-12-14. The owner approved this on 2026-12-14 as its own task before 411. Spec: `task-411-design-decisions.md` decision 1, plus uac-r2's condition of 2026-12-11. POML: `tasks/411p-office-timezone-column.poml`. Branch `work/spaarke-rules-engine-r1-ttz`, cut from master 1350643e32. Nothing was pushed. Nothing touched a live environment.

## Status

| Item | State |
|---|---|
| 1. Schema: `sprk_officetimezone` in `Deploy-RulesEventSchema.ps1`, Pester, data-model doc | done; not applied |
| 2. Writer-only: `EngineEventColumns.WriterOnly`, must-fire / must-not-fire on every BFF write path | done |
| 3. Engine stamp at create | **open: needs a design decision** (below) |
| 4. Reader for 411: `EngineEventColumns.ReadOfficeTimeZone` | done |
| 411 POML corrections | applied to `tasks/411-miss-sweep.poml` |

## 1. Schema

- **Type and width.** Text, 64 (`Kind = 'String'`, group `provenance`), the same idempotent spec list as the other columns, in dry-run by default.
- **Why 64.**
  - It is the calendar loader's own limit on a calendar's `timeZone` (`CalendarLoader.ReadTimeZone`: 1 to 64), so every zone a release can carry fits.
  - The longest IANA id is 32 characters.
  - The width is `EngineEventColumns.OfficeTimeZoneMaxLength`.
- **Field security.** Not field-secured, like the other stamps: the BFF write path decides who writes it (task 305).
- **Pester.** The expected-columns map gains the column, the max is asserted as 64, the idempotent re-run skips 24 items (22 columns, the key and the option), and there is one must-fire test for a same-name column of another type (exit 2).
- **Data model.** One row in `docs/data-model/sprk_event-related-tables.md`, marked "planned; not yet applied", as the other task 300 and 500b-1 rows are.

### DEV apply (on the owner's go; not run by this task)

```powershell
# from the repo root, signed in with az CLI as the operator
pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -PlanOnly                                                  # no connection
pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -WhatIf -EnvironmentUrl https://spaarkedev1.crm.dynamics.com  # read-only: expect WOULD CREATE sprk_officetimezone (String); see below
pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -Apply  -EnvironmentUrl https://spaarkedev1.crm.dynamics.com  # creates the missing columns only, publishes sprk_event
pwsh scripts/rules/Deploy-RulesEventSchema.ps1 -Verify -EnvironmentUrl https://spaarkedev1.crm.dynamics.com  # exit 0
```

- **What already exists on DEV.** The task 300 items are on DEV (`task-700-dev-apply-plan.md`: 22 created, then 22 skipped, Verify PASS). I could not confirm from the repo whether `sprk_candidatepayload` (500b-1) has been applied yet. If it has not, `-WhatIf` also lists it, and `-Apply` creates both columns.
- **Reading the result.** `-Apply` skips every existing item. Exit 2 means a conflicting same-name column: stop and escalate.
- **Afterwards:** copy the column into the SpaarkeMaster solution source, as for 500b-1.

## 2. Writer-only

- `EngineEventColumns.WriterOnly` gains `OfficeTimeZone`.
- `RecordTableRules` reads that list, so `sprk_event`'s `WriterOnlyColumns` and `MappingProtectedColumns` both carry the column.
- `EngineEventCreator.OwnedByTheCreator` refuses an outcome's ordinary column naming it ("an engine stamp"). Only the engine stamp path can write it.

The tests sit in the existing guard suite, `tests/integration/data-mutation/Rules/EngineInvariantTests.cs`, in the "Task 411-pre" section:

- **must-fire**
  - `RefuseWriterOnlyColumns` and `RefuseAppOnlyWrite` (as AppOnly, Caller and Playbook), in three key forms.
  - A person's create (`CallerBlockedColumnRefusal`).
  - The Update Record node, a confirmed proposal written as the person, and a playbook's output mapping: refused, nothing written.
  - A field-mapping push rule aimed at the column is skipped, and the rest of the push is written.
  - An engine outcome's `Columns` naming the column is refused by `EngineEventCreator.BodyOf`.
- **must-not-fire:** `sprk_officetimezones`, `xsprk_officetimezone`, `sprk_timezone`, `utcconversiontimezonecode`, `timezoneruleversionnumber`; the same name on `sprk_todo`; a create naming only ordinary columns.
- The registry test's explicit list gains `sprk_officetimezone`.
- The new assertions avoid `?.RefusalCode.Should()`. That chain skips the assertion when the refusal is null, so a must-fire written that way cannot fail (see "Noticed").

## 4. Reader: `EngineEventColumns.ReadOfficeTimeZone(Entity row)`

It returns an `OfficeZoneRead(DateTimeZone? Zone, string? ReasonCode)`; exactly one of the two is set.

| Case | Result |
|---|---|
| Not `IsEngineStamped` (a person's row; any required stamp missing; origin not Engine) | `office_zone.not_engine_task` |
| Engine Task, no value or empty | `office_zone.missing` (Tasks created before the column, or a zone unknown at create) |
| Longer than 64 characters, padded, or a character outside `A-Za-z0-9/_+-` | `office_zone.invalid` (no trim, no case fold) |
| Well formed but not an id of the pinned TZDB (`CanonicalIdMap`): wrong case, `UTC+01`, a Windows zone name, `Local`, an invented zone | `office_zone.unknown` |
| A pinned-TZDB id, canonical or alias (`America/New_York`, `US/Eastern`) | the zone |

- **No fallback anywhere.** There is no UTC or server-zone fallback on any path (uac-r2 must-fire). The caller (411) skips the row and counts the code.
- **Why `CanonicalIdMap` as well as `GetZoneOrNull`:** `DateTimeZoneCache.GetZoneOrNull` also accepts fixed-offset ids such as `UTC+01`. Those are not IANA zones, and no calendar can carry one.
- **Tests:** `tests/unit/Sprk.Bff.Api.Tests/Services/Rules/Execution/OfficeTimeZoneReaderTests.cs`.

## 3. The engine stamp at create: open, with options

The brief says to stamp the zone "from the plan's evaluated OfficeCalendar". **The code does not have that value at create.**

- `OutcomePlan` carries only `CalendarVersions`: strings such as `USPTO 2027.1`, joined into `sprk_calendarversion`.
- `CreateTaskIntent` carries no calendar.
- The executor (`PlanExecutor.ClaimOf`) holds only `PlanExecutionRequest`. That has the plan and the release id, but no `CalendarSet`.
- The release's `CalendarSet` exists only inside `EvaluateActionJobHandler` (fresh evaluation), `InteractiveRulesService` and `TimelineService`. It is not loaded on the job's resume path (`ResumeStoredPlanAsync` runs the stored plan).
- A held item that a person confirms (409b, `ClosureService.Confirm` → `EngineEventWriter.ConfirmAsync`) becomes a Task by an **update**, not a create.

Stamping needs decisions this brief does not make:

1. **Which calendar is "the office calendar" of a Task.**
   - (a) Per intent: the calendar of the Task's own roll, `TraceStep.Roll.CalendarId` in the intent's trace. A Task with no roll step has no calendar, so no zone.
   - (b) Per plan: the distinct calendar ids in `plan.CalendarVersions`. Stamp only when they all map to one zone; otherwise none.
   - (c) Put the zone in the plan model (Spaarke.Rules). That changes the canonical plan JSON and hash, the golden suites, and the resume path's hash check for in-flight runs.
2. **How the zone reaches the executor.** For example, a calendar-id → IANA-id map on `PlanExecutionRequest`, built from `content.Calendars` by the job and the interactive service. The resume path then needs the release loaded by its id (`RuleStore.LoadCurrentAsync` loads the current release, which may be another one), or it leaves the zone empty with a diagnostic.
3. **Held items.** Either stamp the zone on every claim row, held items included, so the 409b confirm inherits it. Or have `ConfirmAsync` write it. A Task confirmed through 409b today would carry no zone, and 411 would skip it.
4. **Missing zone at create: leave empty, or refuse.**
   - The brief says to do what the create path does for a missing *required* stamp. That is refuse: `CreateStampColumns` throws `engine_write.stamp_incomplete`.
   - The zone is not a required stamp (FR-14 names four). Its nearest sibling, the calendar version, is left empty when it cannot be written (`PlanExecutor.CalendarStampOf`).
   - Refusing would block a deadline Task from being created at all, because 411 needs its zone. That is the more dangerous failure.
   - **Recommendation: leave the zone empty and count a diagnostic** (a stable code in the run's diagnostics, ids only). 411 then skips that Task with its own counted `office_zone.missing`. This conflicts with the brief's literal wording, so it needs the main session's call.

**Recommended shape** (for the main session to approve):

- Use (a) per-intent roll calendar, falling back to (b) when the intent has no roll and the plan used exactly one zone.
- Add a calendar-id → zone map on `PlanExecutionRequest`, filled by the job, the resume path (after loading the release by id) and the interactive service.
- Add `EngineEventStamp.OfficeTimeZone`, written by `EngineEventWriter.CreateStampColumns`, as `CalendarVersion` is, and validated with the same TZDB check as the reader before it is written.
- Stamp claim rows of held Task intents too, so a 409b confirm keeps the zone.
- Leave the zone empty, with a counted diagnostic, when it is unknown.

Expect about 6 to 8 files and a seam test.

## Component justification (CLAUDE.md section 11)

**The column**

1. **Existing:**
   - `sprk_calendarversion` names the calendar release, not its zone.
   - The calendars' `timeZone` lives in content, not on the Task row.
   - `sprk_event` has no zone column, only the platform's `utcconversiontimezonecode` and `timezoneruleversionnumber`, which are for user-local date-times.
2. **Extension:** the column joins task 300's stamp set, in the same script, list and writer. Reading the IP right's office instead (option B) was rejected in decision 1.
3. **Cost of doing nothing:** 411 cannot tell a Task's office-local date (FR-21, NFR-05) without a person-writable or guessed zone.

**The reader**

1. **Existing:** `IsEngineStamped`; `CalendarLoader.ReadTimeZone`, which is private and reads content JSON, not a row.
2. **Extension:** the reader sits beside `IsEngineStamped` and asks it first.
3. **Cost of doing nothing:** each reader of the column would choose its own fallback for a bad value, and the uac-r2 "no UTC fallback" condition would depend on each of them.

## Corrections to the 411 POML (applied)

- **Recipients:** notify only the Task's assignees. That means 421's closed map, with each recipient checked by `NotificationRecipientAccess.CheckAsync` at delivery; only Allowed delivers. There is no docketing owner or supervising attorney in R1, because there is no stored source for either (decision 4).
- **Test folder:** one folder, `tests/unit/Sprk.Bff.Api.Tests/Services/Rules/Sweeps/Miss/`. It mirrors the source folder `Services/Rules/Sweeps/Miss/`, as `Services/Rules/Execution/` does. The ADR-038 constraint line said `.../Rules/MissSweep/`; it now matches the outputs.
- **Added constraint:** read the zone only with `EngineEventColumns.ReadOfficeTimeZone`. A row it gives no zone for is skipped with a counted diagnostic: no miss and no UTC fallback (must-fire).

## Seeding proofs

Each guard was broken in turn in `EngineEventColumns.cs`, rebuilt, and the 411-pre tests run (the filter was `OfficeTimeZoneReaderTests|EngineInvariantTests`). The good file was restored after each seed (byte-compared).

| Seed | Tests that failed |
|---|---|
| A. `OfficeTimeZone` removed from `WriterOnly` | 11: every 411-pre writer-only must-fire (identities x 3 forms, person create, the three generic updates x 3 forms, field-mapping push, outcome columns), the column test, and the 305 registry list |
| B. The `IsEngineStamped` check removed from the reader | 1: "a row that is not engine-stamped gives no zone" |
| C. UTC returned for an unknown id | 5: `Europe/Atlantis`, `europe/berlin`, `EUROPE/BERLIN`, `UTC+01`, `Local` |
| D. The stored value trimmed | 4: the padded and whitespace cases |
| E. The `CanonicalIdMap` check removed (fixed-offset ids accepted) | 1: `UTC+01` |
| F. UTC returned for a missing zone | 2: null and empty |
| Schema: the script from before this task | Pester: 6 of 32 fail (plan, WhatIf, Apply, idempotent re-run, the new conflict case, the task 300 brief check) |

## Gates

The machine was shared, so suites ran one at a time.

| Gate | Result |
|---|---|
| Format (`dotnet format whitespace --folder --verify-no-changes`, the 3 changed .cs files) | exit 0 |
| Build `src/server/api/Sprk.Bff.Api/` | 0 errors, 0 warnings |
| Build of the unit test project | 0 errors, 0 warnings |
| Filtered unit (`Rules\|EngineEvent\|CreateTask\|WriterOnly`) | 4349 passed, **6 failed: `NoticeGroupSeamTests`, which also fail on clean master** (below) |
| Seam filter (`FullyQualifiedName~Seam`) | 3746 passed, 20 skipped, the same 6 failed |
| ArchTests, full | 3472 / 3472 |
| Pester (`tests/scripts/Deploy-RulesEventSchema.Tests.ps1`) | 32 / 32 |
| Full unit | 65,525 passed, 47 skipped, 7 failed: the 6 `NoticeGroupSeamTests` above, plus `ProvisionProjectIdempotencyTests` (a known load flake: a timeout under the full run; passes 55 / 55 alone) |
| Publish size (`dotnet publish -c Release`, zipped; `git archive` of each commit into `C:\tmp\ttz-pub`) | origin/master 1350643e32: 44,263,634 B. Branch 4b674ae6f9: 44,264,409 B (**+775 B**). 162 files each. |
| Packages | none added, so no new CVE surface |

**A defect on master, not caused by this task.** `tests/integration/seam/Rules/NoticeGroupSeamTests.cs` fails 6 of 6 on clean master 1350643e32: `Unable to resolve service for type RecordCreationService while attempting to activate EmailDraftHandler`, at `NoticeGroupSeamTests.World.Executor()`.

- **Cause:** 407b (#4282) gave `EmailDraftHandler` a `RecordCreationService` dependency. 407c (#4283) merged afterwards with a seam world that does not register that service.
- **Proof that it predates this task:** a `git archive` of origin/master was built and run with the same filter: 6 failed, 0 passed.
- **Not fixed here:** it is outside this task's scope. It needs filing and a fix on the rules branch.

## Noticed (not changed)

- **Assertions that cannot fail.** Several existing writer-only assertions use `X?.RefusalCode.Should().Be(...)`. When `X` is null, the chain skips the assertion, so it cannot fail.
  - `EngineInvariantTests.EveryStamp_IsRefused_ForEveryIdentity`: its `RefuseAppOnlyWrite` lines. Its `RefuseWriterOnlyColumns(...)!.Reason` line does hold.
  - `EngineInvariantTests.TheRuleKey_IsRefused_InEveryForm`.
  - `CandidateStorageContractTests.EveryIntakeColumn_IsWriterOnly`.
  - The 411-pre tests avoid the pattern. Fixing the older tests is out of scope; a candidate for a follow-up.
- **Index drift.** `check-task-status-drift.ps1 -Project spaarke-rules-engine-r1` reports 6 POML/INDEX mismatches that were there before this task (418, 420, 421, 500 among them); none is 411 or 411p.
