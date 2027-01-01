# Task 405am, slice S6: a PCT entry that claims no priority

Brief: `tasks/405am-annuity-open-cases.poml`. Drafts, the planner's inputs and the answer about the last payable day: no release was made or changed, and no endpoint, service, registration, package, job, table or column.

## Before and after

| Right | Before | Now |
|---|---|---|
| European entry, priority claimed, no priority date recorded | not planned, the date is named | the yearly fees |
| European entry, no priority claimed | not planned, the priority date is named | two Tasks for year 3, and the yearly fees |
| German entry, priority claimed, no priority date recorded | not planned, the date is named | the yearly fees |
| German entry, no priority claimed | not planned, the priority date is named | not planned: no renewal rule applies (README, AN-36) |
| Either office, not known whether priority is claimed | planned when a priority date was recorded | not planned, the fact `asset.priorityClaim.code` is named |

## What was built

**The fact.** `asset.priorityClaim.code` (fact contract 1.14.0) is `CLAIMED`, `NONE` or null. The drafts for a PCT entry in Germany and at the EPO test it where they tested that a priority date is there. Null means that it is not known.

**Planner number 9.** The fact is an input of the fingerprint from planner 9 on and has a line only when it is not null. The text and the value of planners 1 to 8 are unchanged.

**`EP-PAT-ANNUITY-PCT-YEAR3`.** With no priority claimed the 31 months for the entry count from the international filing date and end after the normal due day of year 3. F is the PCT filing date, E the entry day:

| Task | Day |
|---|---|
| `due` | the earlier of E and F + 31 months, never before F + 2 years |
| `late` | six months after the earlier of E and F + 31 months, never before F + 2 years 6 months |

The 31 months and the six months are added in two steps, because the six months count from the day the 31 months end: for an application filed on 29, 30 or 31 July that is the last day of February.

| F | E | `due` | `late` |
|---|---|---|---|
| 2018-09-20 | 2021-04-20 | 2021-04-20 | 2021-10-20 |
| 2018-09-20 | 2020-12-01 | 2020-12-01 | 2021-06-01 |
| 2018-09-20 | 2020-05-01 | 2020-09-20 | 2021-03-20 |
| 2018-07-31 | 2021-03-01 | 2021-02-28 | 2021-08-28 |
| 2021-07-31 | 2024-03-01 | 2024-02-29 | 2024-08-29 |

**The last payable day.** For a European entry with no priority claimed, `EngineLapseDate` answers `period_payable_later` while the last day of the series is before F + 31 months + 6 months. That is so for year 3 only. The entry day is not asked: no fact says whether an entry came with a request for early processing.

## The law

| Provision | What it gives |
|---|---|
| Rule 159(1) EPC | The steps for the entry, within 31 months of the filing date, or of the priority date where priority is claimed |
| Rule 159(1)(g) EPC; Guidelines A-X, 5.2.4 | The renewal fee for year 3 is due on the last day of the 31 months when its normal due day is earlier |
| Rule 51(1) EPC | The normal due day: the last day of the month of the anniversary |
| Rule 51(2) EPC | Payable with an additional fee within six months of the due day |
| PatKostG, sections 3(2) and 7(1) | The German fees and their late period |

## Choices

1. **The days shown are never after the legal ones.** For an entry before the last day of the 31 months the rule shows the entry day, because a request for early processing needs the fee. Where the law gives a later day, the gap AN-37 says so.
2. **The German rules take `CLAIMED` only.** For an entry on or before the last day of the late period of year 3 the day would be that last day, for a later one six months after the entry. A dated Task's formula cannot choose between the two. A rule for year 3 and the yearly rule go together, so neither takes `NONE`. An attorney's answer is needed on the day as well (AN-36).
3. **A missing claim is named by the yearly rule.** A rule of dated Tasks says nothing about an empty fact; the yearly rule is in the same plan and names it.
4. **The Tasks have no renewal period.** As for the fees already due when a European divisional is filed. The yearly series has the record.

## Where a German entry with no priority claimed is seen

The timeline says "No renewal rule found", at the entry and after a recorded year. The daily check counts the right under its office among those without a renewal rule. The plan has the kind `RuleNotMatched`, for information.

## Known limits

The README's rows AN-01, AN-05, AN-06 and AN-33 to AN-37. Two of them matter for a release: the rules wait until a changed statement starts an evaluation (AN-35, task 405g), and the two Tasks stay open when the statement changes or when year 3 is recorded in the series first.

## Tests

| What | Where |
|---|---|
| Golden cases | `drafts/authored/golden`, `EP/PAT-ANNUITY` and `DE/PAT-ANNUITY`, run by `AuthoredDraftTests` |
| The days of year 3 against the rules' own, for every filing day of four years | `AuthoredDraftTests.PctYearThree_IsNeverAfterTheLegalDays` |
| Both rules or neither; beside the series; the claim not known; Germany | `AuthoredDraftTests` |
| The input counts from planner 9; the plans of planners 1 to 8 | `RenewalInputsFingerprintTests`, `RenewalPlannerPairTests` |
| The timeline of a German entry | `TimelineProjectionTests` |
| The last payable day | `EngineLapseDateTests` |
