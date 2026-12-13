# Task 200: content layout and `Spaarke.Rules.Cli`

> Code: `src/server/tools/Spaarke.Rules.Cli/`. Tests: `tests/unit/Spaarke.Rules.Cli.Tests/` (77). Content: `content/docketing/catalog/GENERIC.json`, the area folders, README section "Layout and the CLI". Not committed, not in `Spaarke.sln` (main session, see hand-offs).

## What was built

| Part | Role |
|---|---|
| `Program.cs`, `CliArguments.cs`, `ExitCodes.cs` | Hand-parsed arguments (no package, ADR-029). Exit 0 clean, 1 errors (also a crash or an unreadable file), 2 usage (unknown command or option, missing value, bad `--stage`, no or missing content folder) |
| `ContentTree.cs` | The only file I/O. Reads `catalog/`, `signal-map/`, `parameters/`, `calendars/**`, `rules/**` into the core's typed models; layout findings `LAYOUT-RULE-PATH`, `LAYOUT-CATALOG-NAME`, `LAYOUT-CATALOG-GENERIC`, `LAYOUT-SIGNALMAP-NAME` |
| `Commands/ValidateCommand.cs` | Loaders, then `RuleValidator.Validate` per rule at the Publish stage (default; `--stage load` relaxes), then `ContentReleaseValidator.CheckCatalog` and `CheckSignalMaps` once. `--updatable-field` supplies the U-05 allow-list |
| `Commands/AnalyzeCommand.cs` | `StructuralChecks.Run` plus `DeepChecks.Run` on one `AnalysisInput` (rules, catalog, catalog file names, signal maps, optional `IpReferenceCodes`), findings in check-id order. Gap warnings stay warnings. `--with-validator` folds SA111/RV050, SA112/RV051, SA115/RV110 through `AnalysisCheckInfo.ValidatorCode`. `--ip-filing-types` reads the IP export `rows[].sprk_code` as the filing-type list |
| `Commands/GoldenCommand.cs`, `Golden/*` | Date suite (`golden/date-edge-cases`) and fact suite (`golden/facts`) |

## Decisions and deviations

