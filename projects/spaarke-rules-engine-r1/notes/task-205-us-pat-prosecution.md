# Task 205 — US patent prosecution pack (draft - not counsel-verified)

Status: complete (2026-12-08). All content is draft: 15 rules `migrated-draft`, 4 `authored-draft`, nothing `verified`.

## What shipped

| Area | Files |
|---|---|
| Rules | `content/docketing/rules/US/PAT/*.json` — 19 rules |
| Catalog | `content/docketing/catalog/US-PAT.json` — 27 Action types (2 milestones), 18 task types |
| Golden cases | `content/docketing/golden/US/PAT/{ruleKey}.json` — 19 files, 67 cases, format `rule-golden-v1` |
| CLI | `src/server/tools/Spaarke.Rules.Cli/Golden/RuleGoldenSuite.cs` (new per-rule runner, finding code `GOLDEN-RULES`); `Commands/GoldenCommand.cs` runs it; `Golden/FactGoldenSuite.cs` doc line |
| Tests | `tests/unit/Spaarke.Rules.Cli.Tests/RuleGoldenSuiteTests.cs` (12 tests, incl. the US-PAT offset-mutation sweep); `CliFixture.cs`; `ValidateCommandTests.cs`; `GoldenCommandTests.PerRuleCases_AreRun` |

### Rules by origin

- Task 004 spike blocks (migrated-draft, all five present): US-PAT-OA-NONFINAL, US-PAT-OA-FINAL, US-PAT-MISSING-PARTS, US-PAT-ISSUE-FEE, US-PAT-371-FORMALITIES.
- Promoted from migration drafts (migrated-draft): US-PAT-RESTRICTION (L177), US-PAT-QUAYLE (L171), US-PAT-RCE (L95), US-PAT-APPEAL-NOTICE (L108), US-PAT-APPEAL-REPLY-BRIEF (L117), US-PAT-OATH-BEFORE-ISSUE-FEE (L105), US-PAT-IDS-FILING (L47), US-PAT-IDS-NATIONAL-STAGE (L3307), US-PAT-PRIORITY-CLAIM (L45, corrected), US-PAT-ABANDONMENT-PETITION (L2950).
- Authored (authored-draft): US-PAT-APPEAL-BRIEF, US-PAT-BENEFIT-CLAIM-PARENT, US-PAT-PROV-12M, US-PAT-PCT-30M.

### Review backlog (not promoted; Q-203-1)

| Reason | Legacy rows |
|---|---|
| Firm-practice reminders (organisation rules, R2) | L1117, L211, L217, L219, L223, L225, L227, L231, L233, L236, L238, L240, L242, L248, L251, L253, L255, L257, L259, L261, L267-T*, L269, L273-T*, L291, L299, L480, L491, L538, L540, L55, L89, L91, L107, L3308, L3309 |
| Program ended (AFCP 2.0, 2024-12-14; COVID program) | L820, L3420 |
| Duplicates | L123 (of L108), L235 (of L117), L3409 (of 371-FORMALITIES), L2908 (of MISSING-PARTS) |
| Stated or uncertain periods (need counsel) | L302, L584, L518, L586, L3749, L120, L294, L766, L793, L1473, L537, L925, L745, L176, L3333, L296, L298, L36-T* |
| First Action Interview pilot | L315, L327, L505, L564 |
| Reexamination mis-mapped to RE | L773, L775, L805, L806, L336, L487, L333 |
| PTE / PTA / reissue / derivation (206 or later; derivation is contentious, U-14) | L2340, L3395, L492, L136, L3178 |
| Other | L316-T*, L3353 |
| Other area | WO L159 (generic PCT 30M) belongs to the WO pack |

## CLI results (final run)

- `validate content/docketing`: 19 rules, 2 catalogs, 0 errors, 0 warnings, exit 0.
- `analyze content/docketing --with-validator --stage publish --ip-filing-types <ip-module-r1 sprk_ipfilingtype_ref.json>`: 0 errors, exit 0, 2 warnings, both accepted:
  - **SA131** US-PAT-BENEFIT-CLAIM-PARENT: `asset.parent.dates.filing` has no milestone that records it. Accepted: the parent's filing date is known when the continuing application is created (it is a fact of the parent link, not a later event).
  - **SA211** slot US-PAT-PRIORITY-CLAIM has a gap when `earliestPriority` is null for UTIL/PLANT. Intended: with no earlier application there is no claim to present.
