# Task 405c: renewal scope and do not renew in the cycle planner

Branch `work/spaarke-rules-engine-r1-t405c`. The brief is `tasks/405c-planner-scope-do-not-renew.poml`, plus three rulings relayed during the task: uac-r2's conditions on the record Task, its precise reopen test, and "read the standing instruction for every ENGINE_MANAGED cycle rule".

**The code commits ship together.** The planner (`fb015195de`) plans a Task with a closed outcome. Without the second commit the executor would create that Task open.

**IP's shape commit: `d7f60d6d57446d0648d5b8951831de8ca026fa39`.** `IpRenewalPeriodStanding` and the required `IpRenewalWriteResult.PeriodStanding`, with no 405c code. `git merge-tree --write-tree --merge-base <sha>^ 2b74fa1f7b <sha>` exits 0. Every construction answers `Open`; computing the real value is IP's (`renewal-period-standing.md`).

## Two alternatives for a do-not-renew period (uac-r2, 2026-12-22)

**The defect.** The plan created only the closed record. When IP did not record the abandonment (W5 refused or decided nothing, or the switch was off), no open Task existed for a renewal that may need paying.

**The plan** now carries both sides, marked by `CreateTaskIntent.Alternative`: `DoNotPayRecord` on `period:N/do-not-pay`, and `OpenTasks` on the period's ordinary `/due` and `/grace`, with their ordinary ids. No `/instruction` Task. The field is null, and left out of the JSON, in every other plan.

**The executor** chooses a side once per period and delivery, from the `PeriodStanding` the RaiseRenewal handler passes on from W3 at that delivery:

| Exists already | Confirmed (`StandingAbandoned`) | Not confirmed, or held by the switch | `Settled` |
|---|---|---|---|
| Nothing | Record | Open Tasks | Nothing |
| Any open-side Task | Finish the open side | Finish the open side | No more; what exists stays |
| Only the record | Nothing more | Open Tasks; the record stays as history | Nothing |

- **"Exists"** means a claim under the open side's intent id that is verified as the engine's own (`EngineClaimHolder.Verified`, 405a). A person's edit of a due date does not undo that. A claim that cannot be read stops the run for a retry, with neither side created.
- **W3 unavailable** stops the run before either side. **A period W3 refuses** still refuses both sides.
- **Another run holds the RaiseRenewal claim.** The confirmation must be read at this delivery, so the handler is asked again (W3 is idempotent on the period), but only for a period with alternatives, at gate Auto, and when the claim was applied by the engine and changed by nobody. Otherwise nobody is asked, the period is not confirmed, and the open Tasks are created. The other run's claim is never released.
- **A lone side is refused** (`rules.exec.alternative_missing`) before anything is applied: a record with no open alternative (also one stored before the mark existed), and the reverse.
- **Reported.** The side not created ends `NotChosen`, with the reason as its code. Event 50531 `RenewalPeriodAlternative` is logged once per period and delivery with the same code: `period_not_confirmed`, `period_held_by_switch`, `period_settled` (warnings), `period_abandoned`, `period_open_side_kept` (information). Ids and codes only. The module counts by event id and has no meter, so none was added.
- **Preview, commit, projection.** Each intent's explanation says it is one of two possibilities, what one execution creates, and the exceptions; the preview has an `alternative` field; the commit answers `NotChosen`. The projection lists both sides. The timeline hides the other side once a Task of one side is recorded, and recalculation then no longer lists it as `Created`.

**Writes to IP's records and the switch (uac-r2).** This change adds no new write to IP's renewal records and no new caller of W3. The one path is still `RaiseRenewalHandler.ApplyAsync`, which on `e13650f4dc` reads `Rules:IpRenewals:Enabled` itself and refuses when off. The re-ask above goes through that same handler, taken from the registry, so with the switch off there is no handler and no call (`TheSwitchOff_CreatesTheOpenTask_AndNeverCallsIp`, also over a claim another run holds). The two switch tests of the handler itself belong to `e13650f4dc`.

## Second review (2026-12-22)

### IP unavailable on the final delivery

This holds for every renewal period, with or without alternatives.

- **The handler** answers `OutcomeApplyResult.StillOwed(IP's code)` for W3's Unavailable on the final delivery only, `standing_pending` included. Before that it still throws, and the run is retried. A refusal still completes the run.
- **The executor** releases the claim this delivery took and records the period Failed with IP's code. The period's own Tasks, whichever side they are on, end `NotReached` with the same code. Every other intent runs. The execution then ends Failed with IP's code, also when a later intent faults.
- **The run** is written Failed with that code, and `ServiceBusJobProcessor` dead-letters the message. The outcomes and the status are one guarded write. A re-drive takes up the stored plan: intents already applied keep their claims, and only the period and its Tasks are still to do.
- The Notify handlers' final delivery is unchanged: a counted drop.

