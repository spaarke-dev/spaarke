# Task 016 notes: the 47 filing types (2026-12-08)

> **Environment**: spaarkedev1 (dev only). **Owner OK** (chat 2026-12-08): "Yes, run wave 3". Content is draft from design v0.4.3 section 5.5.4 and the Helios vocabulary; every row has content version 1.0.0 and a source note (NFR-08); no counsel gate.
> **Seed file**: `scripts/seed-data/reference/sprk_ipfilingtype_ref.json` (47 rows, primary keys kept). **Export entry**: `Export-ReferenceData.ps1` (`sprk_ipfilingtype_ref`).

## Live writes to dev

| What | Detail |
|---|---|
| 47 rows in `sprk_ipfilingtype_ref` | Upserted by alternate key `sprk_code` (scratch script, not committed). Dev count before: 0; after: 47 (24 patent, utility model and SPC; 13 trademark; 10 design) |
| Schema | **None.** No column and no choice value was added (see decisions 1 and 2) |

## How an office set is expressed (for tasks 022, 036, 040)

An office is valid for a filing type when **it is in `sprk_officecodes`** OR **it matches the treaty group**. Both columns may be set (union).

- A treaty group other than None matches an office whose flag is Yes **and whose kind is National** (task 011 notes: regional rows EP, EA, AP, OA, EM, BX also carry flags). The regional rows that are designatable (Madrid and Hague members EM, BX, OA) are therefore named in the office list of `XX-TM-MD` and `XX-DES-HD`.
- Treaty group None with an **empty office list** means any office of kind National (the convention task 010 documents; used by `XX-PAT-APP`, `XX-TM-APP`, `XX-DES-APP`). Treaty group None with a list means those offices only.
- Where the design names an office set that has no office flag (offices with divisionals, utility models, division, series marks, re-registration) the set is an explicit office list of ST.3 codes. Lists are drafts, unverified, and are extended by reference-data release.
- A generic row (`XX-...`) and an office-specific row can both be valid at the same office (for example `XX-PAT-APP` and `US-PAT-UTIL` at US; `XX-PAT-NP` and `US-PAT-NS` at US). Superseded 2026-12-08 (`notes/decisions.md`, rules engine R4c-1): the BFF refuses the generic row where an office-specific row shadows it (`ip_filingtype_generic_shadowed`, task 022), and the wizard offers the office-specific row.

## Decisions and deviations

