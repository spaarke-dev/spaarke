# Task 405k: the pure half of the daily renewal check

Branch `work/spaarke-rules-engine-r1-t405k`. Brief: `tasks/405k-renewal-check-planning-comparison.poml` as of b78e4aa5fd (copied into this branch unchanged). No Dataverse, no clock, no job, no registration, no package.

## What was built

| Part | Where |
|---|---|
| Reason codes | `PlanDiagnosticKind.Abandoned`, `SeriesComplete`, `OutsideRuleRange`, `RuleNotMatched` (`Spaarke.Rules/Plans/OutcomePlan.cs`), emitted by the planner, the evaluator and the rule matcher |
| `ExpectedRenewal.For(ProjectionContext)` | `Spaarke.Rules/Evaluation/Cycles/ExpectedRenewal.cs`: one `ExpectedRenewalResult` per renewal slot, never empty, always with a code |
| `RenewalInputsFingerprint.Compute(RenewalFingerprintInput)` | `Spaarke.Rules/Evaluation/Cycles/RenewalInputsFingerprint.cs` |
| `RenewalComparison.Compare(RenewalComparisonInput, DateTimeOffset now)` | `Sprk.Bff.Api/Services/Rules/Sweeps/RenewalCheck/RenewalComparison.cs` |

## Codes other tasks build on

**What is expected** (`ExpectedRenewalCodes`, with `ExpectedRenewalStatus`):

| Status | Codes |
|---|---|
| `Planned` | `planned` |
| `NothingDue` | `abandoned`, `series_complete`, `outside_rule_range`, `rule_not_matched`, `no_rule`, `not_started`, `scope_off` |
| `CouldNotPlan` | `missing_fact` (with the facts), `first_application_type_not_counted` (task 405al), `scope_not_known`, `hit_policy_conflict`, `content_defect`, `outside_calendar_coverage` |

**Comparison results** (`RenewalCheckCodes`; what to do is `RenewalCheckNext`, which has no "close"):

