# Task 405am, slice S2b: the first payment after a late UK grant

Brief: `tasks/405am-annuity-open-cases.poml`. Drafts and engine only: no release was made or changed, no fact was added, and no endpoint, service, registration, package, job, table or column.

## Before and after

| Right (last day to pay, late period ends) | Before | Now |
|---|---|---|
| Counted from 2018-09-20, granted 2024-07-01 | years 5 and 6 on 2024-10-01, 2025-04-30 | years 5 to 7 on 2024-10-31, 2025-04-30 |
| Counted from 2018-09-20, granted 2024-03-12 | years 5 and 6 on 2024-06-12, 2024-12-31 | years 5 and 6 on 2024-06-30, 2024-12-31 |
| Filed 2020-03-15, granted 2024-01-10 | year 5 on 2024-03-31, 2024-09-30 | year 5 on 2024-04-30, 2024-10-31 |
| Granted more than three months before the fourth anniversary | the ordinary last days | the same |
| The UK part of a European patent, and every other rule | - | the same |

## What was built

Two optional members of `accumulatedAtGrant`:

| Member | Meaning |
|---|---|
| `through`: `grant` or `dueDay` | `grant`, also when absent: the terms whose due date is on or before the grant. `dueDay`: the terms whose anniversary is on or before the grant plus `dueOffset`. Both sides are taken before any month-end move |
| `endOfMonth`: true | The payment's due day moves to the last day of its month. The grace end is still the grant plus `dueOffset` plus grace in one step, then the month end where the cycle has `endOfMonth` |

Either one with another mode is RV083. A version that differs in one of them has another cycle date (SA204). A stated `through: grant` is no difference. Without the two members every plan is the same to the byte when nothing recorded, not payable or paid by the parent ends inside the payment. When something does, the years left are planned with the dates of the payment, for every accumulated payment (below).

**The rest of the payment.** What is done (recorded, paid at the parent, not payable, or left behind by a reinstatement) can end inside the payment after the grant. The next plan is then its later terms, with the same due date, late end and trace: with years 5 to 7 together and a record through 6, year 7 on 2024-10-31, late until 2025-04-30.

| State | Plan |
|---|---|
| Nothing done, or done before the payment | the whole payment |
| Done inside it | the terms after what is done, to its last one |
| Done at its end or after it | the next term by itself |
| An open term after what is done | the same rest, with the open term in it |
| An open term that is not after what is done | the whole payment |
| The last recorded term abandoned or not paid | nothing |
| A block of terms (`termsPerBlock`) | always whole: it is one fee |

The member key and the intent ids are those of the first term that is left. The rule of the grant and the rule of a payment have the same cycle and different Actions, so one Action gives one plan. The six UK rules are the only rules in `content/docketing` with `accumulatedAtGrant` (the other file is a schema example). For each of them this plans the rest of the payment where before it was the year after it; no golden case before this changed.

**What a record counts.** `lastRecordedPeriod` is the highest term covered by a row with a recorded outcome; an open row does not count. A row of several terms counts through its last one. `openPeriodNumber` is the first term of the lowest open row. The limit of a reinstatement is the last term its lapsed row covers.

**Planner number 7.** The same inputs can give another plan once a rule has a member. The fingerprint reads no new fact and its text format stays 2, so a value stored by an earlier planner is unchanged; the number beside it tells that another planner made the plan.

**The daily check compares the years of the payment.** A grant date that is corrected by one day can change the years and no due date. Filed 2018-10-15: granted 2024-07-15 gives years 5 to 7, granted 2024-07-14 gives years 5 and 6; both are due 2024-10-31 and late until 2025-04-30. The comparison read the due dates only, so it said `equal`.

| | |
|---|---|
| Code, next step | `other_periods_covered`, Show |
| Said when | The row of the expected period is trusted and open (or on hold), and the last period it covers is not the expected one |
| Expected last period | `ExpectedRenewalResult.ThroughPeriod`; null means that the rules give one period, so the last one is the period itself |
| It carries | `Period`, `StoredThroughPeriod`, `ExpectedThroughPeriod` (both always set), and in `RowIds` the row |
| Due dates differ too | The same result, no `other_due_date`: `StoredDate` and `ExpectedDate` are the row's when they differ, and `RowIds` holds, after the row, each open Task with another due date |
| Text for a person (405m) | "The renewal record covers years 5 to 7. The rules now give years 5 and 6. Please check the record." With another due date as well: "The due date differs too: the record has {stored}, the rules now give {expected}." |

A row with no stated count, or a count below 1, covers one period, as IP counts it. No result for a row that is not trusted, that is settled, or that a reinstatement leaves behind.

