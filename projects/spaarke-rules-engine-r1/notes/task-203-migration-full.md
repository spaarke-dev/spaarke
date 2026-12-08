# Task 203: full migration (all jurisdictions, taxonomy mapping)

> Draft - not counsel-verified. Every draft is `migrated-draft`; codes, kinds, categories and fact names are proposals.
> Date: 2026-12-08. Branch `work/spaarke-rules-engine-r1`.

## What was built

| Area | Files | Purpose |
|---|---|---|
| Taxonomy | `src/server/tools/Spaarke.Rules.Migration/Taxonomy/` (`OfficeTaxonomy`, `FilingTypeTaxonomy`, `FactTaxonomy`, `CodeTaxonomy`, `ConditionTranslator`) | Legacy jurisdictions → ST.3 offices and calendars; subtypes/relationships/procedures → IP filing-type codes (IP reference list at commit ce84261759, 47 codes) or route/kind codes; IPRight date fields → asset facts; legacy names → Action/Task type codes (identity by code, never label); legacy condition groups → schema v1 tests |
| Emit | `.../Emit/` (`FullMigration`, `FullModel`, `CodeRegistry`, `FullGaps`) | Every active rule → DeadlineFamily (heads + T-MISS/T-EXT tiers + CLOSE closings by the Task label chain), CycleSchedule (IP-CYCLE1 + T-RECUR), FieldDerivation (IP-DERIVE), signal-map entries (DOC-ACTION, DOC-TASK) or catalog entries (MANUAL-ACTION); the draft catalog; a per-rule ledger |
| Report | `.../Reports/FullCoverageReport.cs` → `content/docketing/migration/reports/coverage-full.json` | Every rule accounted for, per office, against the 005 targets, with U-14 handling |
| Wiring | `MigrationRunner`, `Program` (`migrate` command, `--full-drafts`), `DraftValidation` (full tree) | `dotnet run --project src/server/tools/Spaarke.Rules.Migration -- all coverage regression migrate` |

## Deviations from the POML (directional steps)

1. **Layout.** The POML says `drafts/{JUR}/`. The task 200 CLI expects a content root (`catalog/`, `signal-map/{JUR}-{AREA}.json`, `rules/{JUR}/{AREA}/{file}.json`), so `content/docketing/drafts/` is a content root: `catalog/GENERIC.json` + `catalog/MIGRATED-{AREA}[-n].json`, `signal-map/{OFFICE}-{AREA}.json`, `rules/{JUR}/{AREA}/{ruleKey}.json`. A rule over several offices goes under `rules/MULTI/`. U-14 items go under `drafts/_deferred/` (same shape). The task 004 spike drafts stay byte-identical under `drafts/spike/`; their codes are registered in the draft catalog.
2. **Validation stage.** `Spaarke.Rules.Cli validate content/docketing/drafts --stage load` (0 errors). The default stage `publish` fails every migrated draft on RV026 (no citation), by design: migrated drafts carry no sources until counsel adds them.
3. **Spaarke.sln** not edited (dispatcher override); both migration projects are already in it (commit e28d153c11).

## Results (real legacy data, 3,415 rules)

- Converted 2,589 (spike 443 included): 1,417 DeadlineFamily, 45 CycleSchedule, 16 FieldDerivation, 300 signal entries, 311 manual Action types; 893 Action types and 652 Task types in the draft catalog. 0 drafts removed by the validator. Signal conflicts removed: 5 (MG-15).
- U-14: 19 rules deferred into 16 files under `_deferred/`; 69 listed only (no contract IP type). Excluded from every target.
- Not converted: 678, each with a reason in `coverage-full.json` (`notConverted`, `notConvertedReasons`). Inactive: 60.
- 005 targets: 64 Q10 buckets (62 within, 2 flagged as in 005), EP 402 and WO-patent 190 within, all 3,415 rules accounted for.
- **Escalated**: `all.automatic.converted` 1,537 of 1,734 (88.6%). See the owner block below.
- Regression 2020-10-02 (now count-gated, see wave 3b): 449/564/279 against 448/563/280, 0 unexplained, case-051 4/4.

## Gaps (MG ids; each draft lists those that affect it)