1. **No JSON Schema engine in the CLI.** The brief says "Ajv in the CLI/CI". The CLI is .NET and has no schema engine (core: ADR-029; a package here would need an escalation). Ajv runs in CI (task 202; README "Validating"). OQ-105-1 is unchanged. `validate` is the typed model plus the validator.
2. **Default stages.** `validate` defaults to Publish (the task 105 hand-off: a release is validated at Publish). `analyze` defaults to Load, because the IP reference lists do not exist yet (OQ-110-4): at Publish SA149 reports every missing kind. Both take `--stage`.
3. **Golden date mapping is a copy.** `Golden/DateGoldenScenarios.cs` is the production copy of the test assembly's `GoldenDateCorpus.cs` (internal, in `Spaarke.Rules.Tests`) and `DateGoldenSuite.cs` the checks of `EdgeCaseCorpusTests.Compute_ActiveScenario_*` plus the recalculation check. It must change with them. Duplicate worth removing later: let the test suite call the CLI's runner (the tests would reference the CLI project). Not done: the core test project is another task's file.
4. **Fact suite contract.** Fixtures carry facts only, so each fixture is evaluated under every rule trigger of the release (`Evaluator.Evaluate`, production calendars and parameters of the tree, `asOf` of the fixture as both the as-of date and the calendar instant, Action base date = that date, so no clock is read) and must: not throw, give a valid plan (`plan.Validate`), and give the same bytes twice. Diagnostics are not failures (a missing fact is an expected plan diagnostic). With no rules (the seed) it reads the fixtures and says nothing was evaluated.
5. **No vacuous pass.** A date corpus with no active scenario, a facts folder with no fixture, or a missing golden folder is an error. Skipped scenarios (reserved 6, unconfirmed 14 today) are listed, never counted as passing. Per-rule golden files under `golden/{JUR}/{AREA}/` are reported as not run (their format is the content tasks').
6. **`GENERIC.json` holds `SYS.TASK.MISSED`** only (kind `system`, office ANY, all IP types; the code the schema example and design 8.3 use). `RightDateReached` (R9) is not seeded: its code and facts are not fixed anywhere; add it with the sweep task. Consequence: an area catalog must not define a code GENERIC defines (`CATALOG-DUPLICATE-CODE`). The task 001 example `catalog.valid.us-pat.json` does define `SYS.TASK.MISSED`, so it cannot be copied into `catalog/` as is.
7. **Area folders** with `.gitkeep`: `rules/US/{PAT,TM,DES}`, `signal-map/`, `parameters/`, `releases/`. `drafts/`, `migration/`, `golden/`, `calendars/`, `schema/` are as they were. `settings/` is not created (task 303): a test fails when the README layout table and the top-level folders disagree, so 303 updates the table.
8. **Folding uses file, rule key and pointer** of the two findings; SA111/RV050, SA112/RV051 agree on all three (tested). A pair whose pointers differ in some future case is printed twice, not lost.
9. **Rules that do not parse** are `RV001` under `validate` (and `--with-validator`), `LOAD-RULE` under plain `analyze`, and left out of the analysis and the fact suite.

## Verify (2026-12-08)

- `dotnet build src/server/tools/Spaarke.Rules.Cli -warnaserror`: 0 warnings, 0 errors. `dotnet format --verify-no-changes` clean on both projects.
- `dotnet test tests/unit/Spaarke.Rules.Cli.Tests`: 77 passed, 0 failed.
- `dotnet run --project src/server/tools/Spaarke.Rules.Cli -- validate content/docketing` exit 0; `analyze` exit 0 (40 checks); `golden` exit 0 (52 cases, 142 scenarios, 122 run, 0 failed, 20 skipped; 11 fact fixtures, 0 rules, nothing evaluated); `nonsense` exit 2.

## Red to green (mutations; the code is new, so "before" is a deliberately broken copy)

| Mutation | Tests failing |
|---|---|
| validator not run over the rules | 13 |
| date suite finds no problem | 2 |
| `DeepChecks.Run` not called | 3 |
| unknown command returns 0 | 1 |
| fold disabled | 1 |
| `validate` defaults to the load stage | 2 |
| any warning fails the run | 4 |
| signal maps not passed to the analysis | 1 |
| `Judge` verdict direct tests | the three tests of `FactGoldenJudgeTests` pin it; the wiring `Evaluate` to `Judge` is one line and no real content fails it |

Self-review (round 1, fixed): the date and fact suites could pass with nothing to run; a fixture link without `linkTypeCode` and a missing `calendars/` folder crashed; any other crash gave the runtime's exit code. All three are tested now.

## Hand-offs

| To | What |
|---|---|
| main session | Add `src/server/tools/Spaarke.Rules.Cli/Spaarke.Rules.Cli.csproj` and `tests/unit/Spaarke.Rules.Cli.Tests/Spaarke.Rules.Cli.Tests.csproj` to `Spaarke.sln`. Also add the CLI csproj to `_ServerProjectForScan` in `tests/Spaarke.ArchTests/Spaarke.ArchTests.csproj` (the C8 compiled-assembly scan fails for a `src/server` project that no target builds, line 124; the Migration tool has its entry there) |
| 201 | `build-bundle` goes into `Program.Run`'s switch and reuses `ContentTree.Load` and `ValidateCommand.Check` (release validation before a bundle) |
| 202 | Call `validate` and `analyze --with-validator` (add `--stage publish` and the IP list once it exists), then `golden`. Run Ajv over `schema/` examples and every content file (README "Validating"). Exit code 1 and 2 both fail the job |
| 203, 205-209 | Area catalogs: no `SYS.TASK.MISSED`; file name = `catalogId`; signal map `{JUR}-{AREA}.json`; rules under `rules/{JUR}/{AREA}/`. A migrated rule file under `rules/` is validated at Publish: it needs `sources` |
| 211 | `diff` joins the same switch |
| 303 | The U-05 allow-list: `--updatable-field` is the stand-in until the settings file exists; settings map onto `AnalysisSettings.Create` (not wired: the CLI passes no settings) |
| IP module | `--ip-filing-types` reads `sprk_ipfilingtype_ref.json` (`rows[].sprk_code`); when stage, closed-reason, route, kind, subtype and link-type lists exist the other kinds can follow the same shape (OQ-110-4) |

## Owner questions

- **OQ-200-1** Should CI fail on warnings (SA113/SA114 unused codes, SA211/SA212/SA219 gaps)? Today warnings never change the exit code, as OQ-111-2 leaves the gap severity open.
- **OQ-200-2** `golden` fact suite expectation: today only "no throw, valid plan, deterministic". Per-rule expected plans need the per-rule golden-case format (content tasks) before this suite can say a rule is right, only that it runs.

## Review status

The adversarial-reviewer launch was refused (concurrent subagent limit). A self-review was done (above); the one full adversarial pass is owed by the wave review. Findings of K class: none open. Not covered by a test: the `Internal error` catch-all in `Program.Run` (no real input reaches it).