# Task 405n: guards for renewal plans

Branch `work/spaarke-rules-engine-r1-t405n`. Brief: `tasks/405n-renewal-executor-guards.poml`. This file covers step 0 and the first builder's part, 405n-1. The second part, 405n-2, starts after the first review pass. Part 1 lands first (uac-r2, 2026-12-23), and part 2 lands before the renewal switch goes on. The renewal switch stays off.

## Base (step 0)

The base merges 405b, 405c, 405f, 405i, 405k and IP's row state (`IpRenewalRowState`). On 2026-12-23 the agreed heads of 405b (25c11b518a), 405k on 405c (ae1db22408) and 405c's claim holder (4a5ded5736) were merged in. On the same day part 1 was merged onto the IP module branch with its renewal slices (34f916883f); there the engine's own enum of what it found of a row is `IpRenewalRowState`, and the row state a caller of W3 expects is `IpRenewalExpectedRow`. Two changes made the first base one: IP's completion intake passes the standing decision; a period paid by another channel keeps W3's answer when its completion Action is recorded.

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
| The run's review items | `RunDiagnostics.WithExecution`: kinds `RenewalSuperseded`, `RenewalPeriodReview` and, while the switch is off, `RenewalInputsReview` |

**One pass, in this order:** hold the right's lease; read IP's row state through W3 and the version of each Task the write names; read the Action, the release in force, the renewal rows and the facts; compare; give the proof. Using the proof renews the lease, just before the write. The proof hands W3 the state it was given, never a new one.

**Outcomes and codes** (the renewal switch on; for off, see "The renewal switch")

| What | Intent | Run |
|---|---|---|
| Other inputs than now, or none recorded | The period's parts `NotChosen`, `rules.exec.renewal_superseded` | Every other intent runs; `CompletedWithDiagnostics` |
| Inputs stored in another text than this version's | The period's parts `NotChosen`, `rules.exec.renewal_inputs_not_comparable`; what the period's own row says about a Task goes first | Every other intent runs; `CompletedWithDiagnostics`, `RenewalPeriodReview` |
| A begun run's plan was made by another planner | As its inputs say; the number alone changes nothing | `PlannedByEarlierVersion` or `PlannedByLaterVersion`, information: the status is not changed by it |
| The plan's rule, or a rule of its slot, reads a fact the fingerprint does not count | The period's parts `NotChosen`, `rules.exec.renewal_fact_not_counted`; one attempt | Every other intent runs; `CompletedWithDiagnostics`, `RenewalPeriodReview` with the rule key and the fact's name, never its value |
| Another period of the right holds an outcome this version does not know | The period's parts `NotChosen`, `rules.exec.neighbour_outcome_unknown`; one attempt. A read that failed beside it goes first and is retried | Every other intent runs; `CompletedWithDiagnostics`, `RenewalPeriodReview` with the ids of the rows, never what they hold |
| The period is finished | Its Tasks `NotChosen`, `rules.exec.period_settled` | Completes; Tasks that are open stay |
| An ordinary plan, and the row holds the standing abandonment | Its Tasks `NotChosen`, `rules.exec.period_standing_abandoned` | Completes |
| The row at the period's id is not IP's own row of this right and period | Its Tasks `NotChosen`, `rules.exec.period_row_untrusted` | `CompletedWithDiagnostics`, `RenewalPeriodReview` |
| The row holds an outcome this version does not know | The period's parts `NotChosen`, `rules.exec.period_outcome_unknown` | `CompletedWithDiagnostics`, `RenewalPeriodReview` |
| An engine Task names the member, its source Action is empty and its key proves nothing here | That Task `NotChosen`, `rules.exec.period_task_unproven`, with the row's id | `CompletedWithDiagnostics`, `RenewalPeriodReview` |
| The member's Task exists under another key | `AlreadyApplied`, `rules.exec.period_task_exists`, with its id | Completes |
| A row that names the member and is not the engine's Task | Created, `rules.exec.period_task_lookalike`, with the row's id beside it | Completes |
| Lease, inputs or look-up not available | `Failed` with `rules.exec.renewal_lease_unavailable`, `renewal_inputs_unavailable` or `period_tasks_unread` | Retried. On the final delivery the rest of the plan runs and the run ends `Failed` |

**The Action** is compared beside the fingerprint, not in it: the daily check computes the same fingerprint for a right with no Action.

