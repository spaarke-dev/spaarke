# Task 105: validator

> Code: `src/server/shared/Spaarke.Rules/Validation/*.cs`. Tests: `tests/unit/Spaarke.Rules.Tests/Validation/` (204 tests). Not committed (coordinator rule).

## What was built

| Type | Role |
|---|---|
| `DiagnosticCodes` | All 51 codes `RV001`..`RV114` as constants plus `All` (code, name, default severity, summary). A test fails when a constant is missing from `All` or a code lacks a must-fire or must-not-fire case |
| `RuleDiagnostic`, `RuleValidationReport` | Code, severity (task 102's `ContentSeverity`), rule key, RFC 6901 pointer, message, offending value, source name. Match on code and pointer, never the message |
| `RuleValidationContext`, `RuleValidationStage` | Reference data (catalog, parameter sets, calendar ids, UpdateField allow-list), all optional, plus Load or Publish stage |
| `RuleValidator` | `Validate(string json, ctx)` and `Validate(RuleDocument, ctx)`. Never throws for bad content |
| `RuleChecker` (internal, partial: Header, Formula, Match, Blocks, Outcomes) | The passes |
| `ContentReleaseValidator` | Catalog and signal-map checks across files: SV-24 (wraps `SignalMapCatalogCheck`), CM-2 overlap, CM-6 code used as both Action and Task |

## Decisions and deviations

1. **No JSON Schema library, none added.** `Spaarke.Rules` may reference only NodaTime (ADR-029; `RulesPurityTests`). The only JSON Schema package in the repo is JsonSchema.Net 7.3.4 in `Sprk.Bff.Api.csproj`, and there is no `Directory.Packages.props` (versions are inline). The "schema pass" is `RuleJson.Parse` (strict typed model, mirrored one-to-one against `rule.schema.json` by `RuleSchemaMirrorTests`): a load failure is `RV001` with the loader's pointer and is the only finding. Every `if/then`, `propertyNames`, `contains`, `dependentRequired` and pattern rule the model cannot express is a validator check. One consequence: a document with two schema errors reports only the first. Running the schemas through Ajv or JsonSchema.Net in the content CLI (task 200) stays possible and would not conflict. **Owner question OQ-1.**
2. **Step order (SV-04) is looser than the schema text.** The schema lists notificationFiction, offset, shiftDays, endOfMonth, anniversary, graceAfter, window, bounds, roll. The valid 001 example `rule.valid.synthetic-operator-coverage.json` breaks that list (anniversary before endOfMonth, window before graceAfter), and the acceptance criterion says valid 001 examples give no errors. So only three rules are enforced (`RV033`): notificationFiction directly after the anchor, the one plus/minus offset before every other adjustment, roll last. The adjustments between may be in any order. If the owner wants the full order, the synthetic example must change. **OQ-2.**
3. **`action.<fact>` means a single-segment fact declared by the trigger's Action type** (`RV042`, type-checked by `RV043`). The schema says `action.*` is "the triggering Action and its declared facts" without naming built-in attributes (base date, type code). If a built-in is meant to be readable as `action.baseDate`, `RV042` will wrongly flag it. Only one-segment paths are checked; `asset.*` (IP fact contract) and `derived.*` (named functions) have no registry in the core, so they are pattern-checked only. **OQ-3.**
4. **TF-5 (docketing-only "rules never read a Task").** `RV041` is keyed on the domain (`RuleDomainName.Docketing`), not hard-coded. Only Docketing is a known domain today, and an unknown domain stops all checks at `RV013`, so a second domain's pack cannot be tested yet; the guard is `_docketing` in `RuleChecker.Match.cs`.
5. **Publish stage.** At Publish a reference whose reference data was not passed is `RV057` (once per kind: catalog, parameter sets, calendar list, field allow-list), so a pipeline cannot publish by forgetting the catalog; at Load it is skipped. Missing sources are `RV026`: error for an authored draft always and for any rule at Publish, a warning for a migrated or Helios draft at Load.
6. **The four STJ-bound duplicates (RuleEffective/ContentEffective, RuleScope/ContentScope, RuleSourceCitation/ContentSourceCitation, RuleRollMode/ParametersCycleRollMode) are left as they are.** They are STJ-bound with their own converters on the rule side and reader-bound on the content side; merging means rewriting `RuleJsonConverters.cs` and `CatalogReader.cs`, which another agent is editing now, and changes the canonical hash path. The validator reads each through its own type and never converts between them. Revisit after the review fixes land (task 101/102 owners).
7. **Reused from 102 / 101**: `ContentPattern` and `ContentPatterns` (period, codes, member key, asset-date fact, https URL, calendar id, ...), `RuleMarkers.Find`, `CatalogSet.FindActionType/FindTaskType`, `SignalMapCatalogCheck`, `ParametersDefinition`. New in `ValidationPatterns.cs`: rule key, group code, purpose key, fact path, test code value, office code, updatable field path (they are not in `ContentPatterns`). `ContentPatterns` lives in `CatalogReader.cs`, which is under edit; if its members are renamed the validator breaks at compile time, not silently.

## CM-2 and CM-6 (task 102 hand-offs) and the task 115 request

- **CM-2** (reworked after the wave 3a review; the check is now the resolver's own rule, not a look-alike): every pair of entries that one signal can match is run through the same key, ordering and effect comparison `SignalMapResolver` uses (`SignalEntryRules`, `SignalRank`, `SignalOverlap`; see notes/task-115-signal-map-resolver.md). What the resolver would do decides the code:
  - **RV112 (error)**: the pair ties on every resolver rule and differs in any effect (Action type, base date, fiction, extracted facts, trust cap), so the resolver returns red and lists the alternative. Reported on the later entry, naming what differs.
  - **RV114 (warning)**: the resolver settles the pair by steps 3-6 (longer code prefix; entry naming the office before an `ANY` entry; filing-type-restricted entry before an unrestricted one; entry in force since the later date) - deliberate precedence content may rely on - or the two entries are interchangeable (one is redundant).
  - Nothing: no signal matches both (another office, windows that do not meet, restricted filing types with none in common, different fields), or the tier or the match confidence decides (steps 1-2: a code beats a title, an exact entry beats a prefix entry).
  - Matching follows the resolver: titles and fingerprints are compared with `SignalPhrase.Fold` (typographic quotes and dashes, zero-width characters, case, spacing) and `exact` and `phrase` titles are one lookup; code and form number are trimmed, ordinal, case-sensitive; source, IP type and code kind do not keep entries apart (a signal that names none reads all); entries the resolver would not index (`ENTRY-INVALID`) are skipped. The office is evaluated per candidate office (each named one plus "any other"), worst case reported.
  - What changed against the first version: the old check grouped by kind, match mode, source and its own phrase fold, and treated `ANY` against a named office, restricted against unrestricted filing types and older against newer editions as RV112 errors, which meant published content could never use resolver steps 4-6. Examples now caught: exact `Applicant's Response` against phrase `Applicant’s Response`; same Action with another base date; entries with different sources for a signal that names none.
- **Draft US signal map** (`content/docketing/drafts/spike/signal-map/US.json`): the validator finds exactly the 10 duplicates of the task 115 note (later entries US-0011, 0013, 0024, 0035, 0051, 0063, 0257, 0329, 0337, 0373), all `RV112` errors (test `DraftUsMapDuplicatesAreFoundExactly`; the count did not change under the reworked check: no extra RV112 or RV114 in the draft map). Task 209 resolves them.
- Parity tests: `SignalMapOverlapParityTests` loads small maps and asserts the check and the resolver agree (RV112 exactly when the resolver says ambiguous).
- **CM-6**: a Task type code equal to an Action type code is `RV113` (error). Reason: both are stored as event types keyed by one code (`sprk_eventtype_ref.sprk_eventtypecode`, FR-06).

## Run against the content in the repo

- The 8 valid and 13 invalid rule examples of task 001 give clean / the expected code (table in `RuleValidatorTests`).
- The 10 spike draft rules (`content/docketing/drafts/spike/{US,EP-PCT}`) give no findings except `RV026` (warning: no sources yet).

## Not covered here (hand-offs)

| For | What |
|---|---|
| Task 110 / 111 (static analysis) | Chained `memberDate` anchors (SV-21), one terminal member per firstCompletes group, finalDueMember must be terminal in the same group, unclosable groups, loops, overlap and gap between rules, mandatory-bar guard, every asset-date anchor has a milestone Action, unsatisfiable tests (min > max). The validator only checks that referenced members and groups exist |
| Task 104 (calendars) | `RuleValidationContext.CalendarIds` is a plain id list. Notification-fiction existence (`fiction` defined by the named calendar) is not checked: it needs the calendar model. Wire `CalendarIds` from the loaded calendar set |
| Task 200 (CLI) / 201 / 202 | Load catalogs (`CatalogSet.Load`), parameters (`ParametersLoader`), calendars, then pass a `RuleValidationContext` at the Publish stage for a release; call `ContentReleaseValidator.CheckCatalog` and `CheckSignalMaps` once per release. File names go in `RuleValidationContext.Source` and the map keys |
| Task 209 | Resolve the 10 CM-2 duplicates |
| Spec U-05 | The UpdateField allow-list (design 8.2) is still open; `UpdatableFields` is supplied by the caller until it is fixed |
| IP fact contract | `asset.*` fact names and types are not checked (no registry) |

## Open owner questions

- **OQ-1** Is the typed model plus the validator's checks an acceptable "JSON Schema conformance" pass, or must a JSON Schema engine run inside the core (needs an ADR-029 exception for a package)? Recommendation: keep as built; run Ajv in the CLI.
- **OQ-2** Strict SV-04 order or the three firm rules (see decision 2)?
- **OQ-3** Are built-in Action attributes readable as `action.<name>` (decision 3)?
