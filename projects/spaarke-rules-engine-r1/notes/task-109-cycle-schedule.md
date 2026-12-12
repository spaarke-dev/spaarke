# Task 109 — CycleSchedule evaluator: decisions, deviations, owner questions

> Status: implementation complete 2026-12-08, uncommitted (the coordinator commits). Helios-derived semantics are **draft**: every
> reading below that comes from the Helios review, not from a statute or the IP contract, is marked `[Counsel]` or listed as an owner
> question.

## What was built

| File | Role |
|---|---|
| `src/server/shared/Spaarke.Rules/Evaluation/Cycles/CycleSeries.cs` | The projected series: periods (first term .. last term), unrolled due dates, instalment table, count / asset-date stop, accumulated-at-grant and block grouping. Internal; later periods stay projected. |
| `src/server/shared/Spaarke.Rules/Evaluation/Cycles/CyclePlanner.cs` | Facts read (missing / null semantics), period selection from the IP 1.3.0 renewal state, abandon guard, dates (due, grace end, window, instruction deadline) through the date library and the release calendar. |
| `src/server/shared/Spaarke.Rules/Evaluation/Cycles/CycleGoverning.cs` | The `cycleDate` governing date for the matcher: each version's own unrolled due date. |
| `src/server/shared/Spaarke.Rules/Evaluation/RuleTypes/CycleScheduleEvaluator.cs` | Replaces the task 107 stub (same `Trigger` signature): RaiseRenewal, then the instruction, due and grace Tasks. |
| `Evaluation/RuleMatcher.cs` | `cycleDate` versions chosen on their own cycle date (falls back to the Action base date when no version can compute one). |
| `Plans/PlanIntent.cs`, `Plans/OutcomePlan.cs` (narrow) | `RaiseRenewalIntent` + `ThroughPeriodNumber`, `PeriodKind`, `BasisDateKind`, `PaidOtherChannel` (all optional); validation of them. |
| `Explanation/IntentText.cs`, `Explanation/CycleText.cs` (narrow) | RaiseRenewal lines for the new fields; the roll sentence now says the payment opening is not rolled. Three snapshots updated, one added. |
| `content/docketing/schema/examples/rule.valid.cycle-schedule-instalments.json` (+ manifest) | G10 evidence: the maintenance series as an instalment table. |
| `content/docketing/golden/date-edge-cases/case-052.json` (+ README) | G10 golden case: instalment offsets from a month-end base, not from the previous term. |
| `tests/unit/Spaarke.Rules.Tests/Evaluation/Cycles/CycleScheduleTests.cs` | 50 tests: the 14 parameters, US utility, US trademark, RaiseRenewal shape, renewal state, re-entry, negatives. |
| `GoldenFactsRunnerTests.cs`, `EvaluatorContractTests.cs` | The 2 CycleSchedule drafts run over every golden fixture; the AC-7 stub row removed. |

## Decisions and deviations

