# Task 405n: guards for renewal plans

Branch `work/spaarke-rules-engine-r1-t405n`. Brief: `tasks/405n-renewal-executor-guards.poml`. This file covers step 0 and the first builder's part, 405n-1. The second part, 405n-2, starts after the first review pass. **Neither part lands alone.** The renewal switch stays off.

## Base (step 0)

The base merges 405b, 405c, 405f, 405i, 405k and IP's row state (`IpRenewalRowState`). On 2026-12-23 the agreed heads of 405b (25c11b518a), 405k on 405c (ae1db22408) and 405c's claim holder (4a5ded5736) were merged in. Three changes made the first base one: the engine's own enum of what it found of a row is now `IpRenewalRowTrust`, because IP's type has the earlier name; IP's completion intake passes the standing decision; a period paid by another channel keeps W3's answer when its completion Action is recorded.

## What was built (405n-1)

| Part | Where |
|---|---|
| What a plan was made from: per rule and period 405k's fingerprint, and once the Action's type, base date and right, the planner's number and the number of the fingerprint's text | `Evaluation/RenewalInputs.cs`, stored as `RulesRunState.RenewalInputs`; it stays when the plan is dropped for size |
| Recording it, reading it again, comparing | `Evaluation/RenewalInputsReader.cs` |
| The lease per right, one pass before each write | `Execution/Core/RenewalRightGuard.cs` |
| The proof of one pass, for one write | `Execution/Core/RenewalWriteProof.cs` |
| One Task per period member (G1) | `Execution/Core/RenewalPeriodTaskGuard.cs` |
| The executor's use of them | `Execution/Core/PlanExecutor.cs` (`ExecuteAsync`, `BeforePeriodTaskAsync`) |
| The raise with a proof | `IRenewalOutcomeHandler.RaiseAsync`; `RaiseRenewalHandler.ApplyAsync` always faults |
| A date write for the version the guard read | `EngineEventUpdate.ExpectedRowVersion` |
| The run's review item | `RunDiagnostics.WithExecution`, kind `RenewalSuperseded` |

**One pass, in this order:** hold the right's lease; read IP's row state through W3 and the version of each Task the write names; read the Action, the release in force, the renewal rows and the facts; compare; give the proof. Using the proof renews the lease, just before the write. The proof hands W3 the state it was given, never a new one.

**Outcomes and codes**

| What | Intent | Run |
|---|---|---|
| Other inputs than now, or none recorded | The period's parts `NotChosen`, `rules.exec.renewal_superseded` | Every other intent runs; `CompletedWithDiagnostics` |
| Inputs stored in another text than this version's | The period's parts `NotChosen`, `rules.exec.renewal_inputs_not_comparable`; what the period's own row says about a Task goes first | Every other intent runs; `CompletedWithDiagnostics`, `RenewalPeriodReview` |
| A begun run's plan was made by another planner | As its inputs say; the number alone changes nothing | `PlannedByEarlierVersion` or `PlannedByLaterVersion`, information: the status is not changed by it |
| The period is finished | Its Tasks `NotChosen`, `rules.exec.period_settled` | Completes; Tasks that are open stay |
| An ordinary plan, and the row holds the standing abandonment | Its Tasks `NotChosen`, `rules.exec.period_standing_abandoned` | Completes |
| The row at the period's id is not IP's own row of this right and period | Its Tasks `NotChosen`, `rules.exec.period_row_untrusted` | `CompletedWithDiagnostics`, `RenewalPeriodReview` |
| The row holds an outcome this version does not know | The period's parts `NotChosen`, `rules.exec.period_outcome_unknown` | `CompletedWithDiagnostics`, `RenewalPeriodReview` |
| An engine Task names the member, its source Action is empty and its key proves nothing here | That Task `NotChosen`, `rules.exec.period_task_unproven`, with the row's id | `CompletedWithDiagnostics`, `RenewalPeriodReview` |
| The member's Task exists under another key | `AlreadyApplied`, `rules.exec.period_task_exists`, with its id | Completes |
| A row that names the member and is not the engine's Task | Created, `rules.exec.period_task_lookalike`, with the row's id beside it | Completes |
| Lease, inputs or look-up not available | `Failed` with `rules.exec.renewal_lease_unavailable`, `renewal_inputs_unavailable` or `period_tasks_unread` | Retried. On the final delivery the rest of the plan runs and the run ends `Failed` |

