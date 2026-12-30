# Task 114 — Projected timeline and possible next steps: decisions, deviations, owner questions

> Status: implementation complete 2026-12-08, uncommitted (the coordinator commits). Dispatch rules overrode POML step 5: `TASK-INDEX.md`
> and `current-task.md` were not touched. No `Evaluation/**` file was changed: every hook the projection needs already existed.

## What was built

| File | Role |
|---|---|
| `src/server/shared/Spaarke.Rules/Timeline/TimelineProjector.cs` | `TimelineProjector.Project(ProjectionContext, ProjectionSettings)`: the one public entry point; validates the settings, computes the horizon end, runs one projection. |
| `Timeline/ProjectionSettings.cs` | `ProjectionSettings` (horizon, `MaxSteps` 1..1000, expectations) and `ExpectedActionSpec` (Action code, anchor fact, lag, stages, code facts the Action sets). |
| `Timeline/ProjectionContext.cs` | Facts, release rules, calendars, parameters, catalog, open blocks, recorded Actions that start a cycle, as-of date. |
| `Timeline/ProjectionRun.cs` (internal) | The forward simulation: starts (recorded, then expected, nearest first), then one further period of each cycle per round, all through `Evaluator.Evaluate`. |
| `Timeline/ProjectedItem.cs` | `ProjectedItem` (always `Status = Projected`), `ProjectedTrigger`, `ProjectedRenewal`, the enums. Sealed classes, not records (the purity scan bans boxing a `LocalDate`). |
| `Timeline/NextStep.cs`, `Timeline/NextStepFinder.cs` (internal) | Category 3 of design 8.8: the branches of each open block, with no date. |
| `Timeline/TimelineProjection.cs` | The result: items, next steps, diagnostics, bounds, calendar versions. |
| `Timeline/TimelineJson.cs` | `Serialize` (the plan options) and `Canonical` (RFC 8785): byte-identical output. |
| `Timeline/Namespace.cs` | Deleted (placeholder). |
| `tests/unit/Spaarke.Rules.Tests/Timeline/{TimelineFixtures,TimelineProjectionTests,NextStepTests,TimelineContractTests}.cs` | 83 tests. |

## Decisions and deviations

1. **No second period calculator.** A later period of a cycle is found by evaluating the cycle's start Action again with `asset.renewal.lastRecordedPeriod` and `lastPaidPeriod` set to the last period's last term and no open period. `CyclePlanner` and `CycleSeries` remain the only place that knows which period comes next, so each term counts from the base date (Q-109-1), the window opening is not rolled, and a series that was abandoned or has ended plans nothing.
2. **Where the expected dates come from.** The IP fact contract has no "expected date" fact, so the host supplies them in `ProjectionSettings.Expectations` (anchor fact + lag), and every date derived from one is labelled `DateBasis = Estimated`. Dates derived from a recorded Action are `Computed`. This is an owner question (O-114-1), not an escalation: the escalation trigger is about facts the contract lacks for a *computed* date.
3. **Recorded cycles.** `ProjectionContext.RecordedActions` carries the recorded Actions that start a cycle (a recorded grant), so a right already in force projects its later fee periods. The period the right has open (`asset.renewal.openPeriodNumber`) is real, so it is not projected; the next one is.
4. **Nothing is guessed.** A missing fact, a stale expectation (dated before the as-of date), a date outside the calendar's coverage, a lag that overflows the calendar and content that cannot be evaluated are `ProjectionDiagnostic`s with no item. An expectation for another stage is skipped silently (decided, nothing to say).
5. **Bounds.** A step is one evaluation. The limit stops new steps; a cycle advances only while its last period is within the horizon; an item is kept only when its own date is within the horizon. Cycles advance one period per round, so a small limit shows the early periods of every cycle.
6. **Cannot be written.** Nothing public in `Spaarke.Rules.Timeline` is, holds, returns or converts to a plan intent or plan; `ProjectedItem.Status` is get-only over a one-value enum; the JSON carries no `intentId`, `gate`, `closeMode`, `eventKind`, `blockId` or `dueDate`. Test-asserted by reflection with must-fire controls (`TimelineContractTests`).
7. **Next steps** come from three places: the catalog's outcomes for the Task types of the open members (NotApplicable and Missed are not steps), the Actions the rule declares (group closing, block closing, remedies on an Action, remedies on a miss), and for a watch its confirming Actions and lapse. The catalog is the right's full set of paths; the rule says what each does to the block. An outcome that adds a remedy member splits the outcome's step.
8. **Defects found and fixed in scope** (each test failed first): (a) `TimelineProjector` rethrew only `ArgumentOutOfRangeException` for a horizon past the calendar, but NodaTime throws `OverflowException` for months and years: now refused with `ArgumentOutOfRangeException`; (b) the same catch in `ProjectionRun.Expected` for an expectation's lag: now a `ContentDefect` diagnostic; (c) two recorded Actions that start one cycle (a grant and a reinstatement) projected every period twice: an item is listed once per (kind, rule version, member, date) and a second series in the same slot and state is not created; (d) a null stage fact was skipped silently as "not at the stage": now a `MissingFact`, like an absent one; (e) a null `WhenStageCodes` or `SetsCodes` crashed inside the simulation: now `ArgumentNullException` at the entry point.

