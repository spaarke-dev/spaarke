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
| The same rule's Task for the member exists with another Task type (slice 2g) | That Task `NotChosen`, `rules.exec.period_task_other_type`, with the row's id | `CompletedWithDiagnostics`, `RenewalPeriodReview` |
| The member's Task exists under another key | `AlreadyApplied`, `rules.exec.period_task_exists`, with its id | Completes |
| A row that names the member and is not the engine's Task | Created, `rules.exec.period_task_lookalike`, with the row's id beside it | Completes |
| Lease, inputs or look-up not available | `Failed` with `rules.exec.renewal_lease_unavailable`, `renewal_inputs_unavailable` or `period_tasks_unread` | Retried. On the final delivery the rest of the plan runs and the run ends `Failed` |

**The Action** is compared beside the fingerprint, not in it: the daily check computes the same fingerprint for a right with no Action.

**Recording.** The evaluate job records the inputs before anything is executed. When they cannot be read, or the rows do not give the last recorded, last paid and open period the plan's facts state, the job retries (with the switch on); nothing is executed. The interactive commit records none: it refuses a plan with a renewal part (part 2). A period whose rule reads a fact that is not counted, or that stands beside a period with an unknown outcome, is recorded with that reason and no fingerprint: another read would say the same.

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

**The interactive commit** evaluates as the signed-in user and names no background run. A plan with a renewal part is refused before anything is recorded, whichever way the switch stands (part 2, slice 2a). The executor keeps its own rule behind that: `Decides` answers yes for every caller that is not a background run, so no renewal part is written for one.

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
| Begun | Other | Equal | Finished on its own plan; the run says who planned | J `ABegunRun_IsFinishedOnItsOwnPlan` (-1, 1), `RunDiagnosticsTests.Another_planners_plan_is_said` |
| Begun | Other | Changed | Superseded; the run also says who planned | J `ABegunRun_WhoseInputsChanged_IsSuperseded` (-1, 1) |
| Begun | Other | Not comparable | Nothing of the period, `renewal_inputs_not_comparable`; the run also says who planned | J `ABegunRun_InAnotherText_WritesNothingOfThePeriod` (-1, 1) |

"Begun" is `RunRecorder.ExecutionBegan`. An interactive commit of a plan without a renewal part resumes a begun run only with the same plan hash; when the running planner makes another plan, the commit is answered 409 `run_conflict`, as for any other plan. A run whose stored plan did not record its inputs at all is superseded.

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
| Paid, paid by another channel, not payable, a person's abandonment, lapsed | Nothing, `period_settled` | Nothing, `period_settled` |
| Cancelled (also when IP answers that the period is settled) | Nothing, `period_outcome_unknown`; a review item | The same |
| Standing abandonment, W3 confirms it with W5's record | Nothing, `period_standing_abandoned` | The closed record |
| Standing abandonment, W3 answers Open (instruction withdrawn, Monitor only, no intact Decision Record) | Nothing, `period_standing_abandoned` | The open Tasks |
| Not IP's own row of this right and period | Nothing, `period_row_untrusted` (or W3's refusal, when W3 was asked) | The same |
| An outcome this version does not know | Nothing, `period_outcome_unknown` | The same |
| Not readable | Nothing; retried, `renewal_inputs_unavailable`. With the switch off: creates its Tasks | The same. With the switch off: the open Tasks |

**A cancelled earlier period.** A cancelled period has no agreed meaning for the next one. A later period is not written (no claim, no IP row, no Task; `neighbour_outcome_unknown` with the ids of the cancelled rows, and a `RenewalPeriodReview`) until the last period the cancelled row covers, or a later one, is recorded, paid at the parent or not payable, in both positions of the renewal switch. A cancelled row the right's reinstatements leave behind holds nothing back. Correcting the row lets the next evaluation plan the period. One rule for a write and the daily check: `IpRenewalRowReader.CancelledBefore`. It is decided from the read at each write; nothing about it is recorded on a run.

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
| `period_task_unproven` | Open the row named in the outcome. An item that still waits to be confirmed: delete it, and the next calculation makes a new one. A Task: if it is the period's, nothing more; if it is not, remove it |
| `period_task_other_type` | Open the Task named in the outcome and decide which Task type is right. If the Task may stay, nothing more; if the period needs the new type, delete it, and the next evaluation creates the period's Task |

**What stays after the last read.** A create has no condition on IP's row, so an outcome stored after the last read and before the Task is stored is not seen. That is the time of one engine create: the event type read, the assignee reads, the record creation checks and the create request itself. Not measured here. The Task then stays open and the daily check shows it. Accepted by the brief.

**An empty source Action.** `RenewalPeriodTaskGuard` asks the Task's key under the Action this run was started from. If it proves the member, the Task exists. If not, and the row passes the trust check and names the member, the answer is "cannot tell" and no second Task is created. A row that fails the trust check stays a look-alike.

## Decisions for the review

1. **Finished.** Decided by uac-r2 on 2026-12-22 and 2026-12-23, see the table above. A trusted row only; the standing abandonment is an exception only for a plan that carries the two alternatives, and there W3's answer at this delivery decides.
2. **The code of a period that finished after its plan was recorded** is `renewal_superseded` for the whole period, because its outcome is an input. A plan made with the outcome gets `period_settled`. Neither creates a Task.
3. **`StandingAbandoned` and `PaidOtherChannelAtCreation`** are read from the row's own columns. W3 stays the judge of whether W5's record is intact, at every write.
4. **The W5 column guard** now lets `IpRenewalRowReader` read `sprk_decision`, `sprk_decisionactor` and `sprk_pipeline`. Reads only, held by the same guard, and the list holds only columns the reader names. Accepted by uac-r2. `RenewalPeriodTaskGuard.FindAsync` is on the owner-check list by its full signature.
5. **A finished period of another rule's plan** gets no Task either: "whatever kind of plan it is".
6. **G1 reads by engine right.** A row whose engine right is another one or empty is not in that answer. A recalculation reports such a renewal Task as an error (slice 2g); the daily check shows it.
7. **`StandingDecision` null** is handed to W3 as null. It neither sets nor clears a standing. No new plan member, kind or closed value was added.

## Paths that could make a second Task

Every caller of `IEngineEventCreator.CreateAsync`, and what confirms or moves a Task without a create:

| Path | What it creates | Guard, or why none | Test |
|---|---|---|---|
| `PlanExecutor.RunIntentAsync`: evaluation, redelivery, re-drive, interactive commit | The plan's Tasks | G1 and the proof before each create | `RenewalExecutorGuardTests`; the commit refuses a plan with a renewal part: `Commit_OfAPlanWithARenewalPart_IsRefused_AndLeavesNothing` |
| A held item (a gate stricter than Auto) | A confirmation item | G1 and the proof before its create; an item is not counted as the period's Task | `AHeldItem_IsNotThePeriodsTask` |
| `CompletionActionEnqueuer` (three calls) | A completion or `ENGINE.TASK.MISSED` Action, never a Task; its evaluation comes back through the executor | G1 in that evaluation | `TheCompletionActionsEvaluation_CreatesNoSecondTask` |
| `HeldFieldChange.RaiseAsync` | A held change to one Task, keyed by that Task | Not a period member's Task: it carries no renewal member | Accepting it: 405n-2 |
| `RecalculationService.ClaimAsync` | A claim-only row for the Task's new key: no type code, no member. **Never for a renewal period's Task** (slice 2g) | G1 finds the period's Task itself, under any key | `RecalculationRenewalGuardTests` (slice 2g) |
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
| One test per path, 405n-1's paths | J `AFirstEvaluation_ThatIsOutOfDate_WritesNoRenewalPart`, `AStaleRedrive_GetsTheRestOfItsPlan`, `ASecondAsk_NeedsUnchangedFacts`; `Commit_OfAPlanWithARenewalPart_IsRefused_AndLeavesNothing` |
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

- **Done in part 2 (slice 2a):** the commit of a plan with a renewal part, before a right source is wired (`RightSource`). It is refused before a run is recorded.
- **Done in part 2:** the paths named above (slices 2b, 2c and 2e) and the last form of `RenewalWriteProofGuardTests` (slice 2f). Closed by slice 2g: a renewal period's Task has no claim-only item.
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
| It decides for no caller while the switch is off | 3, and `Commit_WithARenewalPart_IsNotApplied` (removed in part 2: the commit refuses earlier) |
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
| The reader makes a caller of its own | 8, `ARequestWithoutABackgroundCaller_WritesNoRenewalPart`, and `Commit_WithARenewalPart_IsNotApplied` (removed in part 2) |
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
- **Who the facts are read as.** `RenewalInputsReader.ReadAsync` makes no caller of its own: it reads as the background run named in the request (`PlanExecutionRequest.Caller`), which the job passes. With no caller, or a signed-in user, nothing is read and no renewal part is written: facts read as a user never feed an engine write (uac-r2 ruling 2b, `IpFactCallerScopeGuardTests`). Neither guard has a new entry. The interactive commit evaluates as the user, so it passes none, and it refuses a plan with a renewal part (part 2).
- **Where the facts are read.** On the evaluation side. The executor asks `RenewalInputsReader.AskAsync` and gets two answers, what the period's row says and what became of the inputs, and no fact. `ExecutionFactPartyIdGuardTests` holds without an exemption: nothing under `Services/Rules/Execution` reads a fact.
- After the rulings, the same BFF filter: 9052 passed, 0 failed. ArchTests, the same classes: 152 passed.
- BFF tests of the rules engine, IP, MCP and interactive auth, and the RecordCreation pipeline seam: 9017 passed, 0 failed.
- `Spaarke.Rules.Tests`: 2917 passed. ArchTests, the renewal, handler, engine right, right source and plan reader classes: 151 passed. The full ArchTests suite was not run here.
- Build with warnings as errors: 0 warnings. `dotnet list package --vulnerable --include-transitive`: none. No package added.
- Publish size, `dotnet publish -c Release`, framework-dependent linux-x64, `Compress-Archive` Optimal, PDBs included, from clean copies: 44.135 MB at step 0's commit, 44.159 MB at `10e350f0a2`, 185 files each: +0.02 MB. Compared with step 0 and not with master, because the branch also holds other tasks' work.

## Part 2 (405n-2)

Part 2 is built in slices, each with its own commits, tests and seeds. This section has one part per slice.

### Slice 2a: the interactive commit refuses a plan with a renewal part

**What it does.** `InteractiveRulesService.CommitAsync` evaluates the plan again and compares it with the previewed one, as before (another plan is 409 `stale_preview`). When the plan then has a renewal part (`RenewalInputsReader.HasRenewalPart`), the commit is refused: 422, `rules.interactive.renewal_not_committed`, "This plan has a renewal part, which only the background evaluation can apply. Nothing was applied." This is asked before the run is recorded, so there is no run row, no event and no message. It holds in both positions of the renewal switch, and for a plan that also has ordinary parts: the whole commit is refused, because a plan applied in part would leave its run unfinished.

**Why.** A commit reads the facts as the signed-in person. A renewal part is applied only from facts a background run read (uac-r2 ruling 2b). The preview still shows the whole plan.

**The task's criterion** "the commit of a plan with a renewal part goes through when nothing changed" falls away with this ruling: such a commit never goes through. The brief now asks for the 422 instead.

**Removed with it.** The commit no longer records renewal inputs, so `InteractiveRulesService` no longer takes a `RenewalInputsReader`, and the answer 503 with `renewal_inputs_unavailable` is gone. `RightSource` stays unwired (`RightSourceWiringGuardTests`).

| Commit of | Before | Now, switch on or off |
|---|---|---|
| A plan with a renewal part | 503 `commit_incomplete`, a run left in progress | 422 `renewal_not_committed`, nothing recorded |
| A plan with a renewal part and ordinary parts | the same; the ordinary parts after the renewal part not reached | 422, the ordinary parts are not applied either |
| Another plan than the previewed one | 409 `stale_preview` | the same |
| A plan without a renewal part | applied | the same |

| Test (`InteractiveRulesServiceTests`) | What it proves |
|---|---|
| `Commit_OfAPlanWithARenewalPart_IsRefused_AndLeavesNothing` (6 rows: two instructions, both switch positions, with and without an ordinary part) | Status, code and text; no run row, event or message |
| `Commit_OfAStaleRenewalPlan_IsStale` | The stale check comes first |
| The commit tests that were there | A plan without a renewal part commits as before |

**Changed expectations.** Removed: `Commit_WithARenewalPart_IsNotApplied`, `Commit_WhoseRenewalInputsCannotBeRead_Is503` and `Commit_ThatFinishesAnotherPlannersRun_SaysSo` (the first two hold the answer this slice replaces; what a run says about another planner is tested in `RunDiagnosticsTests` and `DoNotRenewExecutionTests`). `AnUnknownInstructionCode_IsPlanned_AndForReview` now applies its plan through the background job. The harnesses that commit a plan pick one with no renewal part.

| Seed (restored byte for byte) | Failed of 53 |
|---|---|
| The refusal is left out | 6, the six rows |
| Only a plan of renewal parts alone is refused | 4 |
| Every plan is refused | 14 |
| The refusal comes before the stale check | 1, `Commit_OfAStaleRenewalPlan_IsStale` |

### Slice 2b: recalculation apply, rollback and the rollback's preview

**What it does.** A date a recalculation writes to a renewal period's Task is written only with a pass through part 1's guard (`RenewalRightGuard`), for the apply and for the rollback. `RenewalTaskWrites` is the one place that uses it: one instance per renewal Task, one turn per try and per date column. A Task that changes between the guard's read and the write is a conflict; nothing is written, and the next try takes a new turn. Tasks of other rules do not meet the guard. No recalculation path creates a Task or writes a renewal row, so the one-Task look-up has nothing to look up here.

**Order of one turn.** A rollback's change set and the release in force; the right's lease; the Task's row version (and the period's row state, with the switch on); the facts; the comparison; the lease again; for a rollback the period's own row; the write, conditional on the version read.

**The change set** says why it was made (`Origin`: a release, or a corrected date) and keeps, per source Action, what its changed renewal dates were made from (`Renewals`: the family, the release's content hash, the Action's type code, base date and right, and per slot period the fingerprint). `RenewalOf(item)` leads from an item (its Task, its column and the date it holds) to that entry, for the later accept path. The set names only the periods of its own changed dates. `ActionPlanEvaluator` records the inputs from the same facts the plan was made from; while the switch is on, inputs that cannot be read now are the passing code `rules.exec.renewal_inputs_unavailable`: the job is tried again and stores nothing.

**The renewal switch** is asked for recalculation in one place, `RenewalInputsReader.DecidesRecalculation`, beside `Decides`.

| The comparison before a renewal date | Switch on | Switch off |
|---|---|---|
| The same | written | written |
| Another fact, or the set recorded no inputs | left, `rules.exec.renewal_superseded` | written; the code goes to the log and to `Note` beside the result (`renewal_inputs_unavailable` for a set that recorded none) |
| The facts cannot be read, or the fingerprint cannot be computed | waits, `rules.exec.renewal_inputs_unavailable`, `RetryCode` set | written; the same code as `Note` |

| Whichever way the switch stands | Apply | Rollback and preview |
|---|---|---|
| The lease is another run's, or ends before the write | waits, `rules.exec.renewal_lease_unavailable` | the rollback the same; the preview takes no lease |
| The Task changed after the guard read it | a new turn; after three tries `rules.recalc.still_changing` | the same |
| A person changed the date | held for a person, as for every Task | left, `engine_write.changed_since`, no held change |
| Another run wrote the Task | as for every Task | left, `rules.recalc.rollback_superseded` |
| The period has an outcome, or its row cannot be trusted or understood | not asked by itself (with the switch on the comparison sees it) | left, with the period's code |
| The period's row cannot be read | not asked by itself | waits |
| Another release in force than the one the earlier dates came from, or none | not asked by itself | left, `rules.recalc.rollback_release_in_force`; Tasks of other rules are restored |
| Made for a corrected date, or the set does not say | not asked | left, `rules.recalc.rollback_corrected_date`, "This renewal date follows a corrected date. To change it back, correct that date again."; Tasks of other rules are restored |

"Waits" is the new item state `Unavailable`: nothing is written to that Task and it gets no claim, the other items go on, and `RecalculationWriteResult.RetryCode` tells the caller to run the whole apply or rollback again. The checked base date correction the text names is task 405r.

**A rollback raises no held change for a renewal date.** Its dates are the ones of the earlier release, and no stored set belongs to them, so nobody could later compare them. The item is left and shown.

**Preview.** `RollbackService.PreviewAsync` runs the rollback's own method with nothing written: the writer makes every check and stops before the update (`LookOnly`). It lists every item, with the answer the rollback gives. The rollback decides again. It has no route and no caller yet; `RecalculationApplyUnreachableGuardTests` pins it with the apply and the rollback. All three take the background run (`FactCaller`) as a parameter from the recalculation job; nothing was added to `NamedCallers`.

**Whether a held change is still open** is now what its status says (`EventStatusCode.IsOpenWork`), not whether its row is active. A held change that is Completed or Closed is an active row; a rollback no longer lists it as open. This holds for the Tasks of every rule.

**Reports of two builds.** The schema stays `/2`; `origin` and `renewals` are two optional members.