**The Action** is compared beside the fingerprint, not in it: the daily check computes the same fingerprint for a right with no Action.

**Recording.** The evaluate job and the interactive commit record the inputs before anything is executed. When they cannot be read, or the rows are not the ones the plan's facts counted, the job retries and the commit answers 503 with `rules.exec.renewal_inputs_unavailable`; no run is recorded.

**Calendars that cannot be read** (added by the coordinator, its own commit). When the zone resolver answers `office_zone.calendars_unavailable`, `RaiseRenewalHandler.RaiseAsync` answers as for W3's own Unavailable, before W3 is called: retried, and still owed on the final delivery. W3 stores the zone it is given, so null would clear a stored one. Every other code writes the period with null, as before. Checked first: `PlanExecutionRequest` is built in two places. A first evaluation and the interactive commit always pass the release's calendars. A redelivery or re-drive passes null only while the bundle of the release in force cannot be read or verified; a release that is no longer in force ends as `renewal_superseded` before the zone is asked. The confirm route runs no plan. So no caller passes null for good.

## The planner's number (uac-r2, 2026-12-23)

**What is stored.** `RenewalInputs` holds two numbers beside the fingerprints, both of `RenewalInputsFingerprint`: `PlannerNumber`, which planner made the plan, and `TextFormat`, which text the fingerprints were made from. Neither is hashed into a fingerprint. The engine version stamp of a plan (`OutcomePlan.EngineVersion`) does not identify a build, so it is not compared.

**When it goes up.** Whenever the planner decides something else from the same inputs. `RenewalPlannerPairTests` holds it: one line per number with the hash of the plans for about 55 fixed cases and what changed, and a pinned value over all lines. Plans that change under the same number fail it, a number without a line fails it, and a line that was edited fails it. The rules and the calendar of the cases are fixtures of their own (`tests/fixtures/renewal-planner`), so released content does not touch it. The text is written without the machine's culture or line ends. **What it cannot catch:** a change that no case shows, and somebody who edits an old line and the pinned value together. A new case also needs a new line.

**Two answers.** `RenewalInputsReader.Compare` says what became of the inputs (equal, changed, not comparable, or not computable now) and which planner made the plan (the same, an earlier, a later one). Neither changes the other. Equal inputs under another planner are not the same plan.

| Execution | Planner | Inputs | What happens | Test |
|---|---|---|---|---|
| Not begun | Same or other | Equal, changed or not comparable | Planned again by the running version, with its own numbers; one set of Tasks | J `ARunThatHasNotBegun_IsPlannedAgain` |
| Begun | Same | Equal | Finished on its plan | J `ABegunRun_IsFinishedOnItsOwnPlan` (0), `ARedelivery_AfterTheRunsOwnWrites_Finishes` |
| Begun | Same | Changed | Superseded | J `ABegunRun_WhoseInputsChanged_IsSuperseded` (0), `AStaleRedrive_GetsTheRestOfItsPlan` |
| Begun | Same | Not comparable | Nothing of the period, `renewal_inputs_not_comparable` | J `ABegunRun_InAnotherText_WritesNothingOfThePeriod` (0) |
| Begun | Other | Equal | Finished on its own plan; the run says who planned | J `ABegunRun_IsFinishedOnItsOwnPlan` (-1, 1), `Commit_ThatFinishesAnotherPlannersRun_SaysSo` |
| Begun | Other | Changed | Superseded; the run also says who planned | J `ABegunRun_WhoseInputsChanged_IsSuperseded` (-1, 1) |
| Begun | Other | Not comparable | Nothing of the period, `renewal_inputs_not_comparable`; the run also says who planned | J `ABegunRun_InAnotherText_WritesNothingOfThePeriod` (-1, 1) |