- `golden`: date 122 active / 0 failed; fact 11 fixtures, 19 rules, 132 evaluations / 0 failed; rule 19 files, 67 cases, 19 of 19 rules / 0 failed. Exit 0.
- `dotnet test tests/unit/Spaarke.Rules.Tests`: 2479 passed.
- `dotnet test tests/unit/Spaarke.Rules.Cli.Tests`: 132/132 passed (after the concurrent R4a-4/R4a-5 changes landed `--allow-no-rules`).
- Final tree run (2026-12-08, with a concurrent task's `rules/US/PAT-MAINT/US-PAT-MAINT-FEE.json` present): validate 20 rules exit 0; analyze exit 0 with SA131 and SA211 (above) plus SA114 on `catalog/US-PAT-MAINT.json` (not this task's); golden: all 67 US/PAT cases pass, but the run exits 1 because US-PAT-MAINT-FEE has no golden case yet. That is the new per-rule requirement working; the maintenance-fee task must add `golden/US/PAT-MAINT/US-PAT-MAINT-FEE.json`.

## Gaps recorded in the rules (G205-xx)

| Id | Gap |
|---|---|
| G205-01 | Restriction requirement shortened period taken as 2 months (MPEP 817); confirm |
| G205-02 | 37 CFR 1.495(c) later-of (30M from priority vs 2M from notice) not modelled; 32M ceiling |
| G205-03 | Priority-claim scope: design, reissue and national stage excluded |
| G205-04 | Bypass continuation copendency taken as the 30M PCT window |
| G205-05 | Certified copy (1.55(f)) not authored: needs a "has claimed PRIORITY link" fact (IP hand-off) |
| G205-06 | Priority restoration and late national entry not modelled (no comparison test) |
| G205-07 | RCE excludes design (37 CFR 1.114(e)) |
| G205-08 | Quayle test widened from RE-only; tier fix |
| G205-09 | Legacy tiers restructured to the spike pattern |
| G205-10 | An after-final reply closes OA-FINAL but not RCE or APPEAL-NOTICE (the bar keeps running) |
| G205-11 | Oath/declaration retriggered on Notice of Allowance |
| G205-12 | IDS window also stays open until the first action on the merits (not modelled; 3M only) |
| G205-13 | Effective dates of authored rules |
| G205-14 | Notice of appeal after a second non-final rejection is not triggered |
| G205-15 | US-PAT-PCT-30M overlaps the WO pack's L159 |

### Design and Hague coverage (task 208 hand-offs G208-08 and G208-14, fixed 2026-12-08)

Draft content, no assurance change. A Hague international design application designating the US (`XX-DES-HD`) has the effect of a US design application (35 U.S.C. 385), is examined, and its procedure decided, as one (35 U.S.C. 389(b)), and the patent rules apply to it except as otherwise provided (37 CFR 1.1061(a); 1.1061(b) excludes only 1.74, 1.84 other than (c), and 1.152-1.154). National design applications: 37 CFR 1.151.

| Rule | Decision | Citation | Golden cases added |
|---|---|---|---|
| US-PAT-RESTRICTION | `XX-DES-HD` added | 37 CFR 1.1064(b) (restriction in a notification of refusal or other action), 1.1063(a)(5) (period under 1.134 and 1.136) | `hague-designation`, `neg-hague-designation-of-another-office` |
| US-PAT-QUAYLE | `XX-DES-HD` added | 35 U.S.C. 389(b); 37 CFR 1.1061(a), 1.1063(a)(5) | same two |
| US-PAT-APPEAL-NOTICE | `XX-DES-HD` added | 35 U.S.C. 134(a), 385, 389(b); 37 CFR 41.31 | same two |
| US-PAT-APPEAL-BRIEF | `XX-DES-HD` added | 37 CFR 41.37; 35 U.S.C. 385, 389(b) | same two |
| US-PAT-APPEAL-REPLY-BRIEF | `XX-DES-HD` added | 37 CFR 41.41; 35 U.S.C. 385, 389(b) | same two |
| US-PAT-OATH-BEFORE-ISSUE-FEE | `XX-DES-HD` added; gap G208-10 added to the rule | 37 CFR 1.1067(b): the oath must be in the application; when a notice of allowability says it is missing, it is due no later than the issue-fee payment date, not extendable under 1.136. Same date as the national check, so no separate gap; the date depends on the Hague issue-fee period (G208-10, open) | same two |
| US-PAT-MISSING-PARTS | DESIGN added to scope; `XX-DES-HD` excluded by a `notIn` test (`matchesNull: true`) | 37 CFR 1.53(f)(1) covers applications given a filing date under 1.53(b) or (d), which national designs are (1.151); a Hague designation's US filing date is the international registration date (35 U.S.C. 384(a)), so 1.53(f) does not apply | `design-application`, `design-continuation`, `design-divisional`, `neg-hague-designation`, `filing-type-missing`; old negative `design-out-of-scope` removed |
| US-PAT-ABANDONMENT-PETITION | DESIGN added to scope; US-DES-APP/CON/DIV and `XX-DES-HD` added | 37 CFR 1.181(f) applies to national designs (1.151) and to Hague designations (1.1061(a), 1.181 not excluded by 1.1061(b)) | `design-application`, `design-continuation`, `design-divisional`, `hague-designation`, `provisional-not-listed`, `neg-hague-designation-of-another-office`; old negative `design-out-of-scope` removed |

