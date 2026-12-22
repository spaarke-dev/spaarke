# Task 405c: renewal scope and do not renew in the cycle planner

Branch `work/spaarke-rules-engine-r1-t405c`. The brief is `tasks/405c-planner-scope-do-not-renew.poml`, plus three rulings relayed during the task: uac-r2's conditions on the record Task, its precise reopen test, and "read the standing instruction for every ENGINE_MANAGED cycle rule".

**The two code commits ship together.** The planner (`fb015195de`) plans a Task with a closed outcome. Without the second commit the executor would create that Task open.

## Paused (2026-12-22, machine restart)

**Done.** The planner (`fb015195de`). All code and tests for the created-closed Task are written and are in the commit "wip(rules-engine): 405c paused for restart". It compiles: the BFF with -warnaserror 0/0, and the BFF test project with 0 errors. No seeded fault is left in the code; every seeded file was restored and compared, and the tree was searched for the seeded text.

**Half done.** The notes' results table has gaps, and the commit needs its final message.

**Not confirmed.**

- **BFF scoped tests.** The last complete run had 7,044 passed and 1 failed: `APlanStoredWithoutTheField_ExecutesAsBefore`, whose test plan had no due date. That test is fixed and passed in a later 160-test run. The full scope has not been re-run since; the re-run was stopped for the restart.
- **ArchTests.** The run ended without printing a verdict, so it proves nothing. The raised baseline in `EventStateWriteOwnerGuardTests` (6 to 8) has never been run.
- **Two failures in a wider run that I stopped part way.** `ProvisionProjectIdempotencyTests.ProvisionProject_WhenRecordingTheContainerTimesOut_FailsLoudlyAndLogsTheContainerId` and `ComposePdfIntakeRoundTripSeamTests.ReplaceSave_OntoAPdfItem_Returns422PdfCannotBeSavedInPlace`. Both timed out while the machine was at over 90% CPU, in code this task does not touch. Load is the likely cause, not a proven one: run each alone.
- **Format.** `CycleMemberKeysTests.cs` had LF line endings. Converted to CRLF; the check has not been re-run.

**Next step.** In this worktree, one at a time:

1. `dotnet test tests/Spaarke.ArchTests -p:NuGetAudit=false`
2. `dotnet build tests/unit/Sprk.Bff.Api.Tests "-p:WarningsNotAsErrors=NU1903" -warnaserror`, then `dotnet test tests/unit/Sprk.Bff.Api.Tests --no-build --filter "FullyQualifiedName~Rules|FullyQualifiedName~Services.Ip|FullyQualifiedName~DataMutation.Ip|FullyQualifiedName~Seam.RecordCreation"`
3. The two timed-out tests alone.
4. `dotnet format whitespace . --folder --verify-no-changes --include <the changed .cs files>`

Then fill in the table, remove this section, commit, and send the final report.

## What a CycleSchedule rule plans now

| Scope (`asset.renewalScope.code`) | Standing instruction | Plan |
|---|---|---|
| OFF | not read | Nothing. One informational `ScopeOff` diagnostic. |
| MONITOR_ONLY | ignored | RaiseRenewal, `/due`, `/grace`. Never `/instruction`. |
| ENGINE_MANAGED | ASK, PAY_AUTO | As before this task, byte for byte. |
| ENGINE_MANAGED | DO_NOT_RENEW, period at or above `fromPeriod` (or no `fromPeriod`) | RaiseRenewal and one Task `period:N/do-not-pay`, created closed as Abandoned. |
| ENGINE_MANAGED | DO_NOT_RENEW, period below `fromPeriod` | As ASK. |
| Missing or unknown | – | Nothing. The missing fact, or `ScopeOff` with its own text for an unknown code. |

- A period paid by another channel is decided first: the period row only, whatever the scope or instruction.
- The instruction is read for every ENGINE_MANAGED cycle rule, with or without an instruction Task type. The `/instruction` Task still needs `instructionTaskType`. A missing instruction code is a missing fact.
- Scope and instruction are in the trace only where they change the plan, so an ordinary plan's bytes do not change.

## The record Task

