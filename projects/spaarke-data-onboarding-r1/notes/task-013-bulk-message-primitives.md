# Task 013: bulk-message primitives on `IGenericEntityService` — notes

Date: 2026-12-07. Executor: Opus @ high, FULL rigor.

## What shipped

- `IGenericEntityService`: `CreateMultipleAsync`, `UpsertMultipleAsync`, `ExecuteMultipleContinueOnErrorAsync`, each with a default body that throws `NotSupportedException` naming `DataverseServiceClientImpl`.
- `BulkMessageResult.cs` (new): `BulkMessageResult`, `BulkRowOutcome`, `BulkRowOutcomeKind` (Created / Updated / Failed / NotSent), `BulkFaultCodes` (stable codes: `bulk-request-faulted`, `bulk-message-not-supported`, `service-protection-throttled`, `row-faulted`, `no-response`, `outcome-unknown`).
- `DataverseServiceClientImpl`: one contiguous region "Bulk message primitives" directly after `DescribeBulkUpdateFailure` (pure `internal static` builders and mappers, one I/O wrapper `SendBulkMessageAsync`, a guarded DOP read, one log line).
- `WriteRefusingEntityService`: explicit refusing overrides for the three members.
- Tests: `tests/unit/domain/Dataverse/BulkMessagePrimitivesTests.cs` (34 cases).

## Step 1 — rebase and implementer grep

- **Not merged/rebased (deviation).** The run brief forbids any git state change (other agents share the worktree). `origin/master` is 35 commits ahead but changes none of this task's files (only `DataverseAccessDataSource.cs`, `IAccessDataSource.cs` in `Spaarke.Dataverse`). PR #3874 is still OPEN and edits `DataverseServiceClientImpl.cs`; the new code is one contiguous, additive region so the later merge is trivial. The main session merges master after the wave.
- Implementer grep (`grep -rnE "(class|record) [^{]*:[^{]*\bIGenericEntityService\b" --include=*.cs src tests`), 2026-12-07 — same 13 as the POML: `WriteRefusingEntityService` (src); fakes in `ExternalAccessReconciliationTests`, `PlaybookRunPersistenceTests`, `PromoteDurableFkVisibilityTests`, `OutboxServiceSeamTests`, `PendingPollFallbackSeamTests`, `SignalRDeliverySeamTests`, `DecisionRecordWriterSeamTests`, `SignalWriterSeamTests`, `PlaybookSchedulerJobTests`, `SignalEvaluationTriggerHandlerTests`, `SignalReevaluationJobTests`, `SignalWriterTests`. No fake was edited; all compile (they live in `Sprk.Bff.Api.Tests` via its `integration/**` compile globs).

## Deviations and contract decisions

