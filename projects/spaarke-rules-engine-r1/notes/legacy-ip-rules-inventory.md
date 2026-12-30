# Legacy IP rules engine inventory (read-only)

Sources: `C:\code_files\spaarke legal rules\` (ASP.NET MVC 5 / EF6 authoring app), `C:\code_files\IPRulesEngine-2026-1-1-15-49.bacpac` (copied and unzipped in the session scratchpad; BCP files decoded with a custom parser), `C:\code_files\helios ip platform\` (Dynamics HIPC). Not covered: `Areas/WikiSite` CMS content, `HIPC Platform.docx`, Helios plugin internals, bacpac `Sessions`/`DataSync` tables. Counts come from the decoded BCP data.

## A. Legacy engine architecture

**What the app is.** `RulesEngine/` is an authoring/admin CRUD site plus a read API. It contains no rule evaluator and no date arithmetic.
- `Controllers/HomeController.cs` (3016 lines) has `ManageRules`, `AddRule` (554), `CloneRule` (381), `DeleteRule`, jurisdiction/treaty pickers (`SearchCountries` 799), master-data CRUD, and `SyncWithProd` (1938). `SyncWithProd` copies rules from a staging DB (`ManageContext`) to a prod DB (`ManageProdContext`) using the `*FK` remap helpers (lines 902-1900).
- `Controllers/RulesController.cs:53` exposes `GET api/Rules/GetRules(pageno,pagesize,platformname)` via stored proc `Usp_GetRulesByPaggingService`. It also exposes `GetCountryList`, `GetFieldMapping` (line 64) and `GetTreatiesInfo` (line 78). Field mappings carry `PlatformName`, and all 346 rows are `sfdc`, so the external consumer was a Salesforce-based "IPFolio" app that pulled rules and evaluated them itself. **Correction (Helios docketing review, 2026-12):** Helios also holds an in-house evaluator (`HIPC.Platform\Services\Hipc.DocketEngine\`) over the same rule tables; its comparison operators are wrong in at least five places, so its output is not an oracle.
- `grep` for holiday / business day / AddMonths / month-end in `Controllers/` and `Models/` finds none. The rules are data only. Evaluation semantics live in the consumer and are inferred from the data below.
- Tests: none in the repo outside vendor JS.
- EF model: `RulesEngine.edmx`, `RulesEngine.Context.cs`. DTOs: `Areas/WikiSite/dto/{outcomeDTO,ruleDefinationData,stageTypeDTO,countryListDTO}.cs`, `Models/JurisdictionDTO.cs`.

**How a rule is defined** (`tblRuleDefination`, 36 columns):

| Group | Columns |
|---|---|
| Identity | `ID`, `Activity` (name), `RuleType` (1 Action, 2 Task), `Stage` (FK) |
| Applicability | `MatterType` (comma ID list), `SubType` (comma ID list), `Jurisdiction` (comma list of `tblCountryMaster` IDs), `Treaties` (comma list), `IsStatutory`, `Active` |
| Effective dating | `Start`, `Stop` |
| Trigger | `TriggerdBy` (comma list: 1 IPRight, 2 Document, 3 Submit CheckList, 4 Task, 5 Action), `TriggerCriteria` (1 once when all conditions match, 2 every create/update, 3 daily), `ConditionFormat` (boolean over condition numbers, e.g. `1 AND (2 OR 3)`), `USPTOCode`, `ActivityCode` |
| Date calc | `CalcCode` (see below) |
| Authority | `Reference`, `ReferenceLink`, `DeReferenceLink`, `Notes` (text) |
| Versioning | `releaseVersion`, `versionType`, `versionNumber`, `versionNotes`, `releaseNote`, `RuleStatus`, `ModifiedOn/By`, `LastDataTested`, `LastDataSync`, `IsCustom` |

**Conditions** (`tblConditions`): `Rule`, `Field` (FK to `tblFieldMapping`), `Operator` (12), `Value`, `ValueType`, `ParentConditionID`.
- Operators: contains, !contains, startsWith, endsWith, =, !=, >, <, >=, <=, between, notBetween.
- Value types: 1 Exact Field, 2 Exact Value, 3 Exact Date, 4 Today, 5 LAST_N_Days, 6 NEXT_N_Days, 7 LAST_N_Months, 8 NEXT_N_Months.

**Outcomes** (`tblOutcomes`): `OutcomeType` (1 New Action, 2 New Task, 3 Update Task, 4 Close Task (defined, **0 rows**; closing is done by status writes on another task, review 2026-12), 5 Update IPRight), `Label`, `Field` (target), `Value` + `ValueType`, `BaseField` + `BaseFieldValueType`, `Checklist`.
- A deadline is expressed by several outcome rows. A New Task row sets `Task.Base Date = <BaseField> +0 months`. Update Task rows then set `Due Date = Base +N months` and `Final Due Date = Base +M months`. Further rows set `Extendable = True`, `Status = Missed` or free-text `Comments`.

**Stage type** (`tblStageMaster`, `stageTypeDTO` = ID + Value) is a lifecycle bucket with 6 values: Filing, Prosecution, Grant, Maintenance, Formalities, Appeals. Classification only.

**Date computation, as encoded in the data:**
- Offset units are months and days only (`+Nmonths` / `+Ndays` value types, plus `CalcCode`'s caret form, whose order is **`d^m^y`** (days^months^years; corrected by `review-legacy-rules-2026-12.md`)). Years are written as 12 x months (for example 120). The schema has no business-day, holiday or month-end field.
- `CalcCode` is a free-text mirror of the outcomes, in 4 shapes (of 3415 rules):

| Shape | Count | Example |
|---|---|---|
| Caret `[Base] d^m^y` | 1283 | `[Issue Date] 0^120^0 \| 0^126^0` (due, then final due) |
| Empty | 1058 | |
| Other short forms | 829 | `[PD]6/M`, `723/D`, `3/M/+6/M` |
| `[FD]`-style | 245 | `[FD]/10/Y+12/M/` |

- Deadlines carry a due date plus a "final due" date (statutory or grace-extended) and an `Extendable` flag.
- Base dates are fields on the IPRight (Filing Date, Priority Else Filing Date, Issue Date, Local Filing Date), the Document (Document Date) or the Task (Base Date).

**Taxonomy and linkage.**
- `tblTreaties` has 13 treaty/regional groups (PCT-30, PCT-31, EPC, Madrid, CTM, ARIPO, BOIP, OAPI, Worldwide, London Act, Hague Act, Paris Convention, EUIPO). `tblTreatyGroup` has 733 treaty-to-country links.
- `tblDocCodeMaster` has 16 USPTO document codes (CTNF, NOA and so on). `tblChecklistMaster` has 11 items.

**Versioning and effective dating.**
- `Start`/`Stop` exist, but in 3071 of 3415 rows `Start == Stop`, so they are not real effective ranges (see D).
- Release versioning is per rule (`releaseVersion` such as 12.1, 24, 25; `versionType` Major/Minor/None Selected; `versionNumber`).
- 5 point-in-time snapshot tables exist (`tblRuleDefination_20191122`, `_20200113`, `_20201002`, `_20210426`, `_20220418`; about 2.2-2.6 MB each), plus `tblConditions_20201002` and `tblOutcomes_20200703`/`_20201002`. There is no history table.
- `RuleStatus = 'Released'` is set on only 18 rules.

**Authority citations.** `Reference` is free text on 2710 rules, for example `Law of Industrial Property, Sec. 2, Article 58.`, `IPF 320`, `www.epo.org`. 233 have `ReferenceLink`. Many are secondary sources (Wikipedia, law-firm guides). There is no structured citation (statute, article, effective date).

**Newer, unused schema.** `rule_definition`, `rule_condition`, `rule_outcome`, `rule_family_reference` and `rule_family_membership` hold 3, 3, 3, 2 and 2 placeholder rows ("Rule 1", "Type A/Value 1", `RF-20241028-0001`). A 2024 prototype with no content.

## B. Data model (bacpac row counts from decoded BCP)

| Table | Rows | Matters |
|---|---|---|
| `tblRuleDefination` | **3415** | the rules (above) |
| `tblConditions` | 5699 | 5521 exact-value, 122 today, 52 exact-date, 4 N-months |
| `tblOutcomes` | 9485 | 6134 Update Task, 2309 New Task, 941 New Action, 101 Update IPRight |
| `tblCountryMaster` | 328 | `Name`, `Abbreviation`, `CurrencyCode`, `ConversionFactor` |
| `tblTreaties` / `tblTreatyGroup` | 13 / 733 | |
| `tblFieldMapping` | 346 | IPFolio object/field to server field, `PlatformName` all `sfdc` |
| `tblMatterTypeMaster` | 6 | Patent, Trademark, Design, Utility Model, Domain Names, Special Proceeding |
| `tblSubTypeMaster` | 32 | Original, Provisional, Priority, National/Regional Phase, Divisional, Continuation, CIP, Reissue, Reexam, IPR, Opposition, Madrid Protocol, EU TM, SPC/PTE, Unitary Patent, Plant Breeders' Right, Appeal/Opposition per IP type, others |
| `tblStageMaster` / `tblRuleTypeMaster` / `tblTriggerdBy` / `tblTriggerCriteria` / `tblOutcomeTypesMaster` / `tblOperators` / `tblValueTypes` | 6 / 2 / 5 / 3 / 5 / 12 / 8 | enums |
| `tblDocCodeMaster` / `tblChecklistMaster` / `tblLabelMaster` / `tblExecutionMaster` / `tblExecutionTypeMaster` / `tblDateTypeMaster` | 16 / 11 / 22 / 8 / 3 / 3 | US-centric lookups |
| `tblUserInfo` / `tblAppToken` | 8 / 1 | auth (holds credentials; do not reuse) |

Foreign keys in the model: Conditions to FieldMapping, Operators, RuleDefination, ValueTypes; Outcomes to RuleDefination, ValueTypes; RuleDefination to RuleTypeMaster, StageMaster, TriggerCriteria; TreatyGroup to Country, Treaties. `Jurisdiction`, `MatterType`, `SubType`, `TriggerdBy` and `Treaties` are comma-separated ID strings with **no FK**.

Coverage:
- **Jurisdictions:** 327 distinct country/office IDs referenced by rules (328 in master). Rules per jurisdiction: United States 794, EPO 419, WIPO 374, China 353, Korea 346, Japan 342.
- **IP types (multi-type rules counted in each):** Patent 1923, Design 900, Trademark 811, Utility Model 282, Domain Names 59, Special Proceeding 38.
- **Rule shape:** 2741 rules are single-jurisdiction; 267 list 100 or more jurisdictions (one rule fanned across many countries). 998 Action rules, 2417 Task (deadline) rules.
- **Events and outcomes:** 5 outcome types and 5 trigger sources. The conditions test **792 distinct document-code and title values** (US 436, EPO 208, WIPO 110, EUIPO 35); the 16 codes in `tblDocCodeMaster` are a small subset, and the 22 labels in `tblLabelMaster` are unused (corrected by `review-legacy-rules-2026-12.md`). Conditions most often test Action Type (1296), Document Code (854), and IPRight fields (Relationship to Parent 547, Filing Date 480, Procedure 457, Issue Date 444).

## C. Example rules in plain English

1. **EP, Art. 94(3) extension (rule 203).** When the task "File Response to Communication Pursuant to Art. 94(3) [2 Mo. Response Period]" has Status = "Extension Filed", create a task "... - 1 Mo. Ext.". Due = base date + 3 months, final due = base + 6 months, Extendable = true. Reference: www.epo.org. CalcCode `[Task Date] 0^3^0 | 0^6^0`.
2. **WIPO/PCT (rule 159).** For a patent with Filing Date not null, create the task "File National Stage Applications (30 Mo. Countries)". Due = Priority-else-Filing Date + 30 months (due and final due both 30). CalcCode `[PD]30/M/`. Reference: PCT FAQs.
3. **Brazil trademark renewal (rule 926).** When Issue Date is not null and the Procedure is National or Divisional (`1 AND (2 OR 3)`), create "Pay Renewal Fee". Due = issue date + 120 months, final due = + 126 months. Comment: "Late payment within 6 mo. grace period allowed".
4. **EP opposition (rule 882).** For an EP patent whose Issue Date is set and whose Parent Country Code is not EP, create "End of Opposition Period" at issue date + 9 months.
5. **Honduras design 5th-year tax (rule 2058).** When Filing Date is not null and Relationship to Parent is not International Design, create "Pay 5th Year Corresponding Tax Fee" at filing + 60 months, final due at + 66 months, Extendable. Reference: Law of Industrial Property, Sec. 2, Art. 58.
6. **US non-final rejection (rules 23 and 67).** When a document coded CTNF arrives, create the action "Non-Final Rejection Received". A follow-on task rule ("- 1 Mo. Ext.") has due at base + 4 months and final due at base + 6 months, and sets Status to "Missed" when the due date has passed and the completion date is null.

## D. Data quality signals

- **Effective dating is unusable.** `Start == Stop` in 3071 of 3415 rules; `Stop < Start` in 204; `Stop` is null in 120; 2 rules have `Stop` after 2100 (for example 2917); `Start` ranges from 1916 to 2024. `LastDataSync` is always null.
- **Testing is thin.** `LastDataTested` is set on 21 rules (2025-01 to 2025-05). `RuleStatus = Released` on 18.
- **Last edited.** `ModifiedOn` runs 2016-06 to 2025-07-31. Rules last edited per year: 2018 241, 2019 956, 2020 557, 2021 198, 2022 101, 2023 154, 2024 416, 2025 790. `IsCustom` is 0 everywhere.
- **Offsets are structured in outcomes but duplicated as free text.** Outcome `Value` is a string; 1008 exact-value outcomes are free text (comments, status). `CalcCode` is empty on 1058 rules and uses 3 or more syntaxes. Years are expressed as months (120, 126).
- **Citations.** 445 rules have neither `Reference` nor `Notes`; 705 have no `Reference`; 233 have a link. All free text.
- **Duplicates and artefacts.** 17 duplicate (Activity, Jurisdiction, MatterType) combinations. 95 rule names and 105 outcome labels end in `\r\n`. Names such as "[Deprecated]" and "(Registered before 01 Apr 2021)" stand in for effective-date ranges.
- **Referential gaps.** Comma-list columns have no FK. 1 rule has no outcomes and 2 have no conditions. `ConditionFormat` is null on 2064 rules.
- **Consumer dependence.** Field IDs map to Salesforce (`sfdc`) objects, and base-date semantics belong to the IPFolio app.

## E. Helios findings (`C:\code_files\helios ip platform\`)

HIPC is a .NET and Dataverse (Dynamics 365) IP management platform. **The rule logic is not held there.** It calls an external docket engine.
- `HIPC.Platform/Enterprise.Jobs/DocketEngineJobHandler.cs` (382 lines) drives docketing. It builds a state from the Dataverse entity and sends it to **DARTS** (`DocketEngine/DARTSClient.cs`, `DARTSRequests.cs`, `StateBuilder.cs`). It parses the response (`ResponseParser.cs`) and creates or updates docket tasks and actions in Dataverse (`DocketActivityProcessor.cs`, hash comparison skips no-ops). Then `CustomRules.Trigger` runs.
- `HIPC.Platform/Core/Services/RulesEngineService.cs` (55 lines) is an HTTP client (apiUrl, appName, token) with `GetActionByDocumentCodeAsync`. It looks like a client of the legacy RulesEngine API.
- `HIPC.Platform/Core/Utilities/Dates.cs` (138 lines) has `EnsureNonHolidayWeekday(date, holidaysToAdvance, countryCode)`, `EnsureWeekday` and `IsWeekend`. This is the only holiday/weekend adjustment found; it uses a per-country holiday list.
- Annuity: `CE.Plugins/Plugins/NextAnnuityDueDate.cs`, `CalculateAnnuityFeesFromBundle.cs`, `FilingDeadlines.cs`, `SyncDocketRollupFields.cs`. `DocketAction`, `DocketTask` and `ANNUITY` constants are in `Core/Models/Constants.cs`.
- `Core.Nightly` and the `Nightly*Sync` projects hold nightly sync jobs, including `NightlyDocketTaskSync`.
- Tests: `Hipc.DockerEngine.Tests/RuleToggleEvaluatorTests.cs` (8 tests) covers per-account rule toggles by jurisdiction, matter type and sub-type. `Helios.D365/Services.UnitTest` has 2 files.
- Not found: any copy of the rule definitions, or a business-day calendar service beyond `Dates.cs`.

## F. Reusable as seed vs not

**Reusable (content and taxonomy):**
- The 3415 rules across 327 jurisdictions as a candidate catalogue: activity name, IP type, stage, sub-type applicability, base date, due and final-due offsets in months or days, grace/extendable flags, reference text. Needs normalisation and legal verification. The 790 rules last edited in 2025 are probably the freshest.
- Taxonomies: IP types (including utility model and domain names), 32 sub-types, 6 stages, 13 treaty groups with 733 country links, country master with currency, trigger sources, outcome types.
- The rule shape: trigger conditions, a base-date field, a due date, a final due date, an extendable flag.
- The many-jurisdictions-per-rule fan-out, which points to a rule-template model with per-country overrides.
- Test-case candidates: the 21 `LastDataTested` rules, the 17 duplicate combinations, and the snapshot tables (2019-2022) for regression and diff.
- Helios `Dates.EnsureNonHolidayWeekday` shows the holiday/weekend adjustment requirement.

**Not reusable:** the ASP.NET MVC/EF6 code (CRUD and prod-sync only, no evaluator), `tblUserInfo`/`tblAppToken` (credentials), the `sfdc` field mapping, `DataSync` tables, the Piranha CMS area, the `CalcCode` mini-syntaxes (replace with a structured offset), comma-list ID columns, `Start`/`Stop` as they stand, and the Helios DARTS/Dataverse job code.