## Known limits (K-class)

- **K1** An `OutsideCalendarCoverage` diagnostic is reported for a period beyond the horizon too: the roll is what finds out, and the diagnostic carries no date to filter on.
- **K2** A step that finds a series ended still counts as a step (a 20-term annuity with a limit of 50 reports 21 steps). The step-limit flag is conservative: a series that ends exactly at the limit may be flagged.
- **K3** Expectations do not accumulate: one expectation's outcome does not feed another (the grant expectation sets only the stage code facts it declares).
- **K4** Non-cycle recorded Actions are not projected (their Tasks already exist), and system-Action outcomes are not shown as projected items.
- **K5** A cycle anchored on a derived expiry counts from the original base date (the Q-109-1 reading), not from a re-derived one.

## Red → green

Mutations of the source, each run against the Timeline tests (78-79 at the time) and restored after:

| Mutation | Tests that failed |
|---|---|
| `AddTask` horizon filter off | 6 |
| `AddRenewal` horizon filter off | 5 |
| Step limit off | 5 |
| Cycle retire at the horizon off | 2 |
| Stale-expectation report off | 1 |
| `NotApplicable` listed as a next step | 8 |
| Open period never treated as real | 1 |
| Stage filter inverted | 20+ |
| Later period keeps the open period | 8+ |
| Completed members still open | 4 |
| Miss remedy offered when its source is not open | 2 |
| Calendar versions not reported | 1 |

Restored: Spaarke.Rules.Tests 2442 passed / 0 failed (83 Timeline), RulesPurity 13/13, `dotnet build src/server/shared/Spaarke.Rules -warnaserror --no-incremental` 0 warnings, 0 errors.

## Owner questions

| Id | Question |
|---|---|
| O-114-1 | Where does the expected-lag policy live: task 418 settings (a per-office, per-stage table), or content (a rule or catalog attribute)? Until decided the host passes `ExpectedActionSpec`s. |
| O-114-2 | Show a dated item whose roll could not be done (outside the calendar's coverage) with its unrolled date flagged, instead of leaving it out with a diagnostic? Implemented: left out. |
| O-114-3 | The renewal window opening is read from the trace fact `cycle.windowOpen` because `RaiseRenewalIntent` has no field for it. Add `WindowOpen` to the intent (task 109 hand-off), or keep the trace coupling? |

## Hand-offs

- **Task 420 (BFF endpoint):** build `ProjectionContext` (facts, release rules and calendars from the cache, open blocks, recorded cycle-starting Actions) and `ProjectionSettings` (horizon, `MaxSteps`, expectations from settings 418), call `TimelineProjector.Project`, serialize with `TimelineJson`. Computed on read; no table.
- **Task 601 (UI):** merge projected items with real Tasks and de-duplicate on `Rule.RuleKey` + `MemberKey` (+ block for a real Task): the open renewal period is already left out by `openPeriodNumber`, but a real Task for a member the projection also lists must win.
- **Task 508 (interpreter prior):** `NextSteps` and `Items` are the prior for "what happens next".
- **Task 418 (settings):** horizon, maximum step count (1..1000) and the expectation table.