- A report written before this change is read. Its set does not say why it was made and recorded no inputs. With the switch on its renewal dates are not applied (`renewal_superseded`); in both positions a rollback leaves them (`rollback_corrected_date`). Its other dates go on as before.
- A report written by this build and met by an older one (the application was put back to an earlier version) is refused whole: every report reader refuses a member it does not know. The load answers `rules.recalc.invalid`, the recalculation job ends as poisoned with `rules.recalc.stored_unreadable` and logs an error, and nothing is written: no date of any rule is applied or rolled back from that report. To roll such a set back, put the newer build in place again. Tested with today's reader and a member it does not know.

**Changed expectations.** `Rollback_Control_AClosedHeldChangeIsNotListed` closes its held change by status. The calls of `ApplyAsync`, `RollbackAsync` and `ComputeAsync` name the background run and the origin; the short form of `ComputeAsync` had no caller but tests and is gone. No other expectation changed.

| Criterion | Test (`RecalculationRenewalGuardTests` unless named) |
|---|---|
| Order of the steps, one proof per date, the lease released | `Apply_GoesThroughTheGuard_ForEachDate`, `Rollback_RestoresTheDates` |
| Apply: other facts, no recorded inputs, facts that cannot be read, in each position | `Apply_AfterAFactChanged`, `Apply_OfASetWithoutInputs`, `Apply_WhenTheFactsCannotBeRead` |
| The lease and the row version, in each position | `Apply_WithoutTheLease`, `Apply_ATaskThatChangesInBetween_GoesBackThroughTheGuard`, `Apply_AFactThatChangesWithTheConflict_IsSeen`, `Apply_ATaskThatKeepsChanging_IsAConflict`, `Rollback_ATaskThatChangesInBetween_GoesBackThroughTheGuard` |
| Rollback: other facts, facts that cannot be read, in each position | `Rollback_AfterAFactChanged`, `Rollback_WhenTheFactsCannotBeRead` |
| Limit 1, the Task still holds what the apply wrote | `Rollback_APersonsDate_IsLeft`, `Rollback_AfterAnotherRun_IsLeft` |
| Limit 2, a period with an outcome | `Rollback_OfAnEndedPeriod_IsLeft`, `Rollback_AnOutcomeThatArrivesLate_IsSeen`, `Rollback_WhenThePeriodsRowCannotBeRead` |
| Limit 3, the release in force | `Rollback_WhileAnotherReleaseIsInForce`, `Rollback_WhenTheReleaseInForceCannotBeRead` |
| Corrected date, or a set that does not say | `Rollback_OfACorrectedDate` |
| The preview: every reason, the same answers as the rollback, nothing written | `ThePreview_SaysWhatTheRollbackDoes`, `ThePreview_ShowsARowThatIsGone`, `TheRollback_DecidesAgain_AfterThePreview` |
| After a rollback a later run finds nothing to change | `Rollback_RestoresTheDates`. The daily check (405l, 405m) is not built yet |
| From an item to its Action, its date and its inputs | `AnItem_LeadsToItsActionDateAndInputs` |
| The report, both ways | `ChangeSetStoreTests.RoundTrip_OfTheOriginAndTheRenewalInputs`, `ChangeSetStoreTests.AReportThisBuildCannotReadWhole_IsInvalid`, `RecalculationJobHandlerTests.AStoredReportWithAnUnknownMember_IsPoisoned_AndNothingIsWritten` |
| Recording | `ActionPlanEvaluatorTests` (three tests), `RecalculationJobHandlerTests.TheJob_StoresTheOriginAndTheRenewalInputs` |
| No Task and no renewal row created, no date in a log | `NoTaskAndNoRenewalRowIsCreated` |
| Active and inactive rows | `Apply_TheStatusSaysWhetherATaskIsOpen`, `Rollback_ListsAHeldChange_ByItsStatus` |

**Known limits.** A renewal period's Task has no claim-only item (slice 2g). While the switch is on, one Action whose fingerprint can never be computed keeps its recalculation run from being stored.

| Seed (restored byte for byte) | Failed of the recalculation tests (347 or 348) |
|---|---|
| Renewal Tasks do not go through the guard | 62 |
| The write names no version | 7 |
| One turn for all tries | 7 |
| The comparison decides with the switch off | 10 |
| The comparison never decides | 11 |
| A rollback compares under the release in force | 18 |
| A set that does not say is taken as a release's | 2 |
| Any release in force will do | 6 |
| The release in force is compared with the change set's own | 49 |
| The period's row is not read last | 11 |
| A rollback raises a held change for a renewal Task | 2 |
| The preview writes | 23 |
| The preview does not compare | 2 |
| An item that waits asks for no retry | 6 |
| The comparison's answer is not shown beside the result | 6 |
| The set names every planned period | 1 |
| Inputs that cannot be recorded are ignored | 1 |
| Inputs that cannot be recorded stop the run with the switch off | 1 |
| An unknown origin is read as none | 1 |
| The loaded set drops the inputs | 2 |
| The job does not say the set is a release's | 1 |
| The proof is not spent | 8 |
| A held change is open while its row is active | 2 |
| The corrected date has no text | 4 |
| Incomplete renewal inputs are taken | 2 |
| A report with a member this build does not know is read | 4 |
| The version is read after the facts | 11 |

### Slice 2c: a person confirms a held renewal Task, or accepts a held renewal date

**What it does.** Both go through part 1's guard before they write. `HeldRenewalItem` (`Services/Rules/Evaluation`) is the one place that uses it for them. Its `AskAsync` takes the verified item (`VerifiedEngineRow`); the right, the source Action and the run are the item's own, never the request's. It answers equal, out of date or not available; the exact reason goes to the log as a code. It is the one entry of `NamedCallers` (`RulesBackgroundFactCallerTests`), and exactly two methods call it, pinned by full signature: `ClosureService.ConfirmCoreAsync` and `AcceptHeldChangeService.AcceptAsync`, each after its caller's access checks.

**Order.** The checks there were; the version the person looked at; the right's lease; the versions of the rows; the facts; the comparison; the version again; for a confirmation the Task the period already has; the lease again and, with the switch on, the period's own row; the write, conditional on the version.

**Where the inputs come from.** For a held Task, the run that held it (`RulesRunState.RenewalInputs`). For a held date, the change set of the run named on the item: it must hold a change of this Task, this field, exactly this date and this source Action. A run without a change set (a rollback's) or a set that recorded no inputs is "none recorded".

**The renewal switch** is asked for held items in one place, `RenewalInputsReader.DecidesHeldItem`, beside `Decides`.

| Confirm and accept | Before | Switch on | Switch off |
|---|---|---|---|
| Planned from what is still so | written | written | written |
| Another fact, release or Action date; the period has an outcome; none recorded; a held date that is not in its change set; an item of an earlier rule release | written | 409 `rules.renewal.item_out_of_date` | written, `note` = `rules.renewal.item_out_of_date` |
| The facts, the period's row or the change set cannot be read | written | 503 | written, `note` = `rules.renewal.unavailable` |

| Whichever way the switch stands | Confirm | Accept |
|---|---|---|
| A renewal item without a version | 400 `rules.renewal.version_required` | the same |
| The item is at another version | 409 `rules.renewal.item_updated` with `currentVersion`, `dueDate`, `finalDueDate`, `baseDate` (those there are) | 409 `rules.renewal.item_updated` with `currentVersion`, `field`, `proposedDate` |
| The lease is another run's, or ends before the write | 503 `rules.closure.unavailable` | 503 `rules.renewal.unavailable` |
| The period already has this Task | 409 `rules.renewal.period_task_exists`, with `periodTaskId` and `periodTaskName` only when the caller can read it | not asked: nothing is created |
| Only a row that cannot be verified is the period's Task | 409 `rules.renewal.period_task_unproven`, named the same way | not asked |
| The look-up cannot be made | 503 `rules.closure.unavailable` | not asked |
| The item changed after the lease's read | read once more, then `item_updated` | the Task changed: 409 `engine_write.row_changed`, as before |
| Confirmed already | 200, repeated, as before | - |
| An item of no renewal period | as before; a version is checked when it is given | the same |

| Code | Status | Text |
|---|---|---|
| `rules.renewal.item_out_of_date` | 409 | This item is out of date: what it was planned from has changed, so nothing was written. The next calculation of the right replaces this item. (accept, also: "Until then you can close it and enter the date by hand.") Text of task 405d |
| `rules.renewal.held_item_not_needed` | 409 | Task 405d, when the right was reinstated after the item's period: The right was reinstated after this renewal period, so this item is no longer needed. A fee that is still to be paid has its own Task. You can close this item. |
| `rules.renewal.item_updated` | 409 | This item was updated while you were looking at it. Check the new dates, then confirm again. (accept: "then accept again.") |
| `rules.renewal.version_required` | 400 | The request needs the version of the item you were looking at. |
| `rules.renewal.period_task_exists` | 409 | This renewal period already has this Task, so nothing was written. |
| `rules.renewal.period_task_unproven` | 409 | This renewal period has another item or Task whose rules marking could not be verified, so nothing was written. If it still waits to be confirmed, delete it, then confirm this item again. If it is a Task, ask an administrator to check it. (task 405ae) |
| `rules.renewal.unavailable` (accept), `rules.closure.unavailable` (confirm) | 503 | Whether this item is still up to date could not be checked now, so nothing was written. Try again. |

**A new recalculation replaces the held date.** When an apply holds a date of a renewal Task (`FieldWriteRequest.ReplacesHeldChanges`), the older open held changes of the same field of the same Task are closed as not applicable, by the application, in one all-or-nothing conditional write (`EngineEventWriter.ReplaceHeldChangesAsync`, called by `UpdateFieldHandler` only). The same date again makes no second item, because the proposed date is part of the item's key: the item there is takes the new run's id, stamps and text. An item that such a replacement closed is opened again when its date is proposed again. A held change a person changed or closed, or one that is not verified, is never written. A replacement that cannot be written faults the run, and its next try does it.

**The contract.** For held date changes only ReplaceHeldChangesAsync closes them, from its one caller, never a held Task, and never a row that a person changed or closed.

**A recalculation that holds nothing closes the held change too** (uac-r2, 2026-12-24). Once an apply has decided a date of a renewal Task, no held change of that date that the engine may write stays open, except the one this apply raised or found open. The close is the same write from the same one caller (`UpdateFieldHandler.ReplaceOlderAsync`), under the same lease.

| The date of the renewal Task | Item state | Older open held changes of that date |
|---|---|---|
| Held | `Held` | closed, except the item of this proposal |
| Written | `Written` | closed, after the write |
| The plan leaves it as it is, on facts that could be read | `Unchanged` | closed |
| The proposal's own held change is there and closed for good | `HeldChangeClosed` | closed |
| Refused, not available, still changing, secure, gone, or the write faults | as before | left |
| The facts could not be read while the renewal switch is off, and the plan leaves the date as it is | `Unchanged`, with the note `rules.exec.renewal_inputs_unavailable` | left |
| A rollback or its preview, whatever it does | as before | left |

With the switch off, a date that stands although the plan was made from other facts (note `rules.exec.renewal_superseded`) is a decision: the facts were read. A date the plan does not give is not decided.

**Unchanged dates reach the apply.** The change set lists a date that does not move only when it is a renewal Task's, the plan gives it, and a held change of exactly that date is open at compute (`ChangeSetItemKind.Unchanged`). Every other one is only counted, as before, and an unchanged item is in no count. The apply handles it in the same loop, with the same turn of the guard, and writes nothing to the Task. It decides no claim (a renewal period's Task has no claim-only item: slice 2g). In the report it is a line of kind `unchanged`. A report without one reads as before. A build before this one does not know the kind: it refuses such a report whole (`rules.recalc.invalid`) and writes nothing; the recalculation is computed again under the newer build.

**The proposal's held change is there already.** For every rule's dates:

| How it stands | Item |
|---|---|
| Open, also when a person changed it | `Held`, as before |
| Closed by a newer recalculation, not written since; a renewal date | opened again: `Held`, as before |
| Verified, and closed for good | `HeldChangeClosed` with its id, one of the codes below, `DateNow` and `DatePlanned`; it stays closed and no other is raised |
| Not verified | `Refused`, `rules.exec.claim_holder_unverified` (as before), now with its text and both dates; no id, and nothing is closed |

| Code | When | Text |
|---|---|---|
| `rules.field.held_accepted_before` | the Task's field names this held change and the person who accepted it | A person accepted this date change before and its item is closed, so it was not proposed again. |
| `rules.field.held_declined_before` | a person closed it as cancelled, abandoned or not applicable | A person declined this date change before, so it was not proposed again. |
| `rules.field.held_closed_before` | a person closed it another way | A person closed the item of this date change before, so it was not proposed again. |
| `rules.field.held_closed_unclear` | the row does not say who closed it, or a person wrote a replaced one | The item of this date change is closed and does not show who closed it, so it was not proposed again. |
| `rules.exec.claim_holder_unverified` | it is not verified | The item of this date change could not be verified, so it is not used and the date was not proposed again. |

Each text goes on: "Compare the Task's date now with the date the plan gives. The Task's date can still be changed by hand; once it is the date the plan gives, this is no longer shown. If you may not change the Task, ask someone who may." The words stand beside the codes (`HeldChangeSettled`) and come out in `RecalculationItemOutcome.Text`, as the text of a rollback does; the dates are fields beside it. The change set report is written at the compute, before any of this is known, so the apply's result is the place. Logs carry ids and codes only.

**A closing person** is the outcome's recorded closer or, without one, the row's last writer. The complete route writes as the application and records no person, so an item completed there without an acceptance is `rules.field.held_closed_unclear`.

**Confirm while the period has an outcome already** (uac-r2, 2026-12-24). With the renewal switch on it is refused as out of date. Off, the item is confirmed and nothing is written to the renewal, neither a date nor an outcome. The note of the response is also kept in the Completed run row that records who confirmed (`RunConfirmation.Note`; absent when there is none). It is no part of which confirmation the row is, and an earlier build reads the row without it. The confirm's write does not set the item's description, so no sentence is added there.

**Whether a held change is open** is what its status says, for every rule, as in slice 2b.

| Criterion | Test (`ClosureConfirmRenewalTests`; `HeldChangeAcceptRenewalTests` for accept) |
|---|---|
| The comparison in both positions | `Changed_IsOutOfDate_OrNoted`, `OfAnEarlierRuleVersion`, `NotReadable_Is503_OrNoted`; `Changed_IsOutOfDate_OrNoted`, `NotReadable_IsUnavailable_OrNoted` |
| The change set holds exactly this change | `ASetThatIsNotTheItems_IsOutOfDate_OrNoted` |
| The lease, in both positions | `LeaseHeld_Is503_InBothPositions`; `LeaseHeld_IsUnavailable_InBothPositions` |
| The version, required, checked first and bound to the write | `WithoutAVersion_Is400`, `AtAnotherVersion_IsRefused_ThenConfirmedWithTheNewOne`, `ChangedMeanwhile_IsRefused_WithTheNewVersion`; `TheVersion_IsRequired_AndChecked`, `HeldChangeMovedBeforeTheLease_IsUpdated`, `TaskMovedAfterTheFacts_IsAConflict` |
| The one Task of the period | `PeriodHasItsTask_Is409`, `OnlyAnUnprovenTask_IsItsOwn409`, `LookUpFaults_Is503` |
| No access: the comparison is not reached and no fact is read | `WithoutAccess_NoFactIsRead`; `HeldChangeAcceptAuthTests.ARenewalDate_WithoutAccess_ReadsNoFact`, with its control `ARenewalDate_WithAccess_IsComparedAndAccepted` |
| As before | `AConfirmedItem_AnswersAsBefore`, `AnotherHeldItem_IsAsBefore`; `AnotherHeldChange_IsAsBefore` |
| A new recalculation replaces the item | `ANewRecalculation_WithAnotherDate_ReplacesTheItem`, `ANewRecalculation_WithTheSameDate_RefreshesTheItem`, `ADateProposedAgain_IsOpenAgain`, `ReplacementLeavesAPersonsRowAlone`, `ReplacementConflict_IsRetried`, `OnlyARecalculation_Replaces` |
| A date that is written closes the item (`HeldChangeSettlementTests`, also below); a held Task and the other date's item stay | `Written_ClosesTheOlderHeldChange`, `Written_ButTheCloseConflicts_IsRetried`, `NotWritten_ClosesNothing`, `AReplacementNamesTheTextOfItsKeptItem_AndNothingElse` |
| A date that stands | `Unchanged_ClosesTheOlderHeldChange`, `Unchanged_ButNotDecided_ClosesNothing`, `Unchanged_IsListed_OnlyWithAnOpenHeldChange`; `ChangeSetStoreTests.RoundTrip_OfAnUnchangedItem`, `AnUnchangedLineThatCannotBeRead_IsInvalid`; `ChangeSetModelTests` |
| A rollback and its preview | `RollbackAndPreview_CloseNothing` |
| The proposal's held change is there already | `Settled_IsNotHeld_AndSaysHow`, `ReplacedThenWrittenByAPerson_IsUnclear`, `ReplacedOfAnotherRule_IsUnclear`, `NotVerified_IsItsOwnCode`, `NoLongerVerified_WhenItsStateIsRead_IsItsOwnCode`, `GoneAfterItWasFound_IsRetried`, `StillOpen_IsHeld` |
| Confirm while the period has an outcome | `ClosureConfirmRenewalTests.PeriodWithAnOutcome_IsRefused_OrTheNoteLasts`, `ASecondTry_KeepsItsOwnNote` |
| Who may ask, spend a proof, replace | `RulesBackgroundFactCallerTests`, `RenewalWriteProofGuardTests`, `EngineEventWriterCallerGuardTests.OnlyTheFieldWrite_ReplacesHeldChanges`, `EngineRowSealGuardTests`, `EngineRightStampGuardTests` |