"Begun" is `RunRecorder.ExecutionBegan`. An interactive commit onto a begun run resumes it only with the same plan hash; when the running planner makes another plan, the commit is answered 409 `run_conflict`, as for any other plan. A run whose stored plan did not record its inputs at all is superseded.

**A begun run with changed inputs** (superseded, #4382):

- No new plan is laid over it. Its stored plan and hash stay, and no run is started beside it.
- The parts of the period not yet written are `NotChosen`, `renewal_superseded`. All other parts of its plan run.
- The Tasks and the renewal row it already made stay as they are: not moved, closed or removed. The latest delivery's outcome also says `renewal_superseded` for them, because the guard answers before the claim is asked.
- The run ends `CompletedWithDiagnostics` with the review item `RenewalSuperseded`.
- **Who shows it to a person.** The run's row holds the status and the item, and no screen of the product shows them today. The change starts an evaluation of its own when an Action comes with it; for the rest, the daily check is what finds a right whose period has no Task or an old date. Its comparison is there (405k); its job, table and Tasks for people are 405l and 405m, not built yet. The renewal switch stays off until then.

The same holds for `renewal_inputs_not_comparable`.

**A completion Action whose source Action was deleted** (405b). `RenewalInputsReader.ReadAsync` reads the plan's own Action, which is the completion Action, and takes its right from the engine's stamp on it. It never asks for the source Action, so the next period is planned and written also when that one is gone. When the completion Action itself is gone, the plan is superseded. J `ACompletionAction_WritesTheNextPeriod_WithoutItsSourceAction`.

## What a period's row means for a Task (uac-r2, 2026-12-22 and 2026-12-23)

`PlanExecutor.NoTaskCodeOf` is the one place that decides it, from `IpRenewalRowReader.StateOf`. It is asked twice: with the row the guard's pass read, and with the row read by its id as the last step before the create (`RenewalWriteProof.ReadPeriodRowAsync`), after the look-up and the lease renewal.

| The period's row | Ordinary plan | Plan with the two alternatives |
|---|---|---|
| No row, no outcome, or on hold | Creates its Tasks | The open Tasks |
| Paid, paid by another channel, not payable, cancelled, a person's abandonment, lapsed | Nothing, `period_settled` | Nothing, `period_settled` |
| Standing abandonment, W3 confirms it with W5's record | Nothing, `period_standing_abandoned` | The closed record |
| Standing abandonment, W3 answers Open (instruction withdrawn, Monitor only, no intact Decision Record) | Nothing, `period_standing_abandoned` | The open Tasks |
| Not IP's own row of this right and period | Nothing, `period_row_untrusted` (or W3's refusal, when W3 was asked) | The same |
| An outcome this version does not know | Nothing, `period_outcome_unknown` | The same |
| Not readable | Nothing; retried, `renewal_inputs_unavailable` | The same |

A Task a person deleted says nothing about the period: the next evaluation creates it again.

**What the codes ask of the reader** (the comments of `ExecutorCodes`):

| Code | What to do |
|---|---|
| `renewal_superseded` | Usually nothing. The change starts an evaluation of its own, or the daily check finds the period. Look at the right only when the period still has no Task after that |
| `renewal_inputs_not_comparable` | Open the right and compare its renewal period with its Tasks. Another delivery gives the same answer |
| `period_settled` | Nothing. A Task of the period that is still open is shown by the daily check |
| `period_standing_abandoned` | Nothing while the instruction stands. If the client has changed it, decide the period in IP |
| `period_row_untrusted` | Open the renewal period and correct who created it or which right it is about |
| `period_outcome_unknown` | Open the renewal period and check its outcome; report the value when it is a right one |
| `period_task_unproven` | Open the Task named in the outcome. If it is the period's, nothing more; if it is not, remove it |

