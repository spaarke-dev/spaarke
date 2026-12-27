# Task 203: full migration (all jurisdictions, taxonomy mapping)

> Draft - not counsel-verified. Every draft is `migrated-draft`; codes, kinds, categories and fact names are proposals.
> Date: 2026-12-08. Branch `work/spaarke-rules-engine-r1`.

## What was built

| Area | Files | Purpose |
|---|---|---|
| Taxonomy | `src/server/tools/Spaarke.Rules.Migration/Taxonomy/` (`OfficeTaxonomy`, `FilingTypeTaxonomy`, `FactTaxonomy`, `CodeTaxonomy`, `ConditionTranslator`) | Legacy jurisdictions → ST.3 offices and calendars; subtypes/relationships/procedures → IP filing-type codes (IP reference list at commit ce84261759, 47 codes; 6d782a301d, 50 codes, since wave 4a) or route/kind codes; IPRight date fields → asset facts; legacy names → Action/Task type codes (identity by code, never label); legacy condition groups → schema v1 tests |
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
| MG-04 | Proposed asset fact name (expiry; parent office is the contract fact `asset.parent.officeSt3Code` since wave 4a) |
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
| MG-17 | Legacy "Filing Date" may be a deemed date (wave 4a, below); settled for PCT phase rights: the international filing date (task 203b) |
| MG-18 | Legacy "Filing Date", but on a PCT phase right the period counts from the entry: a draft for those rights only (task 203b, `task-203b-international-filing-date.md`) |
| MG-19 | Two readings of the period, mostly on a PCT phase right: the draft gives the earlier date until a patent attorney has answered (task 203b, same note) |
| MG-20 | A fee due with the entry that the legacy rule leaves out for a PCT phase right: a new draft for those rights (task 203b, same note) |

## Wave 3b review fixes (done in this task)

- **R3b-12** `RegressionReport`: `Passed` now also requires each change count within ±5% of the expected counts (review Q8.2 by default; `--expect-changes c,o,f` for fixtures). The explanation side reads the raw table rows, not the normaliser's output, so a generated change can no longer explain itself. The report states the shared-lookup limit (`diff.limit`).
- **K3** `DraftValidation`: a draft the validator accepts but the model cannot parse is now an error (fail closed, exit 7).

## Wave 4a fixes (review R4a-1..3, 2026-12-08)

Filing-type input: IP task 017 export `scripts/seed-data/reference/sprk_ipfilingtype_ref.json` read from `origin/work/spaarke-ip-module-r1` at commit 6d782a301d (50 rows; branch not checked out). `FilingTypeTaxonomy.Codes` now carries each code's offices, route and kind. New mappings: `XX-PAT-PROV` (provisional subtype and provisional flag at AU, IN), `XX-UM-REG` / `XX-UM-REGPCT` (utility-model original / national phase at AP, OA). The migration uses no link-type codes, so the contract-style required-link codes change nothing here.

- **R4a-2.** Parent-country tests read `asset.parent.officeSt3Code` (contract 1.3.0) and no longer carry MG-04. `matchesNull: true` (G11) is kept on "not equal"; reading a child of a null `parent` as null is fixed on the reader side (fix D).
- **R4a-3.** A procedure (Divisional, Madrid), relationship or provisional-flag test uses filing-type codes only when every (office, IP type) pair of the rule has one. Otherwise the office-independent route/kind test (`RouteOrKind`, MG-16) is used when it expresses the legacy value; a value with no route/kind equivalent is not converted ("relationship to parent with a filing-type code at only some offices", none in the real data). Pairs of an IP type the value cannot apply to (a national phase of a design) count as missing too; the route/kind test reads the same for them.
- **R4a-1. The rule implemented.** Legacy "Local Filing Date" / "National Filing Date" is the date the right was filed at the office. Evidence: rules 1781 and 1394 (national phase: the entry date, review 2026-12), and the divisional rules (CA 3168: "local filing date on or after 2019-10-30", the CA divisional transition, next to a due date from "Filing Date"; CN 1398 request for examination 2 months from it) `[Judgment]`. So the fact follows the filing types the rule's `in` tests (code, route, kind; subtype test included; intersected) admit in the IP reference list: only `PCT_NATIONAL_PHASE` / `REGIONAL_PCT_PHASE` routes → `asset.dates.nationalPhaseEntry`; only routes filed at the office itself (`NATIONAL`, `REGIONAL`, `EU_WIDE`) → `asset.dates.filing`, the right's own filing date. No such test, a mix of both groups, or another route (international registration, designation, validation) → no single fact: the rule is not converted, reason "local filing date with no single asset fact". `notIn` tests are not used to decide (they narrow nothing for certain).
- **Re-check of the 43 drafts on nationalPhaseEntry** (41 in the review plus 2 with only a range test): 30 stay (PCT phase only); 11 move to `asset.dates.filing` (divisional only: ANY-PAT-L2873, CA-PAT-L3168, CA-PAT-L3170, CN-PAT-L1398, DE-PAT-L3443, EP-PAT-L1744, EP-PAT-L1808, EP-PAT-L4025, JP-PAT-L2897, KR-PAT-L2012, MULTI-PAT-L3482); 2 are no longer converted (BR-PAT-L3344 original or national phase; IN-PAT-L2624 divisional or national phase). Rule 2899 (CLOSE, not converted before) now reports this reason first.