### An older plan's dates

uac-r2 asks that a plan older than the one that holds or last wrote the period never updates its dates, on a resume and on the second ask to W3.

- **Built: the claim must be about the same right.** An intent id names the Action, rule and member, not the right. `EngineClaimHolder.RightId` carries the claim's `sprk_engineright`, and the executor asks W3 again only when it equals the run's right. Otherwise nobody is asked, the period is not confirmed, and the open Tasks are created.
- **"No older than" is built in 405n and 405o, without a new column** (uac-r2 2026-12-22). Every path that writes a renewal takes the per-right lease, reads the facts again under it and compares the inputs fingerprint, the plan's own Action included. If they differ, the renewal parts are skipped with one code, everything else runs, and the daily check decides about the period. The lease is confirmed before each W3 call. The full conditions are in those two briefs.
- **Until 405n and 405o land, do not re-drive a Failed renewal run,** because it re-sends the dates of its stored plan. The renewal switch stays off until both are live (switch-on list).

### Other changes

- The explanation of each side now also says that neither is created when the period is already finished in the IP record. (Reworded in fix round 1, below.)
- `spaarke_compute_deadlines` (`Api/Mcp`): the text line of each side ends "one of two possibilities for this period (one execution creates at most one; a later one may create the other)" (fix round 1). `structuredContent` is unchanged.
- The alternatives table has tests for both open Tasks with an Open answer and with the switch off, and for the record together with both open Tasks under each answer.

### Checks of this change

`-p:NuGetAudit=false`, `-warnaserror`: the BFF, `Sprk.Bff.Api.Tests`, `Spaarke.ArchTests`, `Spaarke.Rules.Tests` and `Spaarke.Rules.Cli.Tests` build with 0 warnings and 0 errors.

| Suite | Result |
|---|---|
| BFF tests: Rules, Ip, Mcp, `Seam.RecordCreation` | 9,094 passed, 5 skipped |
| `Spaarke.Rules.Tests`; `Spaarke.Rules.Cli.Tests` | 2,705 passed; 191 passed |
| CLI `golden content/docketing` | 0 errors. No file under `content/` changed, and the evaluator is unchanged, so no plan changes: only the explanation text does. |
| ArchTests, the classes for rules, engine rows, IP writers, MCP, routes, DI and event state | 504 passed. Not the full suite. |

| Seeded fault (each file restored and compared by hash) | Failing tests |
|---|---|
| Unavailable on the final delivery mapped back to a refusal | 10: the five whole-path cases, both handler tests, two `TheFinalDelivery_WithIpUnavailable_CreatesNeitherSide` cases, `AFaultAfterAStillOwedPeriod_KeepsIpsCode` |
| Outcomes stored after the run is marked Failed | 7: the five whole-path cases, `Executor_failure_fails_the_delivery_and_keeps_the_plan_on_the_run`, `Redelivery_after_a_partial_execution_executes_the_stored_plan_with_the_original_release` |
| The claim's right is not compared | `AClaimAboutAnotherRight_IsNotAskedAgain` (2 cases) |
| The MCP line does not mark an alternative | `Compute_EachAlternative_SaysItIsOneOfTwo` |
| The earlier explanation text | `ExplainIntent_Alternatives` |

## The merge with IP (2026-12-22)

IP's `52ed27911a` (the period's standing on W5 and W3, fact contract 1.6.0) and IP's work branch (the switch, `f6cb4619b8`) are merged into the landing branch. IP's files are IP's version, the rules engine's files are 405c's.

