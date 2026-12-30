# Task 405t: a release import asks the validator of save and publish

`POST /api/rules/releases` judges the whole content of a release with the validator that `validate`, `build-bundle` and `assemble` use, at the publish stage, before anything is written.

## One method, two callers

`ContentReleaseValidator.CheckRelease` (Spaarke.Rules) is every check of a release: `RuleValidator` over each rule, `CheckCatalog`, `CheckSignalMaps`. The CLI's rule loop moved into it. `ReleaseImporter.Judge` asks the same method. The importer holds no list of codes, so a check added to the validator applies to both.

| What | How the import decides |
|---|---|
| Rule text | The JSON of each rule artifact in the canonical bundle, as read. No rule is serialized again |
| Reference data | The bundle's own catalogs, parameter sets, calendars and signal maps |
| Fields an UpdateField may write | `FieldAllowList.Fields`, the server's list. The CLI's `--updatable-field` is an option of the build only |
| An error | Refuses the whole release: 422 `rules.release.content_invalid`. The detail starts with the number of errors and their codes (the import script prints the first 600 characters), then gives code, rule key, version, file and pointer, and the code's summary, for the first 20 |
| A draft or citation finding, or a warning | Does not refuse. Returned in `findings` (code, severity, summary, count, first 20 rule keys) and logged (code, count, rule keys) |
| A bundle that does not load (a rule that is not a schema v1 document, a broken catalog) | 422 `rules.release.content_invalid`. The detail starts with the counts and the codes, then the reader's own problems, then the validator's lines (RV001 with the rule key and version) |
| A stored row whose content hash cannot be read, or a retired release | Answers `rules.release.store_unavailable` or `rules.release.retired` before the content is judged. A retired release answers `retired` whatever content is posted under its id |
| A rule key in a detail, a finding or a log line | Without control and other invisible characters, at most 64 characters (the longest a valid key can be) |

## Draft and citation findings

`DiagnosticCodes.IsDraftCitationFinding` states them once: RV026 on a `migrated-draft` or `helios-draft` rule. `--allow-uncited-drafts` and the import both ask it. RV026 on an `authored-draft` rule is an error at every stage, for save, publish and import.

## Decisions

- **The held-change guard (K3) stays and is asked first**, so `rules.release.held_change_unsafe` answers for a field of the engine event until 413c. The validator refuses these fields too: an UpdateField names a fact path, and `sprk_finalduedate` and `sprk_basedate` are column names (RV003), although they are on the server's list. Lifting the guard in 413c therefore does not make a rule with such an outcome importable: 413c must also decide how a rule names these fields.
- **The separate RV069 call is gone from the importer.** The validator gives RV069 there. The planner still asks `RuleValidator.ServiceStartRefusal` for a rule that is already stored.
- **A stored release is not judged.** `ReleaseBundleReader` and `RuleStore` are unchanged.
- **Posting the applied release again is a repair (uac-r2, 2026-12-22).** The same release id with the same content, compared by the hash of the posted bytes, can put files back and run the after-apply steps. It is judged, but an error does not refuse it: errors come back in `findings` with severity `error` and are logged. The same id with any other content is judged in full. A staged release was never applied, so posting it again is judged as an import. A bundle that no longer loads, and the held-change guard (K3), refuse a repair too. The planner's own refusal (RV069) still applies to the stored rule.
- **Two versions of one cycle rule are refused for now** (`rules.release.cycle_rule_versions`, 422; not on a repair of the applied release), until task 405aa decides which version governs when one of them cannot be dated. No committed release holds two.
- **The detail carries the code's summary, not the finding's message.** A message can quote content; `validate` prints it in full.

## The committed releases

| Release | Rules | Result |
|---|---|---|
| 2027.Q1-draft | 46 | Imports, no findings |
| 2027.Q1-draft2 | 46 | Imports, no findings |
| 2027.Q1-full-draft | 1,491 | Imports; RV026 on 1,445 migrated drafts, reported |
| 2027.Q1-full-draft2 | 1,491 | Imports; RV026 on 1,445 migrated drafts, reported |

`ReleaseContentImportTests` states these results and fails when a committed release has none.

## Tests

The validator's case table (`ValidatorCases`, `ReleaseCases`) is linked into Sprk.Bff.Api.Tests. Each case also gives its content as the files of a release, and each case whose finding is an error is posted to the import. A new code needs a case there (`RuleValidatorTests` requires it), so it is posted without an edit to the importer or to its tests.

## Component justification (CLAUDE.md section 11)

- `CheckRelease`: (1) the CLI's rule loop; (2) moved into the shared library, not copied; (3) publish and import must ask one method, or the two lists of checks drift.
- `findings` on the import response: (1) the import response; (2) one field added to it; (3) an administrator must be told when a release holds uncited drafts.

`scripts/rules/Import-RulesRelease.ps1` prints each finding that does not refuse the release.

rework: fix-round-1 task 405t