**Recording.** The evaluate job and the interactive commit record the inputs before anything is executed. When they cannot be read, or the rows do not give the last recorded, last paid and open period the plan's facts state, the job retries (with the switch on) and the commit answers 503 with `rules.exec.renewal_inputs_unavailable`; nothing is executed. A period whose rule reads a fact that is not counted, or that stands beside a period with an unknown outcome, is recorded with that reason and no fingerprint: another read would say the same.

**Calendars that cannot be read** (added by the coordinator, its own commit). When the zone resolver answers `office_zone.calendars_unavailable`, `RaiseRenewalHandler.RaiseAsync` answers as for W3's own Unavailable, before W3 is called: retried, and still owed on the final delivery. W3 stores the zone it is given, so null would clear a stored one. Every other code writes the period with null, as before. Checked first: `PlanExecutionRequest` is built in two places. A first evaluation and the interactive commit always pass the release's calendars. A redelivery or re-drive passes null only while the bundle of the release in force cannot be read or verified; a release that is no longer in force ends as `renewal_superseded` before the zone is asked. The confirm route runs no plan. So no caller passes null for good.

## The renewal switch (uac-r2, 2026-12-23)

`Rules:IpRenewals:Enabled` is asked for this in one place, `RenewalInputsReader.Decides`.

| | On | Off |
|---|---|---|
| The period's row in IP | Written by W3 | Not written: the raise is held |
| The comparison of the inputs, for a background run | Decides, as the table above says | Decides nothing. It is still made, and shown: one `RenewalInputsReview` per rule, period and code when the answer is not "equal" |
| Inputs that cannot be read or recorded | Retried | Not retried. The Tasks are created and the run is shown, `renewal_inputs_unavailable` |
| One Task per period member (G1) | On, retried when it cannot be read | The same |
| The lease per right | On, retried when it is not there | The same |
| The period's own row, when it can be read | Finished, untrusted or unknown: no Task | The same |
| The period's own row, when it cannot be read | Retried | No reason to hold the Task back |

**So with the switch off a renewal Task is still not created exactly as an ordinary Task is.** The lease and the look-up of the period's Tasks stay on, because two sets of Tasks are a fault in both positions. When one of them is not available the delivery is retried, and the parts of the plan after the renewal wait for that retry. On the final delivery the rest of the plan runs.

**The interactive commit** evaluates as the signed-in user and names no background run, so its renewal parts are never written, whichever way the switch stands. `Decides` answers yes for every caller that is not a background run.

**Rollback.** A build before 405n ignores the new fields, and drops them if it rewrites the run. The plan is then "not recorded": superseded and shown with the switch on, created and shown with it off. It is never taken for equal.

## The facts that count (uac-r2, 2026-12-23)

**Every fact a cycle rule reads is an input.** `RenewalInputsFingerprintTests.EveryFactACycleRuleOfAnyReleaseReads_IsAnInput` scans the rule folders, the drafts and every committed release bundle, and names the rule and the fact of any that is not counted. Three facts joined with that scan, each read by rules of the releases `2027.Q1-full-draft` and `2027.Q1-full-draft2` and of the drafts:

| Fact | Read by |
|---|---|
| `asset.dates.filing` | 27 rules, among them `AE-TM-C1007` |
| `asset.dates.earliestPriority` | 5 rules: `AW-TM-C954`, `BS-TM-C955`, `ET-TM-C1148`, `JO-TM-C975`, `KE-TM-C977` |
| `asset.filingType.routeCode` | 38 rules |

The number of the text is **2** with them. A run that stored text 1 is "not comparable" (`renewal_inputs_not_comparable`), never equal. The planner's number is **2** too, for one reason only: two cases were added to `RenewalPlannerPairTests` (a rule's date range that is the cycle date alone, and an open period that is not the first term of its payment), and a new case needs a new line. No plan changed between 1 and 2.

**A rule that reads another fact** is met when it runs: `RenewalInputsFingerprint.NotCounted` looks at the plan's rule and the other cycle rules of its slot. The evaluation answers `renewal_fact_not_counted`, and the daily comparison (405k) says "could not plan" with that same code, the rule and the fact. A release with such a rule needs the fact in the table, a higher number of the text, and a line in the tests.

**Limits.** `NotCounted` reads the cycle rules only. A field derivation rule is evaluated first and its result is read in place of the fact, so none may derive a fact that counts; the same test pins that none does. The draft `US-TM-MADRID-S71` counts from the Action's own date, which is compared beside the fingerprint. The files in `schema/examples` are not a rule folder. A counted fact counts for every slot: a right whose earliest priority date arrives between the evaluation and the write is superseded also when its rule does not read that date, and shown as such.