| Brief | Code | Next |
|---|---|---|
| 1 | `equal` (reason `period_decided` when IP's own row is not payable) | nothing |
| 2 | `start`: no row, or the period was planned again and has no run yet | Start |
| 3 | `run_not_applied`; the reason is the run's refusal code, or `run_not_finished` for a run in progress 90 minutes after its last write | ByRefusalCode (405o's table) |
| 4 | `look_again` | LookAgain |
| 5 | `deleted` (member: `row`, `due`, `grace`, `instruction`, `do-not-pay`) | Show |
| 5, no record of it | `task_missing`: the period's row is open and a Task that should exist is not there (the member; none for a do-not-renew period) | Show, Start |
| 6 | `needs_confirming` (with each Task's outcome in `TaskOutcomes`) | Show |
| 7 | `close_refused_no_row` | Show, Start |
| 8 | `other_due_date` (both dates) | Show |
| 8, the periods | `other_periods_covered` (both last periods): the open row covers more or fewer periods than the rules give now; said instead of `other_due_date`, with the row's dates when they differ too (task 405am, `task-405am-s2b.md`) | Show |
| 9 | `duplicate_task` (open Tasks only) | Show |
| 10 | `row_id_taken` | Show |
| 11 | `look_alike_task` (open Tasks only) | Show |
| 12 | `task_changed_outside` (seal present, does not match; nothing else) | Show |
| 13 | `task_made_before_seal` | Show |
| 14 | `task_has_no_seal` | Show, CountAsFault |
| 15 | `completed_natively` (with `needs_confirming` for a due or grace Task) | Show |
| moved | `period_moved`, on every pass until the period has an outcome, with the period's open Tasks (task 405am); not for a period `period_passed_over` names | Show |
| settled, abandoned or no period, or a right closed or turned off with no period remembered: open Tasks | `open_tasks_left`, by slot and period; not for a period `period_passed_over` or `period_moved` names, which carries them (task 405am) | Show |
| could not plan | `could_not_plan` (reason: an `ExpectedRenewalCodes` code) | Show |
| 16 | `history_unreadable` (the right's, or the parent's where the plan needs it), with the row ids the contract names; the only result for the right | Show |
| 17 | `contradicts_payment` (with `TaskOutcomes`): IP's trusted row is paid and the period's due or grace Task was closed as NotApplicable, Extended, Waived or Abandoned, with none completed; or the row is Abandoned, NotPayable, Cancelled or Lapsed and one was closed as Completed or completed with no engine outcome (null in `TaskOutcomes`) | Show |
| periods with no record that are not the expected one, of a rule that decides its first period by a date (task 405al), also below the last recorded one | `period_passed_over`, one for each run of consecutive periods (`ThroughPeriod`), with their open Tasks and, for a single period, the last day it could be paid, beside the other results or alone (task 405am, `task-405am-s8.md`) | Show |
| two open periods | `two_open_periods`: rows of this application with no outcome or on hold at more than one period; one result for the right with the open rows, beside the others, on every pass, also for a right that is closed or turned off (`right_not_planned` and `open_tasks_left` name Tasks, no result names its open rows) | Show |
| closed or turned off, a period remembered | `right_not_planned` (reason `right_closed` or `scope_off`), once, with the open Tasks; after that `open_tasks_left` | Show |
| none expected, and no open Task | `nothing_due` (reason), or `no_renewal_rule` when no rule covers the right (task 405am) | nothing |

The key is right + slot + period, never the rule. The caller stores `RenewalComparisonOutcome.Remember` only after it has recorded the results; until then "moved", "right not planned" and a person's date come back.

**Active and inactive rows** are passed alike, and no input record has a flag for that state. Open or closed comes from the Task's own status, and an inactive row is never gone or deleted.

**A period stays shown until IP has an outcome for it.** How its Task was closed (whatever the outcome) never settles or hides it: `needs_confirming`, for the expected period and for any other, even while the grace Task is open. A due Task closed as Missed by the sweep, or cancelled and past its due date, leaves the period to its open grace Task. A period passed without an outcome is remembered: `Remember.ExpectedPeriod` is then that earlier period, not today's, so 405l stores the value it is given and needs no extra column. An earlier period that is expected again, or an abandonment, is said once.

**A history that cannot be relied on** (fact contract 1.7.0: the document leaves `renewal`, or `parent.lastPaidPeriod`, out and names it in `unavailableFacts`). The reader passes the row ids the contract names in `UnreadableHistory` or `UnreadableParentHistory` (an empty list when it names none; null when readable). `history_unreadable` is then the only result, whatever is stored, and nothing remembered is forgotten. A closed right and one whose planning is off are not planned, so they do not get it. A `null` history in the document is still "no renewal yet".

**A period planned again** (405s). The reader passes the newest attempt per period in `NewestAttempts` (its Task ids, its run, whether a close of it was refused); empty until 405s connects the seam. That attempt alone judges the period. An earlier open Task is `duplicate_task`; earlier closed Tasks, runs and closures give nothing. The attempt's Action is not passed, because no result depends on it. A read that faults is the caller's "could not check".

**Seals.** The reader passes one of four values: `Verified`, `Mismatch`, `MadeBeforeSeal`, `HasNoSeal`; null means the seal cannot be asked yet, and then the creator check alone decides. Only a verified Task counts. A mismatch is left out and the rest of its period is compared. For the two values with no seal, that code is the only result of the period, until the period has an outcome. In all three cases nothing is started and nothing is called deleted. For a right that is closed or turned off, an open Task with no seal is one of its open Tasks and its seal code is not said; a mismatch keeps its code. **Many "has no seal" results are raised as one alert by the caller, not one Task per row.**

## The fingerprint: signature and what the caller passes

```csharp
public static RenewalFingerprint RenewalInputsFingerprint.Compute(RenewalFingerprintInput input)
// RenewalFingerprint: string? Value (32 lower-case hex digits) or string? NotReadable (the input's name); exactly one is set.
```

| Member of `RenewalFingerprintInput` (all required) | What to pass |
|---|---|
| `string Slot` | the renewal slot (`ExpectedRenewalResult.Slot`) |
| `string ReleaseContentHash` | `sha256:` and 64 digits, of the release the plan is made from |
| `int? Period` | the period the plan was made for, also when today's plan is about another one; null when none is expected |
| `FactSnapshot Facts` | all the right's facts as read now; the function picks |
| `RenewalMilestoneDate? RecordedDate` | (fact, date) when the plan was made from an Action that records the grant or registration date, as the evaluator overlays it; null for the daily check |
| `RenewalPeriodOutcome? PeriodOutcome` | the outcome of the row at `Period`'s own id; null when the read failed or the value is unknown |
| `RenewalHistory? History` | `RenewalHistory.Of(rows)`: every trusted row (`IpRenewalHistory.Trusted`) as `RenewalHistoryEntry(period, lastPeriodCovered, outcome)`, an empty list for no history. `RenewalHistory.Unreadable`: the source says it cannot be relied on; a value of its own, and `PeriodOutcome` is then not read. null: the read failed, so not computed. The function leaves `Period`'s own row out |
| `bool ParentHistoryUnreadable` | true when the source says so of the parent's payment history; it then counts as "unreadable" instead of a missing fact |

`RenewalPeriodOutcome` values the reader must decide, because the outcome column does not say who set it:

- `StandingAbandoned`: IP confirms its own intact standing record under the do-not-renew instruction (W3's `IpRenewalPeriodStanding.StandingAbandoned` states the same thing). Not confirmed: `Abandoned`.
- `PaidOtherChannelAtCreation`: W3 set it when it created the row. A person's: `PaidOtherChannel`.
- `Lapsed`: a value of its own. IP has no outcome option for it today; it is the row's pipeline or the right's closed reason.
- A row this application did not create is `NoOutcome` and is not in `History`.

Counted: slot, release, period, the period's outcome, last recorded, last paid and lowest open period of the **other** periods, and the facts `RenewalInputsFingerprint.Facts` marks as inputs (office, IP type, filing type, **entity size**, lifecycle, stage, grant and registration dates, scope, instruction with its from-period and service start date, the parent's grant date, filing type and last paid period). Entity size is in because the maintenance-fee rules match on it.

**Added by 405n (number of the text 2):** `asset.dates.filing`, `asset.dates.earliestPriority` and `asset.filingType.routeCode`, which rules of the committed full releases count from or match on. A planned rule that reads a fact that is not counted is `could_not_plan` with the reason `rules.exec.renewal_fact_not_counted`, the rule and the fact. A trusted row whose outcome this version does not know is `could_not_plan` with `rules.exec.period_outcome_unknown` or `rules.exec.neighbour_outcome_unknown` and the ids of the rows (`RenewalRowState.Outcome` null). For both, 405l and 405m need nothing more than the result.

Not counted: today's date; the period's own open row; the two outcomes W3 causes on `Period`; and **the next renewal date**, which raising a period sets. That last one holds only while nothing plans from it, and the pinning test fails when a rule or a condition reads it, the parent's included. The plan's own Action (type, base date, right) is **not** in the fingerprint: 405n compares it beside it.

Not computed (`NotReadable` set) is a fault to retry, never "equal" or "changed".

## Consumers of `PlanDiagnosticKind`

| Consumer | Change |
|---|---|
| `OutcomePlan.Validate` | the new kinds need a rule key and name no missing fact |
| `RuleRun.Diagnostics`, `CycleScheduleEvaluator`, `CyclePlanner`, `RuleMatcher`, `HitPolicies` | emit them. `RuleNotMatched` only when an Action triggers cycle rules and none of them applies |
| `IntentText` | a sentence for each, information only |
| `ProjectionRun.Absorb` | skipped like not started, so the timeline is unchanged |
| `RunDiagnostics.SeverityByKind` | Info: never a review item |
| `RuleGoldenSuite` | not "unexpected"; Tasks and renewals are still compared |
| `RulesRunState`, `InteractiveRulesService`, `RulesToolSupport`, `EvaluateActionJobHandler`, `RuleExplainer` | none: they pass on a name or a severity |

**Plans.** The 525 golden plans before and after: 698 intents identical; 61 plans gained diagnostics (`RuleNotMatched` 127, `Abandoned` 6, `SeriesComplete` 3); no other difference.

**Stored plan hash.** `PlanJson.Hash` covers the diagnostics. The checks compare a stored plan with its own stored hash, so none changes its answer. The interactive commit compares a preview with a new evaluation: a preview made before the deployment and committed after it would be asked for again (commit is not available today). A build older than this one cannot read a stored plan that has a new kind.

## Component justification

| New surface | Existing | Extension | Without it |
|---|---|---|---|
| `ExpectedRenewal` | `ProjectionRun` projects 20 years and leaves the open period out | it answers another question; this reuses its context and `Evaluator` | a right with no Action has no expected period |
| `RenewalInputsFingerprint` | none (`PlanJson.Hash` covers a plan, not what it was made from) | no | 405n and 405o cannot tell a stale plan from a current one |
| `RenewalComparison` | none compares a plan with stored rows | no | a missing evaluation looks like "nothing due" |

Placement: the comparison is in the BFF because its reader (405l) and its inputs are the engine's Dataverse code there; the other two are pure and sit with the planner.

## Tests by criterion

| Criterion | Tests |
|---|---|
| First fee or renewal with no Action | `ExpectedRenewalTests.GrantDate_FirstFee`, `RegistrationDate_FirstRenewal`, `History_ChoosesThePeriod`, `Reissue_CountsFromTheOriginal`, `DoNotRenew_BothSides`, `Milestones_AgreeWithTheCatalog` |
| Each reason its own code | `ExpectedRenewalTests.NothingDue_GivesItsCode`, `OutsideRuleRange_GivesItsCode`, `NoRule_GivesItsCode`, `MissingFact_IsNamed`, `InForceWithNoDate_LacksTheDate`, `UnknownCountry_IsNotNoRule`, `DateBeforeTheRuleVersions_KeepsItsReason`, `OtherFailures_GiveTheirCodes`; `CycleScheduleTests.EveryEmptyPlan_GivesItsReason`, `RuleNotMatched_OnlyWhenNoCycleApplies`; `OutcomePlanValidationTests`, `IntentSnapshotTests`, `RunDiagnosticsTests`, `GoldenFactsRunnerTests` |
| Content pairs | `RenewalRulePairTests` (six pairs, eight must-fire changes) |
| The results 1 to 15 | `RenewalComparisonTests.Result1_…` to `Result11_…`, `SealVerified_Counts`, `SealMismatch_ChangedOutside`, `MadeBeforeSeal_OwnCode`, `NoSeal_OwnCode`, `SealNotAvailable_CreatorDecides`, `Seals_AfterTheOutcome`, `Result15_…` |
| Period moved | `PeriodMoved` |
| Open Tasks left, no close | `OpenTasksLeft`, `Codes_AreClosed` |
| History that cannot be relied on | `ExpectedRenewalTests.DocumentWithoutHistory_IsNotNoHistory`, `RenewalInputsFingerprintTests.UnreadableHistory_IsAValueOfItsOwn`, `RenewalComparisonTests.Result16_HistoryUnreadable`, `Result16_ParentHistoryUnreadable` |
| Newest attempt | `NewestAttempt_Decides` |
| Shown until IP has an outcome; contradiction | `OtherOutcomes_DoNotSettle`, `PaidRow_ContradictsTheTask`, `PeriodMoved` |
| Must not fire | `NothingDue`, `SeriesEnded_AfterTheLastTerm`, `OtherWaysOfWorking`, `DoNotRenew_EitherSide`, `DecidedPeriod`, `Result4_RunInProgress`, `CouldNotPlan` |
| Once | `NotPlanned_Once`, `PersonsDate_Once` |
| Fingerprint | `RenewalInputsFingerprintTests`: `FixedInputs_FixedValue`, `TwoDays_Equal`, `EachCountedFact_ChangesIt`, `TheRulingsInputs_AllCount`, `SlotReleaseAndOutcome_ChangeIt`, `OwnEffects_DoNotChangeIt`, `HistoryOfOtherPeriods_Counts`, `RecordedDate_IsOverlaid`, `UnreadableFact_NotComputed`, `OtherInputs_NotComputed` |
| Pinned list | the same class: `EveryFactARuleReads_IsAnInput`, `ARuleThatReadsAnotherFact_IsCaught`, `EveryFactThePlannerReads_IsDecided`, `EveryContractFact_HasADecision`; `IpFactReadModelTests.EveryDocument_…` (the document the BFF builds) |
| Timeline unchanged | `TimelineProjectionTests.DecidedNothing_ProjectsNothing` and the suite as it was |

## Seeded defects

Each was put in, the tests run, and the file restored byte for byte.

| Defect | Tests that fail |
|---|---|
| no reason code for a complete series | 5: `EveryEmptyPlan_GivesItsReason`, `NothingDue_GivesItsCode` (2), two older cycle tests (AC-1, P5) |
| today's date in the fingerprint | 1: `FixedInputs_FixedValue` |
| the next renewal date counted | 5: `OwnEffects_DoNotChangeIt`, `ARuleThatReadsAnotherFact_IsCaught`, `EveryFactThePlannerReads_IsDecided`, `TheRulingsInputs_AllCount`, `FixedInputs_FixedValue` |
| the period's own row counted in the history | 2: `OwnEffects_DoNotChangeIt`, `HistoryOfOtherPeriods_Counts` |
| the standing abandonment counted as a person's | 1: `OwnEffects_DoNotChangeIt` |
| an unreadable history taken as no history | 1: `UnreadableHistory_IsAValueOfItsOwn` (it passed at first; the case with no period was added to the test) |
| comparing on rule key | 2: `Result1_KeyIsNotTheRule`, `Result9_Duplicate` |
| a Task that is not verified counts | 1: `SealMismatch_ChangedOutside` |
| a waived, extended or not applicable Task settles the period | 3: `OtherOutcomes_DoNotSettle` |
| a period passed without an outcome is forgotten | 4: `OtherOutcomes_DoNotSettle` (3), `PeriodMoved` |
| the contradiction is not looked for | 3: `PaidRow_ContradictsTheTask` |
| a closed extra Task is a duplicate | 1: `Result9_Duplicate` |
| a closed look-alike is shown | 1: `Result11_LookAlike` |
| an earlier attempt is judged too | 1: `NewestAttempt_Decides` |

## Checks

| Check | Result |
|---|---|
| Build of the BFF and the CLI, `-warnaserror` | 0 warnings, 0 errors |
| `Spaarke.Rules.Tests` | 2782 passed (before the test updates, 20 tests that expected silence failed on the new reasons) |
| `Spaarke.Rules.Cli.Tests` | 206 passed |
| CLI `golden content/docketing` | 275 evaluations and 250 cases, 0 failed |
| BFF unit tests for Rules and IP, Rules seam and auth tests | 3717 passed |
| ArchTests classes for purity, rules, renewals, engine writers and IP actions | 198 passed; the purity, stage, producer and IP rule-core classes again on the last commit |
| `dotnet format whitespace` | clean |
| `dotnet list package --vulnerable` (BFF, Spaarke.Rules) | none |
| Full ArchTests, publish size | run by the coordinator |

## Known limits

- **Calendar.** The USPTO calendar covers 2015 to 2037, so a period due later gives `outside_calendar_coverage` and is shown as could not plan.
- **Rule window.** In an ordinary run a rule whose version window does not contain the date is `RuleNotMatched` even when a fact is missing too. `ExpectedRenewal` asks again without the window, so the check names the missing fact.
- **A cycle counted from the Action's own date** has no stand-in. No content rule does this, and the pinning test fails if one starts to.
- **A closed or turned-off right** gets only `right_not_planned`, `open_tasks_left`, `task_changed_outside` and `nothing_due`. A look-alike and a closed Task of it are not returned by this function.
- **A period IP decided as not payable** while the planner still expects it is `equal` with reason `period_decided`: the brief's set has no result for it.
- **A cancelled period** has no agreed meaning for the next one. The expected period's own cancelled row is `could_not_plan` with `period_outcome_unknown`; a cancelled period before it that nothing settles is `could_not_plan` with `neighbour_outcome_unknown` and the row's id, beside what else is found.
- **A paid block** is compared with the Tasks of its first period only: a later period it covers has no row of its own, so `contradicts_payment` is not said for it.
- **A payment made in grace.** `contradicts_payment` is not said when another due or grace Task of the period was completed: that one explains the payment.
- **A due Task closed as Missed** gives no result while its grace Task is open: a date that passed is not a person's answer. Once the grace Task is closed too, the period is `needs_confirming`.
- **A row at a period's id that another party created** holds back a start for that period; it is shown.

## After the rebuild on 405c's landing branch (2026-12-22)

- **Contract 1.6.0:** the instruction levels below the first (`renewalInstruction.belowFromPeriod`, two at most) count in the fingerprint now, because IP decides a period by them. The planner reads them with task 405f. The fixed value in the tests changed with it; no fingerprint had been stored, so the format number stays 1. Found by the guard in `IpFactReadModelTests`.
- **An ordinary plan and a finished period (uac-r2):** an ordinary plan creates its Tasks although IP answers Settled. `AnOrdinaryPlan_StillCreatesItsTasks_WhenIpReadsSettled` pins it. The check returns `open_tasks_left` for every open Task of a finished period (`period_passed_over` with the Tasks when no row covers the period, task 405am); 405m shows them, and 405n keeps an executor from adding new ones (row 6f of the switch-on list).

## Fix round 1 (2026-12-23)

rework: fix-round-1 task 405k

Rulings this round follows: the check says "fine" or "nothing due" only when that is what the rows show; people who hold the Delete permission may delete records, Tasks included, so a Task of an open period can be gone.

### Result codes and states

What `RenewalComparison` answers for the expected period N, and for the right:

| State | Code (reason, member) | Next |
|---|---|---|
| Row open or on hold, every Task there, same dates | `equal` | nothing |
| Row decided (paid, abandoned, not payable, lapsed), Tasks closed and not contradicting | `equal` (`period_decided`) | nothing |
| The expected period's row cancelled | `could_not_plan` (`period_outcome_unknown`, the row's id) | Show |
| A cancelled period before the expected one, nothing at or after it settled | `could_not_plan` (`neighbour_outcome_unknown`, the cancelled rows' ids), beside what else is found | Show |
| Row open or on hold, **whatever later period is recorded** | never settled: compared like any open period | as below |
| Row open, a Task gone, and the run recorded it as created | `deleted` (the member), one for each | Show |
| Row open, a Task not there, and no run says it was created | `task_missing` (the member; none for do not renew), one for each | Show, Start |
| Due Task closed or cancelled, and a Task the run created is gone | `needs_confirming` **and** `deleted` (the member) | Show |
| Row gone, the run recorded it | `deleted` (`row`) | Show |
| No row, and no run explains it | `start` | Start |
| Planned again, and the newest attempt has no run and no Task yet | `start` | Start |
| Run refused, skipped, held or stopped | `run_not_applied` (its code, or `run_not_finished`) | by refusal code |
| Run in progress | `look_again` | look again |
| Due or grace Task answered, no outcome in IP | `needs_confirming` | Show |
| Due Task cancelled, grace Task open, due date today or later | `needs_confirming` | Show |
| The same, due date passed | `equal` | nothing |
| Due Task Missed, grace Task open | `equal` | nothing |
| Row paid; Task closed as NotApplicable, Extended, Waived or Abandoned, none completed | `contradicts_payment`, one for the period | Show |
| Row abandoned (either way), not payable, cancelled or lapsed; Task closed as Completed, or completed with no engine outcome | `contradicts_payment`, one for the period (null in `TaskOutcomes` for the second) | Show |
| Row paid; Task completed with no engine outcome | `equal` (`period_decided`): it explains the payment | nothing |
| Settled period (abandoned too) with an open engine Task, with a seal or without | `open_tasks_left`; `period_passed_over` with the Task when no row covers the period and the rule decides its first period by a date (task 405am) | Show |
| Open engine Task with no seal, period not settled | `task_made_before_seal` or `task_has_no_seal`, the only result of the period | Show (the second a fault too) |
| Engine Task with a seal that does not match, any period | `task_changed_outside` | Show |
| Another application's or a person's row at the id, a refused close or not | `row_id_taken` | Show |
| No rule covers the right (no slot), Tasks of any slot open | `open_tasks_left`, by slot and period; `period_moved` with the Tasks for a period that moved (task 405am) | Show |
| No rule covers the right, no open or closed Task to show | `no_renewal_rule` (`no_rule`) since task 405am; `nothing_due` before | nothing |
| Right closed, or scope off whatever facts are missing; a period remembered | `right_not_planned` (`right_closed`, `scope_off`), once, with its open engine Tasks, with a seal or without | Show |
| The same, no period remembered, engine Tasks open, with a seal or without | `open_tasks_left`, by slot and period, on every pass until they are closed | Show |
| The same, no period remembered, no engine Task open | `nothing_due` (`right_closed`, `scope_off`) | nothing |
| The same, an engine Task with a seal that does not match | `task_changed_outside`, beside the code for the other open Tasks and not among them | Show |
| Scope with a code that is not OFF, MONITOR_ONLY or ENGINE_MANAGED | `could_not_plan` (`scope_not_known`) | Show |
| An earlier period is expected again | `period_moved` for the later one, once, with its open Tasks; after that `open_tasks_left` until they are closed | Show |

Codes new in this round: `task_missing` (comparison) and `scope_not_known` (expected period). Changed in meaning: `start` (never for a period whose row is open and that has no newer attempt waiting), `contradicts_payment` (both directions), `needs_confirming` (also an early cancelled due Task), `open_tasks_left` (also Tasks with no seal, and all slots when there is none), `scope_off` (exactly OFF).

### A deleted Task: how it is known

- `RenewalRunState.Created` says what was created. The caller passes what **any** trusted run of the period created, not only the newest one: a later run that found the Task did not create it.
- Without that record the open row still says the period was planned, so the answer is `task_missing` and never `equal`, `needs_confirming` or `start`.
- `task_missing` also starts the period: the Task has the id of its intent, so an evaluation makes it again. `deleted` does not: a person decides.
- With no row, no Task and no run nothing is left to tell the period from one that was never planned: `start`.

### What 405l must pass

- **A run whose Action is gone.** The run row has no lookup to its Action; its id and its payload keep the Action's id, so it stays. Read runs by the recorded run id, or by the Action id that is recorded elsewhere (the intent record, the check's own row), never through the Action row. When a period was seen before and no run can be read, pass what the check's own row recorded ("Task id last seen") as `Created` for that member, so that the answer is `deleted`. A read that faults is "could not check", not a null `Run`.
- **A Task whose link to its Action was cleared.** The comparison reads no link: it uses the reader's `AppCreated`, and for a period planned again `RenewalAttempt.TaskIds`. The intent key is bound to the Action's id, so a reader that takes that id from the link alone reports the living Task as not created here. The answer is then `look_alike_task`, with `deleted`, `task_missing` or `start` for the member. In a period planned again a Task left out of `TaskIds` counts as an earlier attempt's: `duplicate_task`. So the reader takes the Action's id from the trusted run when the link is empty.
- **Tasks of a slot the right's rules no longer cover** while another slot covers it (a corrected type or office): `ExpectedRenewal` names only the slots that cover the right. For each other slot the stored Tasks name, call `Compare` with that slot, `NothingDue` and `no_rule`.
- **Rights without a renewal rule, counted per office (task 405am).** `no_renewal_rule` is given once per right, when no rule covers it. A right whose country has rules but none matches (a German divisional) comes back as `nothing_due` (`rule_not_matched`) per slot: ask `ExpectedRenewal.NoRuleApplies` over all results of the right to count it too. `ExpectedRenewal.FilingTypesWithoutRenewalFee` names the types that can be left out of the count.
  Before `Rules:IpRenewals:Enabled` is switched on, 405l counts by `NoRuleApplies` over all results of a right and leaves out the listed types.