**What stays after the last read.** A create has no condition on IP's row, so an outcome stored after the last read and before the Task is stored is not seen. That is the time of one engine create: the event type read, the assignee reads, the record creation checks and the create request itself. Not measured here. The Task then stays open and the daily check shows it. Accepted by the brief.

**An empty source Action.** `RenewalPeriodTaskGuard` asks the Task's key under the Action this run was started from. If it proves the member, the Task exists. If not, and the row passes the trust check and names the member, the answer is "cannot tell" and no second Task is created. A row that fails the trust check stays a look-alike.

## Decisions for the review

1. **Finished.** Decided by uac-r2 on 2026-12-22 and 2026-12-23, see the table above. A trusted row only; the standing abandonment is an exception only for a plan that carries the two alternatives, and there W3's answer at this delivery decides.
2. **The code of a period that finished after its plan was recorded** is `renewal_superseded` for the whole period, because its outcome is an input. A plan made with the outcome gets `period_settled`. Neither creates a Task.
3. **`StandingAbandoned` and `PaidOtherChannelAtCreation`** are read from the row's own columns. W3 stays the judge of whether W5's record is intact, at every write.
4. **The W5 column guard** now lets `IpRenewalRowReader` read `sprk_decision`, `sprk_decisionactor` and `sprk_pipeline`. Reads only, held by the same guard, and the list holds only columns the reader names. Accepted by uac-r2. `RenewalPeriodTaskGuard.FindAsync` is on the owner-check list by its full signature.
5. **A finished period of another rule's plan** gets no Task either: "whatever kind of plan it is".
6. **G1 reads by engine right and Task type.** A row whose engine right was edited is not in that answer; the daily check shows it.
7. **`StandingDecision` null** is handed to W3 as null. It neither sets nor clears a standing. No new plan member, kind or closed value was added.

## Paths that could make a second Task

Every caller of `IEngineEventCreator.CreateAsync`, and what confirms or moves a Task without a create:

| Path | What it creates | Guard, or why none | Test |
|---|---|---|---|
| `PlanExecutor.RunIntentAsync`: evaluation, redelivery, re-drive, interactive commit | The plan's Tasks | G1 and the proof before each create | `RenewalExecutorGuardTests`, `Commit_WhoseRenewalInputsChanged_SkipsTheRenewalParts` |
| A held item (a gate stricter than Auto) | A confirmation item | G1 and the proof before its create; an item is not counted as the period's Task | `AHeldItem_IsNotThePeriodsTask` |
| `CompletionActionEnqueuer` (three calls) | A completion or `ENGINE.TASK.MISSED` Action, never a Task; its evaluation comes back through the executor | G1 in that evaluation | `TheCompletionActionsEvaluation_CreatesNoSecondTask` |
| `HeldFieldChange.RaiseAsync` | A held change to one Task, keyed by that Task | Not a period member's Task: it carries no renewal member | Accepting it: 405n-2 |
| `RecalculationService.ClaimAsync` | A claim-only row for the Task's new key: no type code, no member | Not found by G1, which reads by type code | Recalculation apply and rollback: 405n-2 |
| Confirming a held item (409b), undo (409c) | No create: they change an existing row | Confirm: 405n-2. Undo creates nothing | 405n-2 |
| 410, a decision closes a Task | No create | The completion Action's evaluation goes through the executor | As for the enqueuer |
| 405d, a lapsed period | None: its Tasks are never made again | A finished period | `AFinishedPeriod_GetsNoTask`, `AnOrdinaryPlan_CreatesNoTask_WhenIpReadsSettled` |
| 405e, a decision change | Not in the base branch, so **no exemption was built** | Handed to 405e with its two tests: an untrusted record exempts nothing; a trusted one gives one set of Tasks, also when repeated | 405e |

## A plan's own writes that are inputs

Searched every handler: the renewal row and its creation outcome (W3), the standing abandonment (W5, called by W3), the right's next renewal date (W3), Tasks, notices, e-mail drafts and completion Actions. Only the row's outcome is an input, and the two values a plan causes itself count as "no outcome" in 405k's function (`TheRunsOwnWrites_AreNoChange`). Field updates of the right are not applied in R1.

