# Task 405am, slice S8: one statement about one period, and years without a record as a range

Brief: `tasks/405am-annuity-open-cases.poml`. The slice changes what the daily renewal comparison reports, and nothing else: no plan, plan diagnostic, stored plan, timeline, planner number, fingerprint, rule or golden file. No endpoint, service, registration, package, job, table or column. The comparison has no production caller yet; 405l gives it one.

## Before and after

| Case | Before | Now |
|---|---|---|
| A period that moved, is passed over and holds open Tasks | `open_tasks_left`, `period_passed_over` and `period_moved` | `period_passed_over` with the ids of the open Tasks |
| A period that moved and holds open Tasks | `open_tasks_left` and `period_moved` | `period_moved` with the ids |
| A period with open Tasks alone | `open_tasks_left` with the ids | the same |
| Series from year 5, year 9 expected, no rows | four results, one for each year | one: 5 through 8 |
| The same, a row for year 7 | year 8 | 5 through 6, and 8 with its last payable day |
| A row for year 10, year 11 expected | nothing | 5 through 9 |
| A row for years 5 through 7, year 9 expected | year 8 | the same |
| A complete series of which only the last year has a row | nothing | the years before it, one range |
| A rule without `firstTermOnOrAfter` | nothing | the same, but for the next line |
| A complete series of any rule, with a cancelled row | nothing for its first period | its periods, as a range |

What is remembered for the next pass is the same as before in every case. No period and no Task that one of the three codes named before is left out now, but for the case in choice 1.

## What was built

| Part | Where |
|---|---|
| `ExpectedRenewalResult.SeriesFrom`: the first period of a series whose first period a date decides; null for every other rule and with no planned series | `ExpectedRenewal` |
| `ExpectedRenewalResult.Series`: the periods of that series up to the expected one, or to the last one when it is complete, each with its last payable day. `SeriesFrom` is its first entry | `ExpectedRenewal`, from `CyclePlanner` |
| `RenewalCheckResult.ThroughPeriod`: the last period of a range; null for a single period | `RenewalComparison` |
| One period has at most one of `period_passed_over`, `period_moved` and `open_tasks_left`, in this order | `RenewalComparison.Compare` |

`Series` is one member more than the task names. **Existing:** `PassedOver` holds only the periods after the last recorded one. **Extension:** its meaning is used for reinstated rights and by tests, so it stays. **Without it:** a single year below the last recorded one has no last payable day, and nobody can say where a complete series ends. It reaches `ExpectedRenewal` beside the plan, as `PassedOver` does: an internal member of `OutcomePlan` that is not in its JSON, so the plan's bytes and hash are the same.

## Who read these before

| Reader | Effect |
|---|---|
| `ExpectedRenewalResult.PassedOver` and `Review` | Only the comparison read them in production code. It reads `Series` now. Both members and their content stay |
| `OutcomePlan.PassedOver` | `ExpectedRenewal` and the golden suite of the CLI. Unchanged |
| The diagnostic `RenewalPeriodPassedOver` | Evaluation run, plan text, timeline. Unchanged: still one for each year after the last recorded one |
| The three codes | `RenewalCheckCodes.NextOf` and tests. The set of codes and the next steps are unchanged |

## Choices

1. **A row covers its periods whatever it holds:** open, on hold, paid, abandoned, not payable, cancelled. The other codes speak of such a row. Only a trusted row covers. The number of the last recorded period alone does not: IP takes that number from a row, so the row is there. A row of several periods that is open or cancelled covers the later ones too, as a row of one period always did for its own; they were named before. While a period is still expected, a cancelled row is also told as `could_not_plan`. **When the series is complete a cancelled row covers nothing,** so its periods are named as `period_passed_over`: "cancelled" says neither paid nor decided, and no other code speaks of the row then. This holds for every rule. For one without `firstTermOnOrAfter`, which has no `Series`, only the periods of cancelled rows are named, with no last payable day. `outside_rule_range` is not a complete series: a cancelled row covers its periods there. No rule in `content/` has such a range (`appliesWhenCycleDate`) today. **The first rule that uses it must first treat a cancelled row there the same way.**
2. **A range carries the open Tasks of all its periods,** in the order of the periods. Splitting a range at each year with a Task would give a right without history several results again.
3. **Periods paid together** are one period of the series: named by all its years, with its one last payable day. When a row covers only the first of them, the others are named, because nothing says that they were paid.
4. **"Consecutive" is by number.** A rule whose years have gaps (a table of instalments) would get one result for each. No rule with `firstTermOnOrAfter` has such a table.
5. **A period whose Task has no seal** keeps the code of the seal as its only result, as before, so a range stops there and goes on after it. Once a later period is recorded that code is no longer said, and then the range names the period with its open Tasks.
6. **Another rule covers the cycle date (`outside_rule_range`):** the periods before that date are named, as before. The period at that date is not.
7. **A right with no slot:** `period_moved` carries the open Tasks of the period in all slots, because the result names no slot. When the code of a seal in one slot keeps `period_moved` back, the open Tasks of the other slot are said as `open_tasks_left`.
8. **`needs_confirming`, `completed_natively` and the seal codes** can still stand beside one of the three for the same period. The task limits the three only.

