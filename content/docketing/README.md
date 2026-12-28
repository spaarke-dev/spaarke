# content/docketing — Spaarke docketing rule content

The official docketing rule library, kept as canonical JSON in this repository so that a schema change and the rules it affects land in one PR (owner decision 2026-12-07). CI validates it and builds it into a content-hashed release bundle, which an environment imports.

> **Everything here is draft.** Content migrated from the legacy rules database carries `assurance: "migrated-draft"`; content seeded from the Helios data carries `"helios-draft"`; newly written content carries `"authored-draft"`. Nothing is labelled verified in R1, and every surface that shows this content says "draft — not counsel-verified".

## Folder map

| Folder | Holds | Schema | Written by |
|---|---|---|---|
| `schema/` | JSON Schema (draft 2020-12) for every content file type, plus `examples/` with valid and invalid examples and `examples/manifest.json` | — | task 001 (v1) |
| `rules/{JUR}/{AREA}/` | One rule per file (`DeadlineFamily`, `Watch`, `CycleSchedule`, `FieldDerivation`, `Notice`), e.g. `rules/US/PAT/US-PAT-OA-NONFINAL.json` | `schema/rule.schema.json` | 205–208 (US pack), later packs |
| `catalog/` | Action type and Task type catalogs: `GENERIC.json` and `{JUR}-{AREA}.json` | `schema/catalog.schema.json` | 200 (`GENERIC.json` seed), 205–209 |
| `signal-map/` | Source signal → Action type maps, `{JUR}-{AREA}.json` | `schema/signal-map.schema.json` | 209, later jurisdictions |
| `calendars/` | Office calendars (`USPTO.json`, `EPO.json`, `EPO-offices/*.json`, `WIPO.json`) and `SOURCES.md` listing the office publications they cite | `schema/calendar.schema.json` | 204 |
| `parameters/` | Dated per-office parameters (treaty periods) and reminder sets | `schema/parameters.schema.json` | 206 onward |
| `golden/` | Golden test cases: `date-edge-cases/` (date library), `facts/` (IP fact fixtures, contract 1.3.0), `{JUR}/{AREA}/` (per-rule cases) | `golden/golden-case-v1.schema.json` (002) | 002, 011, content tasks |
| `releases/{release}/` | Built release bundles: `manifest.json`, `bundle.json`, `RELEASE-NOTES.md` | built by the CLI | 212 onward |
| `drafts/` | Machine-assembled drafts not yet in `rules/`: `spike/` (migration spike), `{JUR}/` (full migration), `_deferred/` (areas awaiting an owner decision); `withheld.json`, when present, names drafts found to be wrong, each with its reason. `authored/`: rules written new and not yet in `rules/`, with their golden cases (patent annuities; its README lists the gaps) | as for `rules/` | 004, 203 |
| `migration/reports/` | Migration reports — aggregates, codes and ids only, never a raw legacy row. `stage-backfill.json` (606b) lists the rules the stage backfill left unset | — | 003–006, 203, 606b |
| `migration/phase-date-classes.json` | Kept by hand: every rule that matches a right in the national or regional phase of a PCT application, with the date its period counts from (international filing date, entry or priority), the reason, the source and any doubt for a patent attorney (class `none`: a rule outside this group, listed for its doubt only). A new or changed rule that matches such a right needs its line here (`PhaseDateClassesTests`). `notAfter` (with `notAfterPeriod`) and `notBefore` name the second date of a draft held to the earlier of two readings. A legacy rule for both direct filings and such rights has two drafts, `{key}` and `{key}-PCT`, because each kind starts on another Action (`CanStartTests`); a rule held to the time limit for the entry has one draft per limit (`{key}-T30`, `{key}-T31`) | — | 203b |
| `settings/` | Default docketing settings (`default-settings.json`), seeded by task 418 as version 1 of the `DK-SETTINGS` policy. Tenant configuration, not release content | `schema/settings.schema.json` (303) | 303 |
| `settings/interpreter-thresholds.json` | Which Action types the AI signal interpreter may show as yellow, and from which score. Written by `tests/eval/docketing-interpreter/gate.py`, never by hand. Not release content | `schema/interpreter-thresholds.schema.json` (509) | 509 |
| `synthetic/dev-portfolio/` | The development-only synthetic IP portfolio (IP fact contract 1.3.0, the `golden/facts/` format; every name `SYNTHETIC-*`): embedded in the BFF and served only behind `Rules:Facts:SyntheticPortfolio` (switch AND this BFF's Dataverse environment on the allowlist). Removed when IP 061 lands | as for `golden/facts/` | DEV slice, `projects/spaarke-rules-engine-r1/notes/dev-synthetic-portfolio.md` |

## Layout and the CLI

The folders on disk, and which of them the content CLI (`src/server/tools/Spaarke.Rules.Cli`, task 200) reads. A test (`tests/unit/Spaarke.Rules.Cli.Tests/LayoutTests.cs`) fails when this table and the top-level folders disagree: update it when a folder is added or removed.

| Path | Read by the CLI as | File location rule (error code when broken) |
|---|---|---|
| `schema/` | not read; the JSON Schemas are checked by Ajv in CI (see "Validating") | — |
| `rules/{JUR}/{AREA}/*.json` | `validate` and `analyze`: one rule per file; `golden`: the facts suite evaluates every rule | exactly `rules/{JUR}/{AREA}/{file}.json` (`LAYOUT-RULE-PATH`); the seed has empty `rules/US/PAT`, `rules/US/TM` and `rules/US/DES` |
| `catalog/{catalogId}.json` | all catalogs loaded as one release (codes are unique across files) | the file name is the `catalogId` (`LAYOUT-CATALOG-NAME`); `GENERIC.json` must exist (`LAYOUT-CATALOG-GENERIC`) |
| `signal-map/{JUR}-{AREA}.json` | signal maps, checked against the catalogs | upper-case, hyphenated name (`LAYOUT-SIGNALMAP-NAME`) |
| `calendars/**/*.json` | all office calendars, loaded as one set | — |
| `parameters/*.json` | parameter sets | — |
| `golden/` | `golden`: `date-edge-cases/case-*.json` and `facts/*.json`; per-rule cases under `golden/{JUR}/{AREA}/{ruleKey}.json` (format `rule-golden-v1`) are run by the per-rule suite (`RuleGoldenSuite`): each case's `expect` lists the rule's `tasks` and, optionally, its `closes`, `renewals` (RaiseRenewal intents of CycleSchedule rules; an absent list expects none) and `missingFacts`, and the boolean `notStarted` (a CycleSchedule start refused by its stage gate reports an informational NotStarted diagnostic: a case passes it only with `notStarted: true`, and a case with `notStarted: true` fails without it), and the boolean `scopeOff` in the same way (a right whose renewal scope is off); `reason` names any other kind of diagnostic that says why the rule plans nothing (for example `RuleNotMatched`, `SeriesComplete` or `FirstApplicationTypeNotCounted`), and the plan must have it; `passedOver` lists the periods with no record that the rule names (`period`, and `lastPayable`, the last day it could be paid); a task created already closed (a do-not-pay record) names its outcome in `closed`, and each side of a do-not-renew period's two alternatives its side in `alternative` (`DoNotPayRecord` or `OpenTasks`); a case that evaluates a CycleSchedule rule gives `asset.renewalScope.code`, `asset.renewalInstruction.code` and `asset.renewalInstruction.fromPeriod`; every rule needs at least one case | the date corpus and the fact fixtures must exist |
| `releases/` | not read (built bundles, task 201 onward) | — |
| `drafts/` | not read: drafts are not release content | — |
| `settings/*.json` | not read by the CLI and not in a release bundle: default tenant settings. Ajv checks them against `schema/settings.schema.json` in CI | — |
| `migration/` | migration reports, not read, except `phase-date-classes.json`: `assemble` and `build-bundle` read its open questions (`doubt`) and stop without it when there are migrated drafts | — |
| `synthetic/` | not read by the CLI and not in a release bundle: the BFF embeds `synthetic/dev-portfolio/*.json` (development-only synthetic IP facts); `Spaarke.Rules.Cli.Tests` evaluates them against the full-draft release | — |

Each area has its own catalog and signal-map file (`catalog/US-PAT.json`, `signal-map/US-PAT.json`), so content tasks never edit the same file. Only `catalog/GENERIC.json` is shared: it holds the system Actions the engine emits (today `SYS.TASK.MISSED`) and the asset-date milestones every area uses (`ASSET.FILING.RECORDED`, `ASSET.NATIONAL_PHASE_ENTRY.RECORDED`, `ASSET.REGISTRATION.RECORDED`). An area catalog must not define a code that `GENERIC.json` defines (`CATALOG-DUPLICATE-CODE`). The seed folders are empty and kept by a `.gitkeep`.

### Commands

```
dotnet run --project src/server/tools/Spaarke.Rules.Cli -- validate [content-folder] [--stage load|publish] [--updatable-field path]...
dotnet run --project src/server/tools/Spaarke.Rules.Cli -- analyze  [content-folder] [--stage load|publish] [--ip-filing-types file] [--with-validator] [--updatable-field path]...
dotnet run --project src/server/tools/Spaarke.Rules.Cli -- golden   [content-folder] [--allow-no-rules]
dotnet run --project src/server/tools/Spaarke.Rules.Cli -- build-bundle [content-folder] --release-id id --version-label label [--effective-date yyyy-MM-dd] [--out folder] [--engine-version v] [--record-build-time] [--allow-uncited-drafts] [--updatable-field path]... [--accept-doubt key]...
dotnet run --project src/server/tools/Spaarke.Rules.Cli -- assemble [content-folder] --drafts folder --out folder [--report folder] [--label label] [--updatable-field path]... [--accept-doubt key]...
```

The content folder defaults to this folder, found from `Spaarke.sln`. Findings are printed one per line as `error|warning CODE file#pointer: message`, sorted, so the same tree always gives the same bytes. **Exit codes: 0 clean (warnings allowed), 1 errors, 2 usage** (unknown command or option, bad value, no content folder).

| Command | What it does |
|---|---|
| `validate` | Loads the whole tree as one release and validates it at the publish stage (default; `--stage load` relaxes missing reference data and citations to warnings): loaders for catalogs, parameters, signal maps and calendars, the rule validator (`RVnnn`) over every rule against that reference data, then the cross-file catalog and signal-map checks once. `--updatable-field` supplies the UpdateField allow-list (open item U-05; not decided yet). |
| `analyze` | Static analysis over the release: the structural checks (`SA1xx`) and the deep checks (`SA2xx`), reported together in check-id order with their ids. Gap findings (`SA211`, `SA212`, `SA219`) are warnings, and so is `SA209` (overlap not fully analysed: a list fact naming more than 11 codes is not enumerated). The signal maps are passed in. The default stage is `load`, because the IP reference lists are not published yet (`SA149` at publish). `--ip-filing-types` reads the IP filing-type export (`rows[].sprk_code`) as the filing-type list. `--with-validator` also runs the validator and folds each pair (`SA111`/`RV050`, `SA112`/`RV051`, `SA115`/`RV110`) into one line. |
| `golden` | Runs the date golden corpus (every active scenario on `expected.computed` and `expected.rolled`; reserved, unconfirmed and phase 3 scenarios are skipped, listed and never counted as passing) and the fact fixtures (each read and evaluated under every rule trigger of the release: no throw, a valid plan, the same bytes twice). The fixtures are read by the engine's one fact-document reader (`IpFactDocument`, the reader the BFF uses). The run prints `Rules evaluated: N` (rules evaluated by the fact suite or the per-rule suite); when N is 0 it fails with `GOLDEN-NO-RULES` (exit 1), because it proves nothing about the rules; `--allow-no-rules` lets such a run pass (for a tree that has no rules yet), and still prints that nothing was evaluated. The load findings of the tree (layout, loaders, and each rule file that does not parse, `LOAD-RULE`) are printed and fail the run, since a rule left out of the load is a rule no suite evaluated. |
| `build-bundle` | Runs the same load and validation as `validate` at the publish stage; on any error it exits 1, writes nothing and leaves an earlier bundle untouched. Otherwise it writes `bundle.json` (one canonical JSON file holding every calendar, catalog, parameter set, signal map and rule; the bundle hash is the SHA-256 of its bytes) and `manifest.json` (release id and label, versions, calendars with their provisional days, every artifact with hash, size and assurance tier, tier counts) to `--out`, default `releases/{version-label}` here. Two runs over the same tree give byte-identical files; a build time is recorded only with `--record-build-time`, and only in the manifest. Importers call `ReleaseManifest.Parse` and `FindBundleMismatch` (task 210). |
| `assemble` | Task 213: one release tree from this folder and the migration drafts (`drafts/`), written to `--out` (outside this folder) with `coverage.json` and `coverage.md` (`--report`): the curated content unchanged, every draft rule not superseded by a curated rule and not deferred (U-14) or withheld (`drafts/withheld.json`), the draft catalogs without the entries the curated catalogs define (Action types a draft rule triggers on widened to its offices and IP types), the draft signal maps no curated map replaces; each draft rule with a validation or analysis error is left out with its findings. Pass `--updatable-field asset.dates.expiry` (the allow-list the releases use): without it the run stops with RV057, because 14 drafts write that field (issue 4352). Build the tree with `build-bundle {out} --allow-uncited-drafts`: a `migrated-draft` or `helios-draft` rule with no citation (RV026) is then a warning, not an error; nothing else is relaxed. An included draft with a `doubt` in `migration/phase-date-classes.json` stops the run with the list of the keys; `--accept-doubt KEY`, once per rule, takes it, and `coverage.md` then names it with its question (task 203b); the `RELEASE-NOTES.md` of the release repeats that list. `build-bundle` asks the same; the assembled tree has a copy of the list, where a question already taken is an `acceptedDoubt`. Without the list both stop when there are migrated (or Helios) drafts. See `releases/2027.Q1-full-draft/RELEASE-NOTES.md`. |

The JSON Schema check is not part of the CLI: the core has no schema engine (ADR-029), so CI runs Ajv over every content file (owner question Q-105-1; task 202). Task 211 adds `diff` to this CLI.

## Rule stage (task 606b)

A rule may declare `stage`: `FILING`, `PROSECUTION`, `GRANT`, `MAINTENANCE`, `APPEALS` or `FORMALITIES` (the legacy classification; `rule.schema.json` `/properties/stage`). It is **optional browsing and grouping metadata only**: the rules browser filters and facets by it (`GET /api/rules/releases/current/rules?stage=`; a rule with none is `unset`), and a future workflow may group by it. **Matching, evaluation and planning never read it**: automation keys on the trigger and on asset facts such as `asset.status.stageCode`. `tests/Spaarke.ArchTests/RuleStageNotReadGuardTests.cs` fails if evaluation or planning code touches it, so do not use it in a `match` test or a formula.

`stage` is content: adding or changing it changes the rule's hash, and a released bundle is immutable, so it reaches a user only with the next release cut. The migrated rules get theirs from `migration/reports/classification.json` through their `migratedFrom` ids:

```
dotnet run --project src/server/tools/Spaarke.Rules.Migration -- backfill-stage [--check] [--content folder] [--root folder]...
```

A rule gets a stage only when every legacy id it came from is classified and all of them agree. A rule whose ids disagree, a rule with no `migratedFrom` (authored or Helios content) and a rule with an unclassified id stay unset and are listed in `migration/reports/stage-backfill.json`. The command is idempotent and edits one line per rule file; `--check` writes nothing and fails when a rule file or the report is stale (a unit test runs it over the committed content). A `migrate` run regenerates `drafts/rules` without stages: run `backfill-stage` after it. Set the stage of an unset rule by hand only as a content decision, in the rule file.

## Rules for every file

- **Closed schemas.** Every object is `additionalProperties: false`. There is no expression language: a formula is a list of steps from a closed operator set.
- **Identity is by code.** Rules trigger on Action type codes and create Task type codes. Labels are display only and are never read by matching or evaluation.
- **No client names or personal data** (ADR-015). Examples and golden cases use synthetic or public data.
- **Draft until verified.** Keep `assurance`, `migratedFrom` / `heliosFrom` and `sources` accurate. Inferred closure groups ship with `closeGate: "Confirm"` until reviewed.

## Validating

The schemas reference each other's `$defs` through `rule.schema.json`, so register every `*.schema.json` by `$id` before validating. With ajv-cli 5:

```
cd content/docketing/schema
npx ajv-cli@5 validate --spec=draft2020 --strict=false -s rule.schema.json -r catalog.schema.json -d "examples/rule.valid.*.json"
```

Rationale, the operator table and the open gaps are in `projects/spaarke-rules-engine-r1/notes/schema-v1.md`.
