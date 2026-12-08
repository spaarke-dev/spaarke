# Task 017 notes: link types, stages, closed reasons, and three filing types (2026-12-08)

> **Environment**: spaarkedev1 (dev only). **Owner OK** (chat 2026-12-08, quoted in the wave-5 brief): "Yes, run wave 5". Content is draft from design v0.4.3 sections 5.5.5 and 6.3 and the research catalogue (section 3); every row has content version 1.0.0 and a source note (NFR-08); no counsel gate. ST.27 mappings and link-type flags are marked `[Counsel]` in the source notes (draft, unverified).
> **Seed files**: `scripts/seed-data/reference/sprk_iplinktype_ref.json` (33 rows), `sprk_ipstage_ref.json` (60), `sprk_ipclosedreason_ref.json` (18), and `sprk_ipfilingtype_ref.json` (now 50 rows). Primary keys kept. **Export script**: three entries added to `Export-ReferenceData.ps1` plus one fix (below).
> Rigor STANDARD, step mode prescriptive. Quality gates (Step 9.5) skipped: seed content and one export-script change, no `tests/**` and no product code.

## Live writes to dev (every one verified by reading the table back)

| What | Detail | Count before / after |
|---|---|---|
| Rows in `sprk_iplinktype_ref` | Upserted by alternate key `sprk_code` | 0 / 33 |
| Rows in `sprk_ipstage_ref` | Created (no key): 13 patent, 12 utility model, 12 SPC, 13 trademark, 10 design; zero duplicate code + IP type pairs | 0 / 60 |
| Rows in `sprk_ipclosedreason_ref` | Upserted by alternate key `sprk_code` | 0 / 18 |
| Rows in `sprk_ipfilingtype_ref` (new) | `XX-UM-REG`, `XX-UM-REGPCT`, `XX-PAT-PROV` (upserted by `sprk_code`) | 47 / 50 |
| Rows in `sprk_ipfilingtype_ref` (changed) | `sprk_requiredlinktypes` on 7 rows changed from fixture-placeholder style to contract style: `WO-TM-IR` MADRID-BASIC to `MADRID_BASIC`; `XX-TM-TRANS` to `TM_TRANSFORM_SOURCE`; `XX-TM-CONV` to `TM_CONVERSION_SOURCE`; `GB-TM-COMP`, `XX-TM-REREG`, `GB-DES-REREG`, `XX-DES-REREG` to `REREG_SOURCE`. Source note of `US-PAT-PROV` said `PROV-BENEFIT`; now `US_PROVISIONAL_BENEFIT` | 7 + 1 rows |
| Schema | **None.** No column, key or choice value was added or changed | |

The first run stopped after 37 stage rows (a scratch-script variable clash on the trademark IP type value); the script is idempotent (stage found by code + IP type, then patched), the re-run finished the other 23 and left no duplicate. Scratch scripts are not committed.

## Decisions and deviations

