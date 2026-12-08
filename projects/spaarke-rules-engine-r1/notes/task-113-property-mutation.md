# Task 113 - property, metamorphic and content-mutation suites, Stryker baseline

Status: implemented in `tests/unit/Spaarke.Rules.Tests/{Properties,Metamorphic,Mutation}/` and `tests/unit/Spaarke.Rules.Tests/stryker-config.json`. Not committed (coordinator commits). No core file changed; no package added; nothing under `content/` written.

## What was built

| File | Holds |
|---|---|
| `Properties/PropertyCheck.cs` | The harness: `Gen` (seeded `System.Random`; dates biased 35% to month ends, 29 Feb, 31 Dec, month starts; `DatePair` gives close pairs half the time), `Property.ForAll(seed, samples, generate, check)` (message names seed, sample index and the sample in ISO form), `SuiteInputs` (production calendars, US spike drafts, a weekend-only synthetic calendar builder) |
| `Properties/DateOperatorProperties.cs` | 12 properties, seeds 101-112, 2,000 samples (5,000 for the parse oracle): plus/minus/graceAfter monotone in the date; plus monotone in the period; month part is one step (PnYmM = P(12n+m)M), days add, PnW = P7nD; month arithmetic clamps; earliestOf/latestOf bound and are inputs, order-free; cap = min; endOfMonth idempotent; anniversary = plus years with the leap-day policy; window exists iff open <= close; shiftDays inverts and period text round-trips; `DatePeriod.TryParse` against a regex oracle (including overflow totals); period equality = component equality with equal hashes |
| `Properties/RollProperties.cs` | 5 properties on the production USPTO and EPO calendars, seeds 201-205, 1,500 samples: roll idempotent; lands on the nearest open day (every day passed over is closed; `none` never moves); monotone; EPO union closed iff a member is closed; bitemporal (an earlier as-of instant never sees more closures) |
| `Properties/EvaluatorProperties.cs` | 5 properties over whole evaluations (5 US DeadlineFamily spike drafts x US patent golden fact fixtures x base dates 2016-2036), seeds 301-305, 150 samples: deterministic bytes and every plan validates; anchor monotonicity per member; due = forward roll of computed, on an open day; linkDate selects the earliest/latest link of its type and ignores other types; the bar holds (final due date bounds every member and is a planned bar in the same block). Plus a non-vacuity fact |
| `Properties/NotInOverNullTests.cs` | Task 005 gap G11: `notIn` over a null fact with `matchesNull` true / false, a present value, an absent fact |
| `Properties/PropertyControlTests.cs` | Must-fire controls: the one-step property falsifies years-then-months arithmetic (message names seed 103 and a 29 Feb sample); the monotonicity property falsifies a month-wrapping plus |
| `Metamorphic/MetamorphicRelationTests.cs` | 7 relations. MR-1 a 28-year shift of every date shifts every planned date by 28 years (drafts, and each shiftable corpus scenario on a weekend-only calendar; the Gregorian calendar repeats every 28 years inside 1901-2099); control: a 27-year shift must break it. MR-2 unrelated rules (other trigger, other office, other drafts) change no byte; control: a related rule does. MR-3 rule, fact and link order change no byte. MR-4 unread facts change no byte. MR-5 six cultures (tr-TR, th-TH, ar-SA, fa-IR, ja-JP, de-DE) give the invariant bytes. MR-6 one more recorded closed day changes only due dates that fell on it, later, never a computed date. MR-7 tier N with tiers 1..N-1 removed gives the same dates |
| `Mutation/ContentMutationTests.cs` | The content-mutation sweep, the unmutated baseline, the seeding proof, the one-unit generator check |
| `Dates/GoldenFormulaParityTests.cs` (changed) | `Map` and `Mapped` made `internal` (Mapped now also carries the rule JSON) so the mutation suite reuses the one corpus-to-rule mapper instead of forking it |
| `stryker-config.json` | Scoped Stryker.NET config (below) |

Counts: 22 properties + 2 controls + 4 G11 facts + 1 non-vacuity fact; 7 metamorphic relations + 2 controls; 4 mutation facts. With theory rows, 161 test cases, all passing. Run time inside `dotnet test`: about 6.4 s of test time (the mutation sweep about 2 s).

## Content-mutation sweep

- **Golden-covered rules** = the task 002 date edge-case corpus scenarios written as DeadlineFamily rules by the `GoldenFormulaParityTests` mapper (active, mappable scenarios; the 4 anniversary scenarios do not map), grouped by case id plus the compact chain, so identical variants are one rule with several golden cases. These are the only rules with legally sourced expected dates. The spike and migrated drafts have fact fixtures but no expected dates (task 011 fixtures are facts only), so they are not golden-covered (hand-off below).
- **Mutants**: for every formula step, +1 and -1 on each non-zero component of `period` (never producing a zero period) and on `shiftDays.days` (never 0). 192 mutants.
- **Result**: every mutant is killed except 2, which are listed as equivalent: case-024 `P7M -> P6M` and `P7M -> P8M`. That case tests the cap on purpose: the 7-month offset is always capped by a 6-month bar on the same anchor, so 6 or 8 months give the same output. Before a mutant may be listed it must also pass a probe: 200 seeded inputs (base date and every date fact moved independently by up to 400 days) that never distinguish it from the original. A mutant that survives without being listed, or that is listed but distinguishable, fails the test. The list is a ratchet: it only shrinks.
- **Seeding proof**: case-001 `P3M -> P4M` is caught, and a hand-edited copy with `P3M1D` is caught.
- **No content write**: the test hashes every file under `content/` (SHA-256 over relative path and bytes) before and after and asserts equality. All mutation happens on in-memory JSON.
- **Vacuity guards**: at least 45 rules and 150 mutants, and killed + listed-equivalent = mutants.