### Fingerprint

The lowest open period of the other rows (no outcome or on hold) counts: the planner plans an open period before a later one, so a plan for N can change when an earlier period closes. The line `history.lowestOpenPeriod` is written only when there is one. No fingerprint is stored anywhere yet; the fixed value in the tests is unchanged, and the format number stays 1.

### Limits

- "The due date has passed" is judged on the UTC date of `now`.
- A period held by `row_id_taken` or `task_changed_outside` does not list its deleted Tasks as well.
- A native completion (no engine outcome) in a period IP records as abandoned, not payable, cancelled or lapsed is a contradiction, because it can mean that the fee was paid (two rulings, below).
- For a closed right, or a scope that is off, only the open Tasks and those with a seal that does not match are said (two rulings, below).

### Tests

| Point | Test | Failed before |
|---|---|---|
| Open Task with no seal, settled period | `OpenTasksLeft_WithNoSeal` | 2 |
| Open row, later period recorded | `OpenRow_IsNeverSettled` | 2 |
| No slot | `NoSlot_ComparesAllSlots`, `NotPlanned_Once` | 2 |
| Scope first; a scope that is not known | `ScopeOff_BeforeAMissingFact`, `UnknownScope_IsNotOff` | 7 and 3 |
| Contradictions | `CompletedTask_ContradictsTheOutcome`, `PaidRow_ContradictsTheTask` (Abandoned) | 5 and 1 |
| Open Task under Abandoned | `OpenTaskUnderAbandoned_IsLeftOpen` | 0: it pins the ruling |
| Lowest open period | `HistoryOfOtherPeriods_Counts` | 1 |
| Cancelled due Task | `Result6_CancelledDueTask` | 1 |
| Task gone or missing | `TaskGoneFromAnOpenPeriod`, `DeletedTask_BesideClosedOnes`, and four tests that name the new code | 5, 1 and 4 |
| Pins | `Result1_KeyIsNotTheRule` (a complete set of another slot), `PeriodMoved` (backward), `Result7_CloseRefused`, `Result11_LookAlike`, `CouldNotPlan_BeforeNothingDue`, `DecidedNothing_ProjectsNothing`, `EveryResult_SaysWhatItIsAbout`, `PlannedPeriod_SaysAllOfItself` | shown by the seeds |