1. **Stage code key: none (criterion 7).** `sprk_ipstage_ref.sprk_code` is filled on all 60 rows and has no alternate key. Reasons: (a) the unit of uniqueness is code **plus IP type** (13 codes repeat across types), and a composite key with a choice column is a schema change to a table task 010's script owns; (b) seeding is create-if-missing by the kept primary key, so a key is not needed to stay idempotent; (c) the seed was checked for duplicate code + IP type pairs (0) and the BFF resolves a stage by code and the right's IP type (fact contract W2: "stage valid for the right's IP type"). If task 026/027 wants database-enforced uniqueness, add a composite key on code + IP type in task 010's script; then rows already comply.
2. **Utility model and SPC stages (decision for the owner to confirm).** Design 5.5.5 has columns for patents, trademarks and designs only. A utility model or SPC right has an IP type of its own and the BFF validates "stage valid for the IP type", so without rows they could not leave Draft. Both use the **patent column** (12 rows each, without `NATIONAL_PHASE`, which is for PCT applications, `WO-PAT-PCT`, a Patent). Stated in each row's source note. Removing them is a row delete in dev plus a re-export.
3. **Codes follow the fact contract (criterion 8), not always the literal design name.** Stage codes are the upper snake case of the design names. Closed-reason codes are the contract's: "Refused / rejected" is `REFUSED`, "Lapsed (fee not paid)" is `LAPSED`, "Revoked / cancelled / invalidated" is `REVOKED`, "Not validated / not entered" is `NOT_VALIDATED`, "Converted, transformed or replaced" is `CONVERTED`, "Transferred out (no longer managed)" is `TRANSFERRED_OUT`.
4. **`SEARCH` has two lifecycles by IP type.** Trademark `SEARCH` is Planned; patent, utility model and SPC `SEARCH` is Pending (the design table). The code is the same, the row is per IP type, so any consumer must read the lifecycle from the (code, IP type) row, never from the code alone.
5. **Stage ST.27 mapping (draft `[Counsel]`).** Planned: Unspecified / Unspecified. Filed, Published (patent), Deferred publication, National phase (Active / Filing, per design): Active / Filing. Search, Examination: Active / Examination. Published for opposition and Under opposition (trademark): Active / Pre-grant challenge. Allowed, Grant fee due, Accepted awaiting registration, Awaiting statement of use, and every Granted, Registered and In grace period: Active / Grant. Under opposition or review, Under cancellation, Under invalidity: Active / Post-grant challenge. Closed: Unspecified / Termination, because the state of a Closed right comes from the closed reason (design 5.5.5).
6. **Closed-reason ST.27 state (draft `[Counsel]`).** The design table fixes the seven v0.4.2 reasons. The eleven older ones follow the design rule. Not active (office may restore): `ABANDONED`, `REFUSED`, `LAPSED`. Terminated (cannot): `WITHDRAWN`, `EXPIRED`, `REVOKED`, `SURRENDERED`, `CONVERTED`, `MERGED`. Unspecified (never reached an office or unknown): `NOT_VALIDATED`, `TRANSFERRED_OUT`. Non-routine: `ABANDONED`, `WITHDRAWN`, `SURRENDERED`, `STOP_PROSECUTION` (criterion 3). Continued in later filings: only the four route-completed reasons (criterion 4).
7. **Link-type catalogue.** The research catalogue has 20 patent and utility-model rows, 14 trademark rows and 7 design rows. Two patent rows are not links (Reexamination and the like are proceedings; term extension and adjustment are attributes), and for trademarks the US filing basis (an attribute) and conflict or opposition (proceedings) are not links; the design deferment of publication is an attribute. The rest became 18 patent and utility model types, 11 further trademark types (12 with the shared `PRIORITY`) and 3 further design types (plus the shared `PRIORITY`, `CONTINUATION`, `DIVISIONAL`, `REREG_SOURCE`). The design's "17, 13 and 7" are therefore 18, 12 and 7 here, counting a shared type once per IP type; the difference is table rows that are or are not links, not missing content. Types that several IP types share are one row with several applicable right types. Types whose relationship is also a procedural parent (continuation, divisional, PCT national phase, designations) are seeded for their **flags**, the rules engine reads them from the parent lookup's type; whether a `sprk_iprightlink` row is also written is task 025's rule (design 6.1).
8. **Flags** (term, filing deadline, inherits dates, renewal handled at parent) are a literal reading of the catalogue "Affects deadlines?" text: "term" gives term, "window or deadline" gives filing deadline, "takes or inherits the date" gives inherits, "renewal is central" gives renewal at parent. Catalogue entries that say only "indirectly" or "sometimes" (`MADRID_REPLACEMENT`, `SENIORITY`, `TM_SERIES_ASSOCIATED`, `RELATED_SUBJECT_MATTER`) and `MULTI_DESIGN_APPLICATION` carry no flag. `FILED_TOGETHER` carries none (criterion 1). Unverified.
9. **Link-type codes in contract style (criterion 9).** `MADRID_BASIC`, `TM_TRANSFORM_SOURCE`, `TM_CONVERSION_SOURCE`, `REREG_SOURCE` exist, and the 47 filing types' required links now use them (all four resolve, checked against the exported seed). Contract-named: `PRIORITY`, `US_PROVISIONAL_BENEFIT`, `SENIORITY`, `TERMINAL_DISCLAIMER`, `FILED_TOGETHER`. Existing fixtures under `tests/fixtures/ip-module/` still carry the hyphen placeholders (DEF-5).
10. **Three filing types (criterion 10).** `XX-UM-REG` (utility model, REGIONAL, offices AP, OA, no parent), `XX-UM-REGPCT` (utility model, REGIONAL_PCT_PHASE, offices AP, OA, parent `WO-PAT-PCT`), `XX-PAT-PROV` (patent, NATIONAL, kind PROVISIONAL, offices AU, IN, no parent, number suffix P like `US-PAT-PROV`; later rights claim it through `PRIORITY`). AP, OA, AU and IN exist in dev as offices. `XX-UM-APP` and `XX-UM-NP` unchanged (CN, DE, FR, JP, KR). No `ZN`, no utility-model divisional. **Names** are mine (the POML gives none): "Utility model regional application", "Utility model regional phase of a PCT", "Provisional application (other offices)".
11. **Multi-select export fix.** `Export-ReferenceData.ps1` skipped every `Virtual` column, which includes a multi-select choice, so `sprk_applicablerighttypes` would have been dropped silently. The script now keeps a column whose `AttributeTypeName` is `MultiSelectPicklistType`; exported value is the comma-separated option values (for example `659490000,659490003`), which the generic `DataverseWebApiReferenceDataSeeder` passes through unchanged. Other tables' exports are not affected (no other multi-select column is exported).
12. **No office status mapping rows** (criterion 6): none seeded.
13. **Export check**: after the export, `prettier --check` passes on all four files. The ArchTest `ReferenceSeedColumnsExistTests` still fails for these tables until task 046 (DEF-4), as it did for the filing types.

