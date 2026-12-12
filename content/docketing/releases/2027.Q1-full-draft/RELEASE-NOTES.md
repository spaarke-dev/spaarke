# Release 2027.Q1-full-draft (docketing/full/2027.Q1-full-draft)

> **Draft - not counsel-verified.** Built on the owner's direction of 2026-12-09, "use the full rule set": every migrated draft of every jurisdiction runs, with a warning, instead of being held back. Nothing is `verified` (`assuranceCounts.verified = 0`, ADR-015). 1,474 of the 1,491 rules are `migrated-draft`: assembled from the legacy rules database by the migration tool (task 203), with no citation and, except for the 46 US rules, no golden case and no human review. Do not present any date or Task this release produces as legal advice.

## Identity

| Item | Value |
|---|---|
| Release id | `docketing/full/2027.Q1-full-draft` |
| Version label | `2027.Q1-full-draft` |
| Bundle hash | `sha256:ac96b139f1794c74ea2ac0d22219b3d12f2a5542e1823ce079aec7041b0b6383` |
| Bundle size | 3,179,049 bytes (`bundle.json`) |
| Bundle format / schema | 1.0 / 1.0 |
| Effective date | none (optional for a draft, OQ-201-2); the importer or task 702 sets `sprk_effectivefrom` |
| Engine version | 1.0.0 (assembly version, OQ-201-1) |
| Date library / tzdb | NodaTime 3.3.7 / 2026f |
| Build time | not recorded |
| Determinism | two builds into two folders gave byte-identical `bundle.json` and `manifest.json` |

## How it is built

The drafts cannot simply be moved into `content/docketing/rules/`: the golden runner requires a per-rule golden case for every rule there, and `content/docketing/drafts/` is the migration tool's output (it regenerates it). So the release is assembled into a working folder outside the repository and built from there. The only change under `content/docketing` for it is in the drafts: `drafts/catalog/MIGRATED-PAT.json` lets `PAT.RESP.EXAM` be closed as `Extended` (review F2, below), and the migration tool now emits that itself.

From the repository root (the CLI is `src/server/tools/Spaarke.Rules.Cli`; `{work}` is any empty folder outside `content/docketing`):

```
dotnet run --project src/server/tools/Spaarke.Rules.Cli -- assemble content/docketing --drafts content/docketing/drafts --out {work} --report content/docketing/releases/2027.Q1-full-draft --label 2027.Q1-full-draft --updatable-field asset.dates.expiry
dotnet run --project src/server/tools/Spaarke.Rules.Cli -- build-bundle {work} --release-id docketing/full/2027.Q1-full-draft --version-label 2027.Q1-full-draft --allow-uncited-drafts --updatable-field asset.dates.expiry --out content/docketing/releases/2027.Q1-full-draft
```

`assemble` (task 213):

1. Copies the curated release content (`calendars`, `catalog`, `parameters`, `signal-map`, `rules`) unchanged.
2. Adds each draft rule under `rules/{JUR}/{AREA}/`, except: a draft whose legacy rules (`migratedFrom`) are all covered by a curated rule (superseded); a draft task 203 deferred under `_deferred/` (U-14); a key or path already taken.
3. Adds the draft catalogs without the entries the curated catalogs already define (the curated definition wins). Where a draft rule triggers on an Action type whose definition does not reach that rule's offices or IP types, the Action type's scope is widened to them (the rule is not changed). This fixes the one systematic failure found: the shared milestones `ASSET.FILING.RECORDED`, `ASSET.NATIONAL_PHASE_ENTRY.RECORDED` and `ASSET.REGISTRATION.RECORDED` were curated for the US release only (scope US, WO), which left 467 draft rules unable to fire (SA101). The widening is listed in `coverage.md`.
4. Adds the draft signal maps no curated map replaces (`FR-PAT`, `UP-PAT`, `WO-TM`).
5. Validates (publish stage) and analyses the tree, leaves out each draft rule with an error, with its findings, and repeats until none is left.
6. Lists every warning left on each included draft, per rule: `coverage.json` (`rules[].warnings`, and `otherWarnings` for the warnings on catalogs and curated content) and `coverage.md` ("Warnings on included drafts, per rule"). No warning code leaves a draft out (see "Review fixes").