Seeded faults, each in a copy or restored and compared by hash, each with a time limit. The comparison's seeds ran in a small project outside the repository that compiles `RenewalComparison.cs` and its test file; unseeded it passes the same 68 tests.

| Fault | Tests that fail |
|---|---|
| the scope is not read first; not read when the country is not known | 8; 5 |
| a scope that is not known is taken as off | 3 |
| no lowest open period; the highest one; the period's own row counted | 1; 1; 1 |
| the order of could not plan and nothing due, between rules and between milestones | 1; 1 |
| `OutsideRuleRange` reported by the timeline | 1 |
| last term covered, client's deadline, paid elsewhere, or kind not set | 1 each |
| an open Task with no seal is not left over | 2 |
| the history settles an open row | 2 |
| with no slot nothing is compared; a seal code of one slot hides the other slot | 2; 1 |
| paid and closed as Abandoned accepted; Completed under another outcome accepted | 1; 5 |
| an open Task counts as a contradiction | 2 |
| the slot filter is gone | 3 |
| a move back to an earlier period is silent | 1 |
| a cancelled due Task always accepted; never accepted; accepted on its due date | 1; 1; 1 |
| a Task that is gone is hidden by the closed ones | 1 |
| a missing Task of an open row is a start | 8 |
| trust filter of a closed right; a refused close starts over a taken id; the seal of a look-alike is read | 1; 1; 1 |
| a native completion does not explain a payment; paid at creation is not paid | 4; 4 |
| a move without reason and date; results without a member | 2; 7 |

