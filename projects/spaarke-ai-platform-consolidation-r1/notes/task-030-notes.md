# Task 030 notes: every run kind writes a run row with its trigger source

FR-14 (#3660), NFR-02, FR-05. Schema agreed with mcp-r2 on 2026-12-08 (POML constraints); mcp-r2 re-notified 2026-12-10. No PR yet (no push in this session): mcp-r2 gets the PR number when it opens, and intake-r1 and specialist-legal-agents-r1 are told after merge, logged in `coordination/coordination-map.md` (FR-29).

## What changed

| Area | Change |
|---|---|
| Schema (solution only) | `sprk_playbookrun/Entity.xml`: `sprk_triggeredby` RequiredLevel `required` -> `none` (description updated); new local choice `sprk_triggersource` (Person 100000000, Schedule 100000001, Intake 100000002, AppOnly 100000003, System 100000004; default Person; IntroducedVersion 1.3.8.0). None of the six specialist columns. |
| Schema script | `scripts/dataverse/Add-PlaybookRunColumns.ps1`: adds `sprk_triggersource` with the same options, and relaxes `sprk_triggeredby` through `$OptionalLookups`. **Not run** (no live Dataverse change in this task). |
| Writer | `PlaybookRunRecordStore`: `PlaybookRunTriggerSource` enum; `PlaybookRunRecord.TriggerSource` (init-only, default Person); every write sets `sprk_triggersource`; `sprk_triggeredby` written only when a person started the run. Reads return the source (missing or unknown -> Person, no backfill). `Records(source)` is the System-run switch. `TryWriteRunAsync` is the fail-safe write (5 s bound, never throws, logs outcome code `playbook_run_persist_failed` with ids, kind, source, error type, elapsed ms only). |
| Switch | `AnalysisOptions.SystemRunRecordsEnabled` (`Analysis:SystemRunRecordsEnabled`), default `false`; documented in `appsettings.template.json`. |
| Engine | `PlaybookOrchestrationService`: the run context carries its trigger source (`ExecuteAsync` Person; `ExecuteAppOnlyAsync` from `TriggerSourceOf(request)`); `PersistRunAsync` gates on `Records(source)` instead of "Person only"; `BuildRunRecord` sets the source and writes the starter only for a person's run. `PlaybookRunRequest.TriggerSource` (optional) lets a System entry name its source. |
| Scheduler | `PlaybookSchedulerJob`: its request sets `TriggerSource = Schedule`. |
| Detached coded run | `DetachedPlaybookRunner`: the coded row sets `TriggerSource = Person` explicitly; its status read uses the source's staleness limit. |
| App-only analysis | `AppOnlyAnalysisService`: new optional `PlaybookRunRecordStore` (DI resolves the scoped store). The direct-Action spine writes a Prompted row (with the Action); the no-node tool path writes an Engine row (with the playbook); the node path's request says `AppOnly` and the engine writes the one row. Start (Running) and final (Completed / Cancelled / Failed) writes go through `TryWriteRunAsync`, in a `finally` that never changes the returned result. |

Write path: every row is written by `PlaybookRunRecordStore.WriteRunAsync` (the app-only path through `TryWriteRunAsync`, which calls it). No other writer. `Services/Intake/**` untouched; `IntakeRunStore` untouched (the `Intake` value is reserved for task 063).

## Deviations and decisions

1. **`PlaybookSchedulerJob.cs` edited** (listed as canonical-reference only). One line: its request names `TriggerSource = Schedule`. Without it the scheduler's rows read `System`, and FR-14 asks for the run's trigger source. No change to its `StartedBy = System` set-site, so `PlaybookRunIdentityTests`' source guard (one set-site per file) is unchanged.
2. **No new `PlaybookRunKind`.** App-only spine = Prompted (one Action, no playbook, as a prompted run); app-only tool path = Engine with the playbook (the engine's own no-node legacy mode writes Engine); node path = Engine (the engine). Escalation trigger 1 did not fire.
3. **The System-run switch sits on the store** (`Records(source)`), read from the existing `AnalysisOptions` (no new options class). Every writer asks before its first write, so an unrecorded run writes no run row and no node rows. Off by default (watch 2, volume). Turning it on needs a reason in the PR (after A11 / #3179 retention and the task 034 measurement).
4. **`sprk_triggeredby` is written only for a person's run.** The scheduler's context still carries the target user (`UserId`) for queries, but that user did not start the run, so the row has no starter. Consequence: `GetOwnedRunAsync`, `GetOwnedRunLinkAsync` and `GetOwnedCodedRunAsync` return null for such rows (they match on the starter), and nothing else about them changes. Escalation trigger 3 did not fire.
5. **Staleness (watch 1) is per trigger source.** `StoredRunStaleness.LimitFor(source)`: Person keeps the #3178 60-minute rule (`PlaybookRunLimits.StaleRunningAfter`); every other source gets `UnattendedStaleRunningAfter` = 24 hours, so a long scheduled or app-only run still Running is not read as TimedOut, while a run lost to a restart is still caught after a day. Both status reads (engine and detached coded) now read `sprk_triggersource` and use its limit. The 24-hour value is a judgement call, not from the spec; the owner may want a different value.
6. **App-only failure code**: `PlaybookRunReasonCodes.Failed`; `PlaybookFailureCategories.FromCode` maps it into the shipped set (ADR-017; no new category). The analysis's own error message is not stored (it can carry exception text; ADR-015). A failed scheduled run stores its node's code (`playbook_node_failed:MODEL_ERROR` in the test) as before.
7. **`InsightsOrchestrator`** is not changed: its System runs name no source, so they read `System`.

## Deploy prerequisite (owner)

From this commit on, the BFF writes and reads `sprk_triggersource` on every run row, including a person's run. A BFF build at or after this commit must not reach an environment until `Add-PlaybookRunColumns.ps1` has created the column there (task 034, with the owner's go). Otherwise a person's run-row write fails; it is caught and logged and the run still completes, but no row is written, and the owner reads that select the column fail. This matters for task 016 (Phase 1 deploy, in progress) if it deploys a SHA that includes this commit.

Observation, not changed: `sprk_playbookid` still shows RequiredLevel `required` in `Entity.xml` (about line 767), although the script already relaxes it on dev. Out of scope here.

## Tests

`tests/integration/data-mutation/PlaybookRuns/PlaybookRunEveryKindTests.cs` (compiled into `Sprk.Bff.Api.Tests`): 30 cases, all pass.

Beyond the POML's named cases (one-line justifications):
- `TriggerSourceOf_TheAppOnlyEntry`: a System request that names `Person` must not produce a Person row with no starter (would read as a person's run).
- The 25-hour assertion in `AnUnattendedRunPast60Minutes_IsNotReadAsTimedOut`: the longer limit must still catch a run lost to a restart.
- `DetachedCodedRun_WhenTheWriteThrows_StillCompletes`: the detached runner is the third writer named in the task; its fail-safe was not covered for the new column.

| Check | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api -p:NuGetAudit=false` | Build succeeded, 0 errors (NU1903 on `Microsoft.Bcl.Cryptography` 10.0.2 is a pre-existing warning-as-error without the flag; no package changed). |
| `PlaybookRunEveryKindTests` | **30 passed**, 0 failed. |
| Affected tests (`Sprk.Bff.Api.Tests`, filter `PlaybookRun`, `AppOnlyAnalysis`, `PlaybookOrchestration`, `PlaybookScheduler`, `Issue3615`, `Issue3178`, `DetachedBinding`, `DetachedPlaybook`, `AnalysisWriterAnchor`, `ExternalDocumentNarrowing`, `ChildRowOwnership`, `AnalysisOptions`, `InsightsOrchestrator`) | **809 passed**, 1 skipped, 0 failed (none of the new tests skip). Includes `Issue3615_PlaybookRunFailureCategoryTests`, `Issue3178_StaleRunningRunTests`, `PlaybookRunPersistenceTests` (incl. `ExecuteAppOnlyAsync_SystemRun_WritesNoRows`: switch off by default), `PlaybookRunIdentityTests` (System set-site guard unchanged). |
| `dotnet test tests/Spaarke.ArchTests` | 3,306 passed, **2 failed**, neither from this change. (1) `SourceScanSnapshotTests.ReadTextAndReadLines_...EqualTheDiskRead`: I edited a doc comment in `AppOnlyAnalysisService.cs` while the 13-minute run was scanning; re-run alone, it passes. (2) `NoThirdDurableHostGuardTests` "only intake's runner ... continues a run": reports `CommunicationPostSendJobHandler` continued via `CommunicationService.TryEnqueuePostSendAsync` / `CommunicationTelemetry` inside six job handlers, plus one empty STALE line. No type this task touches is named; the communication code arrived with the master merge (`77333dfe9e`, `edf884bd49`) after the guard (`d147324b08`). Pre-existing on the branch; for task 022's owner. |
| Whole `Sprk.Bff.Api.Tests` project (`--no-build`) | 61,401 passed, 47 skipped, 91 failed (1 h 37 m, on a shared machine with many concurrent test hosts). Every failure ran 1 to 6 minutes, which points to host-start (WebApplicationFactory) timeouts; none is a run-record test. **Re-run alone** (the 87 failed methods, 106 cases with their parameters): **106 passed, 0 failed**. |

## Placement Justification and publish size

- **Placement Justification (`bff-extensions.md`).** No new surface. The change extends the existing run-record writer, its record type, the existing `Analysis` options section, and the existing app-only analysis service. No new endpoint, interface, DI registration, package, host or options class.

- **Publish size.** No new package, asset or reference; code only. Measured per `.claude/constraints/azure-deployment.md` (NFR-01):

| Field | Value |
|---|---|
| Command | `dotnet publish -c Release src/server/api/Sprk.Bff.Api/Sprk.Bff.Api.csproj -o pub -p:NuGetAudit=false`, from two fresh trees. **Before**: `git archive` of `HEAD` (`466fe4afed`) `src/server` plus `Directory.Build.props`, `global.json`, `config/secure-record-owner-role.json`, in `C:\code_files\art030-base`. **After**: the same tree with this task's 9 `src` files overlaid, in `C:\code_files\art030-after`. Both removed after measuring. |
| RID and mode | Framework-dependent linux-x64 (no `runtimes/` folder). |
| Configuration | Release. |
| Compression | PowerShell `Compress-Archive -CompressionLevel Optimal` over `pub/*`, same tool both sides. |
| PDBs | Included (4 `.pdb` files). |

| Side | Files | Compressed | `Sprk.Bff.Api.dll` |
|---|---|---|---|
| Before (HEAD) | 185 | 42.234 MB (44,285,792 bytes) | 31,877,632 bytes |
| After | 185 | 42.239 MB (44,290,757 bytes) | 31,886,336 bytes |
| Delta | 0 | **+0.005 MB (+4,965 bytes)** | +8,704 bytes |

Absolute 42.24 MB against the 60 MB ceiling: pass; delta far below the +5 MB escalation. (`-p:NuGetAudit=false` because NU1903 on `Microsoft.Bcl.Cryptography` 10.0.2 is a warning-as-error in this tree today; it is pre-existing and unrelated: no package changed here.)