`build-bundle --allow-uncited-drafts` turns RV026 (no citation) on a `migrated-draft` or `helios-draft` rule into a warning; an `authored-draft` without a citation, and every other error, still stops the build. `--updatable-field asset.dates.expiry` is the UpdateField allow-list stand-in (U-05) for the 14 FieldDerivation drafts that derive the expiry date; the owner confirmed on 2026-12-09 that `asset.dates.expiry` stays allowed for this release (Q-213-2).

## The warning

Every intent a rule plans now names its rule's tier on the rule reference (`PlanRuleReference.assurance`, an optional field added to the plan JSON; intent ids unchanged). The plan explanation (`RuleExplainer.ExplainPlan`) opens with `Warning: draft - not counsel-verified. Every outcome below comes from a draft rule that counsel has not reviewed: {rule} version {n} ({tier}), ...`, and each intent's block keeps its `Assurance:` line. Projected next steps carry the tier too. A host must show it (tasks 401, 402, 419, 601).

## Contents

1,534 artifacts: 1,491 rules, 18 catalogs, 16 signal maps, 6 calendars, 3 parameter sets.

| Tier | Artifacts | Of which rules |
|---|---|---|
| `migrated-draft` | 1,492 | 1,474 |
| `authored-draft` | 42 | 17 |
| `helios-draft` | 0 | 0 |
| `verified` | 0 | 0 |

| Source | Rules |
|---|---|
| Curated US rules (release 2027.Q1-draft, unchanged) | 46 |
| Migrated drafts (task 203) included | 1,445 |
| Total | 1,491 |

Drafts read: 1,492 (1,468 under `drafts/rules`, 10 under `drafts/spike`, 14 under `drafts/_deferred`). Included 1,445; excluded 47, each listed in `coverage.json` / `coverage.md`:

| Reason | Drafts | Detail |
|---|---|---|
| superseded | 27 | 20 US drafts and 7 US spike drafts whose legacy rules the curated US rules cover (tasks 205-208 promoted them) |
| deferred-u14 | 14 | held by task 203 under `_deferred/`: the legacy proceeding subtype is not tested, so each would apply to filings the legacy rule excluded; owner question Q-203-3 |
| error-findings | 6 | SA123 (a member anchored on a member that is itself anchored on another member): CN-DES-L3753, CN-PAT-L1400, CN-PAT-L1402, CN-UM-L3754. SA231 (two rules write different expiry dates for the same design right): IL-DES-D3743, IL-DES-D3744 |

Draft rules by jurisdiction (196 jurisdiction folders; top 15 by included; `MULTI` = several offices, `ANY` = any office):

| Jurisdiction | Included | Excluded |
|---|---|---|
| MULTI | 206 | 1 |
| EP | 121 | 2 |
| US | 108 | 30 |
| ANY | 86 | 0 |
| WO | 66 | 0 |
| AP | 33 | 0 |
| CN | 30 | 4 |
| JP | 26 | 0 |
| DK | 24 | 0 |
| CA | 20 | 0 |
| TW | 20 | 0 |
| EM | 19 | 1 |
| OA | 19 | 2 |
| KR | 18 | 2 |
| BG | 16 | 0 |

By IP type (a rule with several types counts under each): PATENT 824 included / 24 excluded, TRADEMARK 346 / 15, DESIGN 322 / 23, UTILITY_MODEL 63 / 2. By rule type: DeadlineFamily 1,386 / 43, CycleSchedule 45 / 2, FieldDerivation 14 / 2.

## Checks run for this release

