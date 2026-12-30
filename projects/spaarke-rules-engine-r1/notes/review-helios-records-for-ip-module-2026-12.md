# Review: Helios record model and record processes, tested against the IP module design (v0.4.1)

> **Date**: 2026-12-07
> **Scope**: the Helios / HIPC record model and record processes (classification, status, relationships, families, filing projects, parties, renewal records, numbering). The docket engine, the annuity algorithm and the intake code are covered by a separate review.
> **Reviewed against**: `spaarke-ip-module-r1` `design.md` v0.4.1, `spec.md` (FR-01..FR-28), `notes/ip-fact-contract-v1.md` (v1.0.0), and `spaarke-rules-engine-r1` `design.md` §5.3, §8.4, §8.6, §12.
> **Markers**: unmarked statements are facts read from the Helios files, each with its source. `[Judgment]` marks this reviewer's opinion. `[Counsel]` marks legal content that is recalled or inferred and not verified.
> **Limits**: the files hold schema, processes and code, not customer data. Where a finding depends on how the data was actually used, it says so. The annuity and renewal tables were read for record shape only.

**Sources and short names**

| Short name | File |
|---|---|
| SOL | `C:\code_files\helios ip platform\Solutions\HIPC\HIPC_9_1_2244_20230115.zip` → `customizations.xml` (168 entities, 86 global option sets, 2,002 one-to-many and 129 many-to-many relationships, 274 workflows) |
| TBL | `C:\code_files\helios ip platform\Solutions\Tables\*.xlsx` (reference rows: subtype, matter type, treaty, autonumber generator) |
| CONST | `C:\code_files\helios ip platform\HIPC.Platform\Core\Models\Constants.cs` (later attribute constants: `DESIGN_NEW` lines 2798–3023, `TRADEMARK_NEW` lines 3025–3274) |
| RH | `C:\code_files\helios ip platform\HIPC.Platform\ManagedRecordsSync\Righthub\Mappings\EnterpriseSubType.cs`, `FilingType.cs`, `PlatformSubType.cs` |
| DSG | `C:\code_files\helios ip platform\HIPC.Platform\CE.Plugins\Plugins\CreateChildrenFromDesignatedStates.cs` |
| PTD | `C:\code_files\helios ip platform\HIPC.Platform\CE.Workflows\Workflows\CreatePatentsFromPTDs.cs`, `CreateTrademarksFromPTDs.cs`; older `C:\code_files\helios ip platform\Helios.D365\Workflows\ConvertPatentDistributionsPTDToPatents.cs`, `EntityCloner.cs` |
| DCR | `C:\code_files\helios ip platform\HIPC.Platform\CE.Plugins\...\DesignCreatedUpdatedDeletedRunner.cs`, `DesignRightCreatedUpdatedDeletedRunner.cs` |

---

## 1. Summary

Design-changing findings first.

1. **The right's identity key (FR-10: office + normalised application number + type) collides in at least four real cases.** A Unitary Patent and its European application share office EP and the application number. Per-class Madrid designations at a single-class office share the international registration number and may have no national number. A repeat designation of the same office under one IR does the same. Helios shows the last two are real: its later designation code created one trademark record per jurisdiction × goods-and-services row, with no number of its own (DSG lines 156–193). The key needs a discriminator (§9, R-01).
2. **Idempotency "per (parent, purpose, office)" (design §8, FR-19) refuses legitimate second filings.** Two divisionals or two continuations from one parent at one office are normal; Helios numbered them with a per-family, per-country sequence and a suffix letter (TBL, autonumber generator). The key must separate "a retry of this wizard run" from "a second filing" (R-02).
3. **Helios needed a "route completed" outcome that the closed-reason list lacks.** Its concluded reasons include National Phase Filed, PCT Filed, Non-Provisional Filed and Validations Filed (SOL, `hip_concludedreasonoptionset`): the record ended because its children took over. The design has no closed reason for a PCT application whose national phases were entered or a provisional whose benefit was claimed. It also has no home for "Not Filed", "Stop Prosecution", "No Request for Exam" and "Other" (§3, R-03).
4. **The filing project was a real pre-filing process, not only a staging table.** It ran in four stages (Initiate Family → Select Jurisdictions → Approve to File → Create Records), with per-country approval by a named client contact, a send-for-approval date, a filing deadline and agent-instruction dates (SOL, `hip_patentdistribution`, `hip_patenttodistribute`). Planned rights can carry this, but the design gives them no approver, approval date, batch identity or "not proceeding" outcome. No new table is needed in R1 `[Judgment]`, but five columns and one closed reason are (§6, R-04).
5. **Design §6.1's statement about Helios is wrong and should be corrected.** Helios had priority child tables per type (`hip_patentpriority` and equivalents) that held several priorities and outside targets (jurisdiction + number + date with no record lookup). What it lacked was a typed link: priority type was free text, and every other relationship was a single lookup (§4).
6. **At least eight Helios classification values have no home in the 47 filing types**, and several are common: EAPO and ARIPO designated states, patent re-registration, design continuation-in-part, non-US provisional, patent of addition, patent conversion, and regional trademark and design filings (OAPI, ARIPO, EAPO designs). Eleven of the 47 filing types have no Helios evidence at all (§2, R-05).
7. **"One filing type" holds `[Judgment]`, and Helios is strong evidence for it.** Helios's own sync could not derive its 33-value vocabulary reliably: `EnterpriseSubType.MapForPatent` throws for 18 of 26 subtypes unless the filing type is EP Validation or Re-Registration, and the three `MapFor*` methods can return only 16 of the 28 non-family platform subtypes (RH lines 39–100). The derivation for import needs office, type, subtype, filing type **and the parent's filing type**, and it must be written and tested before onboarding (§2.4).
8. **Renewal records need more than pay / abandon / hold.** Helios carried a standing instruction per family and right (Auto Pay, Do Not Pay, Instruct, Pay Other Channel), outcomes "Paid Other Channel" and "Closed Not Payable", a "Pay with Issue" state, three instruction dates, and an agent confirmation separate from the client instruction (SOL, `hip_annuity`). Design §9.2 has none of these by name (§8, R-07).
9. **"Agent: one at a time" understates the parties.** Helios held three concurrent firm roles per right (U.S. counsel, foreign associate, service provider), each with its own reference, and a preferred-agent table per client × jurisdiction × activity (SOL, `hip_assignedfirm`, `hip_preferredagent`). "Default agent from the office" (design §8 step 4) is not enough for a firm with several clients (§7, R-08).
10. **Ownership rows cannot hold what Helios assignments held.** One assignment covered many rights and the family, had a conveyance type (assignment, change of name, security agreement, release, government interest, corrective), an execution date, a recordal date and a reel/frame reference (SOL, `hip_patentassignment`). `sprk_ipownership` has dates and shares but no change kind, no recordal reference and no way to group the rows of one transaction (§7, R-09).
11. **Helios enforced "parent must be in the same family" and warned instead of overwriting.** Both are worth copying. The design states neither for the procedural parent (§4, §5, R-10).
12. **The schema allowed a right in several families** (many-to-many patent family ↔ patent and trademark family ↔ trademark, next to the required lookup). No data is available to show whether it was used. D-IP-03 (exactly one family) stands `[Judgment]`, but cross-family links must be stated as allowed and must not carry access (§5, R-11).
13. **Imported Helios data will contain per-class and per-design records at multi-class offices**, records typed as proceedings (Opposition, Reexam, Inter Partes Review, Interference), PTE records, and status values that are transitions, not closures. Each needs an explicit mapping rule before `spaarke-data-onboarding-r1` loads anything (§11).
14. **The numbering design (§5.7) matches what Helios ran in production** almost exactly: a per-client pattern with per-client, per-type counters, and `{family}{country}{00}{suffix}` with suffixes P, D and C. That is good evidence the scheme works. Two additions: reference types to keep on import, and per-office number normalisation (§9).
15. **Twelve recurring Helios faults to avoid** are listed in §12. The three that matter most: status derived by chained workflows from dates and "skip" flags, one option set reused for stage, status and pay stage, and record creation delegated to a background job with recursion-depth guards.

---

## 2. Question 1 — Classification test

### 2.1 What Helios had

| Vocabulary | Values | Source |
|---|---|---|
| `hip_filingtypeoptionset` (on patent, design, filing projects, PTD) | 4 in January 2023: EP Validation, PCT National Phase, Paris Convention, Hague Convention. **`hip_trademark` has no filing-type column in this solution.** | SOL |
| Filing type in the later sync | 9: adds EUIPO (591930001), Madrid (591930002), National (591930003), Re-Registration (846440001), Other (0, also the value for null) | RH `FilingType.cs` lines 8–16, 24–38 |
| `hip_subtype` table | 23 rows, not filtered by matter type. `hip_manualoverride` is described as overriding the "Nightly IDE Version Updater Process", so the list was synced from the docket engine | TBL; SOL `hip_subtype` |
| Subtype in the later sync | 26: adds Plant Breeders' Rights, Plant Variety, Unitary Patent, Utility Model; no IR Transformation | RH `EnterpriseSubType.cs` lines 8–33 |
| `hip_patenttype` | Patent, Design, Utility Model, SPC, PTE | SOL |
| Relationship to parent | Three overlapping sets: `hip_parentrelationshiptype` (9, deprecated), `hip_patentrelationshiptoparenttype` (8), and a `hip_relationshiptoparent` table; later derived from subtype in code, with a typo (`"rexam"`) that never matches "Reexam" | SOL; DCR lines 432–520 |
| Treaty | `hip_treaty` rows (9), plus `hip_filinglist` / `hip_patenttreaty` / `hip_trademarktreaty` option sets; the trademark set reuses EPO and PCT values | TBL; SOL |
| Platform subtype | 33 values, derived from subtype + filing type | RH `PlatformSubType.cs` |