Changed drafts (197 files, compared semantically stage by stage; a file can have several causes): R4a-2 126, R4a-3 19, R4a-1 14 (11 changed, 2 removed, 1 catalog), taxonomy update 53 (6 new UM drafts, 44 changed rules, 3 catalogs), other 0.

| Count | Before | After |
|---|---|---|
| Converted (spike included) | 2,589 | 2,593 |
| DeadlineFamily drafts | 1,417 | 1,421 |
| `all.automatic.converted` | 1,537 / 1,734 | 1,540 / 1,734 |
| Not converted | 678 | 674 |
| … no IP filing-type code for its legacy subtypes | 257 (automatic 119) | 251 (automatic 116) |
| … local filing date with no single asset fact | 0 | 3 |
| … closing rule has conditions beyond its trigger | 5 | 4 |
| … every other reason | unchanged | unchanged |
| Offices with an automatic rule unconverted | 268 | 268 |

Gates: Migration tests 230 pass; regression 2020-10-02 pass (449/564/279, case-051 4/4); `Spaarke.Rules.Cli validate content/docketing/drafts --stage load` 0 errors; validator removed 0 drafts.

Open: a legacy rule over both an original and a national phase filing (BR 3344) means "filing date, or the phase entry date on the PCT route", which `firstNonEmpty(nationalPhaseEntry, filing)` would express; not done (a reading, not a mapping). On divisionals the legacy "Filing Date" may be the parent's (deemed) date while "Local Filing Date" is the divisional's own (CA 3168 uses both): both now read `asset.dates.filing`; whether contract `dates.filing` on a divisional is its own or the deemed date is a question for the IP owner.

## R4a-8: legacy "Filing Date" may be a deemed date (2026-12-08)

IP clarified that `asset.dates.filing` is always the right's own filing date; a divisional's or continuation's deemed date comes from `asset.parent.dates.filing` or a right ancestor in `parentChain`, and which one applies is rule logic. Legacy "Local Filing Date" is the right's own date and is unchanged. Legacy "Filing Date" may hold the deemed date, so **MG-17** ("may be a deemed date on a right with a parent; the draft anchors on the right's own filing date; review whether the deadline counts from `parent.dates.filing`, a `parentChain` ancestor or `earliestPriority`") is added to every draft that reads it (a condition, or the base of the due or final date, the cycle's first period or a derived date) when the rule can apply to a right with a parent. The anchor is not changed: choosing the ancestor is a legal reading. `FactTaxonomy.CanHaveParent` decides: the filing types of the rule's offices and IP types (generic `XX-` codes at every office but WO) narrowed by the rule's `in` tests on filing-type code, route and kind (the fix C intersection), then any type in `FilingTypeTaxonomy.CodesWithParent` (the 31 IP reference rows with `sprk_parentrule` = required parent, 24, or required link types, 7). Fail safe: a test on the parent's office, or no remaining filing type, counts as "can have a parent". MG-17 makes confidence low (`Confidence`); every flagged draft was already low, so no confidence changed.

The legacy "Priority Else Filing Date" is flagged the same way (coordinator decision): on a divisional or continuation with no priority claim `firstNonEmpty(earliestPriority, filing)` falls back to the right's own filing date, which is the wrong anchor (the deemed date comes from the parent). Same mechanics: MG-17, anchor unchanged, confidence low (`FactTaxonomy.ReadsLegacyFilingDate` covers both fields). The Madrid basic-mark link (`WO-TM-IR`) stays parent-capable.

**145 drafts flagged** (138 reading "Filing Date", 7 more reading "Priority Else Filing Date"; 1,510 drafts in all); the other 1,365 are byte-identical to before. Re-run counts are unchanged (2,593 converted, 674 not converted, 1,540 / 1,734 automatic, regression 449/564/279 with case-051 4/4). The only changes are the `gaps` entry and the MG-17 line in `coverage-full.json`. Not flagged and left as is: rules limited to original filing types or other filing types with no parent, and Local Filing Date rules (the divisional-only drafts of R4a-1, for example CA 3168, CN 1398, EP 1744). Task 004 spike drafts are not touched. Review of the 138 is the hand-off to the content owners (205-207 check promoted rules).

## Hand-offs

- IP contract owner: proposed fact names (MG-04) and route/kind values (MG-16); utility-model filing types outside AP/CN/DE/FR/JP/KR/OA; a filing kind for a legacy "Priority" filing.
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
