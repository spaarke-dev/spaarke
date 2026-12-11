# Task 213: full migrated rule set release (2027.Q1-full-draft)

> Draft - not counsel-verified. Date 2026-12-09. Owner direction: "use the full rule set": every migrated draft, every jurisdiction, in a release the engine runs; unverified rules run with a warning; gaps stay flagged.

## Result

| Item | Value |
|---|---|
| Release | `content/docketing/releases/2027.Q1-full-draft/` (`bundle.json`, `manifest.json`, `RELEASE-NOTES.md`, `coverage.json`, `coverage.md`) |
| Release id / label | `docketing/full/2027.Q1-full-draft` / `2027.Q1-full-draft` |
| Bundle hash | `sha256:ac96b139f1794c74ea2ac0d22219b3d12f2a5542e1823ce079aec7041b0b6383`, 3,179,049 bytes, identical across two builds (bundle, manifest, coverage.json and coverage.md byte for byte). Superseded: the first build as `2027.Q1-full` (`sha256:656b621d...789e`, commit 76700564df), before the review fixes and the rename |
| Rules | 1,491 = 46 curated US + 1,445 migrated drafts; 1,534 artifacts; tiers: 1,474 migrated-draft rules, 17 authored-draft, 0 verified |
| Drafts read | 1,492 (drafts/rules 1,468, spike 10, _deferred 14): included 1,445, excluded 47 (superseded 27, deferred-u14 14, error-findings 6) |
| 2027.Q1-draft | rebuilt from its source commit `aa79bdb7ec` (`git archive` into a scratch folder, `build-bundle` with the 212 id and label): `sha256:de3fe6e3...4ac97`, 371,499 bytes, matching its manifest again; the manifest is the builder's bytes again (prettier had reformatted both) |

## Mechanism chosen (and why not promotion)

Promotion into `content/docketing/rules/` was rejected: (1) `golden` fails a tree in which any rule has no per-rule golden case (task 205 rule), and the drafts have none; (2) `drafts/` is the migration tool's output, which `migrate` regenerates and Migration.Tests read; (3) the 46-rule tree is the source of `2027.Q1-draft`. Teaching `build-bundle` a second input root was rejected too: the two roots collide (`catalog/GENERIC.json` in both, seven signal maps in both), so the merge needs rules of its own, and those are clearer as a separate, inspectable step.

So: a new CLI command `assemble` writes one release tree (outside the repository) from the curated content and the drafts, with a coverage report, and `build-bundle` builds it with one new flag. Rebuild commands are in the release notes.

- `src/server/tools/Spaarke.Rules.Cli/Drafts/DraftAssembler.cs`: the assembly (decisions below), validation at publish with the uncited-draft policy, analysis at load (the same `StructuralChecks` + `DeepChecks` as `analyze`), exclusion of erroring drafts, repeat to a fixed point. An error on curated content or a draft catalog/signal map stops the run (exit 1); nothing is excluded silently.
- `Drafts/CoverageReport.cs`: `coverage.json` (format `spaarke.rules.release-coverage/1`; every draft with status, release path, reason, detail, findings; counts by jurisdiction, IP type, rule type, jurisdiction x IP type; catalogs; widenings; signal maps; warning counts) and `coverage.md`.
- `Commands/AssembleCommand.cs`: usage; refuses a non-empty output folder and one inside the content folder.
- `Commands/UncitedDraftPolicy.cs` + `build-bundle --allow-uncited-drafts`: RV026 on a migrated-draft or helios-draft rule becomes a warning with a note; authored drafts and every other finding are unchanged.

Assembly decisions:

1. **Superseded**: a draft whose `migratedFrom` is non-empty and wholly covered by curated rules' `migratedFrom` (20 US drafts, 7 US spike drafts). No partial overlaps exist.
2. **Deferred (U-14)**: the 14 `_deferred/` drafts and the 2 deferred signal maps stay out (Q-203-3 open: their proceeding subtype is not tested, so they would fire on filings the legacy rule excluded). **Owner decision below.**
3. **Spike drafts**: the 3 EP-PCT spike drafts are not elsewhere and are included under `rules/EP/PAT/`.
4. **Catalog merge**: a draft entry whose code a curated catalog defines is dropped (curated wins): GENERIC 1/1, MIGRATED-PAT 213, MIGRATED-TM 14. 22 of those differ from the curated definition (mostly US codes curated by 205-209 and the three shared milestones).
5. **Systematic failure fixed (rule-preserving)**: with the curated definitions, 467 drafts were unreachable (SA101) because the shared milestones `ASSET.FILING.RECORDED` (US, WO), `ASSET.NATIONAL_PHASE_ENTRY.RECORDED` (US) and `ASSET.REGISTRATION.RECORDED` (US) were curated for the US release. Each Action type a draft rule triggers on is widened to that rule's offices (not `ANY`) and IP types. Only these three changed; widening is computed from the rules, not copied from the draft catalog (which says `ANY` for USPTO notices such as `US.PAT.NOA.MAILED`, wrong to copy).
6. **Signal maps**: a draft map with the name of a curated map is replaced by it (AU-TM, CN-PAT, EM-TM, EP-PAT, US-PAT, US-TM, WO-PAT; tasks 209/512 chose which legacy entries to carry); FR-PAT, UP-PAT, WO-TM are included; the spike US map is replaced by the 209 maps.
7. **UpdateField allow-list**: `--updatable-field asset.dates.expiry` for the 16 FieldDerivation drafts (14 included). The field-write inventory (`notes/block-id-and-field-writes.md` 4.3) lists `dates.expiry` as allowed once IP OQ-3 names the writer; the flag is the documented U-05 stand-in. **Owner/IP decision below.**

Exclusions with errors (6, findings in `coverage.md`): SA123 CN-DES-L3753, CN-PAT-L1400, CN-PAT-L1402, CN-UM-L3754 (a member anchored on a member that is itself anchored on another member: the migration emitted chained anchors); SA231 IL-DES-D3743 and IL-DES-D3744 (both write a different expiry date for the same right). Not fixed: changing an anchor chain or choosing between two expiry readings is a legal reading, not a mechanical transform. Hand-off to the migration owner (task 203 generator: anchor CN member t4 on the same date as t2/t3).

Warnings left (accepted for a draft, listed in the release notes and per rule in the coverage report): RV026 1,445 (no citation, one on each included draft), SA113 385 and SA114 53 (on the draft catalogs), SA131 5 and SA211 2 (on curated US rules of 2027.Q1-draft). The 4 SA104 of the first build are fixed (review F2 below).

## The warning design

Before: a plan carried no tier. `RuleDocument.Assurance` held it and the explainer needed a caller lookup (task 112 decision 2, open question 3).

After (pure core, additive, RulesPurity green):

- `PlanRuleReference.Assurance` (`ContentAssurance?`, JSON `assurance`, omitted when null). The evaluator (`RuleRun`) and the projected next steps (`NextStepFinder`) set it from the rule version. Not an intent-id input: no id changes. A plan written before reads (null). `PlanJson.Parse` of a new plan by an old reader would refuse the unknown property: plans are written and read by the same build today (401 persists the canonical plan and its hash).
- Explanation: `TraceText.Block` uses the reference's tier when the caller passes none; `RenderPlan` prefers the plan's tier over the lookup and adds the header line `Warning: draft - not counsel-verified. Every outcome below comes from a draft rule that counsel has not reviewed: {key} version {n} ({tier}), ...` when the plan has intents; new overload `RuleExplainer.ExplainPlan(OutcomePlan)` needs no lookup and refuses a plan without tiers.
- Plan diagnostics carry no tier (they plan nothing). Not added; say if wanted.
- Snapshot `plan.full.txt` gained the warning line (blessed, one-line diff). `CycleScheduleTests.R4c7_EligibleStart_PlanUnchanged` pinned the plan hash: updated, and it now also proves that removing the `assurance` values gives the pre-213 bytes.

## Tests

| Suite | Before (old code) | After |
|---|---|---|
| `Spaarke.Rules.Tests` new `Plans/PlanAssuranceTests` (7) | 5 fail (2 negatives pass) | 7 pass |
| `Spaarke.Rules.Cli.Tests` new `Bundle/AssembleCommandTests` (6) | 5 fail (old `Program`/`BuildBundleCommand`) | 6 pass |
| `Spaarke.Rules.Cli.Tests` new `Bundle/FullReleaseEvaluationTests` (11: bundle vs manifest + 10 jurisdictions) | n/a (needs the release) | 11 pass |
| `Spaarke.Rules.Tests` | | 2,580 pass |
| `Spaarke.Rules.Cli.Tests` | | 167 pass |
| `Spaarke.Rules.Migration.Tests` | | 251 pass |
| `golden content/docketing` | | 46 rules, 244 cases, 0 failed; fact golden 275 evaluations, 0 failed |

Jurisdiction cases (trigger, rule): US L120, EP L1235, WO L2119, CN L2399, JP L1387, KR L2425, GB L2910, CA L2333, AU L1464, EM DES L2146. Each asserts a CreateTask intent with computed date = base + period, due date on or after it, tier `migrated-draft` on every intent and the warning in the explanation.