The vocabulary grew three times in three years (4 → 9 filing types, 23 → 26 subtypes, then 33 derived values). `[Judgment]` This supports design rule 7 (Spaarke maintains the filing types as versioned reference data): the list will keep growing, and it must grow in one place.

### 2.2 Mapping every Helios value

"Office rule" means the filing type is chosen by the right's office.

| Helios value (where) | Filing type(s) | Notes |
|---|---|---|
| Original (subtype) | `US-PAT-UTIL`, `EP-PAT-APP`, `XX-PAT-REG`, `XX-PAT-APP`; `US-DES-APP`, `EM-DES-RCD`, `XX-DES-APP` | Office rule. In the sync, Original = `PatentFirstFiling` (RH line 90) |
| Priority (subtype); Paris Convention, National (filing type) | Same as Original, plus a priority link | In the sync, Priority = `PatentDirectFiling` (RH line 93). Design rule 4 merges "first" and "later" filing; the difference survives only if the priority rows are imported |
| Ordinary Filing (subtype) | `US-TM-APP`, `BX-TM-APP`, `XX-TM-APP` | Office rule |
| Provisional | `US-PAT-PROV` | **No home outside the US** (see 2.3) |
| Continuation | `US-PAT-CON`; `US-DES-CON` for a design; `US-PAT-BYP` when the parent is a PCT application | Three-to-one; needs the type and the parent's filing type |
| Continuation-in-Part | `US-PAT-CIP` | **No home for a design CIP** (`DesignCIP` exists in the 33) |
| Divisional | `US-PAT-DIV`, `EP-PAT-DIV`, `XX-PAT-DIV`; `US-TM-DIV`, `XX-TM-DIV`; `US-DES-DIV`, `XX-DES-DIV` | Office and type rule. No utility-model divisional filing type |
| National/Regional Phase (subtype); PCT National Phase (filing type) | `US-PAT-NS`, `EP-PAT-EPCT`, `XX-PAT-REGPCT`, `XX-PAT-NP`, `XX-UM-NP` | Office and type rule |
| Patent Cooperation Treaty (option-set value 483320000) | `WO-PAT-PCT` | |
| EP Validation (filing type) | `XX-PAT-VAL` | |
| Unitary Patent (later subtype) | `EP-PAT-UP` | Throws in the sync (RH line 99) |
| Utility Model (subtype, matter type, patent type) | `XX-UM-APP`, `XX-UM-NP` | |
| SPC/PTE (subtype); SPC (patent type) | `XX-SPC` | |
| PTE (patent type); `hip_ptematter` lookup | Not a filing type: attribute and task on the patent (design rule 5) | Helios held PTE as its own record. Import rule needed (§11) |
| Reissue | `US-PAT-RE` | Throws in the sync |
| European Community Trademark; EUIPO (filing type) | `EM-TM-EUTM`; `EM-DES-RCD` for designs | |
| Madrid Agreement, Madrid Protocol (subtype); Madrid (filing type) | `WO-TM-IR` when the office is WO, else `XX-TM-MD` | Two-to-two. The sync maps both to `TrademarkMadridDesignation` and can never return `TrademarkInternational` (RH lines 56–68) |
| IR Transformation | `XX-TM-TRANS` | |
| International Design (subtype); Hague Convention (filing type) | `WO-DES-IR` when the office is WO, else `XX-DES-HD` | The sync maps both to `DesignHagueDesignation` (RH lines 41–42) |
| Re-Registration (filing type) | `XX-TM-REREG`, `GB-TM-COMP`; `XX-DES-REREG`, `GB-DES-REREG` | **No patent re-registration filing type** (`PatentReregistration` exists) |
| Plant Variety (later subtype) | `US-PAT-PLANT` for a US plant patent only | The sync treats it as a direct filing (RH line 93) |
| `TrademarkMadridReplacement` (33) | A link, not a filing type (design rule 5) | |
| Opposition, Reexam, Inter Partes Review, Interference (subtypes) | Not rights: proceedings, i.e. matters (design §6.4) | Helios also had `hip_specialproceeding` with types Oppositions, Cancellations, Appeals, Interferences, Inter Partes Reviews, Litigations, so it modelled proceedings twice |
| CCTLD, GTLD (subtypes); Domain Names, Copyright, Defense Publication (matter types) | Out of scope | Intended |

### 2.3 Helios values with no home

| Value | Evidence | Why it matters | Suggested handling `[Judgment]` |
|---|---|---|---|
| `PatentEapoDesignation`, `PatentAripoDesignation`; hip_patent ↔ hip_country "designated states" (many-to-many); `hip_designatedstatesdependent` on the jurisdiction | RH `PlatformSubType.cs`; SOL | A Eurasian or ARIPO patent is maintained per designated state `[Counsel]`. `XX-PAT-VAL` is valid only for EPC, extension and validation states | Either widen `XX-PAT-VAL` to "any regional designated state" or add a designated-states child list on regional rights. Decide before the fact contract freezes: the count is a fee and renewal fact |
| `PatentReregistration`; Re-Registration filing type on patents | RH line 75–76 | Territories that re-register a parent territory's patent `[Counsel]` | Add `XX-PAT-REREG` |
| `DesignCIP` | RH `PlatformSubType.cs` | US design continuation-in-part `[Counsel]` | Add `US-DES-CIP` or state that it is out |
| Provisional, with no office limit; concluded reasons Non-Provisional Filed / Not Filed | SOL | Provisional applications exist outside the US `[Counsel]` | Add `XX-PAT-PROV` valid at offices flagged "has provisional" |
| Patent of Addition (subtype) | TBL | Exists in some offices `[Counsel]` | Add `XX-PAT-ADD`, or map to `XX-PAT-APP` with a link and record the loss |
| Conversion (`hip_patentrelationshiptoparenttype`); status "Converted" (an **active** patent status) | SOL | Patent ↔ utility model conversion, EP → national conversion `[Counsel]`. Filing kind "Conversion" exists as a hidden code but only a trademark filing type uses it | Add `XX-PAT-CONV` or cover with a link type; decide |
| EAEU (subtype); `hip_treaty` rows OAPI, ARIPO; treaty lists on trademarks | TBL | Regional trademark and design rights. Only `BX-TM-APP` and the EU types are regional | State that `XX-TM-APP` and `XX-DES-APP` are valid at regional offices (OA, AP, EA), or add `XX-TM-REG` / `XX-DES-REG` |
| Claims Priority with New Subject Matter (relationship) | SOL; DCR lines 432–520 | A priority claim that adds matter | A link attribute, not a filing type |
| `PatentEuropeanProvisionalProtection`, `PatentEuropeanSplit` (33); "Designated State" (`hip_patentfilingtype`) | RH; SOL | States of an EP application before grant, not filings | No filing type. Covered if pre-grant designated states are held as a list (first row of this table) |
| Plant Breeders' Rights (later subtype) | RH line 25 | A separate right type, not a patent `[Counsel]` | Out of R1; say so in design §3 |
| Other (filing type 0, also the value for null) | RH `FilingType.cs` lines 24–25 | Null filing type was common enough to need a default | Import derivation must work with no filing type |

### 2.4 Filing types with no Helios evidence

`US-PAT-BYP`, `US-PAT-PLANT` (only a later "Plant Variety" subtype), `EP-PAT-UP` (later subtype only, never mapped), `XX-PAT-REG` vs `XX-PAT-REGPCT` as separate types (Helios had treaty lists but one subtype), `XX-UM-NP`, `DE-UM-BRANCH`, `BX-TM-APP`, `XX-TM-CONV`, `GB-TM-COMP`, `XX-TM-SERIES`, `GB-DES-REREG`.

`[Judgment]` None of these should be removed on that ground: they come from the research note, and Helios was US-centred. But they have no legacy rules and no legacy data behind them, so each needs its content sourced and its rules written from scratch. `XX-TM-SERIES` already carries a "could be a field" note in design §5.5.4; Helios gives no reason to keep it as a filing type.

### 2.5 Ambiguous many-to-one mappings and the derivation needed for import