## What 405l must know

- **Conditions before `Rules:IpRenewals:Enabled` is switched on** (agreed with the access review):
  - `ThroughPeriod` is stored, and it is part of what makes a result the same one or a new one.
  - With `LastPayableDay` null, a text never says that the date has passed.
  - `StoredThroughPeriod` and `ExpectedThroughPeriod` of `other_periods_covered` are stored, and they too are part of what makes a result the same one or a new one (`task-405am-s2b.md`).
  - The years of a cancelled row reach a person also when the series is complete. The comparison names them (choice 1); 405l shows that result like the others. It stays until another row covers the years.
- Store `ThroughPeriod` with the result. A result of a range is about all its periods: the key right + slot + period + code is not enough to tell "5 through 8" from "5 through 6". When one year in the middle gets a record, the range becomes two results.
- `RowIds` of `period_passed_over` and `period_moved` are Tasks now; before they were empty. A Task is in one of the three results at most.
- `LastPayableDay` is null for a range, and for a single period when the calendar does not cover the day. Say then that the day is not known here, never that the date passed.
- `period_passed_over` stays until rows cover the years. Recording a later year does not end it. For a right loaded without its history, one row that covers several periods ends the range, or a row for each year.
- `right_not_planned`, `history_unreadable` and `could_not_plan` name no such years: nothing is planned then. The same holds after an abandoned period.
- `period_moved` and `open_tasks_left` can follow each other for one period from one pass to the next: a period that is no longer reached is said once as moved, with its Tasks, and after that its open Tasks until they are closed.

## Condition for a rules release

For the release coordinator. Three things can appear, the first two once a rules release holds the rules that give them: `FirstApplicationTypeNotCounted` (the first application is of a type the rule does not count from), `RenewalPeriodPassedOver` (a year has no record) and `NoRenewalRule` (no renewal rule applies). **Before such a release is taken into use in an environment, the build that runs there must be able to read all three.** That means:

- The BFF there is of a version that knows them. An older one cannot read a stored plan that holds one of the first two; the third is a note of the timeline and a code of the check, never in a plan.
- The timeline widget with their titles is deployed before that BFF, or together with it. `NoRenewalRule` needs no new release: the BFF gives it as soon as it runs (see `task-405am-s4-s3.md`).
- Going back to an older BFF after such a release was in use has the same condition: stored plans may hold the first two.

## Tests

`RenewalComparisonTests` (the tests named 405am) and `ExpectedRenewalTests` (`SeriesFrom_...`).

Expectations that changed:

| Test | Change | Reason |
|---|---|---|
| `PeriodPassedOver_MustNotFire` | "last recorded period 6, and no row for it" gave `equal`; it is now a case of `PeriodPassedOver` that gives `period_passed_over` | S8 names years below the last recorded one that no trusted row covers |
| `PeriodPassedOver` | the three years without a record in the case with no year left are 16, 18 and 20 instead of 19, 20 and 21 | consecutive years are one result now; the case is about the day of each year |

The test helper `PassingOver` now sets `Series` as the engine does.

Results on 2026-12-28, on top of 8d2e69854e: build with `-warnaserror` 0 warnings, 0 errors; Spaarke.Rules.Tests 3637, Spaarke.Rules.Cli.Tests 292, Spaarke.Rules.Migration.Tests 342, BFF tests of Rules and Ip 15298, all passed. With the comparison as it was before, 16 of the 149 tests of `RenewalComparison` fail; with no series from the planner, 7 of the 664 tests of the cycles fail. A temporary test gave the old and the new comparison the same 200,000 made-up inputs: what is remembered and every other code were the same, and no period and no Task was lost but as choice 1 says. It is not in the repository.