### Checks of this round

| Check | Result |
|---|---|
| Builds of the BFF unit tests, the rules tests, the CLI tests and the ArchTests, `-warnaserror` | 0 warnings, 0 errors |
| New and changed tests on the code before the fix | comparison 23 of 68 failed; expected period 10 and fingerprint 1 failed |
| `Spaarke.Rules.Tests` | 2812 passed |
| `Spaarke.Rules.Cli.Tests` (golden cases and fixtures unmodified) | 206 passed |
| BFF unit tests for Rules and IP | 7829 passed |
| ArchTests classes of the area (purity, rules, renewals, engine writers, IP actions) | 180 passed |
| `dotnet format whitespace` on the changed files | clean |
| Full ArchTests, publish size | run by the coordinator |

## Two rulings after fix round 1 (2026-12-23)

**(a) A native completion under a decided row.** A due or grace Task completed with no engine outcome can mean that the fee was paid. Under a trusted row that says Abandoned (either way), Not payable, Cancelled or Lapsed it is `contradicts_payment`, with null for it in `TaskOutcomes`, and still one result for the period. Under a paid row it explains the payment.

**(c) A right that is closed or whose scope is off.** `right_not_planned` is said once when a period is remembered. With nothing remembered its open engine Tasks are said on every pass as `open_tasks_left`, by slot and period, and `nothing_due` only when there are none. An open Task with no seal counts in both. A Task with a seal that does not match has `task_changed_outside` and is not among them.