| Ambiguity | Extra input that resolves it |
|---|---|
| Original / Priority / Ordinary Filing / Paris / National → one "application" type | None needed, provided priority rows are imported as links |
| Continuation → `US-PAT-CON` / `US-PAT-BYP` / `US-DES-CON` | IP type, and the parent's filing type |
| Madrid Agreement / Madrid Protocol → IR or designation | Office (WO or not) |
| International Design → IR or designation | Office |
| National/Regional Phase → five filing types | Office and IP type |
| Divisional → seven filing types | Office and IP type |
| Subtype blank or contradictory with filing type (e.g. subtype Original + filing type EP Validation) | Precedence rule. Helios's sync let the filing type win for EP Validation, Hague and Re-Registration and the subtype win otherwise (RH lines 39–100) |

**Does "one filing type" hold?** `[Judgment]` Yes. Every Helios value that describes a filing maps to exactly one filing type once office, IP type and the parent's filing type are known, and the values that do not map are gaps in the list, not flaws in the model. Helios's own derivation shows the cost of the alternative: it throws `InvalidOperationException` for 18 of 26 subtypes on patents and cannot reach 12 of its 28 non-family output values.

Two conditions:
- The import derivation is a table, not code, with a row per (IP type, subtype, filing type, office class, parent filing type), and unmapped rows go to the validation report (design rule 6 already says this).
- Because parents must be classified before children, the import loads in parent-first order, or classifies in a second pass.

---

## 3. Question 2 — Status test

### 3.1 What Helios had

- **Status reason on the right** (SOL). Patent, active: Unfiled, Pending, In Force, National Phase, Converted; inactive: Lapsed, Closed, Abandoned, Expired, Concluded, Transferred. Trademark, active: Unfiled, Pending, Registered, In Force; inactive: Lapsed, Abandoned, End of Term, Closed, Expired, Concluded, Transferred. Design: Unfiled, Pending, In Force; Lapsed, Closed, Abandoned, Expired, Concluded, Transferred.
- **Prosecution status** (`processstage_category`, SOL): Unfiled, Filed, Published, Granted, Maintained, National Phase, Validated, Registered, Renewed, Designated, Concluded — **and, in the same list, the 20 concluded reasons and three unrelated values (Research, Resolve, Approval)**. The same option set is reused for the annuity pay stage (SOL, `hip_annuity.hip_annuitypaystage`, deprecated).
- **Concluded reason** (20 values, SOL).
- **Four older sets still in the schema**: `hip_patentstatus` (Unfiled, Pending, In Force, Closed — the Spaarke lifecycle, word for word), `hip_patentsubstatus` (12), `hip_lapsereason` (7, deprecated), `hip_closedreason` (7), plus three "reason" columns that are free text on the patent-to-file table.
- **How status was set**: by workflows per process ("Patent: EP / National / PCT / Provisional Filing Status Reason and Prosecution Status"), triggered on about 30 fields, including dates, the concluded reason and seven `hip_skip*` flags set by business rules (SOL workflows). Status was derived from dates and flags, not chosen.

### 3.2 Mapping

| Helios value | Lifecycle · stage · closed reason | Fit |
|---|---|---|
| Unfiled | Planned · Draft / Approved to file | Good. Helios had no "approved" status on the right; approval sat on the filing project |
| Pending + Filed / Published | Pending · Filed / Published | Good |
| National Phase (active patent status; prosecution status) | A PCT application in the national phase | **No stage.** See below |
| Validated; Nationalized (older) | In force · Granted, on the validation or national-phase right | Good; these are states of child rights |
| Designated | Pending · Filed, on a designation | Acceptable. `[Judgment]` a stage "Designated, awaiting protection" would read better for Madrid and Hague |
| Granted / Registered; In Force | In force · Granted / Registered | Good. Helios trademarks had both "Registered" and "In Force" as separate active statuses with no defined difference |
| Maintained; Renewed | In force · Granted / Registered | Good: renewal history is in `sprk_iprenewal` |
| First / Final Office Action; Allowed (older) | Pending · Examination / Allowed | Loss of detail is acceptable; office status keeps it |
| Converted (active patent status) | Closed · Converted, transformed or replaced | Helios kept it active; map with care (§11) |
| Lapsed + Failure to Pay Fees | Closed · Lapsed | Good |
| Expired; End of Term; Expired End of Term | Closed · Expired | Good |
| Abandoned + Intentionally Abandoned | Closed · Abandoned | Good |
| Failure to Respond | Closed · Abandoned | Loses "intended or not", which decides whether revival is possible `[Counsel]` |
| No Request for Exam | Closed · Withdrawn (deemed) | **No clear home** |
| Refused Not Granted | Closed · Refused | Good |
| Opposition Granted; Cancellation Granted; Cancelled | Closed · Revoked / cancelled | Good |
| Combined with Other Records | Closed · Merged | Good |
| Transferred; Sold | Closed · Transferred out | Good |
| Withdrawn | Closed · Withdrawn | Good |
| **National Phase Filed; PCT Filed; Non-Provisional Filed; Validations Filed** | — | **No home.** The record ended because child rights continue it |
| **National Phase Not Filed; Non-Provisional Not Filed; Not Filed; Stop Prosecution** | "Not validated / not entered" covers only part | **Partial home** |
| **Other** | — | **No home** |
| Research, Resolve, Approval | Not statuses | Drop |

### 3.3 Findings

