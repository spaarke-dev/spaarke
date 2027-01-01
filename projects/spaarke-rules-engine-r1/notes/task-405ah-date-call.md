# Task 405ah, slice T: the last day on which a renewal period could be paid

IP asks for this day when a period is about to lapse, and compares it with the end of grace on its own row. `EngineLapseDate.LastPayableDateAsync` gives it, by the rules in force at the call.

## The answer

| Answer | Holds |
|---|---|
| `Known` | the day; whether the rule states what a closed day does to it; release id; rule key, version and content hash |
| `NotKnown` | one code of a closed list; no other value can be made |
| an exception | a read faulted, or a release is in force and cannot be read now: ask again |

| Code (`rules.lapse_date.` +) | When |
|---|---|
| `no_release` | no release is in force |
| `no_rule` | no rule covers the right, or none matches it |
| `more_than_one_rule` | two rules match, in one renewal slot or in two |
| `outside_calendar` | the rule's calendar does not cover a date of the period |
| `facts_incomplete` | a fact is missing or not trusted; the facts are not the IP module's; the right is not found; the facts and the right's rows state different histories; another row has an outcome this build does not know; a European divisional has no filing date to read; a European entry with no priority claimed has no filing date of its PCT application to read |
| `period_not_planned` | the rules plan no such period for the right (scope off, stage, end of the series, an earlier period open or abandoned, a period a reinstatement leaves behind), or one that ends at another period than the row does; also content that cannot be evaluated |
| `period_payable_later` | a European divisional (`EP-PAT-DIV`) whose period has a last day before its own filing date plus six months: the fee may still be payable later than the yearly series says, so a person decides (task 405am, slice S5b). The same for a European entry from a PCT application (`EP-PAT-EPCT`) that claims no priority, whose period has a last day before the PCT filing date plus 31 months, plus six months: that is year 3 (slice S6) |
| `row_not_usable` | no row of the application's own at that id, right and period, or its outcome is one this build does not know |

## How the day is worked out

- `RenewalInputsReader.PlanOwnPeriodAsync` reads the right's rows, its facts and the release in force, all for the call. It hands the period to the planner of every other renewal plan as the right's open one (`ExpectedRenewal`), so a period long past is planned too.
- The row says which period it is and how far it goes. Its outcome is left out of the history, and no date is read from it or from a Task.
- The history of the other rows is counted by IP's own judge, as the comparison of a plan's inputs counts it.
- With grace the day is the last day of grace, else the due date, both as the rule rolls them. "Stated" is true only when the rule's roll names a calendar.
- For a European divisional the day is compared with its own filing date plus six months (Rule 51(3) EPC), the day of the last Task of `EP-PAT-ANNUITY-DIV-PASSED`. The filing date is of the read the period is planned from. The day of the series is taken as its rule gives it, the other one with no move for a closed day, as in that rule. A day before it is `period_payable_later`; on it or later the day is given as for every other right.
- For a European entry from a PCT application that claims no priority the day is compared with the last day for year 3: six months after the last day of the 31 months from the PCT filing date (Rules 159(1)(g) and 51(2) EPC), in two steps, the day of the last Task of `EP-PAT-ANNUITY-PCT-YEAR3` for an entry on the last day of the 31 months. The entry day is not asked. The claim and the filing date are of the read the period is planned from.
- The renewal switch is not asked. Nothing is written. The log holds the right's id, the renewal's id and the code.

## Decisions

- **Two parts.** Nothing under `Services/Rules/Execution` may hold a fact (`ExecutionFactPartyIdGuardTests`), so the reads and the planning are a method of the reader on the evaluation side, and the closed answer is the class IP calls.
- **Every start of a series.** Committed rules also start from the grant and the filing outside the US. Since task 405al `ExpectedRenewal.For` asks for every milestone a series starts from, for the daily check too, so this call uses it and there is one list (`Milestones`).
- **The rule that is named** is the first rule of the slot, also when the period was raised by the slot's next-fee rule. The test over every committed rule shows that both give the same day.
- **An undecided slot goes before a planned one.** With one slot planned and another not decided, nobody can say that only one rule plans the period.
- **Facts and rows that differ** are a doubt and not a fault. They can differ because a row changed between the two reads; the next call then answers.
- **The settings version** is not read: it does not change the rules, and the rule store serves the same index.
- **The caller is a parameter.** The facts of a right are read as a background run, and a user is refused. `RulesBackgroundFactCallerTests` keeps a closed list of who may name that caller; it is unchanged here.

## Two rules for one right

In the full drafts three countries have two renewal rules for one and the same national trademark: CL (C2293, C3638), PH (C1238, C3418) and TZ (C1134, C4007). Their periods are answered `more_than_one_rule`, so a person decides them. Whether each pair should become one rule is a question for the rules administrator.

## When IP's contract is there

IP owns the gateway. In one change:

1. `RulesEngineIpGateway` takes the class, and `IpModule` passes `sp.GetRequiredService<EngineLapseDate>()` beside the entry:

   ```csharp
   public async Task<IpLapseDateAnswer> LastPayableDateAsync(Guid rightId, Guid renewalId, int period, CancellationToken ct) =>
       await _lapseDate.LastPayableDateAsync(rightId, renewalId, period, FactCaller.ForBackgroundRun(), ct).ConfigureAwait(false) switch
       {
           EngineLapseDateAnswer.Known k => new IpLapseDateAnswer.Known(k.Date, k.RollStated, k.ReleaseId, k.RuleKey, k.RuleVersion, k.ContentHash),
           EngineLapseDateAnswer.NotKnown n => new IpLapseDateAnswer.NotKnown(n.Code),
           _ => throw new InvalidOperationException("An answer this build does not know."),
       };
   ```

   The names on IP's side are IP's to choose.
