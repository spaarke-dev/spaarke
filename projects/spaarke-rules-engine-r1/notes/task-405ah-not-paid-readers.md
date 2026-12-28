# Task 405ah, readers: the renewal outcome "Not paid"

Status: built. IP's renewal row gets the outcome "Not paid" (`sprk_iprenewal.sprk_outcome` = 100000006, contract code `NOT_PAID`). This part makes the engine read it. The engine never writes it.

## What it means

Not paid is a final outcome. The period is recorded, and it has no payment. It is not open and not "Not payable". The next period is not planned from it, unless a reinstatement left it behind. In the inputs fingerprint it is a value of its own, never the run's own effect.

## The readers

R = `src/server/api/Sprk.Bff.Api/Services/Rules/`, K = `src/server/shared/Spaarke.Rules/`. "Now": the answer holds in this build. "With IP's lists": the reader asks IP's list of known or recorded outcomes first, so its answer holds once those lists have the value.

| Reader | Answer for Not paid | Test | When |
|---|---|---|---|
| R/Execution/Outcomes/Ip/IpRenewalRowReader.cs:274 `OutcomeOf` | `NotPaid`, whatever the pipeline and the decision say | `IpRenewalRowReaderNotPaidTests.IsTrusted_Settled_NotOpen` | Now |
| same file:303 `StateOf`, :253 `OwnPeriodOf` | finished; the application's own row | same test | Now |
| same file, `ReadAsync` (one row, by IP's own check) | found, with the value | same test, second part | With IP's lists |
| K/Evaluation/Cycles/RenewalInputsFingerprint.cs:475-511 | recorded; not paid, not "Not payable", not open; a value of its own on the period's row | `NotPaidOutcomeTests.NotPaid_HasItsOwnFingerprint`, `NotPaid_StopsTheNextPeriod` | Now |
| K/Evaluation/Cycles/CyclePlanner.cs:452 | the stop after a recorded period with no payment; not at or below the limit of a reinstatement | `NotPaid_StopsTheNextPeriod`, `NotPaid_AtOrBelowTheLimit_DoesNotStop`, three cases of `RenewalPlannerPairTests` | With IP's lists (the facts) |
| K/Evaluation/Cycles/ExpectedRenewal.cs | nothing due, no period, not paid by another channel | the same two tests | With IP's lists (the facts) |
| K/Evaluation/RuleRun.cs:254, K/Explanation/IntentText.cs:255 | the reason says "abandoned or not paid" | `NotPaid_StopsTheNextPeriod` | Now |
| K/Timeline/ProjectionRun.cs (through the planner) | no period projected after it | `NotPaid_StopsTheNextPeriod` | With IP's lists (the facts) |
| R/Evaluation/RenewalInputsReader.cs:447-451, :462 | counted in the history; not an open period left behind | `RenewalGuardTests.ANotPaidNeighbour_CountsAsRecorded`, `RenewalInputsExecutionTests.AnotherPeriodsRow_ThatChanges_SupersedesThePlan` | Now |
| same file:469 `Agrees` | the same last recorded and last paid period as the facts | to add on the joined head (below) | With IP's lists |
| R/Sweeps/RenewalCheck/RenewalComparison.cs:594, :597 | settled, not open: an open Task is left over | `RenewalComparisonNotPaidTests.AnOpenTaskIsLeftOver` | Now |
| same file:717 `Against` | Tasks closed as "Date passed", Abandoned or Not applicable agree; a completed due or grace Task does not | `DatePassedAgrees`, `CompletedDoesNotAgree` | Now |
| R/Execution/Outcomes/Ip/IpRenewalCompletionIntake.cs:422 `OutcomeProblem` | every kind of raise: `rules.ip_completion.period_ended_not_paid`; no Action, no Task closed | `CompletionIntakeNotPaidTests.NoAction_NoTaskClosed` | The function now; the code of a raise with IP's lists |
| same file:442 `BaseDateOf` | no date | `CompletionIntakeNotPaidTests.TheDate_ComesFromANamedOutcome` | Now |
| R/Execution/Outcomes/Ip/RaiseRenewalHandler.cs:219 | not paid by another channel; not raised again | `RaiseRenewalHandlerTests.PaidByAnotherChannel_OnlyWhenIpsRowSaysSo` | Nothing is written now; the code with IP's lists |
| R/Closures/ClosureService.Renewal.cs:82 `StateOf` | ended: a close as Completed is refused, any other goes through | `ClosureServiceNotPaidTests.CompletedIsRefused`, `NotApplicableGoesThrough` | The function and both answers now; the code of the refusal with IP's lists |
| R/Execution/Core/PlanExecutor.cs:686, :809 | settled: no Task is created | `RenewalExecutorGuardTests.AFinishedPeriod_GetsNoTask` | Now |
| R/Execution/Core/PlanExecutor.HeldItem.cs, R/Execution/Core/RenewalRightGuard.cs:229 | the held item is not needed | `RenewalHeldItemTests.AnItemThatIsNotNeeded_IsShown` | Now |
| R/Evaluation/HeldRenewalItem.cs:375 | nothing left to confirm | `ClosureConfirmRenewalTests.PeriodWithAnOutcome_IsRefused_OrTheNoteLasts` | Now |
| R/Recalculation/RenewalTaskWrites.cs | no date of a Task of the period moves back | `RecalculationRenewalGuardTests.Rollback_OfAnEndedPeriod_IsLeft` | Now |
| R/Execution/Outcomes/Fields/AcceptHeldChange.cs:163 | the held change is out of date | `HeldChangeAcceptRenewalTests.Changed_IsOutOfDate_OrNoted` | Now |

Three places of the task's list read no outcome:

- `EngineRenewalTaskConfirmation` answers from the Task and its closure record alone. IP asks it before IP judges the period, so a period that is not paid is IP's to refuse.
- `TimelineMerger` reads Events and the projection, not IP's renewal rows. It has no place for the outcome of a period.
- `IpFactDocument` gives the renewal facts of the contract. The contract has no fact of its own for Not paid.

No reader was added to the list. No client file, saved view or OData filter reads a value of the column.

## The guard

`RenewalOutcomeReadersGuardTests`: each method that answers from the outcome names every value and has no default arm; the two methods that answer from the stored number name every number, and keep one arm for a number they do not know; no other server code names a value; the engine has the number of Not paid only in a comparison or a switch arm. The compiler refuses a switch that leaves a value out (CS8509), so a new value has to be given its place by hand.

## Decisions

- **Planner number 6** (it was 5 until the merge with task 405al, whose planner is number 5). The plans of all earlier cases are the same (their hash without the three new cases is the one of line 4). A held renewal item of an earlier planner is out of date until the next evaluation, as with each new number.
- **One reason for both.** The facts say that a period is recorded and has no payment, not why. So the kind and the code stay `Abandoned`, and the text says "abandoned or not paid", also for an abandoned right. Stored plans keep the text they were made with.
- **The fingerprint's text format stays 2.** The lines of a right with no Not paid period are the same: `ARightWithoutNotPaid_KeepsItsFingerprintInputs` pins both places of each other outcome to the values of the reader before this change.
- **The intake answers `Refused` with a code of its own**, not a new state: a state is part of what IP's gateway maps. It is logged as information, as "never raised" is, because there is nothing to do.
- **`BaseDateOf` keeps one arm for a number it does not know**, because the number comes from a column; that arm gives no date. Before, every other number got the date of the decision.

## On the joined head (IP's lists with the value)

These tests ask `IpFactCodes.IsKnownOutcome` and expect the final answer by themselves. When the lists have the value, replace the condition with the final answer:

- `IpRenewalRowReaderNotPaidTests.IsTrusted_Settled_NotOpen`: `Found`, with the value.
- `CompletionIntakeNotPaidTests.NoAction_NoTaskClosed`: `period_ended_not_paid`.
- `ClosureServiceNotPaidTests`: `RenewalEnded`; the renewal record needs no correction.
- `RaiseRenewalHandlerTests.PaidByAnotherChannel_OnlyWhenIpsRowSaysSo`, "not paid": `not_paid_elsewhere`.

To add there:

- `RenewalInputsReader.Agrees`: a right whose rows are period 1 paid and period 2 Not paid, with the facts IP's document gives for them (last recorded 2, last paid 1), agrees; with last recorded 1 it does not.
- From IP's document to the plan: the same right gives no plan for period 3, and one after a reinstatement with the limit 2.
- `RenewalClosureTests.EndedPeriod_RefusesCompleted` and `IpRenewalCompletionIntakeTests.EachKind_AcceptsItsOutcomes`: the row 100000006.
- The log line of the intake for `period_ended_not_paid` has the level Information.

## Requests to IP

- `IpFactCodes.IsRecordedOutcome` and `IsKnownOutcome` count the value, and the text above the constants says seven values.
- `IpRenewalDecisionRules` (`IsSettled` and the rules for a decision, a close and a correction), `IpRenewalPeriodRules`, `IpRenewalHistory` and `IpRenewalDecisionKey.OutcomeText` name it.
- The label in `Set-IpRenewalSchema.ps1`, `docs/data-model/sprk_iprenewal.md`, and the contract with the code `NOT_PAID`.

## For a release

- Both sides' readers are live on every instance before the first row gets the value: this part and IP's lists. No older build runs afterwards, also not as a rollback.
- The planner number changes with this build (above).

## Seeds

One change at a time in the named file, restored afterwards; the sha256 of each file was the same before and after.

| File | Seed | Failed |
|---|---|---|
| RenewalInputsFingerprint.cs (501 tests) | not recorded 2; paid 2; "Not payable" 2; open 2; the run's own effect 2; planner number 4: 1 | each |
| CyclePlanner.cs (501 tests) | the stop removed 21; the stop without the limit 13 | each |
| RuleRun.cs (501 tests) | the text without "or not paid" 2 | yes |
| IpRenewalRowReader.cs (6,289 tests) | the value not known 8; a lapsed pipeline asked first 1; the state open 8; (1,347 tests) read as an open row with no outcome 8 | each |
| RenewalComparison.cs (6,289 and 1,717 tests) | open 4; agrees with every close 1; read as paid 2 | each |
| IpRenewalCompletionIntake.cs (1,717 tests) | no code of its own 1; the date of the decision 1 | each |
| ClosureService.Renewal.cs (1,717 tests) | not ended 2 | yes |
| Guard (17 tests) | a default arm in the comparison 1; the number in a new choice value 1 | each |

- "The value not known" also breaks the executor, the held item, the rollback, the neighbour and the superseded plan. "Read as an open row" breaks the confirmation and the held change.
- The same tests with IP's two lists holding the value (a local trial, restored, nothing of it committed): 1,717 passed, 0 failed.
- Before the change of the fingerprint, `NotPaid_StopsTheNextPeriod` failed; the values of `ARightWithoutNotPaid_KeepsItsFingerprintInputs` were taken from the reader before the change and passed on both.

## Checks

| Check | Result |
|---|---|
| Builds of the four test projects and the ArchTests, `-warnaserror` | 0 warnings, 0 errors |
| `Spaarke.Rules.Tests` | 3,352 passed |
| `Sprk.Bff.Api.Tests`, classes under Rules and Ip | 10,663 passed |
| `Spaarke.Rules.Cli.Tests` | 233 passed |
| `Spaarke.Rules.Migration.Tests` | 276 passed |
| `Spaarke.ArchTests`, whole | 4,631 passed |
| `dotnet format whitespace --verify-no-changes` on the changed files | clean |
| `dotnet list package --vulnerable --include-transitive` | none; no package changed |
| Publish size (linux-x64, zip) | 46,201,719 bytes before, 46,201,617 after |
| Client tests | not run: no client file changed |

rework: none task 405ah
