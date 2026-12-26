# Task 019 notes: `IStagingStore` and the Blob implementation

Status 2026-12-08: code, tests and workflow step done. Nothing live (no Azure call, no commit). The contract suite ran green locally against Azurite 3.38 and the in-memory store. NOT executed here: the workflow's new Azurite step in GitHub Actions (YAML parsed only; no `actionlint`, no Docker on the authoring machine). The first CI run executes it.

## What was built

- `src/server/services/Sprk.Onboarding.Job/Staging/`: `IStagingStore.cs` (interface, `StagingLedgerEntry`, `StagingException`, `StagingErrorCodes`), `StagingPaths.cs` (pure; `StagingArea`, `StagingReportName`), `StagingRowCodec.cs` (NDJSON row format), `BlobStagingStore.cs`, `StagingOptions.cs` (+ validator, `StagingKinds`), `StagingModule.cs` (`AddStagingStore`).
- `OnboardingJobModule.cs`: one call line, `services.AddStagingStore(configuration)`. `Sprk.Onboarding.Job.csproj`: `Azure.Storage.Blobs` 12.29.1 (the BFF pin). `Azure.Identity` was already at 1.21.0 from task 017.
- Tests in `tests/unit/Sprk.Onboarding.Job.Tests/Staging/`: `StagingStoreContractTests` (abstract), `BlobStagingStoreTests` (contract on Azurite + 7 Blob-only cases; also holds `InMemoryStagingStoreTests` and `BlobStagingStoreArgumentTests`), `InMemoryStagingStore`, `StagingPathsTests`, `StagingModuleTests`, `TestLogs`.
- `.github/workflows/build-onboarding-job-image.yml`: a `Start Azurite` step before the unit tests; the test step sets `ONBOARDING_REQUIRE_AZURITE=true`.

## Interface (closed member list, as the POML asks)

`WriteRowsAsync` / `ReadRowsAsync` (batch, area Raw|Mapped, table, part; `part` null on read = every part in part order), `ListTablesAsync` (batch, area), `PutReportAsync` / `GetReportAsync` (batch, report name), `AppendLedgerEntryAsync` / `ReadLedgerAsync` (batch, table, chunk id; chunk id null on read = every entry in chunk order).

Mapping onto the FR-26 schemas, so task 020 inherits no surprise: rows -> raw and mapped schemas, one row table keyed (batch, table, part, row number) holding the column map; reports -> reports schema keyed (batch, report name); ledger -> ledger schema keyed (batch, table, chunk id). Lineage (task 038) is a third area; `StagingArea` numbering and `StagingPaths` leave room. No member needed a Blob or SQL type, so escalation trigger 1 did not fire. Trigger 2 did not fire: no BFF type is referenced (the ArchTest passes).

## Decisions the POML left open

1. **Row values.** A row is `IReadOnlyDictionary<string, object?>`. Supported: null, string, bool, integers that fit a `long`, float/double/decimal. Anything else (Guid, date, nested) is refused with `ArgumentException` naming the value TYPE only; the caller formats it as a string. Read back: integers are `long`, fractional numbers are `decimal`. Reason: NDJSON cannot round-trip richer .NET types, and the SQL store must return the same values. Callers (tasks 031-035) must keep to this set.
2. **Part number** 0..99999 (five digits). **Chunk id** matches `^[a-z0-9][a-z0-9_-]{0,79}\z` (lower-case, so a case-insensitive SQL collation behaves the same). The table pattern is the POML's, with `\z` instead of `$` so a trailing newline is refused.
3. **Report names** (closed enum, file names fixed by a switch): `ExtractSummary`, `MappingSummary`, `Validation`, `Load`, `Reconciliation`. The POML named no members; add more here, never from a caller string.
4. **Create-only semantics for reports and ledger entries**: the same content again is a no-op success (the ledger returns false), different content fails (`staging-ledger-conflict`, `staging-report-exists`). The POML says "a report file is create-only" without saying what a repeat of identical content does; I applied the ledger rule so a re-run of a stage that regenerates a byte-identical report succeeds.
5. **Missing table or part reads as no rows**, not an error (a SQL `WHERE` returns nothing the same way).
6. **A part is staged in a temp file, then uploaded in one call** (`If-None-Match: *` unless `overwrite`). A row source that fails midway leaves no blob, and an overwrite replaces the old part atomically. Cost: the part must fit the job's temp disk, and customer rows touch the container's ephemeral disk for the length of the write (inside the stamp, deleted on close). Stages should keep parts to a few hundred MB compressed. A streaming block-staging writer is the alternative if a stage needs bigger parts.
7. **Configuration**: `Staging:Kind` (default `Blob`), `Staging:BlobEndpoint`, `Staging:Container`. When the `Staging:` endpoint or container is unset, `Onboarding:StagingBlobEndpoint` and `Onboarding:StagingContainer` are used: those are the environment variables task 018's Bicep sets (`Onboarding__StagingBlobEndpoint`, `Onboarding__StagingContainer`). `Kind=Sql` fails options validation at start ("not available yet (task 020)"), for every stage including `noop`. Endpoint and container are required for every stage except `noop` (same rule as task 017's options, so the image's CI `noop` run still needs no configuration). The validator refuses a secret-bearing endpoint, a non-https endpoint and a query string (rules copied from the BFF's `BlobEndpointRules`).
8. **Row format**: gzip NDJSON, the R1 default. `notes/volume-test.md` (task 004) does not exist in the worktree, so no columnar format was chosen to follow.