| Check | Result |
|---|---|
| `assemble` (validate at publish with `--allow-uncited-drafts`, analyze at load) | 1,491 rules, 18 catalogs, 16 signal maps: 0 errors after 6 exclusions (2 passes); warnings RV026 1,445, SA113 385, SA114 53, SA131 5, SA211 2. On the included drafts the only warning is RV026 (1,445 drafts, one each); the SA113/SA114 warnings are on the draft catalogs, and SA131 5 and SA211 2 on curated US rules of 2027.Q1-draft |
| `build-bundle --allow-uncited-drafts` | `Checked 1534 release file(s): 0 error(s), 1445 warning(s)` (each RV026); without the flag: 1,445 errors, no bundle |
| `golden` on `content/docketing` | unchanged: 46 rules, 244 cases, 0 failed. The drafts have no golden cases |
| Full-release evaluation (`FullReleaseEvaluationTests`) | the committed bundle matches its manifest and carries this release id and label; `PAT.RESP.EXAM` can be closed as `Extended`; one representative trigger each for US, EP, WO, CN, JP, KR, GB, CA, AU and EM plans a deadline, every intent carries its tier, the explanation shows the warning |

## Known gaps (in addition to every gap of 2027.Q1-draft, which this release contains)

- **No citations, no golden cases, no review** for the 1,445 migrated drafts. The draft gap codes (MG-01 to MG-17, MS-*) stay in each rule's `gaps` field.
- **Calendars exist only for USPTO, EPO and WIPO.** Drafts for other offices roll `none` (MG-01): a due date on a weekend or holiday is not moved.
- **Several offices in one rule, no shared calendar** (MG-02); legacy subtypes with no IP filing-type code left out of the test (MG-03); proposed fact names (MG-04); text-matched Action names (MG-05); legacy "Filing Date" possibly a deemed date (MG-17, 145 drafts). See `projects/spaarke-rules-engine-r1/notes/task-203-migration-full.md`.
- **Most migrated Action types are reachable only by hand.** Signal maps exist for 13 office/area pairs (11 curated by task 512, 2 by task 209) plus 3 small draft maps; the 7 draft maps a curated map replaces (and the spike US map) are not carried (their dropped entries are listed in task 512's G512-09/-10). SA113 warns about 385 Action types nothing records automatically.
- **Widened Action types**: the three shared milestones now apply at every office a draft rule needs (see `coverage.md`). Whether each office records these dates is not verified.
- **Excluded**: the 14 U-14 drafts (Q-203-3; the owner confirmed on 2026-12-09 that they stay excluded, Q-213-1) and the 6 drafts with analysis errors stay out until fixed.
- **Label**: first built as `2027.Q1-full`; renamed `2027.Q1-full-draft` on the owner's answer of 2026-12-09 (Q-213-3), so the label says `draft` as ADR-015 asks. The bundle was rebuilt under the new label; no `2027.Q1-full` release remains.

## Review fixes (task 213 adversarial review, 2026-12-09)

- **F2, a tier that could never start.** In `spike/EP-PCT/EP-PAT-ART94-3-P2M.json` the members `ext1`, `ext2`, `ext3` and `bar` start when the previous member is closed as `Extended`, but the draft Task type `PAT.RESP.EXAM` allowed only `Completed`, `Abandoned` and `NotApplicable` (4 SA104 warnings): closing the response as Extended planned neither the extensions nor the bar date. `drafts/catalog/MIGRATED-PAT.json` now lists `Extended` for `PAT.RESP.EXAM`; the migration tool (`CodeRegistry.RegisterDraft`) allows `Extended` on a spike member's Task type whenever another member starts on it, as it already did for its own T-EXT tiers, so a re-run keeps it. SA104 is now 0.
- **No warning code excludes a draft.** A warning marks one part of a rule (SA104 one member, SA127 one closing Action, SA131 one late fact); the rest of the rule still plans, and leaving the rule out would lose its live deadlines, which is worse than a flagged dead branch. Whole-rule failures (SA101, SA102) are errors and already exclude. Instead every warning is listed per rule in the coverage report; today no included draft has any warning other than RV026.
- **F1, the refusal message.** An explanation refused for want of a tier reads "No assurance tier is known for rule {key} version {n}; ..." again (the space after "rule" was lost in task 213), and `PlanAssuranceTests` asserts the exact text.