## Accepted

- A Task a person deleted may be created again by an evaluation after a new rule version.
- A fact that changes after the comparison and before the write, when no newer plan has written yet: that change starts its own evaluation, or the next daily check finds it.
- An outcome that lands between the last read and the moment the Task is stored: the daily check shows the Task.
- A period whose neighbour in the same right holds an outcome this version does not know: the comparison cannot be computed, so the run is retried and ends `Failed` with `renewal_inputs_unavailable`. Nothing is created.
- A create has no version to expect. Two creates under different keys at one moment can both succeed; the daily check shows the second.
- An old plan first and a new one after it: the row gets the newer dates from the new plan. The dates of Tasks that exist are moved by recalculation and the check pass (405n-2), not by the executor.

## Tests by criterion

`X` = `RenewalExecutorGuardTests`, `G` = `RenewalGuardTests`, `J` = `DoNotRenewExecutionTests` (the job path with the real reader is `.RenewalInputs.cs`).

| Criterion | Test |
|---|---|
| Task under an older version, open, closed, inactive, each member; due does not stand for grace | X `TasksOfAnOlderVersion_AreThePeriodsTasks`, `ADueTask_DoesNotSuppressTheGraceTask`; G `EachMember_IsFoundUnderAnotherVersion` |
| Completed before the grace date, then the completion Action's evaluation | X `TheCompletionActionsEvaluation_CreatesNoSecondTask` |
| Settled: no Task; open: Tasks; an open Task stays; a failed read before a create | J `AnOrdinaryPlan_CreatesNoTask_WhenIpReadsSettled` and its partner; X `AFinishedPeriod_GetsNoTask`, `AFailedReadBeforeACreate_IsRetried` |
| An ordinary plan over a standing abandonment: nothing; the plan with the two alternatives: the open Tasks when W3 answers Open | X `AnOrdinaryPlan_OverAStandingAbandonment_CreatesNothing`; J `AnOrdinaryPlan_CreatesNoTask_OverAStandingAbandonment`, `IpReadsOpen_CreatesTheOpenTasks` |
| Row not trusted, outcome not known, last read fails | X `AnUntrustedRow_CreatesNothing`, `AnUnknownOutcome_WritesNothing`, `AFailedLastRead_IsRetried`; `RunDiagnosticsTests.A_period_to_look_at_asks_for_review` |
| An outcome that arrives between the guard's read and the create | X `WhatArrivesBeforeTheCreate_IsSeen` |
| A deleted Task | X `ADeletedTask_DoesNotFinishThePeriod` |
| A Task with no source Action | X `ATaskWithNoSource_ProvenByItsKey_IsThePeriodsTask`, `ATaskWithNoSource_NotProven_CreatesNoSecond`, `AnUntrustedTaskWithNoSource_SuppressesNothing`, `AProvenTask_WinsOverAnUnprovenOne` |
| Look-alikes | X `ALookalike_DoesNotSuppressTheTask` |
| Another right, period or type | X `AnotherPeriodsTask_DoesNotSuppress` |
| Two runs at once; lease lost or not reachable; a Task that appears; W3 not busy | X `TwoRunsAtOnce_GiveOneSetOfTasks`, `ALeaseThatIsNotThere_StopsTheWrite`, `ATaskThatAppears_IsSeenByTheNextLook`, `AnEqualPlan_IsApplied` |
| Second ask | J `ASecondAsk_NeedsUnchangedFacts`, `AClaimAboutAnotherRight_IsNotAskedAgain`, and 405c's test of an unavailable IP |
| Old and new plan, both orders, and paused past its lease | X `OldAndNewPlan_TheNewerDatesStand`, `AnOldPlanPausedAfterItsComparison_WritesNothing` |
| One test per path, 405n-1's paths | J `AFirstEvaluation_ThatIsOutOfDate_WritesNoRenewalPart`, `AStaleRedrive_GetsTheRestOfItsPlan`, `ASecondAsk_NeedsUnchangedFacts`; `Commit_WhoseRenewalInputsChanged_SkipsTheRenewalParts` |
| Action type, base date or right changed | X `ASupersededPlan_WritesNothingOfThePeriod`; J first evaluation |
| The planner's number and the text's number | `RenewalPlannerPairTests`; `RenewalInputsFingerprintTests.FixedInputs_FixedValue`; J `TheRun_StoresWhatItsPlanWasMadeFrom` and the tests of the table above; X `InputsInAnotherText_WriteNothing`; G `TheComparison_GivesTwoAnswers`; `RunDiagnosticsTests.Another_planners_plan_is_said` |
| No recorded inputs; not computable; a plan without renewal parts | X `ASupersededPlan_WritesNothingOfThePeriod`, `InputsThatCannotBeRead_AreRetried`, `APlanWithNoRenewalPart_IsAsBefore`; J `FactsThatCannotBeReadAgain_AreRetried`, `RowsThatChangedAfterTheFacts_AreRetried` |
| Redelivery after the run's own writes | X `ARunsOwnWrites_DoNotSupersedeIt`; J `ARedelivery_AfterTheRunsOwnWrites_Finishes`; G `TheRunsOwnWrites_AreNoChange` |
| Stale re-drive ends `CompletedWithDiagnostics` | J `AStaleRedrive_GetsTheRestOfItsPlan`; `RunDiagnosticsTests.A_superseded_renewal_part_asks_for_review` |
| W3 paused, both orders, with and without a row | X `AnOldPlanPausedInsideW3_IsAnsweredChanged`, `ANewPlanPausedInsideW3_WritesOnItsRetry` |
| Changed on the final delivery | J final delivery tests, X `ALeaseThatIsNotThere_OnTheFinalDelivery_EndsFailed` |
| Version-conditional date write | `EngineEventWriterConcurrencyTests.AnExpectedVersion_DecidesTheWrite`; G `ADateWrite_IsForTheVersionTheGuardRead` |
| Inactive rows read like active ones | X older version (inactive); G `EachMember_...`, `TheRunsOwnWrites_AreNoChange`. Run rows: the recorder's read is unchanged and has no state filter |
| Row state: two passes read twice, none stored, a changed row with equal values | G `AProof_ServesOneWrite`; J `TheRun_StoresWhatItsPlanWasMadeFrom`; X `ARowThatChangedWhileTheFactsWereRead_IsChanged`. A state for another row is IP's own test |
| The state is read before the facts | X `TheStateIsReadBeforeTheFacts` |
| `StandingDecision` null | X `StandingNotKnown_SetsAndClearsNothing` |
| The proof; `ApplyAsync` faults | `RenewalWriteProofGuardTests`, `RulesOutcomeHandlerCallerGuardTests`, G `AProof_IsForOneWriteOnly`, `ApplyAsync_FaultsForARenewal` |
| Lease or look-up not available on the final delivery | X `ALeaseThatIsNotThere_OnTheFinalDelivery_EndsFailed`, `AFaultedLookUp_CreatesNothing` |
| Calendars that cannot be read | `RaiseRenewalHandlerTests.CalendarsThatCannotBeRead_AreRetried_AndAStoredZoneStays`, `CalendarsThatCannotBeRead_OnTheFinalDelivery_AreStillOwed`; still written: `ABadOrMissingZone_ReachesW3AsNull_AndThePeriodIsWritten` (`no_calendar`, `calendar_unknown`, an id that is not valid) |