**Documents without every fact.** A renewal plan is recorded only when the fact document has every counted fact, a null included. IP's read model gives them all (`IpFactReadModelTests`), and so do the three synthetic documents of the development portfolio (`SyntheticPortfolioTests`). The 11 documents of `content/docketing/golden/facts` are fixtures of IP's fact contract at the versions they name, without `renewalInstruction.belowFromPeriod`: **they plan no renewal run**. They serve the evaluator's tests, which record no inputs.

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
| Not readable | Nothing; retried, `renewal_inputs_unavailable`. With the switch off: creates its Tasks | The same. With the switch off: the open Tasks |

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
| `renewal_fact_not_counted` | Tell the developers the rule and the fact the review item names; until this version counts the fact, look after the period by hand |
| `neighbour_outcome_unknown` | Open the renewal periods the review item names and check their outcomes; report a value that is a right one |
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
| `PlanExecutor.RunIntentAsync`: evaluation, redelivery, re-drive, interactive commit | The plan's Tasks | G1 and the proof before each create | `RenewalExecutorGuardTests`; the commit writes no renewal part: `Commit_WithARenewalPart_IsNotApplied` |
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
- With the switch off, a Task made from inputs that have changed since: it is created with the plan's dates and the run is shown. Nothing is written to IP.
- A create has no version to expect. Two creates under different keys at one moment can both succeed; the daily check shows the second.
- An old plan first and a new one after it: the row gets the newer dates from the new plan. The dates of Tasks that exist are moved by recalculation and the check pass (405n-2), not by the executor.

## Tests by criterion

`X` = `RenewalExecutorGuardTests`, `G` = `RenewalGuardTests`, `J` = `DoNotRenewExecutionTests` (the job path with the real reader is `.RenewalInputs.cs`), `E` = `RenewalInputsExecutionTests`.

| Criterion | Test |
|---|---|
| Task under an older version, open, closed, inactive, each member; due does not stand for grace | X `TasksOfAnOlderVersion_AreThePeriodsTasks`, `ADueTask_DoesNotSuppressTheGraceTask`; G `EachMember_IsFoundUnderAnotherVersion` |
| Completed before the grace date, then the completion Action's evaluation | X `TheCompletionActionsEvaluation_CreatesNoSecondTask` |
| The switch off, from the grant's evaluation through 408b-1's close of the due Task as Completed to the evaluation of the completion Action it recorded: instruction, due and grace | J `WhileTheSwitchIsOff_TheDueTasksRealClose_LeadsToNoSecondTask` |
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
| One test per path, 405n-1's paths | J `AFirstEvaluation_ThatIsOutOfDate_WritesNoRenewalPart`, `AStaleRedrive_GetsTheRestOfItsPlan`, `ASecondAsk_NeedsUnchangedFacts`; `Commit_WithARenewalPart_IsNotApplied` |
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
| The switch off: changed, not comparable, not recorded, not read, not computed, a fact that is not counted, an unknown outcome beside it: the instruction, due and grace Tasks each time, one delivery, one review item. The same with the switch on | `E` `SwitchedOff_TheTasksAreCreated`, `SwitchedOn_NothingOfThePeriodIsWritten`; J `WhileTheSwitchIsOff_TheTasksAreCreated`, `WhileTheSwitchIsOff_EqualInputs_ShowNothing`, `AnOpenRowTheFactsDoNotName_IsRetried` |
| The switch off: G1, the lease and the period's own row | `E` `SwitchedOff_TheTaskGuardAndTheLeaseStayOn`, `SwitchedOff_ThePeriodsOwnRow` |
| A rule of a committed release that counts from the filing date, up to the write | `RenewalInputsFingerprintTests.AFilingBasedRenewal_FollowsTheFilingDate`; `E` `ARenewalFromTheFilingDate_FollowsIt`; `RenewalComparisonTests.AChangedFilingDate_IsShown` |
| A fact that is not counted | `RenewalInputsFingerprintTests.NotCounted_NamesTheRuleAndTheFact`; `E` `ARuleThatReadsAnUncountedFact_IsShown`; `RenewalComparisonTests.AFactThatIsNotCounted_IsShown` |
| An unknown outcome of another period, and a failed read beside it | `E` `AnUnknownOutcomeOfAnotherPeriod_BesideAFailedRead`; `RenewalComparisonTests.AnUnknownOutcome_IsShown` |
| Another period's row, the parent's history, the Action's own date as inputs | `E` `AnotherPeriodsRow_ThatChanges_SupersedesThePlan`, `TheParentsHistory_ThatCannotBeRead_Counts`; J `TheRecordedDate_IsTheActionsOwn` |
| The order of look-up, lease and last read; one right's lease does not hold up another's | X `TheLeaseIsConfirmedBeforeEachWrite`, `ALease_HoldsUpItsOwnRightOnly` |
| A run that holds as many review items as it keeps | `RunDiagnosticsTests.What_the_execution_shows_comes_first_and_the_cap_is_told`; J `AFullRun_SaysWhatWasLeftOut` |
| Lease or look-up not available on the final delivery | X `ALeaseThatIsNotThere_OnTheFinalDelivery_EndsFailed`, `AFaultedLookUp_CreatesNothing` |
| Calendars that cannot be read | `RaiseRenewalHandlerTests.CalendarsThatCannotBeRead_AreRetried_AndAStoredZoneStays`, `CalendarsThatCannotBeRead_OnTheFinalDelivery_AreStillOwed`; still written: `ABadOrMissingZone_ReachesW3AsNull_AndThePeriodIsWritten` (`no_calendar`, `calendar_unknown`, an id that is not valid) |