1. **No new treaty-group values** (acceptance criterion 9). "Any national office" = group None + empty list + kind National. The other design sets are office lists. The six task 010 values are unchanged.
2. **No EPC extension or validation flags** on the office table (criterion 8). `XX-PAT-VAL` expresses "any EPC, extension or validation state" as group Any EPC state (kind National) plus the list `BA,GE,KH,MA,MD,TN` (EPC extension state BA; validation states GE, KH, MA, MD, TN; draft, unverified). Fact contract 1.3 lists `EPC_EXTENSION` and `EPC_VALIDATION` as treaty codes: no seeded office has them and no rule here needs them, so they stay out until an office is seeded that needs the flag (then add two columns in task 011's script).
3. **`XX-SPC`** "EU and EEA offices": group Any EU member state plus the EEA states `IS,LI,NO`. Draft.
4. **`XX-TM-REREG` and `XX-DES-REREG`**: the design says only "offices that re-register a parent territory's marks (designs)". The office list is `HK,SG` (draft). **No seeded office qualifies**, so both rows are valid nowhere until such an office is seeded. This is fail-closed; flagged for the owner.
5. **Subtype** is empty on 20 rows (all 13 trademark rows and the 7 design rows other than the three US design patent rows): the choice has no value for them (Utility, Plant, Design patent, Utility model, SPC). Patent rows are Utility, except plant, utility model, SPC; US design rows are Design patent.
6. **Number suffix** only where design 5.7 names the letter: P (provisional), C (continuation: `US-PAT-CON`, `US-DES-CON`), D (every divisional: US, EP, XX patent; US and XX trademark; US and XX design). Blank (design gives none): every other row, including CIP, reissue, branch-off and the transformation, conversion and re-registration types.
7. **Required facts**: only `US-PAT-UTIL` carries `entitySize` (design notes column). The design also says "e.g. entity size for a US application"; the other US patent filings are blank because the design names no others. Fact code is the fact contract's `entitySize`.
8. **Required link-type codes** (task 017 must create these four; strings match the fixture placeholders in `tests/fixtures/ip-module/README.md`): `MADRID-BASIC` (`WO-TM-IR`), `TM-TRANSFORM-SOURCE` (`XX-TM-TRANS`), `TM-CONVERSION-SOURCE` (`XX-TM-CONV`), `REREG-SOURCE` (`GB-TM-COMP`, `XX-TM-REREG`, `GB-DES-REREG`, `XX-DES-REREG`). No other required links: the design names none.
9. **Allowed parent codes are explicit** on every row with parent rule Required. `US-PAT-CON/CIP/DIV` exclude `US-PAT-PROV` (a provisional cannot be a parent; matches fixture `neg-parent-wrong-filing-type`). "Parent pending at filing", "granted EP right" and "EP right designating DE" are rules of tasks 022/023, not data.
10. **Parent same office** is Yes for the divisional, continuation, CIP and reissue types and `EP-PAT-DIV`/`EP-PAT-UP`; No where the parent sits at another office (PCT-based types, validation, SPC, `DE-UM-BRANCH`, Madrid/Hague designations).
11. **Form section names** are a draft vocabulary (the design names none): `Core, Numbers, Dates, Parties, Parent, Priority, PatentFacts, EntitySize, PctFacts, TrademarkFacts, Classes, DesignFacts, DesignItems, Designations`. Tasks 040 and 054 adopt or replace it by a reference-data release.
12. **Firm columns are excluded from the export** (`sprk_firmnameoverride`, `sprk_ishidden`, `sprk_firmsuffixoverride`): a seed never carries them and a release never overwrites them. Dev has 0 rows with any firm column set.
13. **Identity discriminator**: `UP` on `EP-PAT-UP` only; empty on the other 46.
14. **Header comment** of `Export-ReferenceData.ps1` still says "three reference tables" (stale since before task 011); not touched.

## Worked examples (step 2)

All 147 rights in `tests/fixtures/ip-module/*.json` (19 distinct filing types) name exactly one seeded code with the right IP type; every parent filing type is allowed and every `Required` parent is present; offices are valid for the 135 rights at seeded or test offices. `negative-cases.json` is consistent (`US-PAT-UTIL` at EP refused; provisional parent of a continuation refused; `WO-TM-IR` without `MADRID-BASIC`; `US-PAT-UTIL` without `entitySize`).

**Open issue found:** the 12 rights of `pct-national-phase-20.json` at BR, MX, IL, SG, ZA, NZ, TR, ID, VN, SA, UA, EG are valid for `XX-PAT-NP` only when those offices exist as National + PCT offices, but task 011 seeded 17 offices and none of these. The tests (task 065 and the NFR-02 scale test) must seed them as test offices, or the office seed must grow.

## The 47 rows
| # | Code | Name | IP type | Offices (list; group) | Route / kind / subtype | Parent (rule; allowed; same office) | Links | Facts | Child rows | Suffix | Disc |
|---|---|---|---|---|---|---|---|---|---|---|---|
| 1 | `US-PAT-PROV` | Provisional application | Patent | US | National / Provisional / Utility | None |  |  | None | P |  |
| 2 | `US-PAT-UTIL` | Utility application | Patent | US | National / Original / Utility | None |  | entitySize | None |  |  |
| 3 | `US-PAT-CON` | Continuation | Patent | US | National / Continuation / Utility | Required; US-PAT-UTIL,US-PAT-CON,US-PAT-CIP,US-PAT-DIV,US-PAT-NS,US-PAT-BYP; same office |  |  | None | C |  |
| 4 | `US-PAT-CIP` | Continuation-in-part | Patent | US | National / CIP / Utility | Required; US-PAT-UTIL,US-PAT-CON,US-PAT-CIP,US-PAT-DIV,US-PAT-NS,US-PAT-BYP; same office |  |  | None |  |  |
| 5 | `US-PAT-DIV` | Divisional | Patent | US | National / Divisional / Utility | Required; US-PAT-UTIL,US-PAT-CON,US-PAT-CIP,US-PAT-DIV,US-PAT-NS,US-PAT-BYP; same office |  |  | None | D |  |
| 6 | `US-PAT-NS` | PCT national stage | Patent | US | PctNp / Original / Utility | Required; WO-PAT-PCT |  |  | None |  |  |
| 7 | `US-PAT-BYP` | Bypass continuation of a PCT | Patent | US | National / Continuation / Utility | Required; WO-PAT-PCT |  |  | None |  |  |
| 8 | `US-PAT-RE` | Reissue | Patent | US | National / Reissue / Utility | Required; US-PAT-UTIL,US-PAT-CON,US-PAT-CIP,US-PAT-DIV,US-PAT-NS,US-PAT-BYP,US-PAT-PLANT; same office |  |  | None |  |  |
| 9 | `US-PAT-PLANT` | Plant patent application | Patent | US | National / Original / Plant | None |  |  | None |  |  |
| 10 | `WO-PAT-PCT` | PCT application | Patent | WO | PctIntl / Original / Utility | None |  |  | None |  |  |
| 11 | `EP-PAT-APP` | European application | Patent | EP | Regional / Original / Utility | None |  |  | None |  |  |
| 12 | `EP-PAT-EPCT` | Euro-PCT regional phase | Patent | EP | RegionalPct / Original / Utility | Required; WO-PAT-PCT |  |  | None |  |  |
| 13 | `EP-PAT-DIV` | European divisional | Patent | EP | Regional / Divisional / Utility | Required; EP-PAT-APP,EP-PAT-EPCT,EP-PAT-DIV; same office |  |  | None | D |  |
| 14 | `EP-PAT-UP` | Unitary Patent | Patent | EP | Unitary / Original / Utility | Required; EP-PAT-APP,EP-PAT-EPCT,EP-PAT-DIV; same office |  |  | None |  | UP |
| 15 | `XX-PAT-VAL` | EP validation | Patent | BA,GE,KH,MA,MD,TN; group EPC | Validation / Original / Utility | Required; EP-PAT-APP,EP-PAT-EPCT,EP-PAT-DIV |  |  | None |  |  |
| 16 | `XX-PAT-REG` | Regional application | Patent | EA,AP,OA | Regional / Original / Utility | None |  |  | None |  |  |
| 17 | `XX-PAT-REGPCT` | Regional phase of a PCT | Patent | EA,AP,OA | RegionalPct / Original / Utility | Required; WO-PAT-PCT |  |  | None |  |  |
| 18 | `XX-PAT-APP` | National application | Patent | (any national) | National / Original / Utility | None |  |  | None |  |  |
| 19 | `XX-PAT-NP` | PCT national phase | Patent | (any national); group PCT | PctNp / Original / Utility | Required; WO-PAT-PCT |  |  | None |  |  |
| 20 | `XX-PAT-DIV` | Divisional | Patent | CN,JP,KR,DE,FR,GB,IN,CA,AU | National / Divisional / Utility | Required; XX-PAT-APP,XX-PAT-NP,XX-PAT-DIV; same office |  |  | None | D |  |
| 21 | `XX-UM-APP` | Utility model application | UM | CN,DE,FR,JP,KR | National / Original / UtilityModel | None |  |  | None |  |  |
| 22 | `XX-UM-NP` | Utility model from a PCT | UM | CN,DE,FR,JP,KR | PctNp / Original / UtilityModel | Required; WO-PAT-PCT |  |  | None |  |  |
| 23 | `DE-UM-BRANCH` | Utility model branch-off | UM | DE | National / Branch / UtilityModel | Required; XX-PAT-APP,XX-PAT-NP,XX-PAT-DIV,EP-PAT-APP,EP-PAT-EPCT,EP-PAT-DIV |  |  | None |  |  |
| 24 | `XX-SPC` | Supplementary protection certificate | SPC | IS,LI,NO; group EU | National / Original / SPC | Required; XX-PAT-APP,XX-PAT-NP,XX-PAT-DIV,XX-PAT-VAL,EP-PAT-APP,EP-PAT-EPCT,EP-PAT-DIV |  |  | None |  |  |
| 25 | `US-TM-APP` | US application | Trademark | US | National / Original / - | None |  |  | Classes |  |  |
| 26 | `US-TM-DIV` | Divided application | Trademark | US | National / Divisional / - | Required; US-TM-APP,US-TM-DIV; same office |  |  | Classes | D |  |
| 27 | `WO-TM-IR` | Madrid international registration | Trademark | WO | MadridIR / Original / - | None | MADRID-BASIC |  | Classes |  |  |
| 28 | `XX-TM-MD` | Madrid designation | Trademark | BX,EM,OA; group Madrid | MadridDes / Original / - | Required; WO-TM-IR |  |  | Classes |  |  |
| 29 | `XX-TM-TRANS` | Application from a Madrid transformation | Trademark | (any national); group Madrid | National / Transformation / - | None | TM-TRANSFORM-SOURCE |  | Classes |  |  |
| 30 | `EM-TM-EUTM` | EU trade mark | Trademark | EM | EU / Original / - | None |  |  | Classes |  |  |
| 31 | `XX-TM-CONV` | Application from an EUTM conversion | Trademark | (any national); group EU | National / Conversion / - | None | TM-CONVERSION-SOURCE |  | Classes |  |  |
| 32 | `BX-TM-APP` | Benelux trade mark | Trademark | BX | Regional / Original / - | None |  |  | Classes |  |  |
| 33 | `XX-TM-APP` | National application | Trademark | (any national) | National / Original / - | None |  |  | Classes |  |  |
| 34 | `XX-TM-DIV` | Divisional | Trademark | CN,JP,KR,DE,FR,GB,IN,CA,AU | National / Divisional / - | Required; XX-TM-APP,XX-TM-DIV,XX-TM-TRANS,XX-TM-CONV,XX-TM-MD,XX-TM-SERIES,XX-TM-REREG,GB-TM-COMP; same office |  |  | Classes | D |  |
| 35 | `GB-TM-COMP` | Comparable UK trade mark | Trademark | GB | National / ReReg / - | None | REREG-SOURCE |  | Classes |  |  |
| 36 | `XX-TM-REREG` | Re-registration | Trademark | HK,SG | National / ReReg / - | None | REREG-SOURCE |  | Classes |  |  |
| 37 | `XX-TM-SERIES` | Series mark application | Trademark | AU,GB | National / Original / - | None |  |  | Classes |  |  |
| 38 | `US-DES-APP` | Design patent application | Design | US | National / Original / DesignPatent | None |  |  | Items |  |  |
| 39 | `US-DES-CON` | Design continuation | Design | US | National / Continuation / DesignPatent | Required; US-DES-APP,US-DES-CON,US-DES-DIV; same office |  |  | Items | C |  |
| 40 | `US-DES-DIV` | Design divisional | Design | US | National / Divisional / DesignPatent | Required; US-DES-APP,US-DES-CON,US-DES-DIV; same office |  |  | Items | D |  |
| 41 | `WO-DES-IR` | Hague international registration | Design | WO | HagueIR / Original / - | None |  |  | Items |  |  |
| 42 | `XX-DES-HD` | Hague designation | Design | BX,EM,OA; group Hague | HagueDes / Original / - | Required; WO-DES-IR |  |  | Items |  |  |
| 43 | `EM-DES-RCD` | EU design | Design | EM | EU / Original / - | None |  |  | Items |  |  |
| 44 | `XX-DES-APP` | National design application | Design | (any national) | National / Original / - | None |  |  | Items |  |  |
| 45 | `XX-DES-DIV` | Division of a multiple design | Design | AU,CA,CN,DE,FR,GB,KR | National / Divisional / - | Required; XX-DES-APP,XX-DES-DIV,XX-DES-HD,XX-DES-REREG,GB-DES-REREG; same office |  |  | Items | D |  |
| 46 | `GB-DES-REREG` | Re-registered UK design | Design | GB | National / ReReg / - | None | REREG-SOURCE |  | Items |  |  |
| 47 | `XX-DES-REREG` | Re-registration | Design | HK,SG | National / ReReg / - | None | REREG-SOURCE |  | Items |  |  |


## Filing-type code list (reference release 1.0.0)

BX-TM-APP, DE-UM-BRANCH, EM-DES-RCD, EM-TM-EUTM, EP-PAT-APP, EP-PAT-DIV, EP-PAT-EPCT, EP-PAT-UP, GB-DES-REREG, GB-TM-COMP, US-DES-APP, US-DES-CON, US-DES-DIV, US-PAT-BYP, US-PAT-CIP, US-PAT-CON, US-PAT-DIV, US-PAT-NS, US-PAT-PLANT, US-PAT-PROV, US-PAT-RE, US-PAT-UTIL, US-TM-APP, US-TM-DIV, WO-DES-IR, WO-PAT-PCT, WO-TM-IR, XX-DES-APP, XX-DES-DIV, XX-DES-HD, XX-DES-REREG, XX-PAT-APP, XX-PAT-DIV, XX-PAT-NP, XX-PAT-REG, XX-PAT-REGPCT, XX-PAT-VAL, XX-SPC, XX-TM-APP, XX-TM-CONV, XX-TM-DIV, XX-TM-MD, XX-TM-REREG, XX-TM-SERIES, XX-TM-TRANS, XX-UM-APP, XX-UM-NP

rework: none task 016