## Changes to task 017's files (forced by this task, listed so the 017 owner is not surprised)

- `JobRunner.cs`: the start-up catch handled only `OptionsValidationException`. With two options classes using `ValidateOnStart` (job and staging), the host reports invalid ones together as an `AggregateException`, so a start with both invalid logged only "Job failed to start ExceptionType=AggregateException" and lost the option names. It now unwraps an aggregate of `OptionsValidationException` and logs all failures. Proved: 017's `Run_MissingRequiredOptions_FailsAtStart_BeforeAnyStageRuns` failed on this before the fix and passes after. A latent defect that any second `ValidateOnStart` options class would have hit (tasks 020, 021, 030...).
- `StageDispatcherTests.cs`: the shared `Configured` dictionary gained `Staging:BlobEndpoint` and `Staging:Container`, because a non-noop stage now needs them (acceptance criterion 6).
- `Sprk.Onboarding.Job.Tests.csproj`: `Xunit.SkippableFact` 1.5.61 (the repo's version) for the Azurite skip.

## Evidence

- `dotnet test tests/unit/Sprk.Onboarding.Job.Tests`: 180 passed, 0 failed, 0 skipped (task 017's 39 + 141 new), with Azurite running locally.
- With Azurite unreachable: locally 40 Blob tests skip with a stated reason (140 pass); with `CI=true` the same 40 fail ("The Blob contract tests are required here"). Both verified.
- Mutation checks (file restored after each, diff clean): conditional create removed -> 5 failed (ledger, report, create-only race, and the log test); `overwrite` forced true -> 3 failed; a row value logged -> 1 failed (the log-capture test). Before the JobRunner fix, 017's start-up test failed (1).
- `dotnet test tests/Spaarke.ArchTests --filter LayerDependencyTests`: 5 passed. `dotnet build Spaarke.sln`: 0 errors.
- Secret scan of `Staging/` and the module: no key, SAS, connection string or `DefaultAzureCredential`. The only hits are the validator's list of markers it REFUSES. The tests use `UseDevelopmentStorage=true` (the emulator shorthand, no key) and a synthetic key-shaped string inside a refusal test.
- Logs: ids, area, table, part, counts, bytes, codes only. The log test writes sentinel row values, column names, report and ledger content, then provokes every refusal and asserts none appears in any log line or exception message, on Blob and in-memory.

## Gates

Self-run (no sub-agent): ADR-052 (job references `src/server/shared/*` only, ArchTest green), ADR-028 (`TokenCredential` from the job's managed identity, no fallback chain), ADR-010 (one concrete module extension, one call line, `IStagingStore` justified as a two-implementation seam), ADR-015 and NFR-07 (log test), ADR-038 (contract suite, real emulator, no SDK mocks). A separate `code-review` pass was not run in this execution.

## Pending

- First CI run (draft PR): the Azurite step and the contract suite on the runner; `actionlint` on the workflow.
- Open question for the pipeline owners (stages 1-4): reports are create-only, so a stage that re-runs after a mapping change and writes a DIFFERENT `Validation` report will get `staging-report-exists`. Either each run uses a new report name, or the interface gains an explicit overwrite for reports. Decide before task 034 (validation stage). Not changed here because the POML fixes create-only.
- Task 020 (SQL store) reuses `StagingStoreContractTests`: derive, supply `Store` and `Logs`.