- **One type.** W5 sets `IpRenewalPeriodStanding`, W3 passes it on, and the handler and executor read the same enum. There is no second enum and no mapping.
- **The tests take W5's own answer.** `Confirming()` replaces nothing any more; "the switch is off" is the real handler with its option off, not a missing handler. `DoNotRenewExecutionTests.RealStanding.cs` adds Settled, Open and an unreadable Decision Record from IP's stored state.
- **Five tests assumed that W3 always answers Open.** Each now states the fact that makes it so (the client's instruction is Ask) or expects the record that W5 confirms.
- **`CyclePlanner` is unchanged.** It reads `code`, `fromPeriod` and `serviceStartDate` of the top level; `belowFromPeriod` is read from 405f on (row 4b of the switch-on list).

## What a CycleSchedule rule plans now

| Scope (`asset.renewalScope.code`) | Standing instruction | Plan |
|---|---|---|
| OFF | not read | Nothing. One informational `ScopeOff` diagnostic. |
| MONITOR_ONLY | ignored | RaiseRenewal, `/due`, `/grace`. Never `/instruction`. For a rule with no instruction Task type: as before this task, byte for byte. |
| ENGINE_MANAGED | ASK, PAY_AUTO | As before this task, byte for byte. |
| ENGINE_MANAGED | DO_NOT_RENEW, period at or above `fromPeriod` (or no `fromPeriod`) | RaiseRenewal and two marked alternatives: `period:N/do-not-pay`, created closed as Abandoned, or the open `/due` and `/grace`. |
| ENGINE_MANAGED | DO_NOT_RENEW, period below `fromPeriod` | As ASK. |
| Missing or unknown | – | Nothing. The missing fact, or `ScopeOff` with its own text for an unknown code. |

- A period paid by another channel is decided first: the period row only, whatever the scope or instruction.
- The instruction is read for every ENGINE_MANAGED cycle rule, with or without an instruction Task type. The `/instruction` Task still needs `instructionTaskType`. A missing instruction code is a missing fact.
- **What is in the trace.** For a rule with no instruction Task type: the instruction, only when Do not renew decided the plan, and never the scope. So every other plan of such a rule, Monitor only included, has the bytes and hash it had before this task. For a rule that declares one: as before, except that a Monitor only plan names the scope in place of the instruction.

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
| Executor | While IP confirms the abandonment, the claim is held by that row: AlreadyApplied, nothing written. If IP no longer confirms it, the open Tasks are created and the row is left as it is. |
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
- **2026-12-22:** the `do-not-renew` case expects both alternatives (`alternative` in an expected task). All 525 canonical plans of the golden suites were dumped with the planner before and after: that case's plan is the only one whose bytes differ.
- `US-PAT-MAINT-FEE.json` gained 6 cases: `scope-off`, `scope-unknown`, `scope-missing`, `monitor-only-ignores-do-not-renew`, `do-not-renew`, `do-not-renew-from-a-later-period`.

## Placement and new surface

BFF work stays in the rules engine's existing executor, creator and sweep (`bff-extensions.md`). No endpoint, DI registration, package or column.

- `CycleMemberKeys` (Spaarke.Rules). Existing: the evaluator's private suffix. Extension: the server cannot see it, because the library has no InternalsVisibleTo. Without it, the server would keep a second copy of the text to recognise the row.
- `EngineEventClosed` (BFF). Existing: `EngineEventWriter`'s close, which is an update. Extension: a row must never be observable as open, so the close has to travel with the create. Without it, the record would be created open and then closed.

## Known limits

- **The alternatives table uses a stand-in for the answer.** `AnsweringRenewal` runs the real handler, W3 and W5 and replaces only the standing, so every answer is walked over every stored state. The other tests take W5's own answer, except where an earlier run is seeded with no Task ("The merge with IP" above). No released rule has a grace Task type, so the grace Task in those tests is added to the real plan.
- **Undo waits for a Failed run.** Undoing a completion whose run ended Failed on an owed period answers "evaluation pending" until the run is re-driven, as for any Failed run.
- **A race.** The open side is looked up just before the record is created. Two runs of one Action that get different answers in that moment can create both. The result is an extra closed row, never a missing open Task.
- **A rule version change** gives the open Tasks new intent ids. Until recalculation is applied (which claims them), an earlier version's open Tasks do not count as existing. The same is true of every Task today (413a, D7).
- **When a later run asks W3 again, or a Failed run is re-driven,** it sends the period from its own plan (a re-driven run: its stored plan). While the period's row is open, W3 then writes that plan's dates on it and on the right's next renewal date, as any re-send does; a row that is no longer open is not changed. See "An older plan's dates" above.
- **If the registry is bypassed with the switch off**, `e13650f4dc`'s handler refuses, and a refused renewal takes both sides along. Through the registry the open Tasks are created.
- **The MCP preview tool** does not return the `alternative` field. Its text line and its explanation both say that the item is one of two possibilities.
- `IpRenewalDecisionWriter.cs` was edited at its three construction sites only, to compile with the required field.
- A person can reopen the record, and can close it again only natively or through the generic complete route.
- `TodoGenerationService` and the generic events complete treat a reopened record as ordinary open work. Neither is an engine consumer.
- Recalculation lists the record of a changed decision but applies nothing. Creating and cancelling Tasks when a decision or the scope changes is 405e.
- With OFF, the governing-date reader falls back to the Action's base date, as it does for a cycle that has not started.
- `StandingDecision` and `belowFromPeriod` are 405f (IP contract 1.6.0). `CyclePlan.StandingCode` already holds the code read.
- The facts fixtures keep `contractVersion` 1.3.0, with a README note.

## Checks

Run on `fd479ae368` plus the README line of the next commit (2026-12-22):

| Check | Result |
|---|---|
| Build of `Spaarke.Rules.Tests`, `Spaarke.Rules.Cli.Tests`, `Sprk.Bff.Api.Tests` and `Spaarke.ArchTests` (with the projects they reference), `-warnaserror`, NU1903 excepted | 0 errors |
| `tests/unit/Spaarke.Rules.Tests` | 2,705 passed |
| `tests/unit/Spaarke.Rules.Cli.Tests` | 191 passed |
| CLI `golden content/docketing` | 250 rule cases and 275 fact evaluations, 0 failed. With the planner before this fix, `do-not-renew` fails. |
| BFF tests: Rules, `Services.Ip`, `DataMutation.Ip`, `Seam.RecordCreation` | 7,106 passed |
| ArchTests, the classes that scan the changed files (DI, asymmetric registration, claim holder, event writer, engine right, event state, IpRenewal*, outcome handlers, interactive, recalculation, right source, synthetic facts) | 162 passed. The full ArchTests are the coordinator's run. |
| `dotnet format whitespace --folder` on the changed files | Clean |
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

**Two alternatives (2026-12-22).** The BFF faults were built once behind an environment variable and run one at a time; with none switched on, all 290 tests of the changed classes passed. Every file was restored, and the final build was made from the committed code.

| Fault | Failing tests |
|---|---|
| E1 Not confirmed gives the record (the original defect) | 22 |
| E2 Switch off gives the record | 10 |
| E3, E4 Settled gives the open side; the record | 12; 12 |
| E5 An existing open side is ignored | 7 |
| E6 An unverified holder counts as an open Task | `APersonsRow_IsNotTheOpenSide` |
| E7 An unreadable open side counts as none | `AnUnreadableOpenSide_CreatesNeitherSide` |
| E8, E9, E10 A lone side is not refused; the other side may be of another period; of another rule | `ALoneAlternative_IsRefused`: 7; 2; 1 |
| E11 Another run's period is not asked about again | 11 |
| E12 A person-changed claim is asked under | `APersonChangedRenewalClaim_IsNotAskedAgain` |
| E13 An ordinary period is asked about again | `AnOrdinaryPlan_IsNotAskedAgain` |
| E14 A refusal when asked again is hidden | `ARefusalOverAnotherRunsClaim_CreatesNeitherSide` |
| E15 A failed re-ask releases the other run's claim | `IpUnavailable_OverAnotherRunsClaim_CreatesNeitherSide` |
| E16 The reason is not a warning | 20 |
| E17 Both sides are created | 44 |
| E18 A closed Task without the mark is no alternative | 2 |
| H1 The handler drops the standing | 3 |
| T1 The timeline keeps the other side | 2 |
| R1 Recalculation lists the other side as created | 3 |
| P1 The preview drops the side | 1 |
| L1 No open alternative in the plan | 5 |
| L2 The open side is not marked | 3 |
| L3 An ordinary plan is marked | 5, including the pinned plan hash |
| L4 The mark is not validated | 1 |
| L5 The explanation drops the alternative | 1 |
| L6 The projection drops the side | 1 |
| G1 The golden suite ignores the side | 3 |

## Fix round 1 on the landing branch (2026-12-22)

Six review points. What a plan holds and what an execution creates are unchanged, except the texts (point 5) and one trace step (point 6).

**What one execution creates for a do-not-renew period**, read from `PlanExecutor` (`blockedPeriods`, `ChooseSideAsync`). The texts, the POML and this table say the same:

| State | Record | Open Tasks |
|---|---|---|
| The IP record takes the period and W5 confirms that it stands abandoned | created | not created |
| The IP record takes the period and does not confirm (W5 refuses, decides nothing, or answers Open) | not created | created |
| Renewals are not switched on in this environment | not created | created |
| An open Task of this plan already exists | not created | kept; a missing one is created, unless the period is finished or refused |
| The period is already finished in the IP record | not created | not created |
| The IP record refuses the period (W3, final) | not created | not created; the run records the refusal |
| The IP module cannot answer | not created | not created; the run is retried, then ends Failed |
| A setting holds Tasks for a person | not created | an item waits for the person, if the open side is chosen |

A later execution may get another answer, so both sides can come to exist.

1. **The scripted Dataverse answers only the columns a query selects.** `DoNotRenewExecutionTests` uses IP's helper `QueriedColumns.Of` (merged with `b87c2d4af2`). New cases: the right lapses between W3's write and W5's read (`TheRightLapsesBeforeIpReadsIt_CreatesNeitherSide`), and a Decision Record made on a person's behalf or naming a decider (`IpReadsOpen_CreatesTheOpenTasks`).
2. **Projection.** `DoNotRenew_FromALaterPeriod_EndsTheProjectionThere`: grant 2025-02-18, fromPeriod 2.
3. **When IP is not asked again.** `AHeldRenewalClaimOfAnotherRun_IsNotAskedAgain`; `ARenewalHeldByItsOwnGate_IsNotAskedAgain` (Draft, Confirm, Manual).
4. **Guard.** `EngineRightStampGuardTests`: only `PlanExecutor.ClaimOf` sets `EngineEventCreate.Closed` or builds an `EngineEventClosed` (IL, so initialisers and `with` count).
5. **Texts.** `IntentText.AlternativeLine` and `ComputeDeadlinesTool.AlternativeText`.
6. **Trace.** A Monitor only plan names the scope only when the rule declares an instruction Task type. No golden or fixture file changed.

### Seeded faults (each file restored and compared by hash)

Dropped columns in `IpRenewalDecisionWriter`, run over `DoNotRenewExecutionTests`, `IpRenewal*` and `RaiseRenewalHandlerTests` (1,002 tests, all green with no seed):

| Column list | Dropped column | Failing | Of the engine's tests, for example |
|---|---|---|---|
| The renewal row (`:101`) | `sprk_outcome`; `sprk_decision`; `sprk_decisionactor`; `sprk_decidedon`; `sprk_pipeline` | 35; 61; 40; 42; 4 | `IpReadsSettled_CreatesNeitherSide`, `ASecondDelivery_CreatesNothing` |
| | `versionnumber` | 249 | `TheAlternativesTable` |
| | `sprk_decidedbyid`; `sprk_graceperiodend`; `sprk_officetimezone`; `createdonbehalfby`; `sprk_paidon` | 9; 3; 2; 1; 1 | none: IP's own tests catch them |
| | `sprk_designitemid`; `sprk_periodnumber`; `sprk_periodscovered` | 0 | not caught by either |
| The Decision Record (`:523`) | `createdby`, `sprk_regardingipright`, `sprk_actioncode`, `sprk_decidedon`, `sprk_factsnapshot` | 11 each | `ASecondDelivery_CreatesNothing` |
| | `createdonbehalfby`; `sprk_confirmedby` | 2; 2 | `IpReadsOpen_CreatesTheOpenTasks`, only these |
| The right (`:637`) | `statecode`; `sprk_lifecycle`; `sprk_closedreasonid` | 326; 9; 5 | `TheRightLapsesBeforeIpReadsIt_CreatesNeitherSide` for the last two |

| Other fault | Failing tests |
|---|---|
| The projection does not stop at a later do-not-renew period; at the first one | 1 (the new test); 2 |
| A held claim of another run is asked under; a RaiseRenewal its own gate holds is asked | 1; 3 |
| `Closed` set in another method of `PlanExecutor`; `EngineEventClosed` built in another class | 1; 1 (the guard) |
| The scope is always in a Monitor only trace | 4 |
| The earlier explanation text | `ExplainIntent_Alternatives` |

### Checks

`-p:NuGetAudit=false -warnaserror`: `Sprk.Bff.Api.Tests`, `Spaarke.ArchTests`, `Spaarke.Rules.Tests` and `Spaarke.Rules.Cli.Tests` build with 0 warnings and 0 errors.

| Suite | Result |
|---|---|
| `Spaarke.Rules.Tests`; `Spaarke.Rules.Cli.Tests` | 2,710 passed; 191 passed |
| BFF tests: Rules, Ip, Mcp (with `tests/integration/data-mutation/Ip`) | 17,131 passed, 15 skipped |
| ArchTests: engine rows, event state, rules, IP renewals, IL scan | 325 passed. Not the full suite. |

rework: fix-round-1 task 405c

- **A held claim whose row is gone when it is read** (a person may delete a Task at any moment) is a claim fault, never `AlreadyApplied`: the run is retried and the retry creates the Task.
- **On the final delivery** it is still owed: the rest of the plan runs, a renewal period's own Tasks are not reached, and the execution fails with `rules.exec.claim_fault`, so a re-drive takes it up.
- **`FindClaimAsync` answers null only when no row holds the key.** A read that faults throws, and a row that cannot be verified is a holder with `Verified` false (`NoHolder_MeansNoRow_AndAReadFaultThrows`).