## The law

Read on legislation.gov.uk on 2026-12-28.

| Provision | What it gives |
|---|---|
| Patents Rules 2007, rule 37(2) | The first renewal date is the fourth anniversary of the filing date, payable to the end of that month |
| Rule 37(3) | Granted in the three months that end with the fourth anniversary, or later: the first renewal date is the last day of the three months after the grant, payable to the end of that month |
| Rule 38(2), (3)(a) | The next renewal date is the first anniversary after that, payable to the end of its month |
| Patents (Fees) Rules 2007, rule 4(2), (4) | Where rule 37(3) applies the fee is the sum for the last anniversary on or before the first renewal date and all earlier ones |
| Patents Act 1977, section 25(4) | Late payment to the end of the sixth month after the month in which the period ends |

## Choices

1. **`endOfMonth` is a flag, not true or false.** As every other flag of the schema: one meaning has one spelling.
2. **RV083 is a check of the validator alone.** Schema and loader accept the members with every mode, so the two agree on every document. The descriptions in the schema name RV083.
3. **`graceAndWindowFrom: due` counts from the moved due day.** That is what this origin says for every other due date. The UK rules use the default, the anchor.
4. **The three months are counted to the same day number, or to the last day of a shorter month.** Granted on 28 February they end on 28 May. Read as whole calendar months they would end on 31 May. Only an anniversary on 29, 30 or 31 May would then change from a fee of its own to a part of the payment. Its last day to pay is 31 May either way.
5. **An existing golden case was renamed.** Filed 2019-04-20, granted 2024-11-16 was `late-grant-two-years-together` in the file of `GB-PAT-ANNUITY`. The task gives the same facts the key `next-year-inside-the-late-period`. The file of `GB-PAT-ANNUITY-PCT` keeps the old key for its own case.
6. **When the years and the due date differ, the years are said.** Slice S8 gives one statement about one period. The date can agree while the amount does not, so the years are what no other result shows, and the same result has the dates of the row and names the Tasks that have another one. A date a person set on a Task counts as shown only once it was said by itself, with both dates.
7. **New members instead of `ThroughPeriod` on the result.** `ThroughPeriod` says which periods a result is about. Here two last periods stand against each other, as `StoredDate` and `ExpectedDate` do.

## Known limits

- **The years of a settled row are not compared with the rules.** Fewer years than the series has: the missing ones are named already as `period_passed_over`, or are the next expected period. More years: nothing says it. Two things are missing. The series list is empty for the UK rules, because `firstTermOnOrAfter` cannot stand beside `accumulatedAtGrant` (RV080). And no mark tells a row of one payment from a row that was entered for several years of history, which is a right way to record them (`task-405am-s8.md`).
- **A stated count of several years under a rule that plans one year at a time is named too.** The engine never writes one there. The expected period does not say which kind of rule gave it.
- **One period at a time (README, AN-32).** While the payment is open the next year is not planned. It can fall due before the end of the payment's late period, or on the same day. Slice S7 is about this.
- **Only the years after the last recorded one are planned.** With a record of year 6 alone, year 5 is not planned, as in every other series.

## Tests

| What | Where |
|---|---|
| Golden cases of the six rules | `drafts/authored/golden/GB/PAT-ANNUITY`, run by `AuthoredDraftTests` |
| Terms, due day and late end with each member and with both; the same plan without them; the rest of the payment | `CycleScheduleTests` |
| The rest of the payment from both UK rules, as the period the right should have, and in the daily comparison | `ExpectedRenewalTests`, `RenewalComparisonTests` |
| The years of the open row against the expected ones, from both UK rules in both directions, with another due date, and where nothing is said | `RenewalComparisonTests` |
| The last payable day of a row of the rest | `EngineLapseDateTests` |
| RV083 for the three other modes and each member | `ValidatorCases` |
| Schema and loader take the same values; the text round-trips | `RuleSchemaMirrorTests`, `ParametersCycleScheduleTests`, `RuleDocumentModelTests` |
| The cycle date differs with either member | `DeepChecksTests`, `DeepCases` |
| The explained text | `RuleSnapshotTests` |
| The planner number and its plans | `RenewalPlannerPairTests`, fifteen cases more |
| What was stored under planner 6 is another planner's: a plan, a held item, a begun run, a confirmation, a change set | `RenewalGuardTests`, `RenewalHeldItemTests`, `DoNotRenewExecutionTests`, `ClosureConfirmRenewalTests`, `HeldChangeAcceptRenewalTests`, `RecalculationRenewalGuardTests` |