## Stryker baseline

Config (`tests/unit/Spaarke.Rules.Tests/stryker-config.json`): project `Spaarke.Rules.csproj`; mutate `**/Dates/*.cs`, `**/Calendars/CalendarView.cs`, `**/Evaluation/FormulaEvaluator.cs` (the date and roll arithmetic); `coverage-analysis: perTest`; mutation level Standard; concurrency 4; thresholds high 85 / low 70 / **break 0** (reported, not a gate).

Runs were made with Stryker.NET 4.14.2 (global tool) in an isolated copy of the core, the test project and `content/` (so the mutated DLL never lands in the shared worktree's bin folders), with task 114's in-progress `Timeline/` tests removed.

| Run | Test project | Score | Time |
|---|---|---|---|
| Before (red) | without the task 113 suites | **64.49%** | 9.2 min |
| After (green) | with the task 113 suites | **68.09%** (the recorded baseline) | 16.3 min |

Per file, before -> after (killed / survived / no coverage): DatePeriod 61/8/9 -> 75/3/0; DateOperators 42/13/0 -> 43/12/0; FormulaEvaluator 57/19/54 -> 58/18/54 (plus 178 compile errors); CalendarView 28/0/4 unchanged; DateChain 57/32/5 unchanged. The run is longer after because the properties run thousands of samples per mutant they cover.

Reading the numbers:
- Stryker 4.14 in "safe mode" replaces a method body whose mutants do not compile; in FormulaEvaluator that removes whole methods (for example `Roll`), so 178 of its mutants are compile errors and are not in the score.
- An earlier scoped run (with an early version of these suites) showed survivors in window equality, `DatePeriod.Equals`/`Parse` and linkDate `select`; the window, period-equality, parse-oracle and linkDate properties were written for them.
- What still survives is mostly exception-message strings, null guards and equivalent mutants (`Cap` `<=` vs `<`, the `EarliestOf` tie `<` vs `<=`, the `months == 0` shortcut).
- Not yet covered (no defect found, a test gap): FormulaEvaluator linkDate with zero dated links (around line 441), and the param/period exclusive-or at lines 223 and 228.

## Decisions and deviations

1. **No FsCheck or CsCheck.** The escalation trigger forbids adding a test library, so the harness is a seeded generator on `System.Random`. Each property has a fixed seed: a failure reproduces exactly, and the message names the seed and the sample.
2. **`GoldenFormulaParityTests.Map` made internal**, so the corpus-to-rule mapping has one owner.
3. **TASK-INDEX.md not edited** (dispatch rule for this run; the main session updates it). The POML status and a notes line were set.
4. **Bars, not tier order.** The first draft asserted that tiers are dated in document order. That is false for OA-FINAL (its advisory member is earlier than the SSP), so the property became "the bar holds".
5. **Task 005 items**: G11 (`notIn` over null) added here. G10 is done by task 109. SA131 covers milestone anchors for late-arriving facts only. G9 and R4 still have no golden cases (owner list).

## Hand-offs

| To | What |
|---|---|
| 202 (CI gate) | The property, metamorphic and mutation suites are ordinary xUnit facts in `tests/unit/Spaarke.Rules.Tests`; they run in the normal `dotnet test tests/unit/Spaarke.Rules.Tests` on every PR (about 6 s extra test time, under 20 s wall). No extra job or filter. Stryker: nightly or `workflow_dispatch` only, `dotnet tool install -g dotnet-stryker --version 4.14.2`, then `cd tests/unit/Spaarke.Rules.Tests && dotnet stryker -f stryker-config.json`; budget about 16-20 min at concurrency 4 on a 4-core machine (measured 16.3 min locally; set a 40 min job timeout). Run it from a clean checkout (it writes a mutated assembly into bin). Publish `StrykerOutput/**/reports/mutation-report.html` as an artifact; `break: 0` means it never fails the build. Trend the score instead |
| 205-209 (content) | Migrated and spike rules have no rule-level golden expectations, so the mutation sweep cannot cover them. Each rule that gets golden cases (expected computed and due dates) joins the sweep automatically if it is written in the corpus format |
| 110/111 (analysis) | Idea: in real rule content (not a test case like case-024, which tests the cap on purpose), a capped offset that is always at or past its bar on the same anchor is dead content. A static check could flag it |
| 107 (evaluator) | The two FormulaEvaluator gaps above (zero dated links; param/period exclusive-or) need unit tests |

## Verification state at close

- `dotnet test tests/unit/Spaarke.Rules.Tests`: 2,438 / 2,438 pass (29 s).
- `dotnet build src/server/shared/Spaarke.Rules -warnaserror`: 0 warnings, 0 errors.
- `dotnet test tests/Spaarke.ArchTests --filter "FullyQualifiedName~RulesPurity"`: 13 / 13 pass.
- Red before green: Stryker 64.49% -> 68.09% on the scoped files; the must-fire controls (two property controls, MR-1 and MR-2 controls, the mutation seeding proof) fail on purpose against wrong implementations or wrong content.

## Open owner questions

1. Upgrade Stryker.NET to 5.x (needs a tool download)? 5.x reports compile-error mutants more finely than 4.14 safe mode.
2. Golden cases for G9 and R4 (task 005) still need a legal source.

(case-024's equivalent mutants are by design: the case tests that "SSP 2 months + a 5-month extension would be 7 months; the cap returns the 6-month bar", so the 7-month offset is meant to be dominated. No question there.)

rework: none