- **One write.** The engine creator writes the row closed in its one create: status Closed (statecode Active), outcome Abandoned, no completed date, and provenance on the outcome with source Engine, the application's systemuser as closer, the plan's as-of date and the run id. If the application's systemuser cannot be read, nothing is written and the run is retried (`rules.create.closer_unknown`).
- **An engine row like any other** (uac-r2 condition 1): origin, rule, version, release, content hash, member key, intent key, source Action, engine right and run.
- **Nobody's work.** No assignee, not even by a customer's override, and no reminders. `sprk_finalduedate` holds the grace end, as the `/due` Task's does.
- **"Cause Action".** The BFF stores no cause for any close. The record is told apart by its provenance (source Engine, run id) and by having no completion Action.
- **No held form.** All 12 released cycle rules are gated Auto, so today only a customer setting can put a stricter gate on it. The executor then refuses it (`rules.exec.closed_record_held`) and writes nothing, because a held item is open work and confirming it would create an open Task.

### Why `sprk_event` can be created closed

The escalation did not fire. In `src/dataverse/solutions/SpaarkeMaster/Entities/sprk_Event/Entity.xml`, `statuscode` is `ValidForCreateApi=1`, status 659490003 (Closed) has state 0 (Active, the state every new row has), and `EnforceStateTransitions` is 0. The events create already sends statecode 0 with a non-default Active status in one POST, and has live tests (`EventRoutesLiveTests`). **Not proved live:** nobody has created a Closed event in an environment, and this task wrote to none. Check it in dev before the first release that uses it.

## A person reopens the record (uac-r2 condition 2)

The engine never reads the Task's state as a decision. The row is recognised by the member key its intent key binds (`EngineTaskRow.IsDoNotPayRecord`), never by status or by `sprk_memberkey` alone, so a live `/due` Task relabelled with that member key is still missed.

| Consumer | What it does with a reopened record |
|---|---|
| Planner | Nothing changes: the same facts give the same bytes. |
| Executor | The intent's claim is held by that row: AlreadyApplied, nothing written. |
| Miss sweep | Read, then left out as `miss.do_not_pay_record`: no mark, notice or TaskMissed Action. |
| Recalculation | Never moved or superseded. |
| Engine close (`ClosureService`) | Refused `member_unknown` (422), because no release member answers for it. No completion Action. No edit to 405b's files was needed. |
| Open-block reader | Never read: it has no block id. |
| Undo | Counts as changed by a person, so the undo is refused. |
| Timeline | Shows the real row and hides the projected one. |

**A reopen writes no Decision Record here.** Changing the decision goes through the decision route (task 410), which writes that record.

## Golden and fixture changes

No existing expected plan changed. A dump of all 1,038 canonical plans from the old planner (with the new facts) is byte-identical to the new planner's.

- 14 rule golden files gained file-level facts (scope ENGINE_MANAGED, instruction ASK, `fromPeriod` null): the 8 `golden/US/PAT-MAINT` files, and in `golden/US/TM` `US-TM-RENEWAL`, `US-TM-RENEWAL-NEXT`, `US-TM-S71-TEN-YEAR`, `US-TM-S71-TEN-YEAR-NEXT`, `US-TM-S71-SIXTH-YEAR` and `US-TM-S8-SIXTH-YEAR`. The two SIXTH-YEAR rules are not cycle rules, but a cycle rule fires on the same trigger and its missing-fact list would have grown.
- 11 `golden/facts` files and 3 `synthetic/dev-portfolio` files gained a `renewalScope` block (ENGINE_MANAGED, DEFAULT).
- `US-PAT-MAINT-FEE.json` gained 6 cases: `scope-off`, `scope-unknown`, `scope-missing`, `monitor-only-ignores-do-not-renew`, `do-not-renew`, `do-not-renew-from-a-later-period`.

## Placement and new surface

BFF work stays in the rules engine's existing executor, creator and sweep (`bff-extensions.md`). No endpoint, DI registration, package or column.

- `CycleMemberKeys` (Spaarke.Rules). Existing: the evaluator's private suffix. Extension: the server cannot see it, because the library has no InternalsVisibleTo. Without it, the server would keep a second copy of the text to recognise the row.
- `EngineEventClosed` (BFF). Existing: `EngineEventWriter`'s close, which is an update. Extension: a row must never be observable as open, so the close has to travel with the create. Without it, the record would be created open and then closed.