1. **A "route completed" closed reason is missing.** Under design §5.5.5 a PCT application whose national phases were entered, a provisional whose benefit was claimed, and an EP application granted and validated all have to end as something. "Expired" is wrong for the first and third, and "Converted, transformed or replaced" means something else. Helios used four concluded reasons for this. `[Judgment]` Add one closed reason, **Continued in later filings**, and for the PCT a Pending stage **National phase** (Helios had it as an active status). Otherwise reports of "closed rights" will count every successful PCT as a loss.
2. **"Not filed" needs a home.** A Planned right that the client decides not to file is the most common outcome of a filing project. Rename "Not validated / not entered" to **Not filed, not entered or not validated**, so Planned rights can close without inventing a reason.
3. **Add "Deemed withdrawn / no response"** or split Abandoned, so revivable abandonments can be told from intended ones `[Counsel]`.
4. **Do not copy the derivation method.** Deriving status from dates and skip flags through chained workflows is why Helios needed seven "skip" business rules per process. Design §5.5.5 (stage is set; lifecycle is derived from stage) is the right way round.
5. **Family status.** Helios family status mirrored the member statuses and was set by workflows ("Set Status Reason on … Family"), and a plugin (`CloseOrOpenAssociatedRecordsFromFamily`) cascaded closing from the family. The design gives the family no lifecycle. `[Judgment]` Add a **derived** family lifecycle (the most active member's lifecycle), because every Helios family list was a status list (views "Patent Families-In Force / Pending / Closed", SOL). Do not cascade a close from family to rights.

---

## 4. Question 3 — Relationships

### 4.1 What Helios had

| Relationship | How Helios stored it | Source |
|---|---|---|
| Procedural parent | `hip_parentpatent` (**hierarchical**), `hip_parentmark`, `hip_parentdesign`; relationship type as text or lookup | SOL |
| Priority | Child tables `hip_patentpriority`, `hip_trademarkpriority`, `hip_designpriority`: owning right (required), **optional** lookup to the priority record, jurisdiction, application number, filing date, first-priority flag, **priority type as free text (100 characters)**. Plus a many-to-many `hip_hip_patentpriority_hip_patent`, and single-valued shortcuts on the right (`hip_earliestpriorityapplicationnumber`, `hip_firstprioritynumber`, `hip_prioritydate`) kept in step by workflows and plugins (`FirstPriority`, `FirstPrioritySelection`, `MultiplePriority`) | SOL |
| Terminal disclaimer, PTE | Lookups `hip_terminaldisclaimermatter`, `hip_ptematter` to another patent | SOL |
| Designated states (PCT, EP, Madrid, Hague, regional) | Many-to-many from each right type to `hip_country`; a count column used by fee calculation | SOL |
| Subsequent Madrid designation | `hip_issubsequentdesignation` + a date, on the trademark (later model) | CONST `TRADEMARK_NEW` |
| EP validation, PCT national entry | Child patents created from patent-to-file rows; lookups `hip_epvalidation`, `hip_pctnationalphase`, `hip_parisconvention` back to the row | SOL |
| Design items | `hip_designright` child rows (later model): name, Locarno class inherited from the design; `hip_principaldesign` lookup | CONST; DCR lines 594–622 |
| Trademark classes | `hip_goodsandservices`: class, subclass, description, Goods / Services, source (Official / Client / Import / Record Nice), first-use dates, effective dates; status As Filed / As Registered / Withdrawn | SOL |
| "Filed together" | **Nothing.** Per-class and per-design children were siblings under one parent with no link between them | DSG |
| Related matters, cross-type | **Nothing.** No link table and no cross-type family | SOL |
| Assignment | Its own record, many-to-many to rights and to the family | SOL |

### 4.2 Findings

1. **Correct design §6.1.** It says Helios "had no link table, so it could not hold several priorities or outside targets cleanly". Helios could hold both. The accurate lesson: it had **a table per relationship per type** (three priority tables, lookups for everything else), **free-text relationship types**, and **three copies of the earliest priority** on the right that workflows had to keep in step. That is a stronger argument for one typed link table than the current sentence.
2. **Parent in the same family.** Helios refused a parent from another family: "Invalid parent patent. Parent patent must be in the same family as this patent." (SOL workflow "Patent Created/Updated - Validate Parent Patent"; same for marks and designs). The design does not state this. `[Judgment]` Adopt it for the procedural parent (it is what makes the family the access anchor safe), and allow links to cross families.
3. **Designated states before grant have no home.** The design holds designations as child rights of an IR and validations as child rights of an EP right. It has nowhere to hold the list of states an EP, Eurasian, ARIPO or PCT application designates before child rights exist. Helios used a many-to-many to the jurisdiction and a count that fed fees. `[Judgment]` A multi-select or child list of offices on regional and international rights is enough; no child rights until there is a national record.
4. **Subsequent designations.** Design §5.5.4 treats a subsequent Madrid designation as a `XX-TM-MD` with a later designation date. Helios's flag-plus-date agrees. The design needs the designation date in the right's identity when the same office is designated twice (§9).
5. **Trademark class rows.** `sprk_iptrademarkclass` covers class, text, edition, status, basis and use dates. Helios adds two things worth keeping: **class status as filed / as registered / withdrawn with effective dates** (the design has "status" with no values), and **text source** (official Nice term vs client wording). Helios had no per-class filing basis; that part of the design has no legacy data behind it.
6. **Design items.** Helios kept Locarno class on the filing and pushed it to every design right (DCR lines 594–622); the design holds it per item. The design's choice is the more general one `[Counsel]`. Import must copy the filing's class to each item.
7. **"Filed together" is confirmed as needed.** Helios created per-class and per-design siblings with no link and, for patents and trademarks, **no duplicate check** (DSG lines 156–193; only designs check, lines 267–302). The design's link and member key fix both.
8. **Madrid basic mark and five-year dependency, EUTM seniority, Madrid replacement, transformation source, terminal disclaimer.** Helios had a lookup for the last and nothing for the others. No Helios evidence tests these link types; they rest on the research note alone.

---

## 5. Question 4 — Families

| Aspect | Helios | Source | Design |
|---|---|---|---|
| Tables | One family table per type (`hip_patentfamily` 110 attributes, `hip_trademarkfamily` 80, `hip_designfamily` 53) | SOL | One `sprk_ipfamily` |
| Membership | Family lookup **required** on patent and design. Trademark has **two** family lookups (`hip_trademarkfamilyid`, `hip_trademarkfamilynumber`) | SOL | Exactly one family (D-IP-03) |
| Several families | Many-to-many `hip_hip_patentfamily_hip_patent` and `hip_hip_trademarkfamily_hip_tk` exist beside the lookup; none for designs | SOL | Not allowed |
| Cross-type | None. Utility models and SPCs lived in the patent tables, so a patent family could hold them | SOL (`hip_patenttype`) | Family has a type; links cross types |
| First filing | `hip_originatingpatent` / `hip_originatingtrademark` on the family | SOL | "First filing" lookup — same idea |
| Family-level facts | Required: account, title, family matter type, **annuity standing instructions**. Also: annuity payer, annuity responsible, annuity eligible, **annuity no-pay-all-family**, entity status, current applicant, current assignee, client contact, law firm + reference, U.S. counsel and foreign associate (firm, two attorneys, reference each), short title, review scores, import columns | SOL `hip_patentfamily` | Title or mark, type, first filing, earliest priority date, owner, matter, business unit |
| Inheritance | Entity map family → patent copies 6 fields (account, client, client reference, entity status, title, owner); separate plugins copy contacts, categories and classes | SOL entity maps | Field mapping with a purpose key; inherited vs local |
| Status | Mirrored from members by workflow; close cascades to members | SOL | None |

Findings:

1. **Multi-family membership.** The many-to-many relationships show Helios's designers expected a patent to belong to more than one family (a continuation-in-part with parents in two families is the usual case `[Counsel]`). The files cannot show whether customers used it. `[Judgment]` Keep D-IP-03. State in design §6.2 that links may cross families, and in §10.2 that **a cross-family link grants no access**: the access anchor follows the family lookup only.
2. **What a family's type admits is not stated.** Helios put patents, utility models and SPCs in one family. The design gives the family a type and a `{type}` number token but does not say whether a patent family may hold a utility-model branch-off or an SPC. It must: `DE-UM-BRANCH` requires a patent parent, and §4.2 item 2 would then require the same family. `[Judgment]` Family type Patent admits patent, utility model and SPC rights; trademark and design families are single-type; cross-type relations are links.
3. **The family carries renewal policy in Helios, and should here.** Standing instructions are **required** on every Helios family, with a "no pay all family" flag. The design holds renewal decisions only per renewal. See §8.
4. **Access anchor.** Helios had no equivalent: ownership was the Dataverse owner, copied from family or parent by entity map and by the workflow "Inherit from Parent Patent" (which reassigns the child to the parent's owner). `[Judgment]` That supports the family as the anchor, and warns about one thing: when a right moves family, Helios had no restamp at all. The design's restamper covers it.

---

## 6. Question 5 — Filing projects and child applications

### 6.1 The Helios process, end to end (patents)

| Step | Record and fields | Source |
|---|---|---|
| 0. Optional: filing plan from an invention or a right | `hip_filingplanjurisdiction`: related matter, jurisdiction, approved to file (Yes / No) + date, budget, priority (Normal / Urgent), notes, contact | SOL |
| 1. Create the project | `hip_patentdistribution` ("Patent Filing Project"): required account, **parent patent**, family. Numbered `[parent].2.{00}`. Spec size facts (page, word and claim counts, sequence listings, number of priorities) copied from the parent by entity map (15 fields) and re-synced by workflow | SOL; entity maps |
| 2. Select jurisdictions | Filing type (EP Validation / PCT National Phase / Paris Convention / Hague); a country list (`hip_filingprojectlist`, many-to-many to countries) expanded by `AddTreatyCountriesToPatentDistribution`; or countries picked one by one | SOL workflow |
| 3. One row per country | `hip_patenttodistribute` ("Patent to File"), numbered `[project].[country code]`. Entity map patent → row copies 25 fields. Carries a **cost estimate** (official, agent, translation, service, miscellaneous fees, surcharges, total), four price lists, agent type, an annuity forecast | SOL |
| 4. Approve to file | Project: `hip_sendforapprovaldate`, approve-to-file date, **approved by (portal contact)**, approved by (user), comments. Per row: approved (Yes / No), date, approved by contact and by user, portal flags. A client approved rows in the portal; a workflow stamped each row with the approver named on the project | SOL workflows "Portal Approve all Patents marked as Approved", "Check and Set Approval Status" |
| 5. Instruct agents | `hip_filingdatedeadline`, `hip_filingagent` + reference, `hip_agentsinstructeddate`, link to an instruction project | SOL |
| 6. Create records | On demand: `CreatePatentsFromPTDs` selects rows with approved = Yes and active, fails with "No approved patents to file found." if none, then **hands creation to a background job** (PTD lines 54, 93–106). The older version required an application number and a country code on every row before conversion (older PTD lines 94–100) and cloned every same-named attribute | PTD |
| 7. Close | Status Filing Completed or Project Cancelled; completed date | SOL |

Project stages: Initiate Family → Select Jurisdictions → Approve to File → Create Records. Statuses: Draft, Awaiting Approval, Approved to File, In Progress; Filing Completed, Project Cancelled (SOL).

**Trademarks** followed the same pattern (`hip_filingprojecttrademarks` → `hip_trademarktofile` → `CreateTrademarksFromPTDs`). **Designs** had a project with a process flow but no conversion code in the 2023 solution.

**Later designation path** (DSG): a custom action took a parent and a list of jurisdictions and created children directly, with no project, no approval and no filing type set. It copied only the application-required fields plus the family, then applied the parent → child entity map. It created one child per jurisdiction for patents, one per jurisdiction × design right for designs, and one per jurisdiction × goods-and-services row for trademarks. Only the design branch checked for an existing child.

### 6.2 What was and was not copied

| Copied by entity map | Not copied by map |
|---|---|
| Family → patent (6): account, client, client reference, entity status, title, owner | Inventors (many-to-many) — separate plugin `InheritContactsFromFamily` |
| Parent → child patent (3): client, client reference, owner | Applicant and owner rows |
| Patent-to-file → patent (34): the above plus numbers, dates, filing type, subtype, matter type, relationship to parent, parent patent, jurisdiction, annuity payer and responsibility, price lists, and a back-reference to the project | Priority rows — separate plugin (`SyncPriorityRecord`) |
| Trademark-to-file → trademark (9): jurisdiction, matter type, subtype, parent mark, family, project back-reference | Classes and goods and services; assigned firms and agents; categories (separate plugins) |

After creation, the workflow "Inherit from Parent Patent" compared terminal disclaimer, priority matter and PTE matter with the parent and wrote an **alert** on the child ("… differs from parent value of …") instead of overwriting (SOL).

### 6.3 Comparison with design §8 and rules engine §8.6

| Topic | Helios | Design §8 / FR-19, FR-20 / engine §8.6 | Assessment `[Judgment]` |
|---|---|---|---|
| Plan record | Header + row per country | Planned rights; no header | Sound. The row per country **is** a Planned right. The header's content has to go somewhere: see R-04 |
| Approval | Per country, by a named client contact or user, with date; project-level send-for-approval date | Stage "Approved to file"; no approver, date or batch | Gap. A stage alone cannot answer "who approved filing in Japan, and when" |
| Decision not to file | Row stays unapproved; project cancelled | No closed reason fits | Gap (§3.3 item 2) |
| Creation | Background job, non-atomic, depth guards | One change set in the BFF | Design is better |
| Idempotency | None for patents and trademarks | Per (parent, purpose, office[, class]) | Right idea, wrong key (R-02) |
| Filing type of the child | Copied from the row, or not set at all (DSG) | Set by the wizard | Design is better |
| Field copy | Thin entity maps + five plugins | One purpose-keyed profile | Design is better; note that parties, priorities and classes are not "fields" and need their own copy rules (already in design §8 step 5) |
| Divergence from parent | Alert, no overwrite | Never overwrite a local value silently | Agrees |
| Cost estimate | On every row | Out of scope | Fee-related: out of this review. Note it as a known gap for design partners |
| Spec size facts | On the project | On the right | Fine |
| Preconditions | Older code required an application number before creating a patent | Planned rights need no number | Design is better |

**Does a "filing plan" record need to exist in R1?** `[Judgment]` No. A separate plan table would repeat Helios's main structural cost: two record sets with the same fields (25 mapped one way, 34 back), kept in step by maps and workflows. What R1 does need on the Planned right is listed in R-04.

**On engine §8.6 (`CreateFamilyMembers`).** Helios supports its shape (member template, purpose-keyed copy, one creating Action per child, single hop). Two cautions from Helios:
- The creating Action should fire when a right is **confirmed as filed**, not when it is created as Planned. Helios's docket for a child started from its filing facts; a Planned right has none. The contract already has `IP.RIGHT.CREATED` and `IP.RIGHT.CONFIRMED` as candidates (OQ-4); rules should attach to the second.
- The member key in §8.6 must match R-02, or the engine and the wizard will disagree on what a duplicate is.

---

## 7. Question 6 — Parties and ownership

### 7.1 What Helios had

| Role | Storage | Source |
|---|---|---|
| Inventors | Contacts, many-to-many on patent, patent family, design, design family and invention; a `hip_firstinventor` lookup; a text copy `hip_inventors` (1,000 characters). No order beyond "first", no as-filed details | SOL |
| Applicant / owner | `hip_patentapplicantowner` (and trademark, design): applicant name, current owner name, address (text), lookups to right and family. **No dates, no share, no role column.** Plus single lookups on the right: owner / applicant, current assignee, assignee, later prior assignee | SOL; CONST |
| Assignment | `hip_patentassignment` (and trademark, design): right (required), assignee (required), assignor + assignors (contacts, many-to-many), **conveyance type** (Assignment of Assignors Interest, Change of Name, UCC Filing Security Agreement, Release Security Interest Agreement, Government Interest Agreement, Corrective Assignment), execution date, recordal date, requested date, reel/frame; status Active / Pending / Executed / Recorded; its own process flow; many-to-many to rights and to the family | SOL |
| Firms | `hip_assignedfirm` per right or family: record type U.S. Counsel / Foreign Associate / Service Provider, current-firm flag, firm reference, two attorneys, primary contact | SOL |
| Service providers | `hip_serviceprovider` per right: type Filing / Annuity / Translation / Searching / Other, reference | SOL |
| Preferred agents | `hip_preferredagent`: account + agent + jurisdiction, category Filing / Prosecution / Appeals / Disputes / Annuities / Formalities / Misc, primary flag | SOL |
| Payers and billing | On the right: annuity payer, annuity billing agent, prosecution billing agent, renewal billing agent, billing agent | SOL |
| Power of attorney | `hip_powerofattorney` (42 attributes), filled from the right by entity map | SOL; entity maps |

### 7.2 Findings

1. **Inventors (D-IP-06) are well supported.** Helios used contacts, so it had no order, no as-filed data and a text copy of names on the right. Import consequence: `sprk_ipinventorlink` order and as-filed details do not exist in Helios data; only "first inventor" does. Import sets as-filed = current and marks the row as not verified.
2. **Ownership.** `sprk_ipownership` is stronger than Helios's applicant-owner rows (dates, shares, role). It is weaker than Helios's assignment record in four ways `[Judgment]`:
   - **No change kind.** A change of name and a merger change the owner row's name without a transfer; an assignment transfers. Reports of chain of title need the kind.
   - **No recordal facts beyond one date.** Helios kept execution date, recordal date, reel/frame and a status (Pending / Executed / Recorded). The design says documents and tasks cover this; the reference and the execution date are facts users filter on.
   - **No grouping.** One assignment document covers 40 rights. With rows per right and no shared key, a user cannot see or record "this transaction" as one thing. A lookup from the ownership row to the assignment document (or a transaction key) is enough.
   - **Security interests, releases and government interests are not ownership.** The design should say where they go (a document and a task on the right or family) so they are not forced into ownership rows.
   - Also: **as-filed applicant name and address**, as the inventor link has. Helios kept address text on the applicant row.
3. **Agents.** Design §5.6 says "Agent / foreign associate, annuity provider, billing party: one at a time, history through audit". Helios shows three firm roles held **at the same time** on one right: the instructing (domestic) counsel, the foreign associate, and a service provider, each with its own reference and attorney. A corporate client's right filed in Japan through a US firm has two firms on it. `[Judgment]` Add one lookup, **responsible firm** (with reference), next to the agent. Do not copy `hip_assignedfirm` as a table.
4. **Default agent.** Helios's preferred agent was per client × jurisdiction × activity. The design's "default agent from the office" (§5.4, §8 step 4) is one value per office for the whole firm. `[Judgment]` For R1, state the default order in §8: the family's other rights at that office → the client's preference → the office default. Client preference can be a small reference table or deferred, but the design must not imply that one default per office is the answer.
5. **Powers of attorney** have no home. `[Judgment]` A document and a task are enough; say so.
6. **Billing agents by activity** (prosecution, annuity, renewal) existed in Helios. The design has one billing party. Fee-related; noted only.

---

## 8. Question 7 — Renewal and annuity records

Record shape only. Fee calculation and the schedule algorithm are out of scope.

### 8.1 Helios fields against design §9.2

| §9.2 group | Helios (`hip_annuity`, `hip_trademarkrenewal`; SOL) | Fit |
|---|---|---|
| What | Right (required), family, jurisdiction, pay term (text, required), pay year, **blocks** and blocks base term (several terms paid at once), base date + base field (Parent Filing, Filing, Effective Filing, Publication, Allowance, Issue, Priority), designated states + count, treaty (trademark), number of classes (trademark) | Good. Missing: **blocks** (a period covering several terms) and **designated states** for regional rights |
| When | Due date (required), **final due date (surcharge)** = grace end, first pay date, **instruction open date, instruction due date, late-instruction cut-off date**, "advanced weekend/holiday" flag, **original due date** (admin) | The design has one instruction deadline; Helios had three instruction dates and kept the pre-adjustment due date |
| Decision | Instruction: Pay / Do Not Pay / Pay Other Channel. Older set: Pay, Pay in Grace Period, No Pay This Term Only, No Pay All Terms, Hold, Restore. **Standing instruction (required): Auto Pay / Do Not Pay / Instruct / Pay Other Channel** on renewal, right and family. Instructed by (user), **system instructed** flag, instruction date, client instruction project, comments | The design's pay / abandon / hold / undecided misses: pay by another channel; this term only vs all terms; the standing instruction; and "the system instructed it" |
| Payer | Annuity payer, payer reference id, billing agent (required), **agent confirmed** (Pay / Do Not Pay / Pay Other Channel) + confirmed by + date, agent instruction project, agent request reference, cancelled date | The design has provider and reference. Missing: the agent's confirmation as a fact separate from the client's instruction |
| Money | Official, agent and service fees, total, base-currency copies, three price lists, three conversion rates, quote, order, invoice, cost centre, fee code, late-payment bundle | Out of scope here. The design's list covers the links |
| Pipeline | Awaiting Instructions → Instructed → Payment Pending → Awaiting Official Receipt → Paid; **Pay with Issue**; Payment Cancelled; **Paid Other Channel**; **Closed Not Payable**. Trademark duplicate set adds On Hold. Dates: dispatched for payment, completed, official receipt (+ the receipt file) | The design's pipeline lacks: paid by another channel, not payable, cancelled, on hold, and "payable with the grant fee" |
| Basis facts | Entity status as applied (Discounted, Micro, Small, Undiscounted), number of claims, number of designated states | Good |
| On the right, not the renewal | **Eligible**: Yes / Not Yet / No Further / None / Paid with Parent. **Responsible**: Yes-All / Yes-US Only / Yes-EP Only / Yes-SPC Only / No. Next renewal date, annuity last checked, no-pay-all-terms; later `hip_managedrenewals`, last sync date, dirty flag | "Paid with Parent" = the design's "renewal handled at parent" link flag. "Responsible" = the engine's record scope (OQ-6). The rest have no home |

### 8.2 Findings

1. **Standing instruction is the central missing concept.** Helios required it on every family and right. It is what lets a firm run thousands of renewals without a decision each: "auto pay" renewals skip the instruction step, "instruct" renewals wait for the client. The design routes every renewal through a pay / abandon decision on an instruction task (§9.3, FR-22). `[Judgment]` Add a standing instruction on family (default) and right (override), with values Pay automatically / Ask each time / Do not renew / Paid by another channel. The engine reads it as a fact: "ask each time" creates the instruction task; "pay automatically" records the decision as pay with actor = standing instruction.
2. **Outcomes.** A renewal period ends in more ways than paid or abandoned: paid by another channel (the client or another provider paid), not payable (the right closed first, or no fee is due), cancelled. The one-open-period invariant (contract W3) needs all of these as "recorded" or the next period never starts (OQ-5).
3. **"Pay with Issue" / "Not Yet".** In offices where annuities accrue before grant but fall due with the grant fee, Helios parked the renewal in "Pay with Issue" and marked the right "Not Yet" eligible. `[Counsel]` The design's "only the next period exists as a row" works, provided the engine can emit a period whose due date is "with the grant fee" (no calendar date yet). The contract should allow a renewal row with a null due date and a "due on event" marker, or state that no row exists until grant.
4. **Blocks.** One Helios renewal record could cover several terms. The design's "period (annuity year or renewal term number)" is a single number. Add "periods covered" (default 1).
5. **Instruction dates.** Keep one instruction deadline on the row for R1 `[Judgment]`, and let the open date and cut-off date be tasks. But keep **original due date**: Helios needed it (and an "instruction date override" flag) because recalculation overwrote hand-corrected dates. See OQ-8.
6. **Instruction batches.** Helios grouped many renewals into one client instruction project and one agent instruction project. The design has no batch. `[Judgment]` Out of R1, but the renewal list must support multi-select decide, and the Decision Record should be able to cover many renewals in one entry.
7. **Next period only.** Helios's views "All Next Year" and "Annuities - Due Next Quarter" list stored rows, so customers forecast from records. The design's projected (computed on read) periods must feed the same views, or forecasting regresses. This is a UI requirement on FR-24, not a schema change.

---

## 9. Question 8 — Numbering and identifiers

### 9.1 Reference numbers

Helios patterns (TBL, autonumber generator):

| Record | Pattern |
|---|---|
| Family (patent, trademark, design) | Generated from a **template field on the account**, with per-account counters per type (`hip_relatedcurrentposition`, `hip_trademarkcurrentposition`, `hip_designcurrentposition`) |
| Patent | `[family][country code]{00}[subtype: Provisional = P, Divisional = D, Continuation = C]`, duplicate detection on |
| Trademark, design | `[family][country code]{00}` |
| Children | Renewal `[right].1.[pay term]`; filing project `[right].2.{00}`; assignment `[right].3.{00}`; IDS `[right].4.{00}`; special proceeding `[right].5.{00}`; patent to file `[project].[country code]` |

Assessment `[Judgment]`:
- **Design §5.7 is the same scheme**, generalised: a pattern per firm instead of per client, the same family + office + two-digit sequence + suffix. This is direct evidence the scheme is usable in practice.
- **Per-client patterns existed.** Helios stored the template on the client. A law firm with clients who dictate their own docket numbers needs that. §5.7 allows "a user may type a number instead"; consider a per-client pattern override before a design partner asks.
- **Suffix letters were only P, D and C** and only for patents. No Helios evidence supports suffixes for other filing types; leave them empty by default.
- **Country code vs office code.** Helios used the country code; the design uses the office (ST.3). Same for WO, EP, EM.
- **Per-class rights "take consecutive sequence numbers"** (§5.7). Helios did the same by construction.

### 9.2 Office numbers

Helios columns (SOL; CONST): application, publication, patent / registration / design number; national application number and national patent number (for validations); first priority number; parent application number; confirmation number; customer number; `hip_ideapplicationnumber` (the docket engine's own formatted copy of the application number); a kind-code table per jurisdiction. Lengths of 25 characters on the patent-to-file and priority tables. **No normalised columns, no alternate keys, no international registration number column** (the trademark model has none in either the 2023 solution or the later constants).

Findings:

1. **The identity key collides (R-01).** FR-10: "Office + normalised application number + IP type identifies a right".

   | Case | Why it collides or is not enforced |
   |---|---|
   | `EP-PAT-UP` and its `EP-PAT-APP` parent | Same office (EP), same type, same application number `[Counsel]` |
   | Madrid designation split per class at a single-class office (design §5.5.6) | Same office, same type; the rights share the IR number and may have no national number. Null application numbers are not unique-enforced (design §5.3) |
   | A second designation of the same office under one IR (after a refusal, or for more goods) | Same office, same IR number |
   | Hague designation, per design, at a one-design office | Same as the Madrid case |
   | Any right with no application number yet (Planned) | Not enforced at all; acceptable, but say so |

   `[Judgment]` Make the identity (office, IP type, normalised application number **or** international number, **identity discriminator**). The discriminator is empty by default and set by the filing type or the wizard: `UP` for unitary effect, the class number for per-class members, the design number for per-design members, a sequence for a repeat designation. Intake matching (FR-18) then treats a match on the first three parts with different discriminators as "several candidates" and does not auto-associate, which FR-18 already requires for ambiguous matches.
2. **Validation rights carry two numbers.** Helios had national application and national patent number columns beside the EP numbers. A `XX-PAT-VAL` right should store the EP number (its identity with the office) and the national number where the state assigns one `[Counsel]`. Confirm the column set in FR-02 has both.
3. **International number is a must for trademarks and designs.** Helios never had it, and its later designation code created children with no number at all. Design §5.3 already lists it; FR-10 covers it. Import from Helios will find it, if anywhere, in the application or registration number of the WO record.
4. **Normalisation needs per-office rules.** FR-10 defines normalisation as "upper case, separators and spaces removed". Helios kept a second, engine-formatted application number because one format did not serve both display and matching, and its jurisdiction rows hold number-format formulas for office links (TBL). Check digits (EP `12345678.9`), country prefixes, series codes and year formats differ by office `[Counsel]`. `[Judgment]` Keep one shared function, with an optional per-office rule (a pattern on the office row), and test it on real Helios numbers.
5. **A known mis-mapping to guard against.** Helios's Markify field mapping put the registration number into the publication-number column. Any import from Helios trademark data must check that column pair.

### 9.3 Other identifiers to keep on import

On Helios rights and families (SOL; CONST): legacy reference number, client reference number, law-firm reference, U.S. firm reference, foreign agent / associate reference, file reference number, billing reference number, external id, legacy system guid, import id, import name, payer reference id, agent request reference. `[Judgment]` Each needs a `sprk_externalidentifier` type or a column; the design names "client, agent and provider references" only. Add: legacy system id, billing reference, and the provider's case id.

---

## 10. Question 9 — The nine open questions in the fact contract

"Helios evidence" is what the files show. Where there is none, it says so.

| ID | Helios evidence | Answer `[Judgment]` |
|---|---|---|
| **OQ-1** Transport and delivery | No direct evidence on transport. Indirect: Helios created child records in a background job triggered from a plugin (PTD line 54) and set status through chains of workflows, guarded by depth checks (`Depth > 4`, `> 2`). Failures were silent and creation was not atomic | Supports the contract's recommendation: in-process interface, raise through the outbox after commit, at-least-once with an idempotency key. Do not let the raise be a second, separate job that can run without the create having committed |
| **OQ-2** Caller identity | No identity model to copy. Helios did record **who acted in three ways**: a user lookup, a contact lookup (portal approver) and a "system instructed" flag | No evidence for the security decision; it stays with the owner. Whatever identity is chosen, engine writes must be distinguishable on the record (actor kind: user, external contact, engine, standing instruction) |
| **OQ-3** Who writes `dates.expiry` | Helios patents carried **three** expiry dates: `hip_standardexpirationdate`, `hip_calculatedexpiration`, `hip_maximumterm`; trademarks had `hip_expirationdate` and `hip_nextrenewaldate`. The next renewal date was written by plugins (`NextAnnuityDueDate`, `NextTrademarkRenewalDueDate`, `NextDesignRenewalDueDate`) | Agree that the engine writes it through an allow-listed operation. Add: one `dates.expiry` is not enough for patents. Keep **statutory expiry** (engine-derived from the term rule) apart from **adjusted expiry** (after term adjustment, extension, terminal disclaimer). The renewal anchor for trademarks and designs is the current-term expiry; for patents the annuity anchor is the filing date, so the engine should not advance patent expiry on renewal `[Counsel]` |
| **OQ-4** Action type codes | Helios ran a separate process flow per route (National Filing, EP records, WO records, Provisional, Madrid filing, national trademark filing: 14 flow entities in SOL) and behaviour followed filing type, not the act that created the record. Imports and the later designation action created records with no "purpose" at all | Agree: generic codes with `filingTypeCode` as a fact. Purpose is useful for field copy and idempotency, not for rule matching. Rules should attach to the **confirmed** code (filed), not the created code (Planned): §6.3 |
| **OQ-5** What "recorded" means | Helios separated instruction (client), agent confirmation, dispatch for payment, completion and official receipt, each with its own date. A period ended as Paid, Payment Cancelled, Paid Other Channel or Closed Not Payable. The official receipt came last and had its own waiting status | Agree that the pay decision does not start the next period. Refine: the period is **recorded** when the renewal row reaches a terminal payment outcome — paid (dispatched and confirmed), paid by another channel, or not payable. The official receipt is a later sub-state and must not gate the next period: receipts lag by months. "Do not pay" does not start a next period |
| **OQ-6** Provider-managed scope | Helios columns: **annuity responsible** on right and family (Yes-All, Yes-US Only, Yes-EP Only, Yes-SPC Only, No), standing instructions, annuity payer, service provider of type Annuity with a reference; later a managed-renewals flag with last-sync date and a dirty flag, and an update block while a managed record was unreconciled (DCR) | Agree: option columns on family (default) and right (override). Values: managed here / provider-managed, monitor / not tracked. "Monitor" writes the row and the due-date task, no instruction task, as recommended. Helios's partial scopes (US only, EP only) show the setting must be overridable **per right**, not only per client. The reconciliation lock is out of R1 |
| **OQ-7** Onboarding | Every Helios table has `importsequencenumber` and `overriddencreatedon`; families and later rights carry import columns (import id, import name, import status, import case type, import source file name), source and source date, legacy system guid, external id. Helios had **no** way to suppress its plugins on import, and grew admin flags to fight them: "Instruction Date Override", "Ignore Fee Calculation Errors", "Original Due Date" | (a) Yes: batch and source on right, family, renewal, link, ownership and inventor-link rows, and exposed in the fact read. (b) Suppression must be an explicit, authorised write mode, not inferred from a column value. (c) Yes: stage validity and one-open-period belong in the shared registry so the bulk path enforces them. Also keep the imported due date as "original" (OQ-8) |
| **OQ-8** Recalculation and undo | Status "Payment Cancelled" (inactive) with a cancelled date; "Original Due Date" and an override flag on the renewal | Agree: update in place with audit, a Cancelled state, stamp columns on the row. Add an **original due date** column and a **manually pinned** flag that the engine respects: without them Helios's users lost hand corrections on every recalculation |
| **OQ-9** Stage and closed-reason codes in static analysis | One option set served as stage, status and pay stage. Four status vocabularies overlapped. Code derived a relationship from a subtype with a misspelt literal that never matched (DCR lines 432–520), and nothing caught it | Strong support. Check stage, closed-reason **and renewal outcome** codes in the same reference-release check |

**Candidates for contract 1.1, from Helios** `[Judgment]`: designated-states count (fee and renewal fact; `hip_designatedstatesdependent` on the jurisdiction); standing renewal instruction; renewal eligibility ("not yet", "no further"); number of independent claims and page counts (already carried by Helios's filing project); entity status with four values (Discounted, Micro, Small, Undiscounted), which is wider than the design's large / small / micro.

---

## 11. Question 10 — Onboarding mapping risks

What `spaarke-data-onboarding-r1` and the docket build need to know. Each row is a rule to write before loading.

| # | Risk | Evidence | What is needed |
|---|---|---|---|
| 1 | **Three tables per type → one**, with different column names for the same fact (`hip_patentfamily` vs `hip_trademarkfamilyid` + `hip_trademarkfamilynumber`; `hip_jurisdiction` and `hip_country` both on trademark) | SOL | A column map per source table; a rule for which of two lookups wins |
| 2 | **Filing type must be derived**, parent first | §2.5 | A derivation table; parent-first load order or a second pass |
| 3 | **Records that are not rights**: subtype Opposition, Reexam, Inter Partes Review, Interference; patent type PTE; domain names | SOL; TBL | Route to proceedings (matters) or to an attribute on the parent; never import as rights |
| 4 | **Per-class and per-design records at multi-class offices** (later designation path) | DSG | Decide: merge siblings into one right with class rows, or import as separate rights with a "filed together" link and a discriminator (R-01) |
| 5 | **Status values that are transitions**: Concluded + National Phase Filed / PCT Filed / Non-Provisional Filed / Validations Filed; active statuses National Phase and Converted | SOL | Closed reason "Continued in later filings"; stage "National phase" (R-03) |
| 6 | **Free-text and duplicated classification**: matter type, subtype and relationship stored as text copies; three relationship sets | SOL | Use the lookup, fall back to text, report conflicts |
| 7 | **Priority rows**: outside targets with number + jurisdiction + date; priority type as free text; a first-priority flag | SOL | Map to `sprk_iprightlink` with a link type; resolve the lookup where the target is in the batch; derive earliest priority from the rows, not from the three shortcut columns |
| 8 | **Inventors are contacts** of type Inventor, with one "first inventor" and a text list | SOL | Create `sprk_ipinventor` from contacts; order unknown except first; as-filed = current, flagged |
| 9 | **Ownership has no dates**; assignments are separate records, some of which are not transfers | SOL | Build ownership rows from applicant-owner rows (open-ended) and from assignments of kind "assignment" (dated); route security interests and releases to documents |
| 10 | **Firms**: several per right, with a current flag | SOL | Current foreign associate → agent; current U.S. counsel → responsible firm (R-08); the rest → history note or external identifiers |
| 11 | **Numbers**: no normalised form; 25-character limits; registration number possibly in the publication column; no IR number | §9.2 | Normalise on load; column-pair check; identify WO records and lift their number into the international number |
| 12 | **Reference numbers keep their legacy form** (design §5.7). Helios numbers have no separators (`[family][country]{00}[suffix]`) | TBL | Accept as is; collision report |
| 13 | **Renewals**: Helios stored many periods per right, in nine statuses | SOL | Import **closed** periods as history rows (allowed? the one-open-period invariant must ignore them) and at most one open period per right; map statuses to outcomes (§8) |
| 14 | **Family membership many-to-many** | SOL | Check the data: if a right has a second family, keep the lookup and turn the second into a cross-family link |
| 15 | **Import must not trigger the engine** | OQ-7 | Explicit write mode; batch id on every row |
| 16 | **Deprecated columns still hold data** (dozens labelled DEPRECATED, with newer twins) | SOL | Per pair, prefer the current column; fall back to the deprecated one when empty; report differences |

For the **docket build** (rules engine §8.4): it needs, per imported right, the filing type, stage, dates, parent and links to be final before it runs, plus the batch id to select on. Risk 13 matters most: the docket build writes the next renewal period for in-force rights, and must not collide with an imported open period.

---

## 12. Question 11 — What to avoid

Each item is a pattern that recurs across the Helios files. `[Judgment]` on all "avoid" statements.

| # | Helios pattern | Evidence | Avoid by |
|---|---|---|---|
| 1 | Status derived from dates and "skip" flags by chained workflows; seven skip business rules per process | SOL workflows; `hip_skip*` columns | Stage is set by a named actor; lifecycle is derived from stage only (design §5.5.5) |
| 2 | One option set reused for unrelated things (`processstage_category` = stage + concluded reasons + pay stage + Research / Resolve / Approval) | SOL | One reference table per concept; static check of codes (OQ-9) |
| 3 | The same concept in several vocabularies (four status sets, three relationship sets, entity size vs entity status, two renewal status columns on one table) | SOL | Do not add a second column for a concept; migrate the first |
| 4 | Staging tables that mirror the real table (patent-to-file: 149 attributes; 25 fields mapped one way, 34 back) | SOL; entity maps | Planned rights (design §8) |
| 5 | Text copies of lookups (matter type, subtype, relationship, inventors, jurisdiction name) kept in step by workflows | SOL | Read through the lookup |
| 6 | Record creation handed to a background job, with recursion-depth guards in plugins | PTD line 54; `Depth > 4` | One change set in the BFF write path |
| 7 | No idempotency on child creation (patents, trademarks) | DSG | Member key with a run id (R-02) |
| 8 | UI state and admin switches stored on the record (`hip_currenttab`, `hip_process_*`, `hip_alert`, "ADMIN - …" override flags) | SOL | Keep UI state out of the table; a pinned flag only where a user really overrides the engine (OQ-8) |
| 9 | Schema drift left in place: columns labelled DEPRECATED, a lookup pointing at the wrong table (`hip_trademark.hip_adminrelationshiptoparent` → `hip_trademark`), misspelt names (`hip_designatoinsselected`, `hip_goodsandservicesdesccriptiontranslation`), 34 forms on one table | SOL; CONST | Remove on deprecation; one form per type area |
| 10 | Proceedings modelled twice (as right subtypes and as a special-proceeding table) | SOL | One model: matters (design §6.4) |
| 11 | A table per relationship per type (three priority tables, three applicant-owner tables, three assignment tables) | SOL | One link table, one ownership table |
| 12 | Vocabulary re-derived in a second system with rules that throw | RH | One filing-type code that everything reads |

---

## 13. Recommended changes

Each names the document section or FR and the change. All are `[Judgment]`; legal content in them is `[Counsel]`.

### IP module `design.md`

| ID | Section | Change |
|---|---|---|
| R-01 | §5.3; spec FR-10, FR-18 | Change the identity to **(office, IP type, normalised application number or international number, identity discriminator)**. The discriminator is empty by default and set by the filing type or the wizard: `UP` for `EP-PAT-UP`, the class number for per-class members, the design number for per-design members, a sequence for a repeat designation. State that a Planned right with no number has no enforced identity. FR-18: a match that differs only by discriminator is ambiguous and is not auto-associated |
| R-02 | §8 "Rules"; §5.5.6; spec FR-19 acceptance | Replace "idempotent per (parent, purpose, office)" with: **a retry of the same wizard run never creates a second member** (key: run id + parent + purpose + office [+ class or design]). Separately, for purposes that allow one open right per office (national phase, validation, designation), refuse a second **open** right for (parent, purpose, office [, class]) with a stable error code; for divisional and continuation, allow many and warn |
| R-03 | §5.5.5; spec FR-06 | Add closed reason **Continued in later filings** (PCT with national phases entered, provisional whose benefit was claimed, EP application after validation). Rename "Not validated / not entered" to **Not filed, not entered or not validated**. Add **Deemed withdrawn / no response**. Add Pending stage **National phase** for `WO-PAT-PCT`, and consider **Designated, awaiting protection** for `XX-TM-MD` and `XX-DES-HD` |
| R-04 | §8; §5.2 `sprk_ipright`; spec FR-19 | Add to the right, used while Planned: **approved to file by** (user or contact), **approved on**, **filing batch** (the wizard run / Decision Record that created it), **target filing date**, **agent instructed on**. State that a Planned right not pursued closes with "Not filed…". State that no filing-plan table exists in R1 and why (Helios's 149-attribute mirror table) |
| R-05 | §5.5.4; spec FR-04 | Decide and record, for each: `XX-PAT-REREG`; `US-DES-CIP`; `XX-PAT-PROV`; `XX-PAT-ADD`; `XX-PAT-CONV` (or a link); regional trademark and design filings at OA, AP and EA (widen `XX-TM-APP` / `XX-DES-APP` or add regional types); EAPO / ARIPO designated states (widen `XX-PAT-VAL` or use R-06). State in §3 that plant breeders' rights are out. Mark the eleven filing types with no legacy evidence (§2.4) as "content to be sourced" |
| R-06 | §5.2; §6.1; §11 | Add a **designated states** list (offices) on regional and international rights, for the period before child rights exist. Expose its count in the fact read |
| R-07 | §9.2; §9.3; §5.2 `sprk_ipfamily`; spec FR-21, FR-22 | Add **standing renewal instruction** on family (default) and right (override): Pay automatically / Ask each time / Do not renew / Paid by another channel. Widen the renewal outcome list: paid, paid by another channel, not payable, abandoned, cancelled, on hold. Add **periods covered** (blocks), **original due date**, **manually pinned**, and **agent confirmation** (value, by, date). Allow a renewal that is due "with the grant fee" (no calendar date) or state that no row exists before grant. FR-22: "auto pay" records the decision with actor = standing instruction and creates no instruction task |
| R-08 | §5.6 table; §8 step 4; §5.4 | Add **responsible firm** (organisation lookup + reference) next to agent. Replace "agent (default from the office)" with a default order: the family's existing right at that office → the client's preference → the office default. Say where powers of attorney live (document + task) |
| R-09 | §5.2 `sprk_ipownership`; §5.6; spec FR-13 | Add **change kind** (as filed, assignment, change of name, merger, other), **execution date**, **recordal reference**, **as-filed name and address**, and a lookup to the **transaction document** shared by every row of one assignment. State that security interests, releases and government interests are documents and tasks, not ownership rows |
| R-10 | §6.1 or §5.5.2 rule 6; spec FR-08, FR-11 | Add the rule: **a right's procedural parent must be in the same family**; refuse otherwise with a stable error code. Links may point anywhere. On a parent / child mismatch of an inherited fact, show both values and never overwrite silently (already in §5.6; extend to parent-inherited facts such as priority and terminal disclaimer) |
| R-11 | §5.2 `sprk_ipfamily`; §6.2; §10.2 | State what a family's type admits (Patent family: patent, utility model, SPC). State that links may cross families and **grant no access**. Add a **derived** family lifecycle; no cascade close |
| R-12 | §6.1 | Replace the sentence about Helios with: "Helios held priorities in a child table per type, with free-text types and three copies of the earliest priority on the right; every other relationship was a single lookup `[Helios]`." |
| R-13 | §5.2 `sprk_iptrademarkclass` | Give class **status** its values (as filed, as registered, withdrawn) with effective dates; add **text source** (official term, client wording) |
| R-14 | §5.7 | Note that per-client patterns existed in Helios and may be needed (pattern override on the client). Default suffixes: P, D, C for patents only |
| R-15 | §5.2 `sprk_externalidentifier` | List the identifier types to seed: legacy system id, client reference, firm reference, agent reference, provider case id, billing reference |

### IP module `spec.md`

| ID | FR | Change |
|---|---|---|
| R-16 | FR-10 | Add an optional per-office normalisation rule on the office row; test the shared function on real Helios numbers. Add the validation right's national number columns to FR-02's column list if absent |
| R-17 | FR-21 | "Only the next period exists as a row" — add: imported **closed** periods are history rows and are ignored by the one-open-period invariant. Add a UI acceptance to FR-24: forecast views list projected periods |
| R-18 | FR-08 | Add the negative case for R-10 (parent in another family) and for R-02 (second open designation at one office) |

### Fact contract (`ip-fact-contract-v1.md`)

| ID | Section | Change |
|---|---|---|
| R-19 | §1 dates; OQ-3 | Split expiry into statutory and adjusted for patents; state which one the renewal flow advances, per IP type |
| R-20 | §1; "candidates for 1.1" | Add: designated-states count; standing renewal instruction; renewal eligibility; identity discriminator; import batch id and source |
| R-21 | W3; OQ-5, OQ-8 | Define "recorded" as a terminal payment outcome (paid, paid by another channel, not payable); receipt does not gate. Add Cancelled state, original due date, pinned flag |
| R-22 | §2.1; OQ-4 | Name two generic codes, created (Planned) and confirmed (filed); rules attach to confirmed |
| R-23 | OQ-9 | Include renewal outcome codes in the reference-release check |

### Rules engine `design.md`

| ID | Section | Change |
|---|---|---|
| R-24 | §8.6 `CreateFamilyMembers` | Use the member key of R-02 (run id; open-right uniqueness only for one-per-office purposes). Raise the creating Action on confirm, not on Planned create |
| R-25 | §8.4 docket build | Require filing type, stage, parent and links to be final before the build; select by batch id; skip rights that already have an imported open renewal period |
| R-26 | §12 seed | Note that the Helios subtype list was itself synced nightly from the docket engine, so the 32 subtypes in the legacy rule set and the 23 in Helios are the same vocabulary at different dates; map both through the one derivation table (§2.5) |
| R-27 | §14.1 scope | Scope must be settable per right (Helios: Yes-US Only, Yes-EP Only, Yes-SPC Only) |

---

## 14. Risks

| # | Risk | Likelihood · impact `[Judgment]` | Mitigation |
|---|---|---|---|
| 1 | The identity key ships as in FR-10 and refuses unitary patents and per-class designations, or silently fails to enforce uniqueness where numbers are null | High · high | R-01 before schema tasks |
| 2 | The wizard's idempotency key blocks a second divisional, or a retry creates duplicates as Helios did | High · medium | R-02 |
| 3 | Imported PCT and provisional records all land as "closed" with a wrong reason, distorting portfolio reports | High · medium | R-03, onboarding rule 5 |
| 4 | Filing types missing for common cases (regional designations, re-registration, non-US provisional) force users into the nearest wrong type, repeating Helios's data-quality problem | Medium · high | R-05 |
| 5 | Every renewal needs a manual decision because there is no standing instruction; volume makes the feature unusable for a provider-style customer | Medium · high | R-07 |
| 6 | The conclusions here rest on schema and code, not data. Multi-family membership, per-class records and deprecated columns may be used more or less than the schema suggests | Medium · medium | Profile one real Helios export before the onboarding mapping is frozen |
| 7 | The 2023 solution and the later code disagree (trademark filing type, design rights, class columns). A customer on a later build has a different shape | Medium · medium | Onboarding must detect the source version; the column map needs both |
| 8 | Legal content in the mapping tables (which offices have provisionals, re-registration, designated-state maintenance) is recalled, not verified | Certain · medium | `[Counsel]` items sourced per NFR-08 before seeding |
| 9 | Scope growth: R-04, R-07, R-08 and R-09 add about 20 columns across four tables | Medium · low | Each is a column on an existing table; none adds a table. CLAUDE.md §11 justification: each has a named Helios field and a behaviour that fails without it |
| 10 | The other review (docket engine, annuity algorithm) may reach different conclusions on renewal outcomes and "recorded" | Medium · medium | Reconcile §8 and OQ-5 with that review before the contract is revised |