**Changed expectations.** `AcceptAsync` has a version parameter. A closed held change is closed by status in `Accepting_IsRefused_ForAnythingButAnOpenHeldChange`. The confirmation's body has a second member, the version (`TheConfirmer_IsTheCaller_NeverTheBody`).

**New surface (CLAUDE.md section 11).** `HeldRenewalItem`: its class remarks. `ReplaceHeldChangesAsync`: (1) `CloseAsync` closes a person's Task with its siblings and records a closure. (2) It asks for a closing person and a completion Action and cannot refresh a row, so it cannot be used by a background run; the new method reuses its columns, its write and its seal. (3) Without it an out-of-date held date could never be settled except by hand, and two items would ask for one field. No endpoint, registration, package or table column was added; both routes keep their filters, and both request bodies have one optional member more.

**Known limits.** A held change that is raised between the compute and the apply of a set in which its date does not move is not in that set; the next recalculation settles it. An older held date also stays open when the plan no longer gives the date or the Task. Rows of the same member that are not the engine's own are only logged at a confirmation. **Not proven here:** the client (slice 2d), Dataverse's own answer to the conditional writes (only the in-memory tables of the tests), and the accept route in a running application, where it stays unmapped until `AddUpdateFieldOutcomeHandler` runs.

**Guard lists changed.** `RulesBackgroundFactCallerTests`: `NamedCallers` holds `HeldRenewalItem.AskAsync`, with its two callers pinned. `RenewalWriteProofGuardTests`: `HeldRenewalItem.ReadyAsync` may spend a proof. `EngineRightStampGuardTests`: `HeldRenewalItem` builds a request from the item's own verified right, and it and `AcceptHeldChangeService` read that right. `EngineRowSealGuardTests`: the read of the Task a held date is about, the replacement's read and write, and `UpdateFieldHandler.SettledCodeAsync`, which reads how the held change of a proposal stands. Its list of methods that name a sealed column without asking: `RecalculationService.DateOf` (takes only a verified row) and `PlannedDates` (reads the plan) replace `Changes`, which they were moved out of. `EngineEventWriterCallerGuardTests`: the replacement's one caller (still exactly one; its parameters are now the route and the replacement), and the closure service's use of `VersionOf`. `AcceptHeldChangeCallerGuardTests`: the new parameter.

| Seed (restored byte for byte) | Failed of the confirm and accept tests (238 or 239) |
|---|---|
| Held items never ask the switch (always off) | 23 |
| Held items never ask the switch (always on) | 19 |
| A comparison that is not available is called out of date | 6 |
| The period row is not read again before the write | 1 |
| The lease is not renewed before the write | 6 |
| Confirm: no version required | 2 |
| Confirm: the version is not checked first | 5 |
| Confirm: the version under the lease is not checked, nor the write bound to it | 2 |
| Confirm: no look-up of the period's Task | 9 |
| Confirm: an unproven Task does not stop it | 2 |
| Confirm: the Task is named without asking as the caller | 2 |
| Confirm: the caller's right to change the Action is not asked | 4 |
| Accept: no version required | 3 |
| Accept: the version is not checked first | 4 |
| Accept: the version under the lease is not checked | 1 |
| Accept: the write is not bound to the Task's version | 2 |
| Accept: the date in the change set is not compared | 2 |
| Accept: the Task in the change set is not compared | 2 |
| Accept: the field in the change set is not compared | 2 |
| Accept: a run without a change set is not available | 3 |
| Accept: a change set that cannot be read counts as none | 2 |
| Accept: the note is dropped | 11 |
| Accept: open is the row being active | 3 |
| A recalculation does not replace | 5 |
| Replacement: a person's row is written too | 1 |
| Replacement: the item of the same date keeps its old run | 1 |
| Replacement: a replaced item is not opened again | 1 |
| Replacement: any route may replace | 1 |

| Seed of the three rulings (restored byte for byte) | Failed of the recalculation, confirm and field tests (761) |
|---|---|
| A written date closes nothing | 5 |
| A date that stands closes nothing | 6 |
| Compute lists no unchanged date | 13 |
| A date that stands closes although the facts could not be read (switch off) | 1 |
| An unchanged date that moved meanwhile raises a held change | 2 |
| An unchanged date is not compared with the one of now | 2 |
| A rollback closes held changes | 1 |
| Dates of other rules close held changes | 16 |
| An unchanged date is listed without an open held change | 7 |
| An unchanged date of another rule is listed (both checks removed) | 13 |
| A secure Task's unchanged date counts as waiting | 1 |
| The inputs of an unchanged date are not kept | 9 |
| How the item found stands is not asked | 13 |
| A settled proposal leaves the older ones open | 6 |
| A closer that cannot be told is a person | 2 |
| A replaced item a person wrote is taken for replaced | 1 |
| The acceptance is not read | 2 |
| Declined is not told from closed | 4 |
| An open item is not told from a closed one | 6 |
| The two dates are not given | 15 |
| The item found is not verified again when its state is read | 1 |
| A replaced item of another rule counts as held | 1 |
| A Task with a settled date gets no claim | 10 |
| A Task whose dates all stand is claimed | 1 |
| The replacement takes held Tasks of the Action too | 88 |
| The replacement takes the other date of the Task too | 2 |
| The replacement does not ask for the text of its kept item | 1 |
| A stored unchanged line with two dates is read | 1 |
| One column may be unchanged twice in a set | 1 |
| Confirm: the note is not stored | 2 |
| Confirm: a second try keeps the first one's note | 1 |

Runs as printed: `~Services.Rules|~Api.Rules|~Auth.Rules`: "Passed! - Failed: 0, Passed: 4578, Skipped: 0, Total: 4578". ArchTests, 23 named classes: "Passed! - Failed: 0, Passed: 296, Skipped: 0, Total: 296"; the two runs before it each failed only `EngineRowSealGuardTests.EveryMethodThatNamesAStamp_AsksTheCheck`, first for the two methods not listed, then for the stale entry `Changes` (see the guard lists above).

### Slice 2d: the client files for confirming a held renewal item

**What it does** (`Spaarke.UI.Components/src/components/DocketClosing`; no server or `tests/` change).

| Part | Behaviour |
|---|---|
| `DocketConfirmRequest.version` | The item's `versionnumber`, sent as `version` only when given. |
| `DocketConfirmResult.note` | Passed through. `messageForConfirmNote` words the two codes: the item was confirmed, and what it was planned from has changed (or could not be checked), so check its dates. Another value shows nothing. |
| `DocketFailure` | A 409 `rules.renewal.item_updated` carries `currentVersion` (digits) and `dueDate`, `finalDueDate`, `baseDate` (a real day as `yyyy-MM-dd`). A 409 `period_task_exists` or `period_task_unproven` carries `periodTaskId` and `periodTaskName` (non-empty text). A member that is missing or of another shape is left out. |
| Texts | All six `rules.renewal.*` codes of `RenewalItemCodes` have a sentence; the documented-codes test reads them from `HeldRenewalItem.cs`. `item_updated` uses the confirmation's wording ("then confirm again"). |
| `ConfirmClose` | Optional `version`. On `item_updated` it stays open, shows the new dates as calendar days, keeps the new version and sends it on the next click only. An answer without a version keeps the version held. A later failure keeps the new dates beside its sentence. A changed `itemId` or `version` starts clean, and an answer to an earlier one is not shown (the host is still told of a confirmation). `period_task_exists` shows the Task's name when it came. The refusal is in the same `alert`, the note in the same live region, as before. |

**For whoever mounts `ConfirmClose`** (no screen does yet):

- Pass `version` from the same read (`versionnumber`) whose dates the screen shows. A renewal item without it answers 400 `rules.renewal.version_required`.
- A changed `version` starts the component clean. A screen that reads the item again in `onConfirmed` and passes the new version therefore loses the "Task created" line: hold the version the person looked at until the screen leaves the item.
- There is no client for the accept route. Its client needs its own "then accept again" wording for `item_updated`, which answers `field` and `proposedDate` instead of the three dates.

**Prettier** reformatted lines of `ConfirmClose.tsx` and its test that this slice does not otherwise change.

| Seed (restored byte for byte) | Failed of the client service and `ConfirmClose` tests (204) |
|---|---|
| Confirm never sends the version | 1 |
| Confirm sends a version when none is given | 2 |
| Current version: digits not checked / type not checked | 2 / 1 |
| Date: calendar day not checked / taken as it came | 3 / 7 |
| Task id and name taken as they came | 2 |
| Members read at any status / for any code | 1 / 1 |
| Members never attached | 4 |
| `period_task_unproven` carries no Task | 1 |
| A renewal code has no sentence | 1 |
| A note reuses the refusal's wording | 2 |
| Unknown note values not filtered | 3 |
| The `version` prop is not passed on | 5 |
| The new version is not kept | 4 |
| Confirms again by itself | 6 |
| New dates not shown / read as UTC instants | 3 / 3 |
| An update without a version drops the held one | 1 |
| Dates of an earlier update kept | 1 |
| Any failure replaces the update | 1 |
| No fresh start on a changed version / item | 3 / 2 |
| The update survives a fresh start | 2 |
| A late refusal is shown / a late confirmation is shown | 1 / 1 |
| A late confirmation is not told to the host | 1 |
| The Task name is not shown / shown beside any answer / line shown without a name | 1 / 1 / 1 |
| The note is not shown | 2 |

The same tests against the source before the slice: 30 of 204 failed.

Runs, as printed (`src/client/shared/Spaarke.UI.Components`; `@spaarke/auth` built first, for the type check):

```
npx jest src/components/DocketClosing --maxWorkers=2
Test Suites: 4 passed, 4 total
Tests:       234 passed, 234 total
npx tsc --noEmit -p tsconfig.json    tsc exit 0
npx eslint <the four files>          eslint exit 0
npx prettier --check <the four files>
All matched files use Prettier code style!
```

### Slice 2e: a check pass

#### The period of the pass, and asking IP again (points 1 and 2)

`PlanExecutionRequest.CheckPeriod` (`RenewalCheckPeriod`: the period, for example `period:3`, and the rule keys of its slot) is set by whoever runs a check pass (405o). Null is the behaviour of every other run, unchanged.

| Situation | Without `CheckPeriod` | With it |
|---|---|---|
| An intent of a rule of the slot, member `period:3` or `period:3/...` | Applied | Applied |
| Any other intent: `period:30`, `period:4`, `period:3` of a rule of another slot, an intent of no period | Applied | `NotChosen`, `rules.exec.not_in_this_pass`; nothing is read or written for it |
| The period's claim is applied, verified, changed by nobody, about this right, and another run's | IP is asked again only for a period with alternatives (405c) | IP is asked again, with this pass's own proof, before any Task of the period |
| That claim waits for a person, was changed by a person or is not verified, or the plan's inputs have changed | Not asked | Not asked |

| Criterion | Test (`RenewalCheckPassTests`) |
|---|---|
| With `period:3` only that period of that slot is applied | `ACheckPass_IsForOnePeriodOfOneSlot` |
| Without it the whole plan is applied | `WithoutACheckPeriod_TheWholePlanIsApplied` |
| A stranded claim: IP is asked before any Task, one row, one Task | `AStrandedClaim_IsAskedAboutAgain`, `AStrandedClaimOfAnEarlierDelivery_IsAskedAboutAgain` |
| A claim that is not to be asked about is left | `AClaimThatIsNotToBeAskedAbout_IsLeft` |

| Seed (restored byte for byte) | Failed of the 9 tests |
|---|---|
| Every intent of the plan is applied | 1: `ACheckPass_IsForOnePeriodOfOneSlot` |
| The member may start with the period without a slash (`period:30`) | 1: the same |
| A rule of any slot is covered | 1: the same |
| IP is asked again only for a period with alternatives | 1: `AStrandedClaim_IsAskedAboutAgain` |
| IP is asked again in every run | 1: `AStrandedClaim_IsAskedAboutAgain` (the case without `CheckPeriod`) |
| A claim a person changed is asked about | 1: `AClaimThatIsNotToBeAskedAbout_IsLeft` |
| A claim held for a person is asked about | 1: `AClaimThatIsNotToBeAskedAbout_IsLeft` |

New surface: `RenewalCheckPeriod` (its three answers are in its remarks) and the code `rules.exec.not_in_this_pass`.

#### The held Task of the period (points 3 to 6)

A renewal Task that is still held for a person when an evaluation plans its period again is updated in place, or shown. (Slice 2e did this in a check pass alone; since slice 2g, point 6, every evaluation does. "Pass" below stands for either, except in the rows about an item whose Task the plan does not hold: only a check pass shows those.) There is never a second item for it, and the engine never closes, cancels or deactivates one.

**Changed rulings (uac-r2, 2026-12-24, agreed after the review of this slice).** They replace what the brief says at these places; this section describes the code as it is now.

| Before | Now |
|---|---|
| An item that a person changed is shown, not updated | It is updated like any other while its seal verifies. The write holds the run id, the rule stamps, the seal and, when a date changed, the description; what the person did to other columns stays |
| A later update replaces the engine's own lines in the text | A new block goes on top. Nothing below it is removed or changed, the engine's earlier blocks included |
| A text that is too long loses its end | Nothing is cut and nothing is written: the item is shown with a code of its own until a person shortens the description |
| A closed item with the plan's own key is shown when it is out of date, and else answers "already applied" | It is shown as what blocks the period, whatever it was planned from. A settled period, a standing abandonment that is an outcome (slice 2h) and a period that has its Task under another key come first |
| "No longer needed" also when the plan no longer holds the period | "No longer needed ... Close it" only when the period has an outcome. A period without one that is not planned now has a code and a text of its own, which says that the item can be deleted |
| Texts that say to close an item so that its period is planned again | Closing does not free the period: the item keeps its key, and that key may be the plan's own. The texts say to delete the item, or to have a rules administrator plan the period again once that is available |