The other criteria (recalculation, rollback and its preview, confirm, accept, the interactive refusal, versions, `CheckPeriod`, the check pass) are 405n-2's.

## Known limit

- In the daily comparison one trusted row with an unknown outcome ends the whole right's comparison with `could_not_plan`, so its other checks (two open periods, seals, a date that moved) are silent until the outcome is known. It is shown with the row ids.

## Hand-overs

- **405n-2, before a right source is wired (`RightSource`):** the commit of a plan with a renewal Task. Today it answers 503 `rules.interactive.commit_incomplete` with `renewal_inputs_unavailable`: no renewal part is written, the ordinary parts after it are not reached, the run stays in progress, and every further commit answers the same. So either such a commit is refused before a run is recorded, or it is evaluated with background facts and passes that caller (uac-r2's condition of 2026-12-13). `Commit_WithARenewalPart_IsNotApplied` holds what it does until then.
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

**The switch, the facts that count and the second review, 2026-12-23.** Each alone, built, run and restored by hash. The first table is against 562 tests: `X`, `G`, `J`, `E`, `RunDiagnosticsTests`, `RenewalComparisonTests`, `InteractiveRulesServiceTests`, `SyntheticPortfolioTests` and `IpFactReadModelTests`.

| Change made | Tests that failed |
|---|---|
| The comparison decides with the switch off too | 13, `SwitchedOff_TheTasksAreCreated`, `WhileTheSwitchIsOff_TheTasksAreCreated`, `SwitchedOff_ThePeriodsOwnRow` |
| It never decides for a background run | 240 |
| It decides for no caller while the switch is off | 3, `Commit_WithARenewalPart_IsNotApplied` |
| The job retries inputs that were not recorded, whatever the switch | 1, `WhileTheSwitchIsOff_TheTasksAreCreated` |
| With the switch off, a failed last read of the row, or a failed comparison, holds the Task back | 1; 3 |
| No lease with the switch off; the look-up finds nothing | 29; 30, each with `SwitchedOff_TheTaskGuardAndTheLeaseStayOn` |
| No review item; one for each part of the period | 16; 8 |
| A fact that is not counted: recorded as unreadable; not asked; answered as changed | 1; 1; 3, `ARuleThatReadsAnUncountedFact_IsShown` |
| An unknown outcome beside the period: not asked now; not taken from the run | 2; 2 |
| The same: answered before a failed read; retried | 1; 2, `AnUnknownOutcomeOfAnotherPeriod_BesideAFailedRead` |
| The open period is not compared with the facts | 2, `AnOpenRowTheFactsDoNotName_IsRetried` |
| The rows of other periods left out | 3, `AnotherPeriodsRow_ThatChanges_SupersedesThePlan` |
| The parent's unreadable history left out | 1, `TheParentsHistory_ThatCannotBeRead_Counts` |
| The Action's own date left out everywhere; at the comparison only | 1; 1, one case each of `TheRecordedDate_IsTheActionsOwn` |
| One lease for all rights | 1, `ALease_HoldsUpItsOwnRightOnly` |
| The lease renewed before the look-up; the row read before the renewal | 4; 1, `TheLeaseIsConfirmedBeforeEachWrite` |
| The job does not keep that something was left out; the caller is not told; the run's own items first | 1; 2; 2 |
| The filing date not counted; counted and not hashed | 5; 1, `ARenewalFromTheFilingDate_FollowsIt` |
| Daily comparison: a fact that is not counted is planned as usual; another code; an unknown outcome not asked | 1; 1; 2 |
| The reader makes a caller of its own | 8, `Commit_WithARenewalPart_IsNotApplied`, `ARequestWithoutABackgroundCaller_WritesNoRenewalPart` |
| A synthetic document, or IP's fact document, without `belowFromPeriod` | 1; 14 |

| Change made (`Spaarke.Rules.Tests`, 2960 tests) | Tests that failed |
|---|---|
| Filing date, priority date or route not counted | 4; 3; 4, each with `EveryFactACycleRuleOfAnyReleaseReads_IsAnInput` |
| The number of the text not raised | 1 |
| Only the plan's own rule asked, not its slot | 1, `NotCounted_NamesTheRuleAndTheFact` |
| The expected period planned although a fact is not counted | 1 |
| The two new cases left out of the pair test | 1 |
| Three changes of the planner that only the new cases show: the last day of a rule's date range, its first day, and an open period that is not the first term of its payment | 1 each |

**The close with 408b-1, 2026-12-23.** A build with 408b-1 needs 405n part 1. `WhileTheSwitchIsOff_TheDueTasksRealClose_LeadsToNoSecondTask` runs the evaluate job, the executor, `ClosureService.CloseAsync` with `ClosureRight.Over` and the completion Action's own job, over one set of rows; the Dataverse service, the queue, the facts and the clock are doubles. The release is the committed one with an instruction and a grace Task added to the fee's two rules. Built, run and restored by hash:

| Change made | Result |
|---|---|
| The look-up of the period's Tasks answers nothing (`RenewalPeriodTaskGuard.FindAsync`) | The test fails: six Tasks of the period instead of three |

## Checks

- With the switch, the facts that count and the second review, 2026-12-23: `Spaarke.Rules.Tests` complete, 2960 passed; `Services.Rules` 3239 passed; the IP services and domain and the interactive and tool auth tests 1528 passed; ArchTests by filter (Execution, FactCaller, Rules, RightSource, Renewal) 266 passed. The BFF, the ArchTests and every changed or dependent test project build with 0 warnings. The hash of the pair test was again computed on Windows. The complete ArchTests and the publish size were not run here.
- With the planner's number and the merged heads, 2026-12-23: `Services.Rules` 3181 passed; the IP services and the 38 integration and domain classes the merges touched 3763 passed; `Spaarke.Rules.Tests` 2951 passed; all test projects build with 0 warnings. ArchTests, 51 classes about renewal, engine rows, writers, rules and run rows: 532 passed; the one that failed (`RulesBackgroundFactCallerTests`) passes since the change of the next line, after which `Services.Rules` has 3184 passed. The hash of the pair test was computed on Windows; its text has no culture, path or line end in it.
- **Who the facts are read as.** `RenewalInputsReader.ReadAsync` makes no caller of its own: it reads as the background run named in the request (`PlanExecutionRequest.Caller`), which the job passes. With no caller, or a signed-in user, nothing is read and no renewal part is written: facts read as a user never feed an engine write (uac-r2 ruling 2b, `IpFactCallerScopeGuardTests`). Neither guard has a new entry. The interactive commit evaluates as the user, so it passes none and writes no renewal part, also when the inputs are unchanged. What has to be built before its right source is wired is the first hand-over above.
- **Where the facts are read.** On the evaluation side. The executor asks `RenewalInputsReader.AskAsync` and gets two answers, what the period's row says and what became of the inputs, and no fact. `ExecutionFactPartyIdGuardTests` holds without an exemption: nothing under `Services/Rules/Execution` reads a fact.
- After the rulings, the same BFF filter: 9052 passed, 0 failed. ArchTests, the same classes: 152 passed.
- BFF tests of the rules engine, IP, MCP and interactive auth, and the RecordCreation pipeline seam: 9017 passed, 0 failed.
- `Spaarke.Rules.Tests`: 2917 passed. ArchTests, the renewal, handler, engine right, right source and plan reader classes: 151 passed. The full ArchTests suite was not run here.
- Build with warnings as errors: 0 warnings. `dotnet list package --vulnerable --include-transitive`: none. No package added.
- Publish size, `dotnet publish -c Release`, framework-dependent linux-x64, `Compress-Archive` Optimal, PDBs included, from clean copies: 44.135 MB at step 0's commit, 44.159 MB at `10e350f0a2`, 185 files each: +0.02 MB. Compared with step 0 and not with master, because the branch also holds other tasks' work.
