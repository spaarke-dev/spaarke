# Wave 4b adversarial review (tasks 113, 114, 205)

> 2026-12-08. One opus adversarial pass over 113 (property/metamorphic/mutation tests), 2b8626c618 (114 timeline), 401a67e99c (205 US/PAT pack). Static trace plus hand-checked golden dates against the USPTO calendar; no test run (shell contention).

## Fix-now (F)

| # | Class | Finding | Fix owner |
|---|---|---|---|
| R4b-1 | F2 | `US-PAT-BENEFIT-CLAIM-PARENT` counts the 16-month limit only from the immediate parent (`asset.parent.dates.filing`). A CON/CIP/DIV of a continuation misses the grandparent (37 CFR 1.78(d)(3)): e.g. grandparent 2025-03-01, CON1 2025-09-01, CON2 2026-01-15 - docketed Jan 2027, due 2026-07-01. `earliestPriority` is null for continuations (G-3) and no ancestor-chain fact is exposed | content (fail closed when the parent is itself a continuing application; CON-of-CON golden case; fix description). Proper fix: an earliest-ancestor filing date fact (IP contract request) |
| R4b-2 | F4 | `ProjectionRun` expected Actions overlay stage codes only; they cannot set the date fact they establish. A cycle whose base is a date only that Action creates (US maintenance fees on `asset.dates.grant` after an expected `US.PAT.GRANTED`) projects nothing but a MissingFact diagnostic. Untested (fixtures use `asset.dates.filing`) | core: expected Action sets the catalog `recordsFact` date (DateBasis Estimated); grant-based cycle fixture |
| R4b-3 | F3 | Bitemporal property (`RollProperties.cs:86-103`) and MR-6 (`MetamorphicRelationTests.cs:239-268`) pass even if `CalendarView` ignores `recordedAt` | tests: assert the later-recorded closure is open in the earlier view; MR-6 asserts a `before` task is due on `Closed`; must-fire control with a view that ignores `recordedAt` |

Finding 4 of the review (205 golden cases inert at HEAD) is closed: the per-rule runner `RuleGoldenSuite` and `RuleGoldenSuiteTests` were committed with fix D (7bf6267000).

## Known limits (K)

- **K-4b-1** `PropertyControlTests` must-fire control draws 30% 29-February dates; the production property draws ~2%. Proves the harness can fire, not the production generator. Fold into R4b-3 if cheap.
- **K-4b-2** Golden cases restate the rule where the law is uncertain (G205-01, -02, -12, -14); they cannot catch a wrong period. Counsel review (owner section C).
- **K-4b-3** Effective dates: PRIORITY-CLAIM from 1900-01-01 though the 4M/16M regime is post-2000 (BENEFIT 2013-12-18, PCT-30M 2002-04-01). No effect on live dockets; content to tighten when counsel reviews.
- **K-4b-4** Timeline items before the as-of date (`ProjectionRun.cs:404,431` filter only `> horizonEnd`): a lagging `openPeriodNumber` can list a past-dated Computed item. Task 601 must show it as Projected (hand-off).

## Refuted

All other 205 legal periods (OA, issue fee, appeal, missing parts, 371, Quayle, PCT-30M, PROV-12M, abandonment petition, oath); hand-checked golden dates (BENEFIT x4, PCT-30M x3, PRIORITY x3, OA-FINAL x5, IDS x2); IP codes; equivalent-mutant allow-list (`mutants == killed + listed`); 114 determinism, inclusive horizon, cycle re-evaluation from the original base, no intent/block/due date in `ProjectedItem`.