The other criteria (recalculation, rollback and its preview, confirm, accept, the interactive refusal, versions, `CheckPeriod`, the check pass) are 405n-2's.

## Hand-overs

- **405n-2:** the paths named above; the last form of `RenewalWriteProofGuardTests`. `EngineEventUpdate.ExpectedRowVersion` has no production caller until then.
- **405l and 405o:** a comparison with a stored plan, and the key of a pass, need the planner's number beside the fingerprint: equal inputs under another number are not the same plan.
- **405e:** the one exemption in G1, for Tasks made because of a trusted decision record, with its two tests.
- **405h:** G1's trust check gains the Task seal, in `RenewalPeriodTaskGuard.Binds`, by whichever lands second.
- **The screen that will mount `ConfirmClose`:** pass the item's version from its own read (405n-2 adds the prop).

## New surface (CLAUDE.md section 11)

The answers for `RenewalInputsReader`, `RenewalRightGuard` and `RenewalPeriodTaskGuard` are in their remarks. Not in the brief: `IRenewalOutcomeHandler`. Existing: `IOutcomeHandler`. Extension: its `ApplyAsync` has no proof to pass, and every other handler would have to take one. Cost of doing nothing: the executor could reach the raise only through the concrete class of another folder.

## Seeded changes

Each was made alone, built, and run against the renewal classes (261 tests).