## Hand-offs

| To | What |
|---|---|
| 702 | Import `releases/2027.Q1-full-draft` on DEV instead of `2027.Q1-draft` (3.2 MB bundle; `ReleaseManifest.Parse` + `FindBundleMismatch` as in 210). |
| 401 | The persisted plan now has `assurance` on each intent's rule reference (canonical JSON and plan hash change for the same inputs; ids do not). Nothing to change unless a test pins a plan hash. |
| 402 | Stamp or carry the tier onto the created `sprk_event` (or show it from the plan); never drop it. |
| 419 / 601 | Show the warning: `RuleExplainer.ExplainPlan(plan)` (no lookup) or a badge from `intent.Rule.Assurance`. Assert on `AssuranceText.NotVerified`. |
| 114 / 420 | Next steps carry `Rule.Assurance` too. |
| 203 owner | SA123 chained anchors in the 4 CN drafts; SA231 conflicting IL design expiry drafts. |
| 202 (CI) | Optional: a CI step that re-assembles and rebuilds `2027.Q1-full-draft` and compares the hash (as for 2027.Q1-draft). |

## Owner decisions (answered 2026-12-09, "Yes, as recommended")

1. **U-14 deferred drafts (Q-203-3, Q-213-1)**: the 14 stay excluded.
2. **UpdateField allow-list (U-05, IP OQ-3, Q-213-2)**: `asset.dates.expiry` stays allowed for this release; owner's confirmation 2026-12-09.
3. **Release label (Q-213-3)**: renamed `2027.Q1-full-draft` (ADR-015 wording). The folder `releases/2027.Q1-full/` is gone; the bundle was rebuilt under the new id and label (new hash above).

## Review fixes (adversarial review of 76700564df)

- **F2**: `spike/EP-PCT/EP-PAT-ART94-3-P2M.json` starts `ext1`, `ext2`, `ext3` and `bar` on `Outcome(previous, Extended)`, but `PAT.RESP.EXAM` in `drafts/catalog/MIGRATED-PAT.json` had no `Extended` (4 x SA104: an Extended close planned no extension and no bar). Fixed in the draft catalog and in the generator: `CodeRegistry.RegisterDraft` calls `AllowExtended` on a spike member's Task type when another member starts on its `Extended` close, as `FullMigration` already does for T-EXT tiers (`FullMigrationTests.ASpikeTierActivatedOnExtended_*`, fails on the old registry). The release now carries `Extended` on `PAT.RESP.EXAM` (`FullReleaseEvaluationTests.EpExaminationResponse_CanBeClosedAsExtended`).
- **Per-rule warnings**: `DraftOutcome.Warnings` and `AssemblyResult.OtherWarnings`; `coverage.json` writes `rules[].warnings` (included drafts) and `otherWarnings`; `coverage.md` has "Warnings on included drafts, per rule" (all warnings of each draft with one other than RV026, then the RV026-only drafts by jurisdiction, then the other warnings by code and source). `coverage.json` grows from 0.5 MB to 1.1 MB (one RV026 line per draft). Test: `AssembleCommandTests.Assemble_ListsTheWarningsOfEachIncludedDraft` (fails on the old assembler).
- **Decision: no warning code excludes a draft.** Every SA warning on a rule marks a part of it that cannot act (SA104 a member, SA127 a closing Action, SA131 a late fact, SA103 a completion trigger); the rest of the rule still plans. Excluding the rule would drop its live deadlines (in EP-PAT-ART94-3-P2M the 4-month response itself), a worse failure than a flagged dead branch. Rules that can never fire at all are SA101/SA102 errors and are already excluded. The per-rule list makes any such warning visible; after F2 no included draft carries one.
- **F1**: `TraceText.Block` builds "rule " + key again (the space was lost); `PlanAssuranceTests.ExplainPlan_WithoutAnyTier_IsRefused` asserts the exact message for `ExplainPlan`, `ExplainTrace` and `ExplainIntent` (fails on the old text).
- **Tests after the fixes**: Spaarke.Rules.Tests 2,580 pass; Spaarke.Rules.Cli.Tests 169 pass (+2); Spaarke.Rules.Migration.Tests 253 pass (+2); golden 46 rules, 244 cases, 0 failed. `dotnet format whitespace --verify-no-changes` clean on the changed files.

Not done here: the adversarial review pass for this FULL task (one per change set; the main session decides), commit, PR and the task 202 CI run. ArchTests: see the completion report.