| Id | Meaning |
|---|---|
| MG-01 | Office has no calendar yet (only USPTO, EPO, WIPO): roll none |
| MG-02 | Several offices, no shared calendar: roll none |
| MG-03 | A subtype has no filing-type code at an office (or is U-14): left out of the test |
| MG-04 | Proposed asset fact name (publication, allowance, nationalFiling, divisionalFiling, regulatoryApproval, order, parent.officeCode, expiry) |
| MG-05 | Text match on the Action type enumerated (1 to 5 names) |
| MG-06 | "Claims priority" / "first priority number set" tested as earliestPriority is set |
| MG-07 | Proposed milestone Action type recording an asset date (R5) |
| MG-08 | Catalog kinds/categories/outcomes are proposals |
| MG-09 | Not statutory → Recommended |
| MG-10 | Non-ST.3 legacy jurisdictions dropped from scope |
| MG-11 | One draft per trigger Action (schema v1 has one trigger) |
| MG-12 | Tiers and closings merged by the legacy Task label chain |
| MG-13 | U-14 deferred, proceeding subtype not tested |
| MG-14 | Final due before due date: not drafted |
| MG-15 | Conflicting signal entries removed |
| MG-16 | Procedure/relationship with no filing-type code tested on `filingType.routeCode` / `filingKindCode` (review Q6.2 values); "National or Divisional" read as the national route |

## Wave 3b review fixes (done in this task)

- **R3b-12** `RegressionReport`: `Passed` now also requires each change count within ±5% of the expected counts (review Q8.2 by default; `--expect-changes c,o,f` for fixtures). The explanation side reads the raw table rows, not the normaliser's output, so a generated change can no longer explain itself. The report states the shared-lookup limit (`diff.limit`).
- **K3** `DraftValidation`: a draft the validator accepts but the model cannot parse is now an error (fail closed, exit 7).

## Hand-offs

- IP contract owner: proposed fact names (MG-04) and route/kind values (MG-16); utility-model filing types outside CN/DE/FR/JP/KR; a filing kind for a legacy "Priority" filing.
- Task 413/420 (or whoever owns content review): 268 offices have at least one automatic rule unconverted; `officesBelowAutomatic` lists them.
- Legacy two-letter jurisdiction codes are trusted as ST.3 (for example `ZN` appears); a check against the real ST.3 list is not done here.

## 🔔 Human Input Required (owner)

**Situation.** Task 005 set no per-office conversion target; it classified each rule (automatic A / light correction B / rewrite C). Of the 1,734 active, in-scope rules it called automatic, 1,537 are in a draft and 197 are not. That leaves 268 of 270 offices with at least one automatic rule unconverted (most offices by 1 to 15 rules). In aggregate, office-rule pairs converted (56,315) exceed 005's automatic count (55,874), because many B and C rules converted too. Reasons for the 197: 119 legacy subtypes with no IP filing-type code (utility models outside 5 offices; the "Priority" subtype), 46 relationship tests mixing route and kind values or testing "no parent", 7 provisional outside the US, 25 others.

**Options.**
1. Accept 88.6% automatic conversion for r1 and treat the 197 as review backlog (listed in `coverage-full.json`).
2. Extend the IP contract (utility-model filing types, a priority filing kind, a "no parent" fact) and re-run; the tool picks them up with no code change beyond the taxonomy tables.
3. Allow the migration to drop a subtype test it cannot express (broader applicability, low confidence, flagged).

**Recommendation.** 1 now plus 2 with the IP contract owner. Option 3 is a legal reading (rules would fire on filings the legacy rule excluded) and is not taken without counsel.

## Owner questions

- Q-203-1: Option above (automatic-conversion shortfall).
- Q-203-2: G11 — a "not equal" test on a nullable fact (parent office, route) matches null (`matchesNull: true`). Confirm.
- Q-203-3: U-14 still unanswered: deferred rules stay under `_deferred/`.
- Q-203-4: Offices with no calendar (all but USPTO/EPO/WIPO) roll `none` (MG-01). Every roll is new content either way.
- Q-203-5: Signal sources for offices other than USPTO/EPO/WIPO/EUIPO are named `OFFICE_{CC}`; confirm the naming.