## Acceptance check (read from the exported files)

1. Link types: all catalogue links plus `FILED_TOGETHER` with four false flags: pass.
2. Every stage of 5.5.5 per IP type, each with lifecycle, ST.27 state and stage; `NATIONAL_PHASE` is code `NATIONAL_PHASE`, lifecycle Pending, Patent: pass.
3. 18 closed reasons, each with an ST.27 state; non-routine exactly `ABANDONED`, `WITHDRAWN`, `SURRENDERED`, `STOP_PROSECUTION`: pass.
4. Continued exactly `NATIONAL_PHASE_FILED`, `PCT_FILED`, `NON_PROVISIONAL_FILED`, `VALIDATIONS_FILED`, all Terminated; `NOT_FILED` Unspecified: pass.
5. Every required link code in the filing-type seed has a link-type row (4 of 4): pass.
6. No empty source note and no content version other than 1.0.0 in any of the four seed files; no office status row: pass.
7. Stage `sprk_code` filled on 60 of 60; key decision recorded (decision 1): pass.
8. Codes as contract: pass (decisions 3 and 9). Code lists below.
9. Link codes in contract style: pass.
10. Three filing types authored in dev, exported, with source note and version: pass. Rules engine to be told (main session sends the lists below).

## The 33 link types

| # | Code | Name | Term | Filing deadline | Inherits dates | Renewal at parent | Applicable right types |
|---|---|---|---|---|---|---|---|
| 1 | `PRIORITY` | Priority claim (Paris Convention) | - | Y | - | - | P,UM,D,TM |
| 2 | `US_PROVISIONAL_BENEFIT` | US provisional benefit claim | - | Y | - | - | P |
| 3 | `CONTINUATION` | Continuation | Y | Y | Y | - | P,D |
| 4 | `CONTINUATION_IN_PART` | Continuation-in-part | Y | Y | Y | - | P |
| 5 | `DIVISIONAL` | Divisional | Y | Y | Y | - | P,UM,D |
| 6 | `REISSUE` | Reissue | Y | Y | Y | - | P |
| 7 | `PCT_NATIONAL_PHASE` | PCT national phase entry | Y | Y | Y | - | P,UM |
| 8 | `PCT_BYPASS_CONTINUATION` | PCT bypass continuation | Y | Y | Y | - | P |
| 9 | `EP_VALIDATION` | EP validation | - | Y | - | - | P |
| 10 | `EP_UNITARY_PATENT` | EP Unitary Patent | - | Y | - | - | P |
| 11 | `EP_EXTENSION_STATE` | EP extension or validation state | - | Y | - | - | P |
| 12 | `EURO_PCT` | Euro-PCT regional phase | - | Y | - | - | P |
| 13 | `REGIONAL_ENTRY` | Regional system entry (ARIPO, OAPI, EAPO) | - | Y | - | - | P |
| 14 | `UM_BRANCH_OFF` | Utility model branch-off or conversion | - | Y | Y | - | P,UM |
| 15 | `PATENT_OF_ADDITION` | Patent of addition | Y | - | - | - | P |
| 16 | `SPC_BASIC_PATENT` | SPC basic patent | Y | Y | - | - | SPC |
| 17 | `TERMINAL_DISCLAIMER` | Terminal disclaimer | Y | - | - | - | P |
| 18 | `RELATED_SUBJECT_MATTER` | Related subject matter | - | - | - | - | P,UM,D,TM,SPC |
| 19 | `MADRID_BASIC` | Madrid basic mark | Y | - | - | - | TM |
| 20 | `MADRID_DESIGNATION` | Madrid designation | - | Y | - | Y | TM |
| 21 | `MADRID_SUBSEQUENT_DESIGNATION` | Madrid subsequent designation | - | Y | - | Y | TM |
| 22 | `TM_TRANSFORM_SOURCE` | Madrid transformation source | - | Y | Y | - | TM |
| 23 | `MADRID_REPLACEMENT` | Madrid replacement | - | - | - | - | TM |
| 24 | `MADRID_PARTIAL_CHANGE` | Madrid partial change, division or merger | - | - | Y | - | TM |
| 25 | `SENIORITY` | EU trade mark seniority claim | - | - | - | - | TM |
| 26 | `TM_CONVERSION_SOURCE` | EU trade mark conversion source | - | Y | Y | - | TM |
| 27 | `REREG_SOURCE` | Re-registration or derived right source | - | - | Y | - | TM,D |
| 28 | `TM_DIVISION_MERGER` | Trademark division or merger | - | - | Y | - | TM |
| 29 | `TM_SERIES_ASSOCIATED` | Series, associated or defensive mark | - | - | - | - | TM |
| 30 | `HAGUE_DESIGNATION` | Hague designation | - | Y | - | - | D |
| 31 | `MULTI_DESIGN_APPLICATION` | Multiple design application | - | - | - | - | D |
| 32 | `RELATED_DESIGN` | Related or associated design | Y | - | - | - | D |
| 33 | `FILED_TOGETHER` | Filed together | - | - | - | - | TM,D |