| Change made | Tests that failed |
|---|---|
| Comparison of the fingerprint removed | 19 |
| Comparison of the Action type and base date removed | 3 |
| Comparison of the Action's right removed | 1 |
| Agreement of the rows and the facts removed | 1 |
| State read moved after the facts | 3 |
| Lease renewal before a write removed | 7 |
| Lease grant check removed | 0 at first, because the renewal before the write stops it too; `APass_NeedsTheLease` was added and fails |
| Single use of a proof removed | 1 |
| Binding of a proof removed | 4 |
| Look-up of the period's Task removed | 13 |
| Member key binding of the look-up removed | 76 |
| Trusted-row check of the look-up removed | 1 |
| Source Action check of the look-up removed | 1 |
| Finished-period check removed | 3 |
| Expected version check removed | 2 |
| The run's diagnostic of a superseded part removed | 5 |
| Final-delivery rule of the guard removed | 4 |
| Null standing replaced by NONE on the intent handed to `FromIntent` | 0: `IpRenewalPeriod` has no place for a standing, so nothing changes. `StandingNotKnown_SetsAndClearsNothing` pins that and fails when one is added |

**The rulings of 2026-12-22 and 2026-12-23.** Each alone, built, run against the class named (`X`: 82 tests), at most 5 minutes a run. On the code before the rulings, 28 of the 202 tests of `X`, `J` and `RunDiagnosticsTests` fail: the new must-fire cases.

| Change made | Tests that failed |
|---|---|
| Last read of the period's row removed | X 11, among them `WhatArrivesBeforeTheCreate_IsSeen` |
| Standing abandonment no longer finished for an ordinary plan | X and J 6 |
| A plan with the two alternatives treated as an ordinary one | J 57, among them `IpReadsOpen_CreatesTheOpenTasks` |
| Untrusted row read as no row | X 5 |
| Unknown outcome counted as finished | X 5, `AnUnknownOutcome_WritesNothing` |
| Failed row read taken for no row | X 2 |
| Lease taken per run, not per right | X 8, among them `TwoRunsAtOnce_GiveOneSetOfTasks` |
| Lease renewal before a write removed | X 7, among them `ALeaseThatIsNotThere_StopsTheWrite` |
| A row the run wrote itself read as a change | X 43, among them `ARunsOwnWrites_DoNotSupersedeIt` |
| Key under the run's own Action no longer asked | X 2, `ATaskWithNoSource_ProvenByItsKey_IsThePeriodsTask` |
| A Task with no source Action treated as a look-alike | X 3, `ATaskWithNoSource_NotProven_CreatesNoSecond` |
| Trust check removed for a Task with no source Action | X 2, `AnUntrustedTaskWithNoSource_SuppressesNothing` |
| The run's diagnostic of a period to look at removed | `RunDiagnosticsTests` 3 |
| A write of the decision, of its actor or of the pipeline in `IpRenewalRowReader.cs` (three seeds) | `IpRenewalW5ColumnGuardTests`, each time |