1. **No month-end drift (AC-5).** Term k is `base + firstPeriod + (k-1) × period`, applied from the base in one `plus`. This equals "previous unrolled due date + period" (FR-04, case-044) whenever no month clamps, and differs only when it would drift (31 Aug + P6M = 28 Feb; chaining gives 28 Aug, the base gives 31 Aug). Rolled dates never feed a later period. The schema's `period` description ("the previous period's UNROLLED due date plus this period") reads as chaining; the code follows the no-drift acceptance criterion. Owner question Q-109-1.
2. **The payment window opening is not rolled.** Golden case-028 (`window-opens-3y`) and case-029 roll it `none`: an earliest payable date is not a deadline. The 102 parameter text said every cycle date rolls; `CycleText` now says so explicitly.
3. **Grace end and instruction deadline are rolled**; the grace end counts from the UNROLLED due date (case-028 `grace-ends-4y`). With `endOfMonth` the grace end and window move to the month end like the due date `[Counsel]` (Helios 5.4).
4. **Which period** (contract 1.3.0 §2.4/§3.4): an open period is planned again (recalculation; W3 refuses N+1); otherwise the first period after `max(renewal.lastRecordedPeriod, parent.lastPaidPeriod)` (14a); with no renewal history the first period whose rolled final day (grace end, else due) is on or after the as-of date.
5. **Never after an abandon** (IP gap G-2, §3.4 step 7): nothing is planned when the Action is about an Abandoned outcome, or `lastRecordedPeriod > lastPaidPeriod` (or paid null). The lifecycle is never read: abandon-then-IN_FORCE raises nothing (tested directly and through `CompletionActions.Reenter`).
6. **Renewal state absent ≠ no history.** The golden fixtures are still contract 1.2.0 (no `renewal` key): the three state facts are reported missing. `renewal: null` (no renewal row) is "no history". Same for `parent`.
7. **`cycleDate` governing** is each version's own unrolled due date; the matcher keeps a version only when that date is in its effective window. When a version cannot compute one (missing fact, defect) the matcher falls back to the Action base date and the evaluator reports the reason.
8. **RaiseRenewal** (W3 engine fields): `PeriodNumber` = first term, `ThroughPeriodNumber` for blocks and accumulated terms, `DueDate`/`GraceEnd`/`InstructionDeadline` rolled, `NextRenewalDate` = this period's rolled due date (Helios 5.1, fixture `nextRenewalDate` = expiry), `BasisDateKind` from the base fact. Member keys `period:{N}`, Tasks `period:{N}/{instruction|due|grace}`; `BlockId` null.
9. **Grace as a tier** creates a second Task of the due Task type (the schema names no grace Task type; W3 `tasks` lists instruction and due only). Q-109-7.
10. **Standing instruction** (contract 1.2.0): `PAY_AUTO`, `DO_NOT_RENEW`, `PAID_OTHER_CHANNEL` from `fromPeriod` on create no instruction Task; the deadline is still on RaiseRenewal.
11. **14b paid by another channel**: a period due (computed) before `renewalInstruction.serviceStartDate` is raised with `PaidOtherChannel = true` and no Task.
12. **Decided "nothing"** (stage not listed, abandoned, series complete, `appliesWhenCycleDate` out of range) gives no intent and no diagnostic: the diagnostic kinds are a closed set and none means "decided, nothing to do".
13. **Not evaluated in R1, reported as content defects, never guessed**: granularity `designItem`/`class` (Q-109-6), accumulated modes other than `toGrantDate` (Q-109-3), first term number 0 (W3 periods start at 1).
14. **Instalment table (G10)**: term 1 from `firstPeriod`, then the table's terms, each offset from the base; a table row repeating the first term with the same offset is ignored; terms must increase.

## Golden results