Types: P = Patent, UM = Utility model, D = Design, TM = Trademark, SPC = SPC.

## The 60 stages

Order within an IP type is the listed order (10, 20, ...). State / ST.27 stage in brackets.

**Patent** (13):

- Planned: `DRAFT` [Unspecified / Unspec], `APPROVED_TO_FILE` [Unspecified / Unspec]
- Pending: `FILED` [Active / Filing], `PUBLISHED` [Active / Filing], `SEARCH` [Active / Exam], `EXAMINATION` [Active / Exam], `ALLOWED` [Active / Grant], `GRANT_FEE_DUE` [Active / Grant], `NATIONAL_PHASE` [Active / Filing]
- InForce: `GRANTED` [Active / Grant], `UNDER_OPPOSITION_OR_REVIEW` [Active / PostGrant], `IN_GRACE_PERIOD` [Active / Grant]
- Closed: `CLOSED` [Unspecified / Termination]

**Utility model** (12):

- Planned: `DRAFT` [Unspecified / Unspec], `APPROVED_TO_FILE` [Unspecified / Unspec]
- Pending: `FILED` [Active / Filing], `PUBLISHED` [Active / Filing], `SEARCH` [Active / Exam], `EXAMINATION` [Active / Exam], `ALLOWED` [Active / Grant], `GRANT_FEE_DUE` [Active / Grant]
- InForce: `GRANTED` [Active / Grant], `UNDER_OPPOSITION_OR_REVIEW` [Active / PostGrant], `IN_GRACE_PERIOD` [Active / Grant]
- Closed: `CLOSED` [Unspecified / Termination]

**SPC** (12):