Behaviour change to note: US-PAT-MISSING-PARTS had no filing-type test; with the Hague exclusion, a patent whose filing type is unknown is now reported as a missing fact (FR-03) instead of planned (golden `filing-type-missing`). It still fires for US-PAT-PROV (37 CFR 1.53(g) is the provisional counterpart; not changed here). Golden: US/PAT +21 cases (14 positives that fail on the previous rules, 7 negatives); dates checked with an independent script (AddMonths with month-end clamp, forward roll over weekends and `calendars/USPTO.json` closed days), not with the engine. `analyze` output byte-identical before and after (7 warnings, none on these rules).

## Owner / counsel questions

- Q-205-1: on a final rejection, three parallel option blocks (OA-FINAL, RCE, APPEAL-NOTICE) or one block with option members?
- Class of IDS, reply-brief and petition tasks: kept Mandatory from legacy; confirm.
- G205-01, G205-02, G205-04, G205-13 above.
- MS-04: should NOA or abandonment close open items as Completed rather than NotApplicable?
- Q-R3b-1 (still open).
- Paris 12M foreign-filing deadline: owned by the foreign-office packs or a generic pack, not US/PAT.

## IP code check (coordinator message)

Every code used is in the IP 017 lists: filing types US-PAT-UTIL/CON/CIP/DIV/BYP/NS/RE/PLANT/PROV, US-DES-APP/CON/DIV, WO-PAT-PCT, US-TM-APP (negative cases); no link-type or stage tests in the rules; lifecycle PENDING/CLOSED only in the CLI example-rule cases. **No out-of-list codes — nothing to hand off.**

## Hand-offs

- **Main session**: move the milestones ASSET.FILING.RECORDED and ASSET.NATIONAL_PHASE_ENTRY.RECORDED from `catalog/US-PAT.json` to `catalog/GENERIC.json` before 207/208 (duplicate-code risk); task 205 must not edit GENERIC.
- **Main session**: the independent adversarial review of this change set did not run (concurrent-subagent limit at the time); run it with the wave review. A focused self-check covered the claim-timing formulas (later of 4M/16M, combined slot = max(F+4M, min(parent, priority)+16M)) and the runner's fail-closed paths.
- **Main session / R4a agent**: keep the `RuleGoldenSuite.Run(tree)` line in `GoldenCommand.cs` and the `PerRuleCases_AreRun` test when landing R4a-5.
- **Maintenance-fee task (PAT-MAINT, in progress)**: add `golden/US/PAT-MAINT/US-PAT-MAINT-FEE.json` in `rule-golden-v1` (see `golden/US/PAT/*.json`), or `golden` fails the tree; resolve SA114 (PAT.MAINT.FEE.DISCOUNTED never created).
- **206**: shared US/PAT rules already cover design prosecution; PTE/PTA backlog rows above.
- **207**: ABANDONED.NOTICE is now PATENT/DESIGN only; trademark needs its own code.
- **208**: OA, issue fee, appeal, restriction and Quayle rules already include DESIGN; do not duplicate.
- **209**: signal map must map ELC, A.QU, APRB, IDS, OATH etc. to the new codes (legacy ACTION.* codes renamed).
- **212**: counts — 19 rules (15 migrated-draft, 4 authored-draft), 67 golden cases, 2 accepted warnings (SA131, SA211), 15 gaps.
- **IP module**: a "has claimed PRIORITY link" fact (G205-05).

## Deviations

- `TASK-INDEX.md` and `current-task.md` not updated: the dispatch forbids it (main session owns them).
- Scope: the per-rule golden runner (CLI) was added because the acceptance criterion "golden passes 100% for US/PAT" had no runner (`golden` reported per-rule cases as "not run"). It lives in the CLI, not in `Spaarke.Rules`; no core source was changed.
- `CliFixture.Seed()` now copies only GENERIC, calendars and the date/fact golden suites so area content committed by the packs does not leak into fixture trees.