**The planner's number, 2026-12-23.** Each alone, built and run, at most 5 minutes a run, restored and compared by hash. With both numbers ignored, 20 of the 315 tests of `X`, `G`, `J`, `RunDiagnosticsTests` and `InteractiveRulesServiceTests` fail.

| Change made (`RenewalPlannerPairTests`, 17 tests; the last line `RenewalInputsFingerprintTests`) | Tests that failed |
|---|---|
| Grace counted from the due date | 1 |
| The service start day counted as before the service | 1 |
| The parent's paid terms not counted | 1 |
| An open period no longer goes first | 1 |
| A paid period planned again | 1 |
| An unknown scope planned as managed | 1 |
| The number raised with no line | 1 |
| A line's text edited | 1 |
| Dates of the text written in the machine's culture | 5 |
| The text's number raised and the pinned value not | 1 |

| Change made (the 315 tests) | Tests that failed |
|---|---|
| Another text taken for comparable | 9, among them `ABegunRun_InAnotherText_WritesNothingOfThePeriod` |
| Another planner is not said | 16, among them `ABegunRun_IsFinishedOnItsOwnPlan` |
| Another planner supersedes the period | 8, `ABegunRun_IsFinishedOnItsOwnPlan`, `ABegunRun_InAnotherText_WritesNothingOfThePeriod` |
| Another planner, and the inputs are not asked | 4, `ABegunRun_WhoseInputsChanged_IsSuperseded` |
| Another text is called superseded | 8 |
| Another text is no review item | 7 |
| A later planner is a review item | 6 |
| A stored plan is resumed before execution began | 7, `ARunThatHasNotBegun_IsPlannedAgain` |
| The two numbers are not stored | 245 |

## Checks

- With the planner's number and the merged heads, 2026-12-23: `Services.Rules` 3181 passed; the IP services and the 38 integration and domain classes the merges touched 3763 passed; `Spaarke.Rules.Tests` 2951 passed; all test projects build with 0 warnings. ArchTests, 51 classes about renewal, engine rows, writers, rules and run rows: 532 passed; the one that failed (`RulesBackgroundFactCallerTests`) passes since the change of the next line, after which `Services.Rules` has 3184 passed. The hash of the pair test was computed on Windows; its text has no culture, path or line end in it.
- **Who the facts are read as.** `RenewalInputsReader.ReadAsync` makes no caller of its own: it reads as the background run named in the request (`PlanExecutionRequest.Caller`), which the job passes. With no caller, or a signed-in user, nothing is read and no renewal part is written: facts read as a user never feed an engine write (uac-r2 ruling 2b, `IpFactCallerScopeGuardTests`). Neither guard has a new entry. The interactive commit evaluates as the user, so it passes none and writes no renewal part. **For the task that wires its right source:** it then evaluates with background facts (uac-r2's condition of 2026-12-13) and passes that caller.
- **Where the facts are read.** On the evaluation side. The executor asks `RenewalInputsReader.AskAsync` and gets two answers, what the period's row says and what became of the inputs, and no fact. `ExecutionFactPartyIdGuardTests` holds without an exemption: nothing under `Services/Rules/Execution` reads a fact.
- After the rulings, the same BFF filter: 9052 passed, 0 failed. ArchTests, the same classes: 152 passed.
- BFF tests of the rules engine, IP, MCP and interactive auth, and the RecordCreation pipeline seam: 9017 passed, 0 failed.
- `Spaarke.Rules.Tests`: 2917 passed. ArchTests, the renewal, handler, engine right, right source and plan reader classes: 151 passed. The full ArchTests suite was not run here.
- Build with warnings as errors: 0 warnings. `dotnet list package --vulnerable --include-transitive`: none. No package added.
- Publish size, `dotnet publish -c Release`, framework-dependent linux-x64, `Compress-Archive` Optimal, PDBs included, from clean copies: 44.135 MB at step 0's commit, 44.159 MB at `10e350f0a2`, 185 files each: +0.02 MB. Compared with step 0 and not with master, because the branch also holds other tasks' work.