## Known limits

- A person can reopen the record, and can close it again only natively or through the generic complete route.
- `TodoGenerationService` and the generic events complete treat a reopened record as ordinary open work. Neither is an engine consumer.
- Recalculation lists the record of a changed decision but applies nothing. Creating and cancelling Tasks when a decision or the scope changes is 405e.
- With OFF, the governing-date reader falls back to the Action's base date, as it does for a cycle that has not started.
- `StandingDecision` and `belowFromPeriod` are 405f (IP contract 1.6.0). `CyclePlan.StandingCode` already holds the code read.
- The facts fixtures keep `contractVersion` 1.3.0, with a README note.

## Checks

| Check | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api -warnaserror` | 0 warnings, 0 errors |
| `tests/unit/Spaarke.Rules.Tests` (-warnaserror) | 2,703 passed |
| `tests/unit/Spaarke.Rules.Cli.Tests` (-warnaserror) | 188 passed |
| CLI `golden content/docketing` | 250 rule cases and 275 fact evaluations, 0 failed |
| BFF tests: Rules, `Services.Ip`, `DataMutation.Ip`, `Seam.RecordCreation` | NOT CONFIRMED on the final code (see Paused) |
| Full ArchTests | NO RESULT (see Paused) |
| `dotnet format whitespace --folder` on the changed files | Failed on one file, line endings only; fixed after, not re-run |
| Vulnerable packages of the BFF | `dotnet list package --vulnerable --include-transitive`: none |

- The BFF test project builds with `WarningsNotAsErrors=NU1903`: its own YamlDotNet 8.1.0 has a known advisory (GHSA-r5w3-c3gf-w53h). This task did not add it.
- Publish size is not measured here; the coordinator measures it.
- The tests found one defect in this task's own code before it was committed: recalculation does not read `sprk_sourceaction`, so a reopened record was listed as superseded. `IsDoNotPayRecord` now takes the Action id from its caller.
- `EventStateWriteOwnerGuardTests`: the creator's allowed engine-stamp sites go from 6 to 8, for the outcome and its provenance on a row created closed.

### Seeded faults

Each fault was put into the code, the tests run, and the file restored and compared byte for byte. The B faults were seeded together in two builds, so each is matched to its own test below.

| Fault | Failing tests |
|---|---|
| L1 OFF not honoured | 5, including the projection |
| L2 Missing scope ignored | 2 |
| L3 MONITOR_ONLY plans the instruction Task | 5, including the projection |
| L4 Instruction read only when the rule has an instruction Task type | 6 |
| L5 `fromPeriod` ignored | 4 |
| L6 Record planned open | 4 |
| L7 Do not renew wins over a period paid elsewhere | 1 |
| B1 A tightened gate holds the record | `ATaskPlannedClosed_IsNeverHeld` (3 cases) |
| B1 A customer's override assigns the record | `ATaskPlannedClosed_IsClaimedClosed_AndUnassigned` |
| B1 Close not written with the create | `EngineCreate_OfAClosedRecord_IsOneCreate_AlreadyClosedByTheSystem`, `ClosedBody_RefusesWhatIsNoClosedRecord`, `ADoNotRenewRun_StoresOneClosedRecord`, `ASecondDelivery_CreatesNothing` |
| B1 Sweep does not exclude the record | `ADoNotPayRecord_IsNeverMissed` |
| B1 Recalculation does not exclude the record | `AReopenedDoNotPayRecord_IsNeverMovedOrSuperseded` (2 cases) |
| B2 Intent key not asked | `ADueTaskRelabelledAsTheRecord_IsStillMissed` |
| B2 Creator assigns the record | `EngineCreate_OfAClosedRecord_IsOneCreate_AlreadyClosedByTheSystem` |
| B2 Unknown closer not checked | `EngineCreate_OfAClosedRecord_WithNoKnownCloser_WritesNothing` |
| B2 A row a person changed is resumed | `AReopenedRecord_BringsNothingBack` |
| B2 No refused-period cascade | `ARefusedPeriod_CreatesNoRecord` |
| B2 `ScopeOff` asks for review | `RunDiagnosticsTests.NotStarted_and_ScopeOff_are_informational_...` |
