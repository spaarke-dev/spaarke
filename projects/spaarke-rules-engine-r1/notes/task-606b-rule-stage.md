# Task 606b: rule-level stage (FR-39)

Owner decision 2026-12-15 (option 1 of the 606a question): add an optional `stage` to each rule, to support browsing and future workflow automation. Branch `work/spaarke-rules-engine-r1-t606b`, from master `a966d2b59d` (606a, #4339). STANDARD rigor.

## What changed

| Area | Change |
|---|---|
| Schema | `rule.schema.json` `/properties/stage`: optional, closed set `FILING`, `PROSECUTION`, `GRANT`, `MAINTENANCE`, `APPEALS`, `FORMALITIES` (the legacy classification). Valid example `rule.valid.watch.json` carries one; `rule.invalid.unknown-stage.json` (stage `PENDING`) must fail Ajv on `enum` at `/stage`. |
| Model | `RuleStage` enum and `RuleDocument.Stage` (nullable, no default); `RuleStageNames` gives the schema spelling from the same `JsonStringEnumMemberName` the loader reads. The loader is strict, so an unknown stage, a wrong case, an integer or `null` fails at `/stage`. Added to the mirror test's closed sets. |
| Backfill | `Spaarke.Rules.Migration backfill-stage` (next to the task-203 migration commands; file-only, needs no legacy data). Sets `stage` from `migration/reports/classification.json` through each rule's `migratedFrom`, only when every legacy id is classified and all agree. Writes `migration/reports/stage-backfill.json`. Idempotent; `--check` writes nothing and fails on stale files. |
| API | `GET /api/rules/releases/current/rules`: `stage` filter, `stages` facet, `stage` on the list item and on the detail. Same gate as the other filters (route-level `SystemAdmin` + docketing administrator, then handler validation). |
| Guard | ArchTest `RuleStageNotReadGuardTests`: the evaluator and planner never read the rule's stage. |

## Decisions

- **Metadata only.** Evaluation, matching and planning must not read `stage`. Automation keys on triggers and asset facts (`asset.status.stageCode`). The guard scans the compiled IL of `Spaarke.Rules.Evaluation*`, `Spaarke.Rules.Plans*`, `Spaarke.Rules.Bundles*` (`CompiledRuleIndex`) and `Sprk.Bff.Api.Services.Rules.Evaluation*` for `RuleDocument.Stage` (get or set), `RuleStageNames` and `RuleStage` (as a type token or a type argument). The rules browser (`ReleaseRulesReader`) reads it by design and is outside the scope.
- **Unset.** A rule with no stage is `null` on the list item and the detail, and `unset` in the facet and as a filter value (case ignored). `unset` has to be a valid filter value, or the facet could not be used.
- **Bad filter.** A `stage` that is not one of the six or `unset` is 400 `rules.rules.query_invalid`, the code a bad `skip` or `top` already gets. The earlier filters (jurisdiction, ipType, ruleType, trigger) never answered 400: an unknown value just matches nothing. A blank `stage` is no filter. The gate runs first: a caller refused by the route's policies gets 401/403 even with a bad `stage` (added to the auth matrix).
- **Backfill rule.** `stage` is set only when all legacy ids agree. Three outcomes are left unset and reported: `conflict` (ids classified differently), `no-migratedFrom` (authored and Helios content) and `unclassified-id` (an id the classification does not hold; none today). The classification may only use the six stages: any other value stops the run.
- **Edit, not rewrite.** The command inserts one line after `ruleType`, so each rule file's diff is one line and the rest of the file keeps its bytes. A stage already there is replaced, and removed when the rule is now a conflict, which makes the result a function of the classification and the files.
- **Both rule folders.** The command covers `drafts/rules` (the machine drafts) and `rules` (the curated 46). Both carry `migratedFrom` and both go into a release, so a stage facet that skipped the curated rules would show them all as unset. The two are separate commits: drop the curated commit, and its guard test with it, to leave the curated rules untouched.
- **Folder-listing guard.** `FolderEnumerationGuardTests` bans listing folders anywhere in the migration tool, to protect the legacy folder (credential and personal-data files sit beside the rule tables). The backfill walks the repository's rule files, so that guard now exempts only the `Stage` folder, and a new test fails if a file in that folder names the legacy reader, the allow-list or the legacy folder.

## Backfill result (classification.json, 3,415 legacy rules)

| | Rules | Set | Conflict | None |
|---|---|---|---|---|
| `drafts/rules` | 1,468 | 1,448 | 20 | 0 |
| `rules` (curated) | 46 | 21 | 8 | 17 (no `migratedFrom`) |
| Total | 1,514 | 1,469 | 28 | 17 |

By stage: FILING 442, PROSECUTION 560, GRANT 110, MAINTENANCE 330, APPEALS 26, FORMALITIES 1. The 28 conflicts and 17 none are listed in `stage-backfill.json` with the legacy ids by stage. Deciding them is a content question: set the stage by hand in the rule file, or fix the classification.

## Releases are not re-cut

A release is immutable (task 210: the same id with new content is `content_conflict`). No release was touched. The committed releases (`2027.Q1-draft`, `-draft2`, `-full-draft`, `-full-draft2`) have no `stage` on any rule, so on today's applied release the stage facet is `unset` for every rule (the API tests prove it) and the filter finds nothing but `unset`. The next release cut picks the stages up, and its rule hashes change with them. Until then, 606's stage filter has nothing to filter by.

A `migrate` run regenerates `drafts/rules` without stages. Run `backfill-stage` after it; the committed-content test (`StageBackfillCommittedContentTests`) fails when the files are stale.

## Component justification (CLAUDE.md section 11)

1. Existing: the 606a list reader, its filters and its facets; the migration tool's reports and `classification.json`; the model's closed-set enums and mirror test.
2. Extension: all three are extended (one filter, one facet, one field; one more command in the migration tool; one more enum). No new service, DI registration, package, endpoint or Dataverse column.
3. Cost of doing nothing: 606's criterion "filter by stage" cannot be met, and there is no stage to key a future workflow grouping on.

## Known limits

- Stage is not shown in the controlled-English explanation (`RuleExplainer`): it is browsing metadata, shown as a field.
- The classification gives a legacy rule's stage, not the stage of a merged rule: a DeadlineFamily built from legacy rules in two stages is a conflict and stays unset (28 today).
- The guard does not see a read through reflection, a serializer or a `dynamic` call (none exists in scope).

## Gates (final state of the branch)

| Gate | Result |
|---|---|
| Format (`dotnet format whitespace --folder --verify-no-changes`, every changed `.cs`) | clean |
| Build `Sprk.Bff.Api` with `-warnaserror` | 0 warnings, 0 errors |
| Content gate `scripts/ci/rules-content-check.ps1`: ajv, validate, analyze, purposes, golden, bundle | all PASS (ajv: 46 rules valid, 51 control examples, 0 wrong; analyze: 0 errors, 9 warnings, the SA211 ones that were there before) |
| `Spaarke.Rules.Tests` | 2,656 passed |
| `Spaarke.Rules.Cli.Tests` | 182 passed |
| `Spaarke.Rules.Migration.Tests` | 275 passed (22 are stage tests) |
| `Sprk.Bff.Api.Tests` filter `Rules\|ReleaseRules\|RulesStore\|Content\|Schema` | 5,949 passed, 7 skipped (live seams, no environment), 0 failed |
| Seam Rules (`Sprk.Bff.Api.Tests.Seam.Rules`) | 62 passed |
| `Spaarke.ArchTests` | 3,514 passed |
| Publish delta (framework-dependent linux-x64, Release, `Compress-Archive -CompressionLevel Optimal`, with PDBs; fresh short-path worktrees; master side = merge base `a966d2b59d`) | master 43.380 MB (45,487,379 bytes), branch 43.382 MB (45,489,258 bytes), +1,879 bytes, 185 files each side; no package change; `dotnet list package --vulnerable --include-transitive`: none |

The master side is the merge base, not `origin/master`, so only this task's change is in the delta.

## Must-fire seeding

Each new test was shown to fail when the behaviour it guards is broken, then the seed was reverted (`git checkout` of the file). The four reader and endpoint seeds were applied together in one run, and so were the two backfill seeds; the failures are attributed to the seed that breaks them.

| Seed (what was broken) | Tests that failed |
|---|---|
| Reader `Matches` ignores the stage | `Stage_Filter_Narrows` (all 8 cases), `Stage_Filter_CombinesWithTheOthers`, the two auth-host list tests |
| Facet counts only rules that have a stage (no `unset`) | `Stage_Facet_CoversTheWholeRelease`, `Stage_ReleaseWithoutStages_IsAllUnset`, the auth-host facet test |
| `StageOf` always null | `Stage_ItemAndDetail_CarryTheStage`, the auth-host staged-release test |
| Endpoint stops validating `stage` | `List_BadStage_Is400` (all 4 values) |
| Schema enum gains `PENDING` | Ajv control `rule.invalid.unknown-stage.json` ("expected invalid, Ajv says valid"), mirror closed-set test |
| `RuleStage` spelling `FILING` becomes `Filing` | mirror closed-set test, `EveryStageSpellingLoads` |
| `RuleStage` gains a `PENDING` member | `AnUnknownStageFails("PENDING")`, mirror closed-set test, `EveryStageSpellingLoads` |
| Backfill picks a stage when the ids disagree | `Decide_Disagreement_IsAConflict` (2), `Run_SetsOnlyAgreement_AndIsIdempotent`, `Command_WritesTheReport_...`, `TheCommittedContentIsBackfilled` |
| Backfill does not remove an existing stage line | `Apply_IsIdempotent_Replaces_AndRemoves`, `Run_FollowsTheClassification` |
| `RuleMatcher.Triggers` reads `rule.Stage` | `TheEvaluatorAndPlannerNeverReadTheRuleStage` ("RuleMatcher::Triggers calls RuleDocument::get_Stage") |

The gate-before-validation row (`?stage=NOT-A-STAGE` in the route matrix of `ReleaseImportAuthTests`) goes through the same route-level policies as the existing `?top=0` row; it was not seeded separately.

## Seen on the way (not changed here)

- The committed `2027.Q1-full-draft2` coverage says 6 drafts are left out for error findings; assembling master's content today leaves out 20 (SA123 and similar, checked on the merge-base content with this branch's CLI, so not caused by the stage). The next full cut will have 1,431 draft rules in it, not 1,445.