No code, setting, column or endpoint is new. The tables above are up to date with both.

| Point | Test |
|---|---|
| (a) each of the five outcomes | `NativeCompletion_ContradictsTheOutcome` |
| (a) paid, no outcome in IP, the instruction Task, a Task that is not trusted | `NativeCompletion_IsNoContradiction` |
| (c) every pass until closed | `NotPlanned_OpenTasksLeft`, `NotPlanned_Once` |
| (c) by slot and period | `NotPlanned_BySlotAndPeriod` |
| (c) no seal, a period remembered and not | `NotPlanned_WithNoSeal` |
| (c) a seal that does not match | `NotPlanned_ChangedOutside` |
| (c) nothing open, look-alikes, another slot | `NotPlanned_NothingLeft` |

Seeded faults, each in a copy outside the repository; unseeded all 86 comparison tests pass.

| Fault | Tests that fail |
|---|---|
| a native completion is not looked for under a decided row; does not explain a payment | 5; 5 |
| the open Tasks of a right that is not planned are not said | 11 |
| a Task with no seal is left out of `open_tasks_left`; of `right_not_planned`; of both | 4; 4; 6 |
| a changed Task is silent; is among the open Tasks; a changed look-alike is said | 2; 5; 2 |
| a look-alike counts as an open Task | 5 |
| the open Tasks are grouped by period only | 3 |
| the remembered period is kept | 1 |