**Order in the executor.** The first pass of the renewal guard (lease, period's row, facts, comparison, proof); the held items of the period; for the one to update a second pass that reads its version under the lease; the period's Task under another key (G1), the lease again and the period's own row last; the one conditional write (`EngineEventWriter.PlanHeldItemAgainAsync`). A proof reaches exactly one write.

| The held item | What the pass does | Outcome of the Task, and what is shown |
|---|---|---|
| Of this run already (a redelivery) | nothing | `AwaitingConfirmation` or `ReviewItem`; when the period has its Task beside the item, that Task answers and the item is shown (slice 2i) |
| Planned by the same version from the same things | nothing | `AlreadyApplied`; when the period has its Task beside the item, the same (slice 2i) |
| Out of date, verified, its old plan stored and believed, whoever wrote it last | updated in place, stays held | `AwaitingConfirmation` or `ReviewItem`, `rules.exec.held_item_updated` |
| The same, and its description has no room for the new dates | nothing | `NotChosen`, `rules.exec.held_item_text_full`, one review item; updated by the next pass once the description is shorter |
| Out of date, and it is another rule's or Task type's, or its old plan cannot be read or believed (an item of another Action of the right is never updated: task 405ae) | nothing | `NotChosen`, `rules.exec.held_item_not_updated`, one review item |
| Its seal does not verify | nothing | as before this slice: `rules.exec.claim_holder_unverified` under the plan's own key, else `rules.exec.period_task_unproven` |
| Its version or its run moved after the read | nothing | `Failed`, `rules.exec.held_item_not_updated`: retried and judged again; still owed on the final delivery |
| Of a later version of the rule than the plan | nothing | `NotChosen`, `rules.exec.held_item_newer_version`, one lasting review item |
| A person closed it, any key but the plan's own | the period's item is made as for an empty period | as for any Task |
| A person closed it, and it has the plan's own key | nothing | `NotChosen`, `rules.exec.period_blocked_by_closed_item`, one review item in every pass until the item is deleted; never "already applied" |
| The same, and the period is settled, stands abandoned (as an outcome: slice 2h), or has its Task under another key | nothing | the code of that (`rules.exec.period_settled`, `period_standing_abandoned`, `period_task_exists`); the closed item is not shown |
| It is open and the period has an outcome, whether or not the plan holds the period; a standing abandonment is one unless the plan's open side runs because IP did not confirm it (slice 2h) | nothing | review item `rules.renewal.held_item_not_needed` |
| It is open, the plan holds nothing of the period, and the period has no outcome | nothing | review item `rules.renewal.held_item_not_planned` |
| The plan did not finish planning the slot, or holds the period without this Task, or the period's row says neither "open" nor how it ended | nothing | review item `rules.exec.held_item_not_updated` |
| The period's row cannot be read when the plan holds nothing of the period | nothing | `Failed` with the read's code: retried; still owed on the final delivery. With the renewal switch off: read as "no row" |
| The items cannot be read, or the write faults | nothing | `Failed`, `rules.exec.period_tasks_unread` or `rules.exec.claim_fault`: retried; still owed on the final delivery |

With the renewal switch off the comparison refuses and delays nothing, as in slices 2a to 2c, except this update, which needs the answer "equal" in both positions (slice 2g); the lease, the versions and G1 hold in both positions.

**What the write changes.** The run id; the rule version, release, content hash, engine version and calendar version of the new plan; the description when a date changed; the seal, last. Never the identity stamps (`EngineEventColumns.IdentityStamps`), the state, the band or the confirmation state. The old seal is checked first. A request that differs from the row in right, member, rule or source Action is refused; since slice 2g the source Action given is the item's own. `AnOutOfDateItem_IsUpdatedInPlace` and `NoDateChanged_TheTextIsNotWritten` pin the exact set of columns.

**The text.** At the top of the description, one line for each date that changed: "The dates were updated on 24 December 2026. Due date: 1 June 2026, now 1 September 2026." The same form serves "Base date" and "Final due date"; a date that is not there is "none". The day is the plan's `AsOf`. A later update puts its lines above the ones that are there; each keeps its day. The text below is not changed to the last character, and never cut (`HeldItemDates.Above`). Old and new dates come from the two stored plans, never from the text.

**Confirming an updated item.** `ClosureService.Confirm` finds the intent in the plan of the run named on the item by rule, stamped version and member (`EngineTaskOrigin.RenewalIntentOf`), and the item's own key must still be the one of this member at that version or an earlier one. The run that records the confirmation carries the item's own key, by which the confirmer is found later. Items of no renewal period are looked up as before. An item of a later version than the one in force is out of date with the switch on, and confirmed with the note with it off (slice 2c's comparison).

| Code | Text, or what to do |
|---|---|
| `rules.renewal.held_item_not_needed` | "This item is no longer needed: the renewal period it was made for is settled. Close it." (the text of a run's review item; the client's map has the text of the refusal, task 405d) |
| `rules.renewal.held_item_not_planned` | "The renewal period this item was made for is not planned now. The item can be deleted: if the period is planned again, its Task is made again." (also in the client's map) |
| `rules.exec.held_item_updated` | Confirm the item |
| `rules.exec.held_item_not_updated` | "This item may be out of date and was not updated. Check it. To replace it, delete it; the next calculation of the renewal period makes a new one if the period still needs it." (task 405ae) |
| `rules.exec.held_item_text_full` | "This item is out of date and was not updated, because its description has no room for the new dates. Shorten the description; the item is updated the next time the renewal period is planned." |
| `rules.exec.period_blocked_by_closed_item` | "This renewal period is planned again, and its Task was closed without being confirmed, so the period has no Task. Check the period's dates; if it still needs a Task, create one yourself." |
| `rules.exec.held_item_newer_version` | "This item was planned by a later version of its rule than the one in use, so it was not updated. To replace it, delete it, or have a rules administrator plan the renewal period again once that is available." |
| `engine_write.held_plan_route`, `engine_write.description_full` | The write's own refusals, for the log |

| Criterion | Test (`RenewalHeldItemTests` unless named) |
|---|---|
| Updated in place: one write, same identity, new run and stamps, seal verifies, still held, text | `AnOutOfDateItem_IsUpdatedInPlace` (both switch positions, same and later release) |
| Confirming afterwards gives the new dates, also under another release | `AnUpdatedItem_IsConfirmedWithTheNewDates`; `ClosureConfirmRenewalTests.PlannedAgainUnderALaterRelease_IsConfirmed`, `AnItemItsPlanDoesNotHold_IsRefused` |
| A later update goes on top and changes nothing below, edited or not | `ASecondUpdate_KeepsTheEarlierLines`, `TheTextThatIsThere_IsNeverChanged`, `OneLinePerDate` |
| A text with no room: shown, then updated once it is shorter | `ATextWithNoRoom_IsShown_ThenUpdated` |
| An item that a person wrote last: updated, and the owner, the assignee and the note stay; the same facts write once | `ATouchedItem_IsUpdated_AndKeepsWhatThePersonDid`, `TheSameFactsTwice_WriteOnce` |
| Only the columns named are in the write | `AnOutOfDateItem_IsUpdatedInPlace`, `NoDateChanged_TheTextIsNotWritten` |
| Active and inactive alike; the gate of now does not matter | `WhateverTheGateIsNow_TheItemStaysHeld` |
| A redelivery writes nothing more; the same facts write nothing | `ARedelivery_WritesNothingMore`, `AnItemThatIsNotOutOfDate_IsLeft`, `SamePlannedFrom_AsksEverything` |
| Not the engine's to update | `AnItemThatIsNotTheEnginesToUpdate_IsShown`, `TheWrite_Refuses` |
| The old seal does not verify: not updated, not resealed | `AnItemThatIsNotVerified_IsLeft`, `TheWrite_Refuses` ("seal") |
| Its version moved | `AnItemThatMoved_IsNotUpdated`, `TheWrite_IsForWhatWasRead` |
| What changes during the step is heard | `WhatChangesDuringTheStep_IsHeard`, `AFaultInTheStep_WritesNothing`, `ASupersededPlan_UpdatesNothing`, `ThePeriodHasItsTask_TheItemIsLeft` |
| Settled, or not planned now: unchanged and shown, with different codes | `AnItemThatIsNotNeeded_IsShown`, `AnUnreadableOutcome_IsNotGuessed`, `AConfirmedAbandonment_IsAnOutcomeForAHeldItem` (slice 2h); not said when nobody can say it: `WhenNobodyCanSay_ItIsShownAsNotUpdated` |
| A later version: one review item; closing it is no outcome, and the next pass plans the period, the whole way | `AnItemOfALaterVersion_IsShown_AndClosingItIsNoOutcome`; confirming: `ClosureConfirmRenewalTests.OfALaterRuleVersion` |
| A period blocked by its closed item: not planned, closed, planned again (same facts and others), shown, deleted, made once | `APeriodBlockedByAClosedItem_IsShown_UntilTheItemIsDeleted`, `AClosedItemOfThisRun_IsShown`; not when settled, abandoned with IP's confirmation, or with a Task: `AClosedItem_BlocksNothing` |
| The texts never say that closing helps | `TheTexts_SayWhatHelps` |
| More than one item; rows that are no item of the pass | `OfTwoItems_OneIsUpdated`, `ARowThatIsNoItemOfThePass_IsNotShown` |
| A read that faults | `AFaultedLookUp_WritesNothing`, `AFaultedLookUpAlone_MakesNoSecondItem`, `AFaultedLastLook_IsRetried` |

Seeds, one change each, restored byte for byte. This table is of the slice as first built; the seeds about a person's change, about replaced lines and about cutting the text are of code that is gone, and `AClosedItemWithTheOwnKey_IsShown` is now `APeriodBlockedByAClosedItem_IsShown_UntilTheItemIsDeleted`. The seeds of the changed rulings follow below it. The first run was over `RenewalHeldItemTests` and `ClosureConfirmRenewalTests` (138 tests); the rows with a star are of a second run, after tests were added for them (143).

| Seed | Failed | Tests that failed |
|---|---|---|
| The held items are not asked for | 62 | nearly all of `RenewalHeldItemTests` |
| The pass's own item is not recognised | 1 | `ARedelivery_WritesNothingMore` |
| A later version is not asked for | 1 | `AnItemOfALaterVersion_IsShown_AndClosingItIsNoOutcome` |
| "Planned from the same things" is not asked | 2 | `AnItemThatIsNotOutOfDate_IsLeft`, `AClosedItemWithTheOwnKey_IsShown` |
| A person's change is not asked for before one item is chosen | 1 | `OfTwoItems_OneIsUpdated` |
| The Task type is not compared | 1 | `AnItemThatIsNotTheEnginesToUpdate_IsShown` |
| A closed item with the plan's own key goes the ordinary way | 1 | `AClosedItemWithTheOwnKey_IsShown` |
| A closed item of any key holds the period back | 1 | `AnItemOfALaterVersion_IsShown_AndClosingItIsNoOutcome` |
| A standing abandonment is not an outcome * | 1 | `AStandingAbandonment_IsAnOutcomeForAHeldItem` |
| The other items are not shown | 2 | `OfTwoItems_OneIsUpdated` |
| The lowest version is updated | 1 | `OfTwoItems_OneIsUpdated` |
| The state follows the gate of now | 1 | `WhateverTheGateIsNow_TheItemStaysHeld` |
| A faulted look-up counts as "none" * | 1 | `AFaultedLookUpAlone_MakesNoSecondItem` |
| The period's row of the second pass is not heard * | 1 | `AStandingAbandonment_IsAnOutcomeForAHeldItem` |
| No last steps before the write (G1, lease, row, proof) | 10 | `ThePeriodHasItsTask_TheItemIsLeft`, `WhatChangesDuringTheStep_IsHeard`, `AFaultInTheStep_WritesNothing` and others |
| A faulted write is not caught | 2 | `AFaultInTheStep_WritesNothing` |
| An item that moved is given up, not retried | 2 | `AnItemThatMoved_IsNotUpdated` |
| A settled period is not shown | 6 | `AnItemThatIsNotNeeded_IsShown`, `WhatChangesDuringTheStep_IsHeard`, `AStandingAbandonment_IsAnOutcomeForAHeldItem` |
| A plan that did not finish says "no longer needed" | 1 | `WhenNobodyCanSay_ItIsShownAsNotUpdated` |
| A period that is still planned says it too | 1 | the same |
| An ordinary run shows items too | 58 | the same, and most others |
| An item that a person closed is shown as not needed * | 1 | the same |
| A faulted last look is not retried | 2 | `AFaultedLastLook_IsRetried` |
| A standing abandonment is not "settled" | 2 | `AnItemThatIsNotNeeded_IsShown`, `AStandingAbandonment_IsAnOutcomeForAHeldItem` |
| The look-up takes another slot's rule; another period; the raise; a row with a Task type; another right's Action (five seeds) | 1 each | `ARowThatIsNoItemOfThePass_IsNotShown` |
| The look-up takes rows that no longer wait * | 1 | the same |
| "The same things": not comparable; Action and planner; slot; no fingerprint | 1, 5, 1, 1 | `SamePlannedFrom_AsksEverything` |
| "The same things": the fingerprint | 20 | the same, and most updates |
| The write: any route | 1 | `TheWrite_Refuses` |
| The write: the version read is not compared | 2 | `AnItemThatMoved_IsNotUpdated` |
| The write: the run read is not compared | 1 | `TheWrite_IsForWhatWasRead` |
| The write: "waits for a person" is not asked * | 2 | `TheWrite_Refuses` |
| The write: "changed by a person" is not asked * | 1 | `TheWrite_Refuses` |
| The write: identity stamps are written again | 4 | `AnOutOfDateItem_IsUpdatedInPlace` |
| The write: no reseal | 6 | `AnOutOfDateItem_IsUpdatedInPlace`, `AnUpdatedItem_IsConfirmedWithTheNewDates` |
| The text: its own lines are not replaced; an edited line is ignored | 4, 2 | `ItsOwnLines_AreReplaced`, `ASecondUpdate_ReplacesTheLines` |
| The text: a line for every date | 9 | `OneLinePerDate`, `AnOutOfDateItem_IsUpdatedInPlace` and others |
| The text: not cut | 1 | `ALongText_KeepsTheNewLines` |
| A run that is not trusted is believed | 1 | `AnItemThatIsNotTheEnginesToUpdate_IsShown` |
| Confirm: the intent is found by its id | 2 | `PlannedAgainUnderALaterRelease_IsConfirmed` |
| Confirm: the confirmer is recorded under the plan's id | 2 | the same |
| Confirm: any member of the plan | 8 | `AnItemItsPlanDoesNotHold_IsRefused` and the tests of the period's Task |
| "Waits for a person" without the status | 1 | `TheWrite_Refuses` ("closed") |

Seeds of the changed rulings, over the same two classes (162 tests):

| Seed (restored byte for byte) | Failed | Tests that failed |
|---|---|---|
| An item that a person wrote last is not the engine's | 10 | `ATouchedItem_IsUpdated_AndKeepsWhatThePersonDid`, `TheSameFactsTwice_WriteOnce`, `ASecondUpdate_KeepsTheEarlierLines`, `OfTwoItems_OneIsUpdated` and others |
| The write always holds the description | 1 | `NoDateChanged_TheTextIsNotWritten` |
| The write holds the status as it was read | 7 | `AnOutOfDateItem_IsUpdatedInPlace`, `NoDateChanged_TheTextIsNotWritten`, `ATouchedItem_IsUpdated_AndKeepsWhatThePersonDid` |
| An earlier line of the engine is replaced | 6 | `ASecondUpdate_KeepsTheEarlierLines`, `TheTextThatIsThere_IsNeverChanged` |
| A text with no room is cut | 2 | `ATextWithNoRoom_IsShown_ThenUpdated`, `TheWrite_Refuses` |
| No room has no code of its own | 1 | `ATextWithNoRoom_IsShown_ThenUpdated` |
| The same facts are planned again | 2 | `TheSameFactsTwice_WriteOnce`, `AnItemThatIsNotOutOfDate_IsLeft` |
| The write is not for the version read | 3 | `AnItemThatMoved_IsNotUpdated`, `TheWrite_IsForWhatWasRead` |
| An item that is not verified holds nothing back | 3 | `AnItemThatIsNotVerified_IsLeft`; `ClosureConfirmRenewalTests.OnlyAnUnprovenTask_IsItsOwn409` |
| A closed item is updated | 9 | `TheWrite_Refuses`, `APeriodBlockedByAClosedItem_IsShown_UntilTheItemIsDeleted`, `AnItemOfALaterVersion_IsShown_AndClosingItIsNoOutcome`, `AClosedItem_BlocksNothing` |
| A closed item goes the ordinary way | 6 | `APeriodBlockedByAClosedItem_IsShown_UntilTheItemIsDeleted`, `AClosedItemOfThisRun_IsShown`, `AClosedItem_BlocksNothing` |
| Blocked only when the closed item is out of date | 4 | the same three |
| A standing abandonment is not asked first; the period's Task under another key is not asked | 1, 1 | `AClosedItem_BlocksNothing` |
| The closed item is not shown | 5 | `APeriodBlockedByAClosedItem_IsShown_UntilTheItemIsDeleted`, `AClosedItemOfThisRun_IsShown` |
| A period that is not planned is called settled | 8 | `AnItemThatIsNotNeeded_IsShown`, `APeriodBlockedByAClosedItem_IsShown_UntilTheItemIsDeleted`, `AnUnreadableOutcome_IsNotGuessed` |
| The period's outcome is not asked | 2 | `AnItemThatIsNotNeeded_IsShown` |
| A row that cannot be read is guessed | 2 | `AnUnreadableOutcome_IsNotGuessed` |
| A row that cannot be read delays with the switch off | 1 | `AnUnreadableOutcome_IsNotGuessed` |
| An unknown outcome is called not planned | 1 | `WhenNobodyCanSay_ItIsShownAsNotUpdated` |
| Client: the new code has no sentence | 1 of 181 | "documented codes" in `docketClosingService.test.ts` |

A seed that removed a comparison of the item's source Action made no test fail: the trust check of the stored run already refuses another Action's plan. The comparison is removed. (Slice 2g: the plan of another Action's run is believed under the conditions named there.)

**Guard lists changed.** Each new entry is one method of this slice.

| Guard | Change |
|---|---|
| `EngineEventWriterCallerGuardTests` | new pin: only `PlanExecutor.UpdateHeldItemAsync` calls `PlanHeldItemAgainAsync`, by full signature, with a must-fire control |
| `RenewalWriteProofGuardTests` | `UpdateHeldItemAsync` may take the step before a renewal Task's write (`BeforePeriodTaskAsync`), as the create does. The methods that may use a proof are the same four |
| `EngineRowSealGuardTests` | `Reseal`, the seal column, the identity stamps and the read columns: `PlanHeldItemAgainAsync`; the read columns: `RenewalPeriodTaskGuard.FindHeldAsync`; the stamp names: `EngineTaskOrigin.AwaitsAPerson` in the place of `IsHeldItem`, whose part it now is |
| `ExternalDocumentNarrowingGuardTests` | `PlanHeldItemAgainAsync` is listed beside `UpdateAsync`, for the same reason: it is the stamp columns' own writer, on `sprk_event` only, under the version read |
| `EngineRightStampGuardTests` | the period guard asks the shared check in two pinned methods, `FindAsync` and `FindHeldAsync`; the right is still read in the first alone |

**New surface (CLAUDE.md section 11).** No table, column, endpoint, package or DI registration.

| New | Existing | Why not extended | Without it |
|---|---|---|---|
| `RenewalPeriodTaskGuard.FindHeldAsync` | `FindAsync` | that one answers one created Task, by Task type; a held item has none | a check pass makes a second item, or answers "already applied" |
| `EngineEventWriter.PlanHeldItemAgainAsync` | `UpdateAsync`, `ConfirmAsync` | the first refuses a held row's stamps, the second ends the hold | a person can only confirm dates that no longer hold |
| `RunRecorder.ReadPlanAsync` | the same code inside `ClosureService` | moved, not copied, so that both readers believe the same run | two copies of one trust check |
| `EngineTaskOrigin.RenewalIntentOf`, `AwaitsAPerson` | the confirm's look-up by intent id; `IsHeldItem` | the id changes with a release; `IsHeldItem` leaves out an item to do | an item updated across releases cannot be confirmed |
| `RenewalInputsReader.SamePlannedFrom` | the comparison with the facts of now | it compares two recorded sets, with no read | every pass writes to every held item |
| `HeldItemDates` | - | its answers are in its remarks | a person confirms new dates without being told |

**Decisions for the review**

- With several items a later version decides alone. Else the highest version the engine may update is updated, and the others are shown.
- An item that a person closed and that has the plan's own key is shown, because that key cannot be used again. Deleting it, undoing the close, or a new version of the rule ends it.
- Before a period is shown as blocked, G1 is asked, so that a period that has its Task under another key is never shown as one without a Task.
- For an item whose period the plan does not hold, the period's own row is read once more. Only so can "settled" and "not planned now" be told apart.
- Whether a standing abandonment is an outcome for a held item, when the plan has alternatives, follows from the side `ChooseSideAsync` chose (slice 2h).
- Neither "no longer needed" nor "not planned now" is said when the plan has a diagnostic a person must look at, or when only the Task is gone from a period that is still planned.
- The day in the text is the plan's, so a retry writes the same text.

**Known limits and hand-overs**

- 405o: `EvaluateActionJobHandler` does not call the executor for a plan with no intents. A check pass must call it all the same, or an item of a period that is no longer planned is not shown.
- An item updated across releases keeps the block it was made with, so a later close of the block reports its siblings as left open.
- When the period has its Task, a held item beside it is left and shown (slice 2h).
- A standing abandonment that lands between the second pass and the last read of the period's row, in a plan with alternatives whose open side runs, does not stop the update. The confirmation asks IP (slice 2h).

Runs as printed: `~Services.Rules|~Api.Rules|~Auth.Rules`: "Passed!  - Failed:     0, Passed:  4683, Skipped:     0, Total:  4683". ArchTests, the 537 tests of the classes that name the rules engine: "Passed!  - Failed:     0, Passed:   537, Skipped:     0, Total:   537"; the run before it failed two, each for a list entry of the table above (`EngineRowSealGuardTests.EveryMethodThatNamesAStamp_AsksTheCheck`, `ExternalDocumentNarrowingGuardTests.EveryGenericUpdateWriter_AsksTheAppOnlyRefusal`). Client, `DocketClosing`: 235 passed, 235 total; `tsc --noEmit`: no error. After the changed rulings: `~Services.Rules|~Api.Rules|~Auth.Rules`: "Passed!  - Failed:     0, Passed:  4737, Skipped:     0, Total:  4737". Client, `DocketClosing`: 236 passed, 236 total; `tsc --noEmit`, eslint and prettier: no finding. The complete unit and ArchTests suites were not run here.

### Slice 2f: the last form of the proof guard, two writers at once, claim-only items, and the trace of the criteria

#### The proof guard

`RenewalWriteProofGuardTests` holds what the type `RenewalWriteProof` cannot. Each list has a reason beside each entry, and an entry that is no longer needed fails.

| Rule | How it is held |
|---|---|
| Only the guard creates a proof | `Give` has one caller, the guard's pass |
| Only the guard calls W3's state read, only the raise calls W3's write | the two lists of `IpRenewalPeriodWriterCallerGuardTests`, asked here again and defined there only |
| The methods that may use a proof are a closed list | `AllowedSpenders`: the raise, the step before a renewal Task's write, one turn of a recalculation, a held item's last step |
| Every way to write a renewal Task or a date of one takes a proof | `TaskWriters`: every caller of the create, the date write, the confirmation and the new plan of a held item. One that can write a renewal Task names the step in which it takes the proof, and must call that step itself. One that cannot says why not |

| Listed writer | Step in which it takes the proof, or why it needs none |
|---|---|
| `PlanExecutor.RunIntentAsync` creates | `BeforePeriodTaskAsync` |
| `PlanExecutor.UpdateHeldItemAsync` plans a held item again | `BeforePeriodTaskAsync` |
| `RecalculationService.WriteAsync` writes a date | `RenewalTaskWrites.NextAsync` |
| `AcceptHeldChangeService.AcceptAsync` writes a date | `HeldRenewalItem.ReadyAsync` |
| `ClosureService.ConfirmCoreAsync` confirms | `HeldRenewalItem.ReadyAsync` |
| `CompletionActionEnqueuer.ClaimAndEnqueueAsync`, `RecordMissAsync` create | Actions, never a Task |
| `HeldFieldChange.RaiseAsync` creates | a held change; its date is written by the acceptance |
| `RecalculationService.ClaimAsync` creates | a claim-only row: no member, type or date |
| `UpdateFieldHandler.WriteFieldAsync` updates | the one way to the update; its own callers are listed |

**Order.** The scan pins which method calls which. That the step comes before the write, for every renewal Task, is tested by the path tests; the executor faults on a renewal Task without a proof. Closing an Event and marking it missed write no date and create nothing; `RenewalTaskCloseGuardCensusTests` holds the closes.

Tests: `ARenewalWriteIsMadeOnlyWithTheGuardsProof` (the real assembly passes), `AWriterWithoutItsStepFires` (each of the five), `Controls` (a probe for each rule; one that only holds a proof and one that only names the writes do not fire), `AnotherCreateInTheExecutorFires`.

#### The retry code of a recalculation

`RecalculationApplyUnreachableGuardTests` also asks every method that calls the apply, the rollback or its preview to read `RecalculationWriteResult.RetryCode` in that same method and to use the value. This binds task 413b, the first caller, and stays when its caller is allowed: when the code is set, the job runs the whole call again. Tests: `EveryCaller_ActsOnTheRetryCode` (no caller today), `RetryCodeDetector_MustFireAndMustNotFire` (never read, thrown away, or read in another method: fires; decided on: does not).

#### Two writers of one period at the same moment

One in-memory store with row versions, one lease that ends by its own clock. The first writer stops at a hook and the second runs there from start to end, so each order is the same in every run. No test waits for time.

| Case | Test (`RenewalConcurrencyTests` unless named) |
|---|---|
| Two ordinary runs | `RenewalExecutorGuardTests.TwoRunsAtOnce_GiveOneSetOfTasks` (was there) |
| A check pass and an ordinary run, either first; also when the lease of the first ends | `ACheckPassBesideAnOrdinaryRun_GiveOneSetOfTasks`, `ACheckPassAndAnOrdinaryRun_WhenTheLeaseEnds` |
| An evaluation (a check pass; since slice 2g an ordinary run too) that updates a held item, and its confirmation, both orders; also when the lease ends | `AConfirmationDuringAnUpdate`, `AnUpdateDuringAConfirmation` |
| Two check passes, or a check pass and an ordinary run in both orders (slice 2g), on one held item; also when the lease ends after the comparison, or between the last check and the write | `TwoEvaluations_UpdateAnItemOnce` |
| A recalculation's apply and a check pass, both orders; also when the lease ends | `RecalculationRenewalGuardTests.ACheckPassDuringAnApply`, `AnApplyDuringACheckPass` |
| An old and a new plan, both orders; the old one stops past its lease | `RenewalExecutorGuardTests.OldAndNewPlan_TheNewerDatesStand`, `AnOldPlanPausedAfterItsComparison_WritesNothing` (were there) |
| The new one stops past its lease | `ANewPlanStoppedAfterItsComparison_WritesOnItsRetry` |
| Either stops inside W3 | `RenewalExecutorGuardTests.AnOldPlanPausedInsideW3_IsAnsweredChanged`, `ANewPlanPausedInsideW3_WritesOnItsRetry` (were there) |

#### Claim-only items of a renewal period (replaced by slice 2g)

This part says what slice 2f found and how it was then. Since slice 2g such an item is not made any more, and the tests of the table are gone.

| What | Holds | Test (`RecalculationRenewalGuardTests`) |
|---|---|---|
| It writes no date and no outcome of the period | yes | `AClaimOnlyItem_WritesNoDateAndNoOutcome` |
| It starts no next period | yes | `AClaimOnlyItem_StartsNoNextPeriod` |

**Settled by slice 2g:** no claim-only item is made for a renewal period's Task, so the renewal guard has nothing to decide for one, and no key is held by such a row.

#### Seeds

| Seed (restored byte for byte) | Failed | Tests that failed |
|---|---|---|
| Over `RenewalConcurrencyTests` and `RecalculationRenewalGuardTests` (113 tests) | | |
| No lease at all | 29 | all six new tests of `RenewalConcurrencyTests`, `ACheckPassDuringAnApply`, `AnApplyDuringACheckPass`, and tests of slice 2b |
| A lease another run holds is no reason to wait (the lease is still confirmed before a write) | 1 | `AConfirmationDuringAnUpdate` |
| The lease is not confirmed before a write | 20 | `ACheckPassAndAnOrdinaryRun_WhenTheLeaseEnds`, `AConfirmationDuringAnUpdate`, `AnUpdateDuringAConfirmation`, `TwoEvaluations_UpdateAnItemOnce` and others |
| A held item is planned again whatever its version | 1 | `TwoEvaluations_UpdateAnItemOnce` |
| The same facts are planned again | 4 | `TwoEvaluations_UpdateAnItemOnce` |
| The comparison decides nothing | 10 | `ANewPlanStoppedAfterItsComparison_WritesOnItsRetry` and tests of slice 2b |
| No look for the Task the period has | 1 | `ACheckPassDuringAnApply` |
| A claim-only row holds a date | 2 | `AClaimOnlyItem_WritesNoDateAndNoOutcome` |
| A claim-only row holds a Task type | 2 | `AClaimOnlyItem_StartsNoNextPeriod` |
| Over the two ArchTests classes of this slice | | |
| The confirmation does not take its last step | 1 | `ARenewalWriteIsMadeOnlyWithTheGuardsProof` |
| The create does not take its last step | 1 | the same |
| Another method creates an Event | 1 | the same |
| Another method writes a date | 1 | the same |
| A caller of the apply ignores the retry code | 2 | `EveryCaller_ActsOnTheRetryCode`, and the test that there is no caller |

**Guard lists changed.** `RenewalWriteProofGuardTests`: `AllowedSpenders` has a reason for each of the same four; `TaskWriters` is new, with the entries above; the separate pin of the create inside the executor is gone, because the create's list holds it for the whole assembly. `RecalculationApplyUnreachableGuardTests`: no list changed; the text for the first caller names the retry code. No other guard list changed.

#### Every criterion of the brief

`X` = `RenewalExecutorGuardTests`, `H` = `RenewalHeldItemTests`, `P` = `RenewalCheckPassTests`, `N` = `RenewalConcurrencyTests`, `R` = `RecalculationRenewalGuardTests`, `C` = `ClosureConfirmRenewalTests`, `A` = `HeldChangeAcceptRenewalTests`, `J` = `DoNotRenewExecutionTests`. "Part 1" points to the table "Tests by criterion" above.

| # | Criterion, in short | Test, or why not met |
|---|---|---|
| 1 | The period's Task under an older version, each member | Part 1 |
| 2 | Completed before the grace date, then the completion Action | Part 1 |
| 3 | IP answers settled or open; an open Task stays; the last read fails | Part 1 |
| 4 | A look-alike does not suppress, its id is shown | Part 1 |
| 5 | Another right, period or type does not suppress | Part 1 |
| 6 | Two runs at once; the lease lost; a Task that appears; W3 not busy | Part 1; with a check pass: N `ACheckPassBesideAnOrdinaryRun_GiveOneSetOfTasks`, `ACheckPassAndAnOrdinaryRun_WhenTheLeaseEnds`; two check passes: N `TwoEvaluations_UpdateAnItemOnce` |
| 7 | A check pass with a stranded claim; without `CheckPeriod` as before | P `AStrandedClaim_IsAskedAboutAgain`, `AStrandedClaimOfAnEarlierDelivery_IsAskedAboutAgain`, `AClaimThatIsNotToBeAskedAbout_IsLeft` |
| 8 | The second ask | Part 1; P as in 7 |
| 9 | An old and a new plan, both orders, also past the lease | Part 1; the new plan past its lease: N `ANewPlanStoppedAfterItsComparison_WritesOnItsRetry` |
| 10 | One test per path with changed facts | Part 1 for the evaluation, the re-drive and the second ask; the commit: 30; apply: R `Apply_AfterAFactChanged`; rollback: R `Rollback_AfterAFactChanged`; confirm: C `Changed_IsOutOfDate_OrNoted`; accept: A `Changed_IsOutOfDate_OrNoted`; check pass: H `ASupersededPlan_UpdatesNothing`. A renewal period's Task has no claim-only item (slice 2g) |
| 11 | The Action's type, base date or right changed | Part 1 |
| 12 | No recorded inputs; not computable; no renewal part | Part 1; R `Apply_OfASetWithoutInputs`, `Apply_WhenTheFactsCannotBeRead` |
| 13 | A redelivery after the run's own writes | Part 1; of a check pass: H `ARedelivery_WritesNothingMore` |
| 14 | A stale re-drive gets its other Tasks | Part 1 |
| 15 | W3 paused, both orders, with and without a row | Part 1 |
| 16 | Changed on a delivery that is not the last, and on the last | Part 1 |
| 17 | A Task that changed before the date write goes back through the guard | Part 1; R `Apply_ATaskThatChangesInBetween_GoesBackThroughTheGuard`, `Apply_GoesThroughTheGuard_ForEachDate` |
| 18 | Rollback: restored, or left for each reason | R `Rollback_RestoresTheDates`, `Rollback_AfterAFactChanged`, `Rollback_APersonsDate_IsLeft`, `Rollback_AfterAnotherRun_IsLeft`, `Rollback_OfAnEndedPeriod_IsLeft`, `Rollback_WhileAnotherReleaseIsInForce` |
| 19 | Inactive rows are read like active ones | Part 1; R `Apply_TheStatusSaysWhetherATaskIsOpen`; H `WhateverTheGateIsNow_TheItemStaysHeld` |
| 20 | W3's row state | Part 1 |
| 21 | The state is read before the facts | Part 1; for a Task's version: R `Apply_GoesThroughTheGuard_ForEachDate` |
| 22 | `StandingDecision` null is "not known" | Part 1 |
| 23 | An evaluation (**changed ruling**, slice 2g: not a check pass alone) updates an out-of-date held item; it is confirmed with the new dates, also when another Action's run updated it | H `AnOutOfDateItem_IsUpdatedInPlace`, `AnUpdatedItem_IsConfirmedWithTheNewDates`, `AnItemOfAnotherAction_IsUpdated_AndConfirmed`, `TheWrite_Refuses`; C `PlannedAgainUnderALaterRelease_IsConfirmed`. **Changed ruling:** a second update adds its lines above the first ones, H `ASecondUpdate_KeepsTheEarlierLines` |
| 24 | A held item that does not verify, that a person changed, or that moved | H `AnItemThatIsNotVerified_IsLeft`, `AnItemThatMoved_IsNotUpdated`. **Changed ruling:** an item that a person changed is updated, H `ATouchedItem_IsUpdated_AndKeepsWhatThePersonDid` |
| 25 | An item that is not needed is shown and left | H `AnItemThatIsNotNeeded_IsShown`. **Changed ruling:** `held_item_not_needed` is for a period with an outcome only; without one it is `held_item_not_planned` |
| 26 | Confirm and accept with an old version, or without one; the client | C `AtAnotherVersion_IsRefused_ThenConfirmedWithTheNewOne`, `WithoutAVersion_Is400`, `AnotherHeldItem_IsAsBefore`; A `TheVersion_IsRequired_AndChecked`; `ConfirmClose.test.tsx` |
| 27 | Rollback of a corrected date, or of a set that does not say | R `Rollback_OfACorrectedDate` |
| 28 | The rollback's preview | R `ThePreview_SaysWhatTheRollbackDoes`, `TheRollback_DecidesAgain_AfterThePreview` |
| 29 | Rollback, then a daily check | **Not met here:** the daily check is tasks 405l and 405m. That a later run finds nothing to change: R `Rollback_RestoresTheDates` |
| 30 | An interactive commit of a plan with a renewal part answers 422 | `InteractiveRulesServiceTests.Commit_OfAPlanWithARenewalPart_IsRefused_AndLeavesNothing`, `Commit_OfAStaleRenewalPlan_IsStale`. The earlier criterion, that such a commit goes through when nothing changed, is **withdrawn** (uac-r2, 2026-12-24) |
| 31 | Confirm and accept: changed, unchanged, a read that faults, no recorded inputs, no renewal period | C and A `Changed_IsOutOfDate_OrNoted`; C `NotReadable_Is503_OrNoted`, `AnotherHeldItem_IsAsBefore`; A `NotReadable_IsUnavailable_OrNoted`, `AnotherHeldChange_IsAsBefore` |
| 32 | The proof guard's probes; `ApplyAsync` faults | `RenewalWriteProofGuardTests` (this slice); `RenewalGuardTests.ApplyAsync_FaultsForARenewal` |
| 33 | `CheckPeriod` | P `ACheckPass_IsForOnePeriodOfOneSlot`, `WithoutACheckPeriod_TheWholePlanIsApplied` |
| 34 | Each path to a second Task; a trusted decision record | Part 1's table of paths, and slice 2f for confirm and apply; the paths after a recalculation, without a claim: R `ARenewalTask_GetsNoClaim_AndNoSecondTask`, `AChangedTaskType_IsShown_AndMakesNoSecondTask` (slice 2g); the decision record is handed to 405e |
| 35 | A plan without a renewal period: no extra read, no lease | X `APlanWithNoRenewalPart_IsAsBefore` |
| 36 | Lease or look-up not available on the final delivery | Part 1; H `AFaultInTheStep_WritesNothing`, `AFaultedLastLook_IsRetried` |
| 37 | Every test protects a criterion or a constraint | the tables of each slice |
| 38 | Build, suites, vulnerable packages, publish size | rules part: the runs below. **Open here:** the complete suites, the whole ArchTests, the package scan and the publish size are measured on the finished branch by the coordinator |
| 39 | A retry across a change of the planner's number | J `ABegunRun_IsFinishedOnItsOwnPlan` (an earlier and a later planner, two places to stop) |

Runs as printed: `~Services.Rules|~Api.Rules|~Auth.Rules`: "Passed!  - Failed:     0, Passed:  4761, Skipped:     0, Total:  4761". `Spaarke.Rules.Tests`: "Passed!  - Failed:     0, Passed:  3035, Skipped:     0, Total:  3035". ArchTests, the 55 classes that name the rules engine: "Passed!  - Failed:     0, Passed:   549, Skipped:     0, Total:   549". The complete unit and ArchTests suites were not run here.

### Slice 2g: no claim-only row for a renewal period's Task, a changed Task type, and a waiting item in every evaluation

#### Points 1 to 5: no claim-only row, and a changed Task type

**Changed ruling (uac-r2, 2026-12-24).** "The comparison is needed for claim-only items" is replaced by "no claim-only row for these items". A claim-only row holds the new rule version's key so that the next evaluation makes no second Task. For a renewal period's Task the executor's look-up (`RenewalPeriodTaskGuard.FindAsync`, "G1") does that before every create, under any key, for open, closed, completed and inactive Tasks. A claim that stays after the Task or the waiting item was deleted would keep the period without a Task.

| | Before | Now |
|---|---|---|
| Compute, a renewal Task whose dates stand or that may not move | a claim-only item | counted as unchanged; no item |
| Apply, after a renewal Task's dates were written, held or refused as not open work | a claim for the new version's key | none |
| A change set that holds a claim-only item for a renewal Task, given or stored | valid | not valid: refused whole, nothing is written |
| Apply, rollback and preview of a change set that is not valid | `rules.recalc.invalid`, no text | `rules.recalc.calculate_again`: "This recalculation cannot be used any more, so nothing was changed. Calculate it again." |
| Compute, a renewal Task that names no engine right | unchanged or moved | an error for a person (`ErrorTasks`); nothing is planned for its member |
| Compute, a renewal Task whose Task type is not the plan's | unchanged or moved | an error for a person |
| Executor, the same rule's Task for the member exists with another Task type | a second Task | nothing is created: `NotChosen`, `rules.exec.period_task_other_type`, with that Task's id; the run asks for a review |
| Confirming a held item of such a period | a second Task | 409 `rules.renewal.period_task_exists`, as for the period's Task |
| Claims of all other rules (D7, D9, D10, D12) | as they are | unchanged |

**Which Tasks (one predicate).** `RenewalTaskMember.GuardedTaskPeriodOf(memberKey)`: a period's instruction, due and grace Task and its do-not-pay record. The executor asks it through `PeriodOf(intent)`, together with the event kind Task; the recalculation asks it through `ChangeSetItem.IsGuardedPeriodTask()`. `AnyPeriodOf`, which is wider, is not used for claims. `TheClaimIsLeftOut_ExactlyWhereTheExecutorLooks` runs both sides for twelve member keys and both event kinds and fails when they differ.

**A stored item has no event kind.** Validity is judged by the member key alone, except that an item which moves the base date is a system Action's (a Task's dates are the other two). That is enough: only `CycleScheduleEvaluator` plans these keys, always for a Task, and a member key that a rule's author writes is letters and digits only. If a system Action ever had such a key, compute counts it as an error, so it is shown and never left out silently.

**Decisions for the review**

- The refusal has a code of its own. `rules.recalc.invalid` is also the answer when a change set cannot be stored, and there "calculate it again" would not help.
- Points 3 and 4 hold for renewal Tasks only. A Task of another rule with a changed type or no right is treated as before.
- The other type is asked after "cannot be verified" and before "exists" in the executor's order; when the period also has its Task under the plan's own type, that Task answers.
- The rule key is part of the condition: two rules of one slot may use one member with two Task types, and each has its Task (`TwoRulesOfOneSlot_EachHaveTheirTask`). A row without a type is not a Task and does not count. The case "another Task type" of `AnotherPeriodsTask_DoesNotSuppress` (slice 1) said the opposite and is replaced.
- A confirmation answers with the existing code and text for a Task the period already has. Its extension names that Task.
- `RecalculationApplyUnreachableGuardTests` is unchanged: the apply still has no caller.

**Known limits**

- **A renewal Task with no engine right.** The look-up reads by right and does not find it. The next evaluation of the new version therefore makes the period's Task beside it (`ATaskWithNoRight_IsAnError`). The recalculation shows the Task as an error first; a person puts it right or deletes it.
- **A stored change set that is not valid.** The run id of a recalculation is fixed by the release, so its job stays with `rules.recalc.stored_unreadable`, and the stored row must be removed before the same release can be calculated again. The apply has no caller, so no such row exists outside a test.
- **The way out of a changed Task type** is a person's: keep the Task, or delete it, and the next evaluation makes one of the new type.

**Tests** (`RecalculationRenewalGuardTests` unless named). Each is followed by an ordinary evaluation of the new rule version, and by a check pass where the table says so.

| What | Test |
|---|---|
| Open, moved, completed, closed, inactive: no claim, no second Task, nothing lost; the other rule's claim stays; both switch positions | `ARenewalTask_GetsNoClaim_AndNoSecondTask` |
| Not moved at the write (completed since, or a person's date) | `ATaskNotMovedAtTheWrite_GetsNoClaim` |
| The Task deleted: made again by an ordinary run and by a check pass | `ADeletedTask_IsPlannedAgain` |
| The waiting item deleted: made again by a check pass | `ADeletedWaitingItem_IsPlannedAgain` |
| A fault in the look-up: nothing created, retried | `TheLookUpFaults_NothingIsCreated` |
| No engine right; a changed Task type | `ATaskWithNoRight_IsAnError`, `AChangedTaskType_IsShown_AndMakesNoSecondTask`, `RenewalGuardTests.ATaskOfAnotherType_IsToldApart`, `RunDiagnosticsTests`, `ClosureConfirmRenewalTests.ATaskOfAnotherType_Is409` |
| The one predicate | `TheClaimIsLeftOut_ExactlyWhereTheExecutorLooks` |
| A set with such an item is refused whole | `ASetWithARenewalClaim_IsRefusedWhole` |
| Two rules of one slot | `RenewalExecutorGuardTests.TwoRulesOfOneSlot_EachHaveTheirTask` |

They replace slice 2f's `AClaimOnlyItem_WritesNoDateAndNoOutcome` and `AClaimOnlyItem_StartsNoNextPeriod` (two theories). The renewal claims that `Apply_GoesThroughTheGuard_ForEachDate` and `HeldChangeSettlementTests` expected are gone from them.

**Seeds** (each changed in one place, built, run over the six classes below, seen to fail, and restored byte for byte; 421 tests in each run):

| Seed | Failed | Tests that failed |
|---|---|---|
| S1 compute lists a claim-only item for these Tasks | 12 | `TheClaimIsLeftOut_ExactlyWhereTheExecutorLooks`, `ARenewalTask_GetsNoClaim_AndNoSecondTask` |
| S2 apply claims after them | 13 | the same two, `ADeletedTask_IsPlannedAgain`, `ATaskNotMovedAtTheWrite_GetsNoClaim`, `Apply_GoesThroughTheGuard_ForEachDate` |
| S3 a set that holds such an item is valid | 9 | `TheClaimIsLeftOut_ExactlyWhereTheExecutorLooks`, `ASetWithARenewalClaim_IsRefusedWhole` |
| S4 the recalculation asks `AnyPeriodOf` | 6 | `TheClaimIsLeftOut_ExactlyWhereTheExecutorLooks` (the period itself, another member of it) |
| S5 the shared reading leaves the do-not-pay record out | 2 | the same (the record) |
| S6 the executor reads the member on its own, without the record | 1 | the same (the record) |
| S7 an item that moves the base date is not told apart | 3 | the same (a system Action) |
| S8 a Task with no right is no error | 2 | `ATaskWithNoRight_IsAnError` |
| S9 another Task type is no error | 4 | `AChangedTaskType_IsShown_AndMakesNoSecondTask` |
| S10 the look-up does not name the Task of another type | 10 | `ATaskOfAnotherType_IsToldApart`, `ATaskOfAnotherType_Is409`, `AChangedTaskType_IsShown_AndMakesNoSecondTask` |
| S11 the look-up does not ask the rule key | 5 | `ATaskOfAnotherType_IsToldApart`, `ATaskOfAnotherType_Is409`, `TwoRulesOfOneSlot_EachHaveTheirTask` |
| S12 a row without a Task type counts | 4 | `ATaskOfAnotherType_IsToldApart`, `PlannedAgainUnderALaterRelease_IsConfirmed`, `AHeldItem_IsNotThePeriodsTask` |
| S13 the source Action's right is not asked | 1 | `ATaskOfAnotherType_IsToldApart` |
| S14 the intent key is not asked | 1 | `ATaskOfAnotherType_IsToldApart` |
| S15 the new code asks for no review | 5 | `RunDiagnosticsTests`, `AChangedTaskType_IsShown_AndMakesNoSecondTask` |
| S16 the confirmation does not ask for the other type | 2 | `ATaskOfAnotherType_Is409` |
| S17 the apply answers `rules.recalc.invalid` | 2 | `ApplyAndRollback_RefuseAnInvalidOrTooLargeChangeSet`, `ASetWithARenewalClaim_IsRefusedWhole` |
| S18 a fault of the look-up counts as "none" | 4 | `AFaultedLookUp_CreatesNothing`, `TheLookUpFaults_NothingIsCreated` |
| S19 the executor creates beside a Task of another type | 4 | `AChangedTaskType_IsShown_AndMakesNoSecondTask` |

Classes: `RecalculationRenewalGuardTests`, `RenewalGuardTests`, `RenewalExecutorGuardTests`, `RunDiagnosticsTests`, `ClosureConfirmRenewalTests`, `RecalculationServiceTests`.

Run at the end of points 1 to 5 (`~Services.Rules|~Api.Rules|~Auth.Rules`): `Failed: 0, Passed: 4830, Skipped: 0, Total: 4830`.

#### Point 6: every evaluation treats a waiting item alike

**Changed ruling (uac-r2, 2026-12-24).** "Only a check pass updates a waiting item" is replaced: any engine evaluation of a renewal period treats an open waiting item of the period's Task as a check pass does. An interactive commit writes no renewal part and is not affected.

**One way for both.** The loop over a plan's intents calls `PlanExecutor.HeldItemAsync` for each renewal Task, whatever kind of evaluation it is: the condition on `CheckPeriod` is gone, nothing is copied. The read, the judging, the lease and the single conditional write are those of slice 2e.

| Situation in an ordinary run | Before | Now |
|---|---|---|
| The period's Task waits for a person, planned from other things | the same key: "already applied" with the old dates; another key: a second item or a Task beside it | updated in place, `rules.exec.held_item_updated`; the key stays, no second one |
| It cannot be updated (another rule of the slot, another Task type, its plan is not believed, no room, a later version) | the same | stays and is shown with its code, nothing is created; the period's other Tasks go on |
| It was closed and has the plan's own key | "already applied" | `rules.exec.period_blocked_by_closed_item`, shown |
| It was closed under another key | not looked at | does not hold the run back |
| The items cannot be read | not read | nothing is created; retried, or still owed on the final delivery |
| Its Task is not in the plan, or the period has an outcome | not said | not said: showing these stays with a check pass alone (`ShowItemsNotNeededAsync`) |

**Which items.** Open ones of the Task's member whose rule is of the same slot. A check pass names the slot's rules. An ordinary run takes them from what it recorded about its own plan (`RenewalInputs.Periods`, the same slot and period); without a record only the Task's own rule counts. An item of another slot's rule is not touched.

**An update needs a positive comparison, in both positions of the renewal switch.** The facts read in the update's own pass, under the lease, must equal what this run's plan was made from, so the newer dates stand when an older plan is delivered again.

| The comparison in the update's pass | Switch on | Switch off |
|---|---|---|
| Equal | updated | updated |
| Not equal, or not comparable | the item stays and is shown with the code | the same |
| No recorded inputs | the whole period is withheld with a code before an item is read | the item stays and is shown, `rules.exec.renewal_inputs_unavailable` |
| A read that can be tried again | retried, as before | not retried: the item stays and is shown, `rules.exec.renewal_inputs_unavailable`; the next evaluation looks again |
| There is no open item | as before | the Task is created as before |

The last cell of the fourth row is a decision. While the switch is off the comparison delays nothing anywhere else, so a retry here would be the one exception. The item is not lost: it waits, a person sees the code, and the next evaluation updates it.

**An item of another Action of the same right.** `RunRecorder.ReadPlanOfItemAsync` reads the plan of the run the item names. It believes it only when all of these hold; otherwise the item is left and shown, and a confirmation answers 422 `rules.closure.plan_untrusted` (for the first point its own check of the source Action answers before that, as before):

1. the item is verified, and its own source Action exists and is about the right (read now, `ActionRightOfAsync`; an Action that is gone or has no trusted right is not);
2. the run row is trusted exactly as before (`IsTrustedRunOf`: intact, not marked, and the id is the one of its own Action, right and pass key), and its right is this right;
3. the run's own Action, when it is not the item's, exists and is about the right too;
4. the plan holds the Task of the item's sealed rule, version and member, and the item's key is one of its own source Action (`EngineTaskOrigin.RenewalIntentOf`).

A plan is believed on the run row and these four checks. The Action that the evaluation or the confirmation has already checked is not read a second time.

What reads the item later:

| Reader | What it does now |
|---|---|
| `PlanHeldItemAgainAsync` | is given the item's own source Action and checks it against the row. The key and the source Action are identity stamps and are never written |
| `ClosureService.Confirm` | reads the plan of a renewal period's item through the same method. Every other item, and the block close, are read as before |
| `HeldRenewalItem.AskAsync` | compares what the run recorded with the facts of that run's Action (`HeldItemInputs.ActionId`), because the type and the date recorded are that Action's |
| `BeginConfirmationAsync`, `ConfirmerOfAsync` | the item's own key and source Action, unchanged |
| `RecalculationService`, the block close | read no waiting item; a confirmed Task names its own source Action |

**Undo, rollback and claims.**

| Place | What it does to an item that another run only updated |
|---|---|
| `UndoService.DecideAsync` | lists rows by their source Action, not by run id. Undoing the updating Action does not list the item. The same after a check pass |
| Undoing the Action that made the item | lists it, as it does today for every row that Action made and nobody touched: an engine write is no person's change. This rule is not changed. When another Action's run has updated the item since, the period has no item until the next evaluation makes one. The write of the undo is not built yet; whoever builds it should start an evaluation of the right |
| `RollbackService` | finds rows of a recalculation's run only; an evaluation's run is never one |
| The executor's compensation and `ReleaseClaimAsync` | only for a row this delivery created. A fault later in the plan leaves the update; the retry finds the item as its own |

**Other decisions**

- **Two rules of one slot may use one member.** An item of the other rule is left to that rule's own Task when the plan holds one; else the first evaluation would make one item of the two. When the plan does not hold it, the item is shown and nothing is created. This holds for a check pass too, where the second rule's Task was not made before.
- When the comparison of the first pass already withholds the period (switch on, a superseded plan), the item is not read. The run shows the period's code, without the item's id, as before.
- A standing abandonment counts as an outcome for the item in an ordinary run too (for a plan with alternatives when IP confirmed it: slice 2h): the Task ends with `rules.exec.period_standing_abandoned`. The item itself is then shown by a check pass.
- The guards name one caller, because there is one call: the loop in `ExecuteAsync`, which both kinds of evaluation share. The reason in the list names both.

**Known limits**

- An item whose run's Action was deleted cannot be updated or confirmed. It is shown; deleting it lets the next evaluation make the period's Task again.
- An item of a rule that no longer plans the period is not in an ordinary run's record, so it is not touched and the Task is made beside it. A check pass, which names the slot's rules, shows it.
- Two Actions of one right with different types or dates plan "from other things", so evaluations of the two in turn each write the run id and stamps. The text gets a line only when a date changed. Measured in slice 2h. Changed since by task 405ae.
- Each renewal Task of an ordinary run has one more read of the right's engine rows.

**Texts.** Two texts said "the next check"; both hold for every evaluation now: `rules.exec.held_item_text_full` ends "the item is updated the next time the renewal period is planned", and `rules.exec.period_blocked_by_closed_item` says "it is created again the next time the renewal period is planned". The client's map holds neither.

| Criterion | Test (`RenewalHeldItemTests` unless named) |
|---|---|
| Updated by an ordinary run, in both switch positions | `AnOutOfDateItem_IsUpdatedInPlace` |
| Run A plans, the facts change, run B updates, A is delivered again: B's dates stay | `AnEarlierPlanDeliveredAgain_ChangesNothing` |
| Cannot be compared now; nothing recorded | `WhenNobodyCanCompareNow_TheItemIsNotUpdated`, `ARunWithNoRecordedInputs_UpdatesNothing` |
| Made under Action 1, updated under Action 2, confirmed: the key stays, one Task, the new dates | `AnItemOfAnotherAction_IsUpdated_AndConfirmed`, `AnItemGoesBetweenTwoActions` |
| The trust | `AnItemWhoseActionsAreNotOfItsRight_IsLeft`, `AnActionThatCannotBeRead_IsRetried`, `AnItemThatIsNotTheEnginesToUpdate_IsShown` |
| An ordinary run beside a check pass and beside a confirmation, both orders | `RenewalConcurrencyTests`: `TwoEvaluations_UpdateAnItemOnce`, `AConfirmationDuringAnUpdate`, `AnUpdateDuringAConfirmation` |
| The slot; two rules of one slot | `TheSlot_IsTheOneTheRunRecorded`, `TwoRulesOfOneSlot_HaveAnItemEach` |
| Closed under the own key and under another | `APeriodBlockedByAClosedItem_IsShown_UntilTheItemIsDeleted`, `AClosedItemOfThisRun_IsShown`, `AnItemOfALaterVersion_IsShown_AndClosingItIsNoOutcome` |
| The other Tasks go on; a later fault and the retry | `TheOtherTasksOfThePeriod_GoOn` |
| Undo of the updating run | `UndoingTheRunThatUpdatedTheItem_LeavesTheItem` |
| A read fault; the same facts; whatever the gate | `AFaultedLookUpAlone_MakesNoSecondItem`, `TheSameFactsTwice_WriteOnce`, `WhateverTheGateIsNow_TheItemStaysHeld` |

Tests that said the opposite and are changed: `RenewalExecutorGuardTests.AHeldItem_IsNotThePeriodsTask` (an ordinary run made a Task beside the item), and the case "another source Action" of `AnItemThatIsNotTheEnginesToUpdate_IsShown`. `WhatChangesDuringTheStep_IsHeard` now expects the item to be shown when a fact changes before the update's pass. `OfTwoItems_OneIsUpdated` and `ThePeriodHasItsTask_TheItemIsLeft` make their first state another way, because an ordinary run no longer makes it.

Seeds, one production change each, restored byte for byte. Run over `RenewalHeldItemTests`, `RenewalConcurrencyTests`, `RenewalExecutorGuardTests`, `ClosureConfirmRenewalTests` and `UndoServiceTests` (366 tests).

| Seed | Failed | Tests that failed |
|---|---|---|
| Only a check pass asks for waiting items (the condition of slice 2e is put back) | 54 | the `ordinary: True` cases of nearly every test above, `AHeldItem_IsNotThePeriodsTask`, `TheOtherTasksOfThePeriod_GoOn` |
| The update asks for no positive comparison | 6 | `AnEarlierPlanDeliveredAgain_ChangesNothing`, `ARunWithNoRecordedInputs_UpdatesNothing`, `WhenNobodyCanCompareNow_TheItemIsNotUpdated`, all with the switch off |
| An item that cannot be compared is left but not shown | 7 | the same three, `WhatChangesDuringTheStep_IsHeard` |
| Every recorded rule of the period counts as the slot | 1 | `TheSlot_IsTheOneTheRunRecorded` ("another slot") |
| Only the Task's own rule counts as the slot | 1 | the same ("the same slot") |
| An item of the plan's other rule is not left to its own turn | 2 | `TwoRulesOfOneSlot_HaveAnItemEach` |
| The item's plan is read under the run's own Action, as in slice 2e | 11 | `AnItemOfAnotherAction_IsUpdated_AndConfirmed`, `AnItemGoesBetweenTwoActions`, `UndoingTheRunThatUpdatedTheItem_LeavesTheItem`, `AnItemWhoseActionsAreNotOfItsRight_IsLeft` |
| The Action of the item's run is not checked | 3 | `AnItemWhoseActionsAreNotOfItsRight_IsLeft` ("the run's Action ...") |
| The item's own Action is not checked | 2 | the same ("the item's Action ...") |
| The right of the run row is not asked | 1 | the same ("the item names a run of another right"). The first form of this case made no test fail, because the Action was refused first; the Action is now of the item's right |
| The confirmation believes only a run of the item's own Action | 4 | `AnItemOfAnotherAction_IsUpdated_AndConfirmed` |
| The confirmation compares with the item's own Action | 4 | the same |
| The write names the run's Action | 11 | the same, `AnItemGoesBetweenTwoActions`, `UndoingTheRunThatUpdatedTheItem_LeavesTheItem` and the premises of `AnItemWhoseActionsAreNotOfItsRight_IsLeft` |
| A fault of the look-up counts as "no item" | 4 | `AnActionThatCannotBeRead_IsRetried`, `AFaultedLookUpAlone_MakesNoSecondItem` |
| A closed item with the plan's key is left to the claim | 11 | `APeriodBlockedByAClosedItem_IsShown_UntilTheItemIsDeleted`, `AClosedItemOfThisRun_IsShown`, `AClosedItem_BlocksNothing` |
| No last check before the update | 22 | `TwoEvaluations_UpdateAnItemOnce`, `AConfirmationDuringAnUpdate`, `AnOutOfDateItem_IsUpdatedInPlace`, `ThePeriodHasItsTask_TheItemIsLeft` and others |
| The write is for any version and any run | 7 | `TwoEvaluations_UpdateAnItemOnce`, `AnItemThatMoved_IsNotUpdated`, `TheWrite_IsForWhatWasRead` |
| The undo asks for the rows of the right | 15 | `UndoingTheRunThatUpdatedTheItem_LeavesTheItem`, and `UndoServiceTests` |
| An item that is left stops the run | 15 | `AnItemThatIsNotTheEnginesToUpdate_IsShown`, `AnItemWhoseActionsAreNotOfItsRight_IsLeft`, `TheSlot_IsTheOneTheRunRecorded` |

**Guard lists changed**

| Guard | Change |
|---|---|
| `RenewalWriteProofGuardTests` | new `HeldItemCallers`, by full signature with a reason each: `HeldItemAsync` is called only by `ExecuteAsync`, `UpdateHeldItemAsync` only by `HeldItemAsync`, `ReadPlanOfItemAsync` only by `JudgeAsync` and `ClosureService.ReadStoredPlanAsync`; must-fire controls for each. `TaskWriters` and `AllowedSpenders` hold the same methods |
| `EngineRowSealGuardTests` | `ChangeSetItem.IsGuardedPeriodTask` in `NamesWithoutAsking` (points 1 to 5): it compares a column's name and reads no row |
| `EngineEventWriterCallerGuardTests`, `EngineRightStampGuardTests` | texts only |

New surface: `RunRecorder.ReadPlanOfItemAsync`. Existing: `ReadPlanAsync`, whose reading it shares. It could not be used as it is: it asks for one Action that both the item and the run have. Without it an item that another Action's run updated can be neither updated again nor confirmed.

Runs as printed, with points 1 to 6: `~Services.Rules|~Api.Rules|~Auth.Rules`: "Passed!  - Failed:     0, Passed:  4893, Skipped:     0, Total:  4893". `Spaarke.Rules.Tests`: "Passed!  - Failed:     0, Passed:  3035, Skipped:     0, Total:  3035". ArchTests, the 69 test classes whose files name the rules engine (a wider choice than the 55 of slice 2f): "Passed!  - Failed:     0, Passed:   888, Skipped:     0, Total:   888". An earlier run of six of these classes failed two tests, `EveryMethodThatNamesAStamp_AsksTheCheck` (the new predicate was not listed) and `OnlyTheReviewedTypes_ReadTheRowsRight` (the reader of the stored plan read the item's right a second time; that read is removed). The complete unit and ArchTests suites were not run here.

### Slice 2h: the item's own row, a later version's Task, a standing abandonment, the planner of an item, and the confirmation asking IP

Rulings of uac-r2, 2026-12-24, after the review of slices 2e to 2g.

| Point | Required | Where |
|---|---|---|
| The period's Task, asked for a held item | Every row counts but the item itself, by its id. For a create the rows with the plan's own key are left out, as before. A row with no Task type (another held item, a claim) is never the period's Task | `RenewalPeriodTaskGuard.FindAsync(request, task, heldItem)`; `PlanExecutor.BeforePeriodTaskAsync` and `HeldItemAsync`, `HeldRenewalItem.FindOtherTaskAsync` |
| A recalculation under an earlier version of a rule than the one that made a Task | The Task is an error for a person, `rules.recalc.task_of_later_version`, for every kind of Task: no write, and its intent is not listed as to come. A renewal period's Task has no item and no claim; for any other Task the plan's intent id is claimed (slice 2i). The version is the one the Task's key names, not its stamp | `RecalculationService.ComputeActionAsync` |
| A standing abandonment, for a held item, in the executor | Decided once, from the code of the side `ChooseSideAsync` chose | `PlanExecutor.EndedForHeldItem`, asked by `HeldItemAsync`, by `UpdateHeldItemAsync` in its own pass and in its last steps, and by `ShowItemsNotNeededAsync` |
| The same, when a person confirms the item | IP is asked at that moment, and again before the write | `HeldRenewalItem.AskIpAsync`, `IpRenewalDecisionWriter.ReadPeriodStandingAsync` |
| The planner of a held item | Only a plan of the running planner updates an item; an item of another planner's plan is out of date when a person confirms or accepts it. Switch off: it goes on with the note, like every other comparison there | `UpdateHeldItemAsync`; `HeldRenewalItem.AnswerOf`, the one place for both routes |
| An out-of-date item beside the period's Task | It stays and is shown: `rules.renewal.period_task_exists`, the code a confirmation of it answers; beside a Task that is not verified `rules.renewal.period_task_unproven` | `UpdateHeldItemAsync` |
| The recalculation's error Tasks | Each kind has a code, and one log line names the code and the Tasks' ids. The secure answer is asked first; a secure Task is counted as waiting only and its id is not logged | `RecalculationService.ComputeAsync`, `TaskError` |

**When a standing abandonment is an outcome for a held item (the executor)**

| The choice for the period | For the item |
|---|---|
| IP confirmed it: `rules.exec.period_abandoned`, `period_open_side_kept` | an outcome |
| IP did not confirm it: `period_not_confirmed` | none: an open item is judged and updated like any other, a closed one is shown as what blocks the period |
| Nobody asked: `period_held_by_switch` | none, the same |
| A plan without the two alternatives has no choice | the period's row answers: an outcome, as before |

`AStandingAbandonment_IsAnOutcomeForAHeldItem` of slice 2e is two tests now: `AConfirmedAbandonment_IsAnOutcomeForAHeldItem` and `AnAbandonmentIpDoesNotConfirm_IsNoOutcome`; `AClosedItem_BlocksNothing` keeps the confirmed case, `AClosedItem_BlocksAPeriodIpDoesNotConfirm` has the other.

**Intended:** while the renewal switch is off nobody asks IP during a run, so the executor may update an item whose confirmation then answers "out of date": the confirmation asks IP in both positions of the switch.

#### The confirmation asks IP

`IpRenewalDecisionWriter.ReadPeriodStandingAsync(renewal, right, period)` is a fourth entry of W5 and writes nothing. It judges by the standing entry's own steps in their order: the row and whether it counts, the same right, the right's state and closed reason, the instruction's facts, the derived decision, the period's standing with its record. `JudgedRowAsync` and `JudgedPeriodStandingAsync` are shared by both, and so is the lease (`UnderLeaseAsync`).

| W5 says | The item | Switch on | Switch off |
|---|---|---|---|
| Open, also for the scope Monitor only or Off, a scope that is not known, and a withdrawn instruction | not ended; the comparison of the facts decides | confirmed when nothing else changed | the same |
| Standing abandoned, or settled | out of date | 409 `rules.renewal.item_out_of_date`, nothing written | confirmed with the note |
| Refused: `ip_renewal.not_found`, `ip_renewal.history_unreadable` | cannot be said | 503, nothing written; W5's code only in the log | the note, never a 503 |
| Not available: busy, changed, lease lost, a fault | cannot be said | the same | the same |

- **When it is asked.** The period's row says that it stands abandoned, the item is not the do-not-pay record, and the item's own believed plan carries the two alternatives for its rule and period (`PlanExecutor.CarriesAlternatives`, the executor's own question). And only when everything else is as it was planned: a changed fact, a closed right or another planner answers "out of date" first.
- **The last steps before the write,** in this order: IP again; our own lease is renewed, because IP's answer takes several reads; the period's own row; the write. When that last read says for the first time that the period stands abandoned, IP was not asked in this step: the item is out of date and nothing is written. The person can ask again, and IP is asked then.
- **Lease.** The call takes the right's lease of W3 and W5, another one than the renewal guard's, which the confirmation holds already. One try, busy when it is held, renewed once before the answer, given back in every case.
- **When IP's answer "open" is what decides.** The client's instruction and the scope are inputs of the plan, so when either has changed the item is out of date before IP is asked. IP is asked for a period whose row says abandoned while the instruction is the one the item was planned from: IP answers "open" when its Decision Record is missing or not intact.
- **The answer to the person** is the general text. It names no abandonment and no record.
- **The accept** of a held date knows no plan: what it reads is the change set, with what its renewal parts were made from, and that says nothing about alternatives. So it does not ask IP, no read was added, and a standing abandonment stays an end for it, as before.

**Known limits**

- **The open side kept.** While a held item holds the plan's key of a period that IP confirmed as abandoned, the open side is kept, so no do-not-pay record is made; also after a person closes the item (`AnItemThatHasTheKey_KeepsTheOpenSide`). The item is shown as no longer needed. Deleting it frees the key.
- **IP's answer holds for the moment it was read** and is not stored. The instruction on the right, its parent and its family, and the right's stage are not covered by a lease. A later change is put right by the daily check.
- **`ip_renewal.history_unreadable` does not go away by trying again.** The item stays open and visible. The daily check (405o) must list it with words that say what a person can do.
- **A rule that has no intent in the plan any more** has no version to compare a Task with: its Task is superseded, as before.
- **Two Actions of one right in turn on one item** (`TwoActionsInTurn_UpdateOneItem`). When the two plans give different dates, each evaluation of the other Action updates the item and adds one line of text (about 85 characters), until the description of 2000 characters is full, after 20 to 30 turns; then the item stays and is shown with `rules.exec.held_item_text_full`. When only the types differ, the item is written every turn and gets no text. It happens when two Actions record the same date of the right with different base dates. Not changed here. Ruled and changed since: `task-405ae-held-item-two-actions.md` (the item's own Action plans it again; a plan of another one never writes it).

**Where the owner resolver is registered.** The run recorder needs `IRecordOwnershipResolver`, and the two notice seam fixtures (`NotifyOutcomeSeamTests`, `NoticeGroupSeamTests`) now register it. In production `AddDataverseMetadataServices` does (`MetadataServiceExtensions.AddRecordOwnershipResolver`), called in `Program.cs` without a condition, before `AddRulesModule`. The BFF is the only host that calls `AddRulesModule`; its background jobs run in the same process, so there is no separate jobs host. The resolver stays a required dependency.

**Tests**

| What | Test |
|---|---|
| The item closed, a later version's Task made, the item open again, evaluated and confirmed: one Task; also by another Action's run | `RenewalHeldItemTests.AReopenedItemBesideThePlansOwnTask_IsLeft`, `RenewalGuardTests.ForAHeldItem_OnlyItsOwnRowIsLeftOut` |
| The item beside the Task, open or completed: left and shown | `ThePeriodHasItsTask_TheItemIsLeft` |
| A later version's Task; a Task of the plan's version or before | `RecalculationRenewalGuardTests.ATaskOfALaterVersion_IsAnError`, `ATaskOfThePlansVersionOrEarlier_IsAsBefore` |
| Each error Task's code, the secure one not named | `AnErrorTask_IsNamedInTheLog_UnlessSecure` |
| Another planner's run | `AnotherPlannersRun_UpdatesNothing`; the cases "an earlier planner" and "a later planner" of `ClosureConfirmRenewalTests` and `HeldChangeAcceptRenewalTests` |
| W5's read and its standing entry over the same data give one standing; nothing written, nothing counted, the lease given back, also after a fault and a cancellation | `IpRenewalDecisionWriterTests` (`.StandingRead.cs`) |
| The record missing or not intact (the cases a confirmation meets), Monitor only and the withdrawn instruction (they prove how the answer is read): three ways | `TheRead_AndTheStandingEntry_GiveOneStanding`, `RenewalHeldItemTests.IpSaysOpen_TheItemIsConfirmed` |
| IP confirms; the right lapsed; IP does not answer | `IpSaysEnded_TheItemIsOutOfDate`, `IpDoesNotAnswer_Is503_OrNoted` |
| IP confirms, or cannot answer, between the comparison and the write | `IpIsAskedAgainBeforeTheWrite` |
| The row says it only in the last read | `AbandonedInTheLastRead_IsOutOfDate` |
| IP is not asked when its answer does not matter | `IpIsNotAsked_WhenItsAnswerDoesNotMatter` |

**Seeds.** Each is one production change on the final code, built, run and restored byte for byte, in a copy of the source. Totals: 678 tests for the executor, the confirmation and the accept, 552 for the recalculation, 1055 when the tests of W5 are in.

| Seed | Failed | Tests that failed |
|---|---|---|
| A1 the look-up for a held item leaves out every row with the plan's key | 9 | `AReopenedItemBesideThePlansOwnTask_IsLeft`, `ForAHeldItem_OnlyItsOwnRowIsLeftOut` |
| A2 the update does not name its item | 8 | `AReopenedItemBesideThePlansOwnTask_IsLeft` |
| A3 the confirmation does not name its item | 8 | `AReopenedItemBesideThePlansOwnTask_IsLeft` |
| A4 the look-up beside a closed item does not name it | 0 | none: a key is held by one row at most, so for a closed item that has the plan's own key "by id" and "by key" are the same. The id is given so that there is one rule |
| A5 a create leaves nothing out by key | 9 | `EachMember_IsFoundUnderAnotherVersion`, `ACheckPassAndAnOrdinaryRun_WhenTheLeaseEnds`, `AnItemThatIsNotVerified_IsLeft`, `ARunsOwnWrites_DoNotSupersedeIt` |
| B1 the version of the Task is not asked | 15 | `ATaskOfALaterVersion_IsAnError`, `AnErrorTask_IsNamedInTheLog_UnlessSecure` |
| B2 the Task's stamp is asked, not the version its key names | 5 | `Rollback_AfterAnotherRun_IsLeft`, `ThePreview_SaysWhatTheRollbackDoes`, `ATaskOfThePlansVersionOrEarlier_IsAsBefore` |
| B3 its intent stays to come | 14 | `ATaskOfALaterVersion_IsAnError`, `AnErrorTask_IsNamedInTheLog_UnlessSecure` |
| C1 an abandonment is an outcome whatever the choice was | 14 | `AnAbandonmentIpDoesNotConfirm_IsNoOutcome`, `AClosedItem_BlocksAPeriodIpDoesNotConfirm`, `AnItemOutsideThePlan_WithNoConfirmation_IsShownAsNotUpdated` |
| C2 the confirmed choice is no outcome | 5 | `AConfirmedAbandonment_IsAnOutcomeForAHeldItem`, `AnItemThatHasTheKey_KeepsTheOpenSide`, `AClosedItem_BlocksNothing` |
| C3 the open side kept is no outcome | 4 | `AnItemThatHasTheKey_KeepsTheOpenSide`, `AClosedItem_BlocksNothing`, `AConfirmedAbandonment_IsAnOutcomeForAHeldItem` |
| C4 HeldItemAsync judges without the choice | 4 | `AnItemThatHasTheKey_KeepsTheOpenSide`, `AClosedItem_BlocksNothing`, `AConfirmedAbandonment_IsAnOutcomeForAHeldItem` |
| C5 the update's own pass judges by the row alone | 4 | `AnAbandonmentIpDoesNotConfirm_IsNoOutcome` |
| C6 the last steps before the update judge by the row alone | 5 | `AnAbandonmentIpDoesNotConfirm_IsNoOutcome` |
| C7 what a check pass shows at the end judges without the choice | 1 | `AConfirmedAbandonment_IsAnOutcomeForAHeldItem` |
| C8 what a check pass shows at the end judges by the row alone | 3 | `AnItemOutsideThePlan_WithNoConfirmation_IsShownAsNotUpdated` |
| D1 the update does not ask for the running planner | 6 | `AnotherPlannersRun_UpdatesNothing` |
| D2 the answer about an item does not ask for the running planner | 8 | `ASetThatIsNotTheItems_IsOutOfDate_OrNoted`, `Changed_IsOutOfDate_OrNoted` |
| E1 an item beside the period's Task is not shown | 11 | `AReopenedItemBesideThePlansOwnTask_IsLeft`, `ThePeriodHasItsTask_TheItemIsLeft` |
| E2 an item beside an unverified Task is not shown | 1 | `ThePeriodHasItsTask_TheItemIsLeft` |
| F1 an error Task is not named in the log | 20 | `ATaskOfALaterVersion_IsAnError`, `AnErrorTask_IsNamedInTheLog_UnlessSecure` |
| F2 the log line comes before the secure answer | 5 | `AnErrorTask_IsNamedInTheLog_UnlessSecure` |
| S1 IP is never asked | 20 | `IpDoesNotAnswer_Is503_OrNoted`, `IpSaysOpen_TheItemIsConfirmed`, `IpIsAskedAgainBeforeTheWrite`, `IpSaysEnded_TheItemIsOutOfDate` |
| S2 IP is asked although the plan has no alternatives | 1 | `IpIsNotAsked_WhenItsAnswerDoesNotMatter` |
| S3 IP is asked before the comparison | 1 | `IpIsNotAsked_WhenItsAnswerDoesNotMatter` |
| S4 IP is not asked again before the write | 8 | `IpSaysOpen_TheItemIsConfirmed`, `IpIsAskedAgainBeforeTheWrite` |
| S5 our lease is renewed before IP is asked again | 4 | `IpSaysOpen_TheItemIsConfirmed` |
| S6 a standing abandonment seen only in the last read does not stop the write | 1 | `AbandonedInTheLastRead_IsOutOfDate` |
| S7 no answer from IP counts as open | 10 | `IpDoesNotAnswer_Is503_OrNoted`, `IpIsAskedAgainBeforeTheWrite` |
| S8 a settled period counts as open | 2 | `IpSaysEnded_TheItemIsOutOfDate` |
| S9 a standing abandonment by IP counts as open | 4 | `IpSaysEnded_TheItemIsOutOfDate`, `IpIsAskedAgainBeforeTheWrite` |
| S10 with the switch off, IP's second answer still stops the write | 2 | `IpIsAskedAgainBeforeTheWrite` |
| W1 the read does not compare the period | 1 | `ARowOfAnotherRightOrPeriod_IsChanged` |
| W2 the read does not renew the lease before it answers | 11 | `IpSaysOpen_TheItemIsConfirmed`, `IpDoesNotAnswer_Is503_OrNoted`, `AFault_IsUnavailable_AndTheLeaseIsGivenBack` |
| W3 a row of another right is refused, not changed | 1 | `ARowOfAnotherRightOrPeriod_IsChanged` |
| W4 the standing is read from the row alone | 9 | `AFault_IsUnavailable_AndTheLeaseIsGivenBack`, `TheRead_AndTheStandingEntry_GiveOneStanding`, `IpSaysEnded_TheItemIsOutOfDate`, `IpIsAskedAgainBeforeTheWrite` |
| W5 the lease is not given back | 180 | `TheRead_AndTheStandingEntry_GiveOneStanding`, `ARowTheEntryRefuses_IsRefusedByTheRead`, `NoIntactRecord_IsOpen`, `ARowThatDoesNotCount_IsRefused_ByWhatItIs` and others |
| W6 the right's lapse is not carried to the judgement | 6 | `APaidOrLapsedPeriod_IsDecisionClosed_ForEveryDecision_AndNothingIsWritten`, `AClosedRightWhoseReasonCannotBeRead_IsOpen_AndStillBlocksTheDecision`, `AFinishedPeriod_IsSettled_UnderEveryInstructionAndScope` |

The two seam fixtures: 22 of their tests failed before the resolver was registered, none after.

**Guard lists changed**

| Guard | Change |
|---|---|
| `IpRenewalDecisionWriterCallerGuardTests` | new pin "standing read": `ReadPeriodStandingAsync` has exactly one caller, `HeldRenewalItem.AskIpAsync`, because one method makes both calls of the confirmation; must-fire controls as a call, a lambda and a method group, and a method that only names it does not fire |
| `RulesBackgroundFactCallerTests` | `HeldRenewalItem.AskAsync` has one parameter more, W5's writer; the two callers are the same |
| `EngineRightStampGuardTests`, `RenewalWriteProofGuardTests` | the look-up and the last steps have the held item as a parameter, and the choice where it is asked; the callers are the same. The remarks say that order is tested by the path tests |

New surface (CLAUDE.md section 11). `ReadPeriodStandingAsync`: (1) the standing entry judges the same things. (2) It writes a decision when one is due, so a person's confirmation cannot use it to ask; the judging is shared. (3) Without it a person could not confirm the open side's item of a period whose row says "abandoned" while IP's Decision Record is missing or not intact. No endpoint, registration, package or column was added.

Runs as printed, on the final code: `~Services.Rules|~Api.Rules|~Auth.Rules|~Seam.Rules|~Domain.Rules|~DataMutation.Ip`: "Passed!  - Failed:     0, Passed:  7008, Skipped:     0, Total:  7008". The other namespaces that hold tests naming the rules engine or IP's renewal writers (`DataMutation.Rules`, `Auth.Ip`, `Contract.Api.Ip`, `Mcp.Rules`, `DataMutation.Notifications`, `RecordOwnership`, `Seam.RecordCreation`, `Domain.Ip`, `Shared.Ip`, `Shared.RulesFacts`, and every `IpRenewal` class): "Passed!  - Failed:     0, Passed:  7965, Skipped:     0, Total:  7965"; the two groups overlap. `Spaarke.Rules.Tests`: "Passed!  - Failed:     0, Passed:  3035, Skipped:     0, Total:  3035". ArchTests, the 64 classes whose files name the rules engine or IP's renewals: "Passed!  - Failed:     0, Passed:   776, Skipped:     0, Total:   776". The BFF, the unit tests and the ArchTests build with `-warnaserror` and no warning. The complete unit and ArchTests suites were not run here.

### Slice 2i: one Task for a later version's Task, and an up-to-date item beside the period's Task

After uac-r2's check of slice 2h, 2026-12-24.

| Point | Required | Where |
|---|---|---|
| A Task that a later version of the rule made than the plan's | It stays an error for a person. For a Task that is not a renewal period's, when the plan has an intent for it whose id is not claimed yet, the set also has the claim-only item of D10. The next evaluation of the plan's version makes no second Task, also beside a completed one. No date moves and nothing is written on the Task | `RecalculationService.ComputeActionAsync`: `NeedsClaim` and `ListClaim`, shared with D10 and D12 |
| The same for a renewal period's Task | As in slice 2h: the error, no item, no claim. The executor finds the Task before every create | the same (`RenewalTaskMember.PeriodOf`) |
| A claim that cannot be carried | No item and no second error: the Task has one already | the same |
| A secure Task of this kind, or one under a secure Action | Counted once as waiting, not as an error and an item. It is in no item, no other count, no report and no log line | `ActionDiff.Waits`, asked in both places that count |
| An item that is up to date, or is this run's own, beside the period's Task | The period's Tasks are asked with the item's id, as for an out-of-date item. The Task answers, and a person is shown the item with the code a confirmation of it answers. Without a Task the answer is as before | `PlanExecutor.UpToDateItemAsync`; `EndBesideItem`, shared with `UpdateHeldItemAsync` |

**The outcome of the Task intent beside such an item** is what `EndOf` answers for every period that has its Task:

| The Task beside the item | The intent | The item is shown with |
|---|---|---|
| Open, completed or inactive | `AlreadyApplied`, `rules.exec.period_task_exists`, the Task's id | `rules.renewal.period_task_exists` |
| Of another Task type | `NotChosen`, `rules.exec.period_task_other_type` | `rules.renewal.period_task_exists` |
| Not verified | `NotChosen`, `rules.exec.period_task_unproven` | `rules.renewal.period_task_unproven` |
| The Tasks cannot be read | `Failed`, `rules.exec.period_tasks_unread`: retried; still owed on the final delivery | not shown by this delivery |

**This run's own item** (`HeldItemVerdict.OfThisRun`) meets the same state: between two deliveries of a run a person can close the item, another evaluation makes the period's Task, and the item is opened again. It is treated the same way.

**A rollback of a set with such a claim** leaves the claim as it is, as every claim-only row (D7): `RollbackService` restores changed dates only, lists nothing for a claim-only item, and its preview is the same. Afterwards the plan's version finds the claim and the later version finds the Task's own key, so either evaluation makes no second Task (`ARollback_KeepsTheClaimOfALaterVersionsTask`). `RollbackService` is not changed.

**The confirmation asking IP** (slice 2h). `IpSaysOpen_TheItemIsConfirmed` has the two cases a confirmation meets: the Decision Record is missing, and it is not intact. The withdrawn instruction and the scope Monitor only stay as cases of how the answer "open" is read; the test says so. When our own lease ends before the write, the answer is 503 `rules.closure.unavailable` and nothing is written, in both positions of the renewal switch (`IpDoesNotAnswer_Is503_OrNoted`).

**Decisions**

- "Counted once" is decided by the Task: an item of a Task that is in `ErrorTasks` is not counted as waiting. So it holds for every kind of error.
- A set that is computed again after its claim was written has the error only: the id is claimed. A person still looks.
- The look-up beside an up-to-date item is one more read of the right's engine rows, only when there is such an item.

**Known limit.** A claim-only row stays when its Task is deleted (D7), so the plan's version does not make an ordinary Task again after a person deleted it. The same as for every claim of D10.

**Tests**

| What | Test |
|---|---|
| Compute, apply, the next evaluation of the plan's version, and compute again: one or two dates, no date, completed, not planned; ordinary and renewal; both switch positions | `RecalculationRenewalGuardTests.ATaskOfALaterVersion_IsAnError` |
| Rollback and preview, then an evaluation of each version | `ARollback_KeepsTheClaimOfALaterVersionsTask` |
| A claim that cannot be carried | `ALaterVersionsTask_WhoseClaimCannotBeCarried_IsOneError` |
| Secure Task, secure Action: set, report, apply, preview, rollback, log | `ASecureTaskOfALaterVersion_IsCountedOnce_AsWaiting` |
| The item beside the Task: open, completed, another type, not verified; this run's own or not; an ordinary run or a check pass; the confirmation's code | `RenewalHeldItemTests.AnUpToDateItemBesideThePeriodsTask_IsShown` |
| The Task has the plan's own key | `AReopenedItemBesideThePlansOwnTask_IsLeft` (evaluated with nothing changed, then with another date) |
| A read that faults, and the retry without a Task | `AFaultedLookUpBesideAnUpToDateItem_IsRetried` |
| IP says open; our lease ends | `IpSaysOpen_TheItemIsConfirmed`, `IpDoesNotAnswer_Is503_OrNoted` |

**Seeds.** One production change each on the final code, in a copy of the source, restored byte for byte. `RecalculationRenewalGuardTests`, `RenewalHeldItemTests` and `RecalculationServiceTests`: 498 tests in each run.

| Change | Tests that fail |
|---|---|
| No claim is listed for a Task of a later version | 9: `ATaskOfALaterVersion_IsAnError`, `ARollback_KeepsTheClaimOfALaterVersionsTask` |
| The renewal Task is claimed too (with the check of a claim's values, which refuses it too, taken out) | 28: `ALaterVersionsTask_WhoseClaimCannotBeCarried_IsOneError`, `ATaskOfALaterVersion_IsAnError` and 4 others |
| A claim that is held is listed again | 14: `ATaskOfALaterVersion_IsAnError` and 6 others |
| A claim that cannot be carried is listed | 6: `ALaterVersionsTask_WhoseClaimCannotBeCarried_IsOneError` and 2 others |
| A claim that cannot be carried is a second error | 1: `ALaterVersionsTask_WhoseClaimCannotBeCarried_IsOneError` |
| The claim stands in place of the error | 18: `ATaskOfALaterVersion_IsAnError`, `ALaterVersionsTask_WhoseClaimCannotBeCarried_IsOneError` and 1 other |
| A secure Action: the claim item is counted beside the error | 2: `ASecureTaskOfALaterVersion_IsCountedOnce_AsWaiting` |
| A secure Task: the claim item is counted beside the error | 2: `ASecureTaskOfALaterVersion_IsCountedOnce_AsWaiting` |
| The claim item of a secure Task is listed | 4: `ASecureTaskOfALaterVersion_IsCountedOnce_AsWaiting` and 2 others |
| The apply writes no claim-only row | 32: `ATaskOfALaterVersion_IsAnError`, `ARollback_KeepsTheClaimOfALaterVersionsTask` and 11 others |
| A rollback takes the claim for an item of its own | 4: `ARollback_KeepsTheClaimOfALaterVersionsTask` and 1 other |
| An up-to-date item answers without the look-up | 18: `AReopenedItemBesideThePlansOwnTask_IsLeft`, `AnUpToDateItemBesideThePeriodsTask_IsShown`, `AFaultedLookUpBesideAnUpToDateItem_IsRetried` |
| This run's own item answers without the look-up | 10: `AnUpToDateItemBesideThePeriodsTask_IsShown`, `AFaultedLookUpBesideAnUpToDateItem_IsRetried` |
| The item beside the period's Task is not shown | 23: `AnUpToDateItemBesideThePeriodsTask_IsShown`, `AReopenedItemBesideThePlansOwnTask_IsLeft` and 1 other |
| The item beside an unverified Task is not shown | 5: `AnUpToDateItemBesideThePeriodsTask_IsShown` and 1 other |
| A look-up that faults counts as none | 4: `AFaultedLookUpBesideAnUpToDateItem_IsRetried` |
| The look-up beside an up-to-date item does not name the item | 8: `AReopenedItemBesideThePlansOwnTask_IsLeft` |
| IP confirms an abandonment without its record | 4: `IpSaysOpen_TheItemIsConfirmed` |
| IP takes any record of the right for the decision's | 2: `IpSaysOpen_TheItemIsConfirmed` |
| With the switch off, our own lost lease does not stop the write | 1: `IpDoesNotAnswer_Is503_OrNoted` |
| Our own lost lease does not stop the write, in any position | 1: `IpDoesNotAnswer_Is503_OrNoted` |
| IP's lost lease is read as out of date | 9: `IpDoesNotAnswer_Is503_OrNoted` and 1 other |

With the three production files as they were before this slice, 37 of the 498 fail: 16 `AnUpToDateItemBesideThePeriodsTask_IsShown`, 8 `AReopenedItemBesideThePlansOwnTask_IsLeft`, 6 `ATaskOfALaterVersion_IsAnError`, 4 `AFaultedLookUpBesideAnUpToDateItem_IsRetried`, 3 `ARollback_KeepsTheClaimOfALaterVersionsTask`. The rest of the changed cases state what held already; the seeds above show that they can fail.

No guard list is changed: the new methods write nothing, and the callers of the listed ones are the same. No surface was added: no column, endpoint, registration, package or contract.

Runs as printed, on the final code: `~Services.Rules|~Api.Rules|~Auth.Rules|~Seam.Rules|~Domain.Rules|~DataMutation.Ip|~DataMutation.Rules|~Mcp.Rules`: "Passed!  - Failed:     0, Passed:  7605, Skipped:     0, Total:  7605". ArchTests, the 9 classes that name a changed type: "Passed!  - Failed:     0, Passed:   116, Skipped:     0, Total:   116"; they ran on a build that differs from the final code in one line break of a comment. The BFF, the unit tests and the ArchTests build with `-warnaserror` and no warning. The complete unit and ArchTests suites were not run here.