- **US utility patent (case-028)**: grant 2023-08-15 → period 1 due 2027-02-15 rolled 2027-02-16 (Washington's Birthday), grace 2027-08-15 → 2027-08-16, window 2026-08-15 (not rolled); grant 2020-02-18 (period 1 recorded) → period 2 due 2027-08-18, grace 2028-02-18; grant 2016-02-16 (2 recorded) → period 3 due 2027-08-16, grace 2028-02-16. The instalment example gives the same dates.
- **US trademark (case-029)**: registered 2021-05-04 → S8/S15 window 2026-05-04, deadline 2027-05-04, grace 2027-11-04; S8/S9 renewal 2031-05-04 → 2031-05-05. Golden fixture `renewal-due-trademark-us` + `renewal: null` → period 1 due 2027-02-14 → 2027-02-16, grace 2027-08-14 → 2027-08-16.
- **case-052** (new): base 2026-08-31 → term 1 2027-02-28 → 2027-03-01, term 2 2028-02-29, term 3 2029-08-31. `validate_corpus.py`: `cases=52 variants=90 active=41 reserved=6 unconfirmed=5 phase3=4 calendars=7 errors=0`.
- **Golden fact runner, CycleSchedule drafts × 11 fixtures**: out of scope everywhere except `renewal-due-trademark-us` (S8/S9: MissingFact on the three `renewal.*` facts, fixture is 1.2.0) and `trademark-us-application` (S8/S9: MissingFact on `asset.dates.registration` and the `renewal.*` facts). `US-TM-MADRID-S71` matches no fixture (no US Madrid designation fixture).
- **Re-entry (task 108)**: a completed TM.RENEWAL re-enters as `US.TM.RENEWAL.FILED`; the expiry write gives 2037-02-14 and a cycle triggered by that Action raises period 2 computed on the same date, due 2037-02-17 (Saturday, then Washington's Birthday).

## Red → green

The task 107 stub (`git show 7a2b1fdf98:…/CycleScheduleEvaluator.cs`) copied back: 44 of the then 65 cycle + golden-runner tests failed (NotImplementedException); restored: all pass. Full suite after all hand-offs: Spaarke.Rules.Tests 1974 passed / 0 failed; RulesPurity 13/13; `dotnet build src/server/shared/Spaarke.Rules` 0 warnings, 0 errors.

## Owner / counsel questions

| Id | Question |
|---|---|
| Q-109-1 | FR-04 and the schema say "next period from the previous UNROLLED date"; AC-5 says a month-end anchor must not drift. The code counts every term from the base (identical except where chaining drifts). Confirm, and amend the schema description. |
| Q-109-2 | Should the instruction deadline roll (implemented: yes, with the cycle's roll), and should the window opening never roll (implemented: never, per case-028/029)? `[Counsel]` |
| Q-109-3 | `accumulatedAtGrant` modes `grantDateOnly`, `byTerms`, `yearBeforeGrant`: no defined meaning; reported as content defects. Only `toGrantDate` (terms due on or before grant payable at grant + `dueOffset`) is evaluated. |
| Q-109-4 | W3 has no field for a period that pays several terms (blocks, accumulated); the plan carries `ThroughPeriodNumber` for task 405 to map or refuse. |
| Q-109-5 | `nextRenewalDate`: this period's rolled due date (Helios 5.1, fixture) vs "the due date after this period" (106 doc). Implemented: this period's. |
| Q-109-6 | Series per design item or per class: the facts carry renewal state per right only. Not evaluated (content defect). |
| Q-109-7 | Grace as its own tier: which Task type? Implemented: the due Task type. W3 `tasks` lists instruction and due only. |
| Q-109-8 | `basisDateKind` for an `actionBaseDate` base (Madrid S71): null today; is `IR_DATE` intended? |
| Q-109-9 | Cycle Tasks carry no block id, so a completion of one records an Action with no `Regarding`; the engine learns the period's outcome from the W3 renewal state only. A cycle rule must be triggered by the completion Action (e.g. `US.TM.RENEWAL.FILED`) for the next period to be raised on re-entry; the spike drafts trigger only on registration / protection granted. |
| Q-109-10 | 14b compares the computed (unrolled) due date with the service start date. Rolled instead? |
| Q-109-11 | `US-TM-RENEWAL-S8-S9` has no `windowOpenBefore` (the S8/S9 window opens one year before); draft content for task 005. |

## Hand-offs

- **405** (W3 mapping): RaiseRenewal → `WriteIpRenewalPeriod`, its `tasks` from the period's CreateTask intents; `ThroughPeriodNumber`, `PaidOtherChannel`, `BasisDateKind` null (Q-109-4, Q-109-8).
- **114 / 420** (projected series view): `CycleSeries.Build` is internal and reusable.
- **011** (golden fixtures): move the renewal fixtures to contract 1.3.0 (`renewal` object, `renewalInstruction.serviceStartDate`), then the runner's in-scope branch can expect a period.
- **005** (drafts): Q-109-9 triggers and Q-109-11 window; schema notes §9 G10 evidence now exists (example + case-052).
- **112** (explanations): `CycleText` roll sentence and `IntentText` RaiseRenewal lines changed.
- **413** (recalculation): an open period is re-planned with the same member key `period:{N}`.
- **Coordinator**: commit b21965f9fc (task 108) contains task 109's `CycleScheduleEvaluator.cs` and the `GoldenFactsRunnerTests.cs` cycle theory, but not `Evaluation/Cycles/`; HEAD alone does not compile until 109 is committed.
