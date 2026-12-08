# Wave 4b adversarial review (tasks 113, 114, 205)

> 2026-12-08. One opus adversarial pass over 113 (property/metamorphic/mutation tests), 2b8626c618 (114 timeline), 401a67e99c (205 US/PAT pack). Static trace plus hand-checked golden dates against the USPTO calendar; no test run (shell contention).

## Fix-now (F)

| # | Class | Finding | Fix owner |
|---|---|---|---|
| R4b-1 | F2 | `US-PAT-BENEFIT-CLAIM-PARENT` counts the 16-month limit only from the immediate parent (`asset.parent.dates.filing`). A CON/CIP/DIV of a continuation misses the grandparent (37 CFR 1.78(d)(3)): e.g. grandparent 2025-03-01, CON1 2025-09-01, CON2 2026-01-15 - docketed Jan 2027, due 2026-07-01. `earliestPriority` is null for continuations (G-3) and no ancestor-chain fact is exposed | content (fail closed when the parent is itself a continuing application; CON-of-CON golden case; fix description). Proper fix: an earliest-ancestor filing date fact (IP contract request) |
| R4b-2 | F4 | `ProjectionRun` expected Actions overlay stage codes only; they cannot set the date fact they establish. A cycle whose base is a date only that Action creates (US maintenance fees on `asset.dates.grant` after an expected `US.PAT.GRANTED`) projects nothing but a MissingFact diagnostic. Untested (fixtures use `asset.dates.filing`) | core: expected Action sets the catalog `recordsFact` date (DateBasis Estimated); grant-based cycle fixture |
| R4b-3 | F3 | Bitemporal property (`RollProperties.cs:86-103`) and MR-6 (`MetamorphicRelationTests.cs:239-268`) pass even if `CalendarView` ignores `recordedAt` | tests: assert the later-recorded closure is open in the earlier view; MR-6 asserts a `before` task is due on `Closed`; must-fire control with a view that ignores `recordedAt` |

**Fix status R4b-2 (2026-12-08):** the main case does not reproduce at HEAD. `Evaluator.Evaluate` step 1 (the R3b-6 milestone overlay) sets the catalog `recordsFact` of a milestone Action to the Action's date, and `ProjectionRun` evaluates expected Actions through it, so an expected `US.PAT.GRANTED` (catalog milestone, `recordsFact: asset.dates.grant`) projects the grant-based fees, all `Estimated`; the Maintenance fixture was already grant-based. Pinned by `Timeline/TimelineMilestoneTests.cs` (fees from the expected grant all Estimated, no MissingFact; deterministic; no catalog → MissingFact `asset.dates.grant`, nothing projected); the first test fails when the projection passes no catalog. Defect found and fixed (main-session decision: recorded data wins, `Evaluator` unchanged): the overlay overwrote a recorded grant date with the estimate (a right with grant 2027-06-15 at stage FILED counted its fees from 2028-03-03). Now `ProjectionRun.Expected` simulates an expected milestone whose `recordsFact` the right already holds on the recorded date, labels its items `Computed`, skips the stale-estimate check (the date is a fact), and adds the new diagnostic `ExpectedMilestoneRecorded`. Tests `RecordedGrant_WinsOverTheEstimate` and `RecordedGrant_BeforeAsOf_IsNotStale` failed on the old `ProjectionRun` (2 of 5) and pass now.

**Fix status R4b-3 (2026-12-08):** fixed. `RollProperties.CheckBitemporal` also asserts that every listed closed day recorded after `At` (not a weekend, no withdrawal) is open in the earlier view; MR-6 records whether `Closed` was picked from the baseline and then asserts a `before` task is due on it. Must-fire controls in `PropertyControlTests` run both checks, with their own seeds and generators, against a lookup that ignores `recordedAt`: they fire; with the new assertions removed they do not (3 controls failed). K-4b-1 folded in: the one-step control uses `DateOperatorProperties.MonthPartSeed`, `Samples` and `MonthPartSample`.

Finding 4 of the review (205 golden cases inert at HEAD) is closed: the per-rule runner `RuleGoldenSuite` and `RuleGoldenSuiteTests` were committed with fix D (7bf6267000).

## Known limits (K)

- **K-4b-1** `PropertyControlTests` must-fire control draws 30% 29-February dates; the production property draws ~2%. Proves the harness can fire, not the production generator. Fold into R4b-3 if cheap.
- **K-4b-2** Golden cases restate the rule where the law is uncertain (G205-01, -02, -12, -14); they cannot catch a wrong period. Counsel review (owner section C).
- **K-4b-3** Effective dates: PRIORITY-CLAIM from 1900-01-01 though the 4M/16M regime is post-2000 (BENEFIT 2013-12-18, PCT-30M 2002-04-01). No effect on live dockets; content to tighten when counsel reviews.
- **K-4b-4** Timeline items before the as-of date (`ProjectionRun.cs:404,431` filter only `> horizonEnd`): a lagging `openPeriodNumber` can list a past-dated Computed item. Task 601 must show it as Projected (hand-off).

## Refuted

All other 205 legal periods (OA, issue fee, appeal, missing parts, 371, Quayle, PCT-30M, PROV-12M, abandonment petition, oath); hand-checked golden dates (BENEFIT x4, PCT-30M x3, PRIORITY x3, OA-FINAL x5, IDS x2); IP codes; equivalent-mutant allow-list (`mutants == killed + listed`); 114 determinism, inclusive horizon, cycle re-evaluation from the original base, no intent/block/due date in `ProjectedItem`.