- Planned: `DRAFT` [Unspecified / Unspec], `APPROVED_TO_FILE` [Unspecified / Unspec]
- Pending: `FILED` [Active / Filing], `PUBLISHED` [Active / Filing], `SEARCH` [Active / Exam], `EXAMINATION` [Active / Exam], `ALLOWED` [Active / Grant], `GRANT_FEE_DUE` [Active / Grant]
- InForce: `GRANTED` [Active / Grant], `UNDER_OPPOSITION_OR_REVIEW` [Active / PostGrant], `IN_GRACE_PERIOD` [Active / Grant]
- Closed: `CLOSED` [Unspecified / Termination]

**Trademark** (13):

- Planned: `DRAFT` [Unspecified / Unspec], `SEARCH` [Unspecified / Unspec], `APPROVED_TO_FILE` [Unspecified / Unspec]
- Pending: `FILED` [Active / Filing], `EXAMINATION` [Active / Exam], `PUBLISHED_FOR_OPPOSITION` [Active / PreGrant], `UNDER_OPPOSITION` [Active / PreGrant], `ACCEPTED_AWAITING_REGISTRATION` [Active / Grant], `AWAITING_STATEMENT_OF_USE` [Active / Grant]
- InForce: `REGISTERED` [Active / Grant], `UNDER_CANCELLATION` [Active / PostGrant], `IN_GRACE_PERIOD` [Active / Grant]
- Closed: `CLOSED` [Unspecified / Termination]

**Design** (10):

- Planned: `DRAFT` [Unspecified / Unspec], `APPROVED_TO_FILE` [Unspecified / Unspec]
- Pending: `FILED` [Active / Filing], `EXAMINATION` [Active / Exam], `DEFERRED_PUBLICATION` [Active / Filing], `ALLOWED` [Active / Grant]
- InForce: `REGISTERED` [Active / Grant], `UNDER_INVALIDITY` [Active / PostGrant], `IN_GRACE_PERIOD` [Active / Grant]
- Closed: `CLOSED` [Unspecified / Termination]

## The 18 closed reasons

| # | Code | Name | ST.27 state | Non-routine | Continued in later filings |
|---|---|---|---|---|---|
| 1 | `ABANDONED` | Abandoned | NotActive | Y | - |
| 2 | `WITHDRAWN` | Withdrawn | Terminated | Y | - |
| 3 | `REFUSED` | Refused / rejected | NotActive | - | - |
| 4 | `LAPSED` | Lapsed (fee not paid) | NotActive | - | - |
| 5 | `EXPIRED` | Expired | Terminated | - | - |
| 6 | `REVOKED` | Revoked / cancelled / invalidated | Terminated | - | - |
| 7 | `SURRENDERED` | Surrendered | Terminated | Y | - |
| 8 | `NOT_VALIDATED` | Not validated / not entered | Unspecified | - | - |
| 9 | `CONVERTED` | Converted, transformed or replaced | Terminated | - | - |
| 10 | `MERGED` | Merged | Terminated | - | - |
| 11 | `TRANSFERRED_OUT` | Transferred out (no longer managed) | Unspecified | - | - |
| 12 | `NATIONAL_PHASE_FILED` | National phase filed | Terminated | - | Y |
| 13 | `PCT_FILED` | PCT filed | Terminated | - | Y |
| 14 | `NON_PROVISIONAL_FILED` | Non-provisional filed | Terminated | - | Y |
| 15 | `VALIDATIONS_FILED` | Validations filed | Terminated | - | Y |
| 16 | `NOT_FILED` | Not filed | Unspecified | - | - |
| 17 | `STOP_PROSECUTION` | Stop prosecution | NotActive | Y | - |
| 18 | `NO_EXAM_REQUEST` | No request for examination | NotActive | - | - |

## The three new filing types

| Code | Name | IP type | Offices | Route / kind / subtype | Parent | Suffix |
|---|---|---|---|---|---|---|
| `XX-UM-REG` | Utility model regional application | Utility model | AP, OA | Regional / Original / Utility model | None | |
| `XX-UM-REGPCT` | Utility model regional phase of a PCT | Utility model | AP, OA | RegionalPct / Original / Utility model | Required; `WO-PAT-PCT` | |
| `XX-PAT-PROV` | Provisional application (other offices) | Patent | AU, IN | National / Provisional / Utility | None | P |

## Code lists for the rules engine (reference release 1.0.0)

