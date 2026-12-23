# Task 405i: a rule that sets the service-start flag is refused

A rule that sets `paidOtherChannelBeforeServiceStart` (cycle parameter 14b) is refused until the conditions in the 405i brief are met.

## The check

One check, `RuleValidator.ServiceStartRefusal`, with one code, **RV069** (`CycleServiceStartRefused`, an error at every stage), at `/cycle/paidOtherChannelBeforeServiceStart`.

| Place | Who asks | What happens |
|---|---|---|
| Save (`validate`, load and publish stage; `assemble`) | `RuleChecker.CheckCycle` | Error RV069, exit 1. `assemble` leaves the draft out and names RV069 in the coverage report |
| Publish (`build-bundle`) | the same, through `ValidateCommand.Check` | Error RV069, exit 1, no bundle. `--allow-uncited-drafts` does not relax it |
| Import (`POST /api/rules/releases`) | `ReleaseImporter`, beside the held-change guard | The whole release is refused, 422 `rules.release.content_invalid`; the detail names RV069, the rule key and version. Nothing is written |
| Planning (evaluate job, preview, commit, recalculation, timeline) | `CyclePlanner`, behind the one entry `Evaluator.Evaluate` | No intent, and one `ContentDefect` diagnostic whose message starts with `RV069:`. It is a review item on the run |

## Decisions

- **A stored release still loads.** The check is in the importer, not in `ReleaseBundleReader`, which every load uses. Only the rule with the flag plans nothing; the release's other rules plan as before.
- **The scope is read first.** A right whose renewal scope is Off plans nothing and says `ScopeOff`, for this rule as for any other (fact contract 1.5.0). For every other right the refusal comes before any fact is read.
- **The flag does not choose the version.** A `cycleDate` rule with several versions is dated as if no version set the flag (`CycleGoverning`). When the version in force on the cycle's due date sets it, the answer is RV069 and no plan. When another version sets it, the version in force plans as before.
- **A version is used only for a cycle in its own window.** When a version of a `cycleDate` rule cannot be dated (a missing fact, a content defect), the version in force on the Action's date plans only when it is also in force on the date of the cycle it plans. Otherwise the rule is undecided: a missing fact gives `MissingFact`, a defect gives `ContentDefect` with the version and the reason (`RuleMatcher.UndatedVersion`).
- **`false` is not a spelling.** The schema allows the flag as `true` or absent. A written `false` does not load (RV001), as before this task. "Without the flag" in the tests means absent, and the typed value `false`.
- **The Helios schema example keeps the flag.** It shows every cycle parameter and is schema-valid. The validator tests expect RV069 on it, and on no other valid example.
- **The planning code of parameter 14b stays.** It is reached again when the refusal is lifted. The two planner tests of its result were replaced by tests of the refusal; lifting it brings them back (see commit history).

## Content

`ServiceStartFlagContentTests` reads every JSON file under `content/docketing` except the schema folder (curated rules, drafts, built releases, golden files) and fails when one sets the flag. No golden file changed.

## Lifting the refusal

Remove the condition in `RuleValidator.ServiceStartRefusal`. That is separate work and needs every condition in the 405i brief.