2. The gateway's method is added to `IpLapseDateGuardTests.AnswerCallers`.
3. The gateway's method is added to `RulesBackgroundFactCallerTests.NamedCallers`, a uac-r2 review item; or IP's lapse job names the caller and passes it.
4. `NoEngineGateway` answers NotKnown, and `IpLapseDateGuardTests` gets its test of that default.

## Why the new parts (CLAUDE.md section 11)

- **`EngineLapseDate`.** Existing: the planner and the inputs reader, both used. Extension: neither has an answer for IP, and the reader's facts may not be held on the execution side. Without it: IP has one date and needs two to compare.
- **`PlanOwnPeriodAsync`.** A method of the reader there is, with the same rows, judge, facts and rule store. Without it, a second way to read a plan's inputs would be needed.
- **`Rule`** on the expected renewal. An addition only. Without it the answer could not name the version it was worked out with.
- Placement: the BFF, as a class of the rules module beside the other two entries IP calls. No endpoint, package, column, table or background work.

## Tests

In `EngineLapseDateTests`, unless another class is named. They use the real reader, rule store, planner and committed content over a fake Dataverse store and stated facts.

| Rule | Tests |
|---|---|
| T1 | `TheStoredDate_IsNeverRead`, `AReleaseChangedSincePlanning_GivesTheNewDate`, `APastPeriod_KeepsItsDay` |
| T2 | `ARowOfTwoPeriods_GivesItsOwnFinalDate`, `TheRowsOwnOutcome_IsLeftOut` |
| T3 | `WithGrace_GivesTheLastDayOfGrace`, `WithoutGrace_GivesTheDueDate` |
| T4 | `ACalendarOnTheLastStep_IsStated`, `ModeNone_IsNotStated` |
| T5, T6 | `ADoubt_GivesItsCode`, `EachCode_HasACase` |
| T7 | `AFault_Throws` |
| T8 | `ItWritesNothing`, `ADoubt_GivesItsCode` (the log) |
| T-1 every committed rule | `EveryCommittedRule_GivesThePlannersOwnFinalDate` |
| T-2 | `EachCode_HasACase` |
| T-3 | `WithGrace_GivesTheLastDayOfGrace`, `AReleaseChangedSincePlanning_GivesTheNewDate`, T-1 |
| T-4 | `AFault_Throws` |
| S5b-1 (405am) | `AFeeAlreadyDueAtADivisionalsFiling_HasNoLastDay`, `AnotherFilingType_KeepsItsDay`, `WithoutAFilingDate_ADivisionalHasNoLastDay`, `TheComparedDay_IsTheOneOfTheRulesTask` |
| S6 (405am) | `YearThreeOfAnEntryWithoutPriority_HasNoLastDay`, `AnotherFilingTypeWithoutPriority_KeepsItsDay`, `WithoutAPctFilingDate_AnEntryWithoutPriorityHasNoLastDay`, `TheComparedDayOfYearThree_IsTheOneOfTheRulesTask` |
| T-5 the switch | `ADoubt_GivesItsCode`, `ItWritesNothing` |
| Callers | `IpLapseDateGuardTests`, `OnlyABackgroundRun_IsAnswered` |
| The planner's additions | `ExpectedRenewalTests.AnyStart_PlansEverySeries`, `PlannedPeriod_NamesItsRuleVersion` |

T-1 lists the rules that no start of a series reaches (two drafts, started by other Actions: `no_rule`) and the six rules of the section above, which are also shown alone in a release. A new rule of either kind fails the test until it is listed.

### Seeds

Each seed was put in, the 67 tests of the class were run, and the file was put back with the same sha256.

| Seed | Failed |
|---|---|
| Before: no answer is worked out | 65 |
| T1: the stored end of grace is read | 1 |
| T1: an answer is kept | 1 |
| T2: the row's last period is not compared | 3 |
| T2: the row's own outcome counts in its history | 1 |
| T3: the due date, also with grace | 21 |
| T4: a closed day is always "stated" | 4 |
| T5: an undecided slot beside a planned one is passed over | 1 |
| T5: the first of two rules is taken | 4 |
| T5: the facts and the rows are not compared | 1 |
| T6: outside the calendar has another code | 1 |
| T7: a fault becomes a code | 8 |
| T7: a release that cannot be read counts as none | 1 |
| T8: a call writes | 12 |
| T8: the log holds more than the ids and the code | 35 |
| T-5: the renewal switch is asked | 65 |

## Checks

- Builds with `-warnaserror`: BFF, its unit tests, ArchTests; 0 warnings.
- `Sprk.Bff.Api.Tests`, the Rules and Ip classes: 11,803 passed, 0 failed. `Spaarke.Rules.Tests`: 3,335 passed, 0 failed. ArchTests, all: 4,616 passed, 0 failed.
- Publish size: 46,209,672 bytes (zip, linux-x64), 7,923 more than a fresh publish of the branch's base 5546d40522. 185 files, as before. No package was added; none has a known vulnerability.
- `dotnet format whitespace` over the changed files: clean.
- The other classes of `Sprk.Bff.Api.Tests` and the integration suites belong to the complete run of the branch. Nothing ran against a live environment.