**Stage codes by IP type (lifecycle in the table above):**

- Patent: DRAFT, APPROVED_TO_FILE, FILED, PUBLISHED, SEARCH, EXAMINATION, ALLOWED, GRANT_FEE_DUE, NATIONAL_PHASE, GRANTED, UNDER_OPPOSITION_OR_REVIEW, IN_GRACE_PERIOD, CLOSED
- Utility model: DRAFT, APPROVED_TO_FILE, FILED, PUBLISHED, SEARCH, EXAMINATION, ALLOWED, GRANT_FEE_DUE, GRANTED, UNDER_OPPOSITION_OR_REVIEW, IN_GRACE_PERIOD, CLOSED
- SPC: DRAFT, APPROVED_TO_FILE, FILED, PUBLISHED, SEARCH, EXAMINATION, ALLOWED, GRANT_FEE_DUE, GRANTED, UNDER_OPPOSITION_OR_REVIEW, IN_GRACE_PERIOD, CLOSED
- Trademark: DRAFT, SEARCH, APPROVED_TO_FILE, FILED, EXAMINATION, PUBLISHED_FOR_OPPOSITION, UNDER_OPPOSITION, ACCEPTED_AWAITING_REGISTRATION, AWAITING_STATEMENT_OF_USE, REGISTERED, UNDER_CANCELLATION, IN_GRACE_PERIOD, CLOSED
- Design: DRAFT, APPROVED_TO_FILE, FILED, EXAMINATION, DEFERRED_PUBLICATION, ALLOWED, REGISTERED, UNDER_INVALIDITY, IN_GRACE_PERIOD, CLOSED

**Stage code to lifecycle** (identical across IP types except `SEARCH`, which is Planned for Trademark and Pending for the others):

- Closed: CLOSED
- InForce: GRANTED, IN_GRACE_PERIOD, REGISTERED, UNDER_CANCELLATION, UNDER_INVALIDITY, UNDER_OPPOSITION_OR_REVIEW
- Pending: ACCEPTED_AWAITING_REGISTRATION, ALLOWED, AWAITING_STATEMENT_OF_USE, DEFERRED_PUBLICATION, EXAMINATION, FILED, GRANT_FEE_DUE, NATIONAL_PHASE, PUBLISHED, PUBLISHED_FOR_OPPOSITION, UNDER_OPPOSITION
- Planned: APPROVED_TO_FILE, DRAFT
- SEARCH: Planned (Trademark), Pending (Patent, Utility model, SPC)

**Closed-reason codes:** ABANDONED, WITHDRAWN, REFUSED, LAPSED, EXPIRED, REVOKED, SURRENDERED, NOT_VALIDATED, CONVERTED, MERGED, TRANSFERRED_OUT, NATIONAL_PHASE_FILED, PCT_FILED, NON_PROVISIONAL_FILED, VALIDATIONS_FILED, NOT_FILED, STOP_PROSECUTION, NO_EXAM_REQUEST

**Link-type codes:** PRIORITY, US_PROVISIONAL_BENEFIT, CONTINUATION, CONTINUATION_IN_PART, DIVISIONAL, REISSUE, PCT_NATIONAL_PHASE, PCT_BYPASS_CONTINUATION, EP_VALIDATION, EP_UNITARY_PATENT, EP_EXTENSION_STATE, EURO_PCT, REGIONAL_ENTRY, UM_BRANCH_OFF, PATENT_OF_ADDITION, SPC_BASIC_PATENT, TERMINAL_DISCLAIMER, RELATED_SUBJECT_MATTER, MADRID_BASIC, MADRID_DESIGNATION, MADRID_SUBSEQUENT_DESIGNATION, TM_TRANSFORM_SOURCE, MADRID_REPLACEMENT, MADRID_PARTIAL_CHANGE, SENIORITY, TM_CONVERSION_SOURCE, REREG_SOURCE, TM_DIVISION_MERGER, TM_SERIES_ASSOCIATED, HAGUE_DESIGNATION, MULTI_DESIGN_APPLICATION, RELATED_DESIGN, FILED_TOGETHER

**New filing-type codes:** XX-UM-REG, XX-UM-REGPCT, XX-PAT-PROV

rework: none task 017