1. **Two guard tests updated (not fakes).** `ProcedureDryRunPlanningContractTests.EveryMemberOfTheSeam_IsClassified` fails by design when the seam gains a member, and `DryRunNoWriteGuardTests` (ArchTest) lists the write members its IL scan forbids in dry-run code. Both now classify the three primitives as writes, and the contract test's theory calls each on the refusing service and the overlay. Without this the build's tests fail and the ArchTest would not catch a dry-run calling a bulk write.
2. **Retry-After waits: only the ones that surface are recorded.** SDK 1.2.26 (`ServiceClient`) exposes no event, counter or property for the throttle pauses its built-in retry takes (public members checked in the package XML: `MaxRetryCount`, `RetryPauseTime`, `LastError`, `LastException`, `RecommendedDegreesOfParallelism`, no retry hook). So `RetryAfterWaits` holds the `Retry-After` of a service-protection fault that reaches the call (after the SDK's retries), nothing inferred. NFR-09's full 429 count therefore needs task 014 to run its bulk `ServiceClient` with `MaxRetryCount = 0` (its own client; the shared BFF client is untouched) so every throttle surfaces as a `service-protection-throttled` result with its wait. **014 must decide this.**
3. **"Server duration" is `Elapsed`, client-measured.** The SDK exposes no server execution time. `Elapsed` is the round trip measured around `ExecuteAsync`, including any SDK throttle pause, and is documented as such.
4. **Unsupported-message detection is by fault text.** Microsoft Learn documents no dedicated error code for "table does not support CreateMultiple". `IsBulkMessageNotSupported` matches "does not support entities of type" or "MessageProcessor.Empty" in the fault or its inner faults. Confirm the live text in the volume spike (tasks 003/004) against a core table (e.g. `account`).
5. **Outcome-unknown, never inferred.** No Dataverse fault (timeout, dropped connection), a whole-batch `ExecuteMultiple` fault (not transactional), an elastic-table partial-success fault (`Plugin.BulkApiErrorDetails`), or a success response whose ids/results cannot be matched to the rows → every row `Failed` with `outcome-unknown` and `OutcomeUnknown = true`. 014 must reconcile those by key before retrying a create.
6. **Service-protection refusal → `NotSent`, not `Failed`.** The limit is evaluated before the request runs, so nothing was applied; `RequestRolledBack` stays false and the wait is recorded.
7. **`ExecuteMultipleContinueOnErrorAsync` accepts Create/Upsert/Update requests of one table only** (the ones whose outcome maps to Created/Updated), 1–1,000, `ContinueOnError = true`, `ReturnResponses = true`.
8. **Upsert duplicate-key check compares string key values case-insensitively** (Dataverse's default collation); the exception names row indexes, never key values.

## Test scope

Covers the POML criteria: builders (order, no bypass parameter, 1,000 limit, empty / >1,000 / mixed-table / null row / no key / duplicate key incl. case), success mapping (CreateMultiple ids in order; Upsert Created/Updated; ExecuteMultiple row 2 of 3 faulted; Update; missing response; wrong-kind response), failure mapping (standard-table rollback for both messages; unsupported message, wrapped; throttle with Retry-After; timeout; whole ExecuteMultiple fault), DOP normalisation, the log line carries no row value or exception, and the default bodies throw. Beyond the criteria: the "ids do not match rows" and "wrong-kind response" cases — one line each: they are the two remaining paths that could otherwise report an unconfirmed row as written.

Seeding proof: removing the id-count check in `MapCreateMultipleResponse` and ignoring `item.Fault` in `MapExecuteMultipleResponse` each fail a test (2 failures), then restored.

## Quality gates

- Code review: inline (the `adversarial-reviewer` launch was refused: concurrent subagent cap of 4 reached during the wave). Finding fixed: F1 — after a failed lazy connect, the DOP read re-touched `_serviceClient` and rethrew the connect error past the promised result; now `ReadDegreesOfParallelism` checks `IsValueCreated` and never throws. Known limits: K4 — the SDK could in theory surface a cancellation wrapped in another exception type (then mapped to outcome-unknown rather than propagated); K4 — unsupported-message text is unconfirmed live (item 4).
- **Pending:** one full adversarial-verifier pass when a subagent slot is free (main session).
- ADR check (inline): ADR-002 no bypass parameter (asserted in tests); ADR-044 ids are `Guid` values; ADR-038 pure-function tests under the KEEP path, no `IServiceClient`/`ServiceClient` mock (Moq only on the interface for the default-body check, the `ExecuteTransactionTests` precedent), no `Stopwatch` in tests; ADR-010 no DI change. No new package.

## Test and build results

- BFF build and `Spaarke.sln` build: 0 errors, 0 warnings.
- New tests: 34/34 pass; `BulkUpdateTransactionTests` and `ExecuteTransactionTests` unchanged and passing.
- Affected suites after the F1 fix (all `Domain.Dataverse`, the bulk/transaction tests, `ProcedureDryRunPlanningContractTests`, and the suites holding the IGenericEntityService fakes: `SignalWriterTests`, `SignalReevaluationJobTests`, `ExternalAccessReconciliationTests`): **3,135 passed, 0 failed**.
- Full `Sprk.Bff.Api.Tests` run: **aborted** ("Test host process crashed", MSBuild child nodes exited early) under machine load from the parallel wave; 4 endpoint tests had failed before the crash (auth 401/404 contract tests, unrelated to this seam). Re-run the full suite after the wave.
- ArchTests: 3,081 passed, 7 failed — **none caused by task 013** (`DryRunNoWriteGuardTests` passes):
  - 6 × POA compiled-scan guards (`PoaShareClientSingletonGuardTests` and siblings): `src/server/services/Sprk.Onboarding.Job/Sprk.Onboarding.Job.csproj` → `FileNotFoundException`; the new, untracked job project (another wave task) is not built/loaded by the scan.
  - `#2253 K3` (`AccessTableReaderScanTests`): `sprk_importbatch` / `sprk_importbatches` named in `Services/Finance/Files/StoredFileContracts.cs:125,136`, which another agent has modified in the worktree; the table must be added to `InheritedAccessPermission.AccessTables` or `NotAccessTables` with a reason.

## Placement Justification (for the PR)

Shared library `Spaarke.Dataverse`, on the existing `IGenericEntityService` / `DataverseServiceClientImpl` seam (reuse-scan row 1: extend the entity service). Callers: the onboarding job's bulk writer (014), the BFF, and the rules-engine docket build (D-DK-22). No endpoint, DI registration, background work or package is added to the BFF.

## Publish-size delta — MEASURED (2026-12-08)

**Result:** master 8ac3a23122 zip 44,157,701 bytes, 186 files; branch 59d0cefab7 (Wave 1 = tasks 011 + 013 BFF changes, master merged) zip 44,169,215 bytes, 186 files. **Delta +11,514 bytes (+0.011 MB)**, no new file, no new package. Branch total 42.12 MB (thresholds: +5 MB per task, 55 MB review, 60 MB stop). The master build is an ancestor of the branch, so the delta is this branch only.

Method (run by the main session after the wave commit; the agent run could not create worktrees):

```powershell
git worktree add C:\wt013m origin/master; git worktree add C:\wt013b work/spaarke-data-onboarding-r1
dotnet publish C:\wt013m\src\server\api\Sprk.Bff.Api -c Release -o C:\wt013m\pub
dotnet publish C:\wt013b\src\server\api\Sprk.Bff.Api -c Release -o C:\wt013b\pub
Compress-Archive C:\wt013m\pub\* C:\wt013m\m.zip; Compress-Archive C:\wt013b\pub\* C:\wt013b\b.zip
# compare file counts (must match) and zip sizes; remove with scripts/worktree/Remove-WorktreeSafe.ps1
```

rework: fix-round-1 task 013
