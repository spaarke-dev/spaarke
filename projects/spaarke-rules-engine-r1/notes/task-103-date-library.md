# Task 103: date library (periods, anchors, operators, computed/rolled pair)

Spec FR-01, FR-02, FR-03 (missing attribute), NFR-01. Date: 2026-12-08.

## What was built

`src/server/shared/Spaarke.Rules/Dates/` (the placeholder `Namespace.cs` is deleted):

| File | Holds |
|---|---|
| `DatePeriod.cs` | Unsigned, non-zero ISO-8601 period (`P3M`, `P3Y6M`, `P3W`, `P30D`); parses the golden notation (a superset of the rule schema's canonical spelling); `TotalMonths` = 12Y+M, `TotalDays` = 7W+D |
| `DateOperators.cs` | Pure operators: `Plus`, `Minus`, `EndOfMonth`, `Anniversary` (+ `LeapDayPolicy`), `EarliestOf`, `LatestOf`, `Cap`, `Window` (+ `DateWindow`), `GraceAfter`, `ShiftDays`; reserved `PlusBusinessDays`, `NextFixedDate`, `PlusStatedPeriod` throw |
| `Anchor.cs` | Anchor from date facts: `From`, `FirstNonEmpty`, `Of`, `FromInstant` (office zone); a null or absent fact is missing, never defaulted; reserved `ActionFactDate` throws |
| `DateResult.cs` | `DateResult` (outcome, computed, rolled + roll reason, window open, missing attributes, trace), `DateOutcome`, `DateTraceStep` |
| `DateChain.cs` | Immutable flat step list over the operators: applies each step to the current date, saves values by name (`as`), records the trace, returns a `DateResult` |
| `ReservedOperatorException.cs` | Typed refusal for the four v1-reserved names |

Tests: `tests/unit/Spaarke.Rules.Tests/Dates/` — `DateOperatorsTests`, `DatePeriodTests`, `DateChainTests`, `GoldenDateCorpus` (loader and chain-notation mapping) and `EdgeCaseCorpusTests` (the golden runner).

## Semantics decided here

- **One month step.** A period's month part is ONE `PlusMonths(12Y+M)`, then its day part is one `PlusDays(7W+D)` (rule schema `$defs/period`; task 007). NodaTime's own `Period` adds years and then months as two steps: 29 Feb 2020 + P1Y1M is 28 Mar 2021 with `Period` and 29 Mar 2021 here. A unit test pins both values so nobody "simplifies" to `Period`.
- **Minus** applies the month part then the day part, negated. Mixed month+day periods occur in no golden case and the rule schema forbids them; only the golden notation allows them.
- **Anniversary** (golden form `years: N`) = `PlusYears(N)`; 29 Feb in a common year gives 28 Feb (default) or 1 Mar (`LeapDayPolicy.March1`, rule schema `leapDay: mar1`).
- **Window** (golden form `window(open, close)`): the computed date is the close; `DateResult.WindowOpen` carries the open. This matches SV-02 (the close edge is the formula result).
- **Missing anchor** → `DateOutcome.CannotEvaluate` naming every missing fact; later anchors are still resolved (so all missing facts are named) and traced; other steps are skipped.
- **Trace lines** match the golden case-027 format exactly (`anchor 2018-09-05`, `endOfMonth -> due 2026-09-30`). Dates render with `LocalDatePattern.Iso` only.
- **The pair.** `Rolled` and `RollReason` are null until task 104 applies the roll. The pair has no ordering invariant (backward roll, SV-01).

## Golden runner result

`computed` is the value just before the chain's roll, so the runner checks it on every active scenario whose pre-roll steps the library owns (a superset of the acceptance set "no roll or calendar in the chain").

- Corpus: 51 cases, 139 scenarios.
- **Passing on `computed`: 109 active scenarios**, including every active scenario with no calendar roll (the acceptance set) and the case-027 trace.
- **Skipped (not passing): 20** — reserved 6 (018, 038, 047, 048, 049, 050); unconfirmed 14 (011 ×3, 012 ×3, 017 ×2, 030 ×3, 031 ×2, 032/us-designated). The 4 phase-3 cases (017, 018, 030, 038) are all also reserved or unconfirmed.
- **Deferred to task 104 (not passing): 10** active scenarios that need `notificationFiction` before the roll: 005 ×2, 008, 019 ×2, 020 ×4, 025. (008/regional-phase-31m has no fiction and passes here.)
- The four reserved-operator cases (047-050) run through the mapping and throw `ReservedOperatorException`.
- Mutation check: making `Plus` chain month steps one at a time fails 15 tests, 11 of them golden scenarios.

No corpus expectation disagreed with the library; no expectation was changed.

## Deviations

- Tests use xUnit `Assert`, not FluentAssertions: `Spaarke.Rules.Tests` has no FluentAssertions reference (task 100 scaffold idiom); adding one is a new test package.
- `DateChain` is a type the POML goal did not list. The trace has to be built somewhere; it maps 1:1 onto the flat step list and is what the evaluator will use.
- Build, tests and the purity guard were first verified in isolated copies (git HEAD plus this task's `Dates/` and test folder), because task 101's in-progress `Model/` files did not compile in the shared worktree at the time: Spaarke.Rules 0 warnings, 197/197 tests, `RulesPurity` 13/13. Later the worktree compiled and the 193 `Dates` tests passed there too; the other failures in that run were task 101's in-progress Model tests.

## Hand-off to task 104

- Extend `EdgeCaseCorpusTests` / `GoldenDateCorpus.ComputeBeforeRoll`: map `roll` and `notificationFiction`, and compare `expected.rolled`. The 10 deferred scenarios list is printed by `Corpus_SkippedScenarios_AreOnlyReservedUnconfirmedOrPhase3`; `Corpus_DeferredScenarios_AllNeedNotificationFiction` must be rewritten when they become computable.
- Set `DateResult.Rolled` / `RollReason` (today expression-bodied `null`); add the roll step to the trace. The golden traces use `roll forward -> 2027-06-14` (case-020) and fiction lines that are free text (`10-day fiction -> deemed 2023-11-06`, `received 9 days after the date: excess 2 days -> 2027-06-12`); case-019 and case-020 assert them.
- `EPO-7-DAY-EXCESS` is applied after the period and before the roll; `EPO-10-DAY` directly after the anchor (corpus README).
- Roll from the unrolled date; the next cycle runs from the unrolled date (case-044).

## Open items for the evaluator (task 105 and later)

- The rule schema's `anniversary` takes `of` (a fact), `strict` and `leapDay`, not the golden `years`. What "the anniversary of `of`" relative to the current date means (next anniversary on or after it, strictly after when `strict`?) is not defined in the spec, design or schema notes. The library offers `Anniversary(date, years, leapDay)`; the `of`/`strict` semantics need a decision.
- The rule schema's `window` is `edge: open, sign, period|param, from: anchor|value`: compute the open with `Plus`/`Minus` from the anchor or the current value, then `DateOperators.Window(open, close)`.
- The rule schema's `earliestOf`/`latestOf`/`cap` take one date reference, an optional signed period and `whenNull`. The library operators take dates; `whenNull` is the evaluator's.
- Task 101's `Model/RuleOperators.cs` has its own `RuleLeapDay` enum (schema values). Map it to `Dates.LeapDayPolicy` in the evaluator; do not add a third.

rework: none task 103
