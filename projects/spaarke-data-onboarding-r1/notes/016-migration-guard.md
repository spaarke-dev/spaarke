# Task 016: MigrationGuard, consumer checks and ArchTest (notes)

> 2026-12-13. Worktree `spaarke-wt-onboarding-016`, branch `work/onboarding-016-migration-guard` (from 9ec6ae2537). All changes are
> uncommitted, for the main session to review and commit. Consumer table: `notes/migration-guard-consumers.md`.

## What was built

- `Spaarke.Dataverse/Onboarding/MigrationGuard.cs`: `MigrationGuard`, `MigrationGuardRow`, `MigrationSuppression`. Registered as a
  singleton in `GraphModule.cs` (with `TryAddSingleton(TimeProvider.System)`).
- Twelve guarded consumers (10 at the first pass; EligibleApproverRefreshJob and RecordSyncJob joined in part C; table in the consumer note), with the facts read from the row each consumer already reads. The admin records-index sync (`DataverseIndexSyncService`) is guarded too, but the ArchTest does not discover it (it is no job); see the consumer note.
- `EventEntity.ImportBatchId` (event list select and mapper), `DocumentEntity.ImportBatchId` / `ContentNotMigrated`
  (`GetDocumentAsync` column set and mapper).
- `AppOnlyDocumentAnalysisResult.Suppressed` and `SuppressedReasonCode`; the job handler completes a suppressed result.
- `GetRowSuppressionAsync` for a job that holds only a row id (RagIndexingJobHandler): one retrieve of the guard columns.
- Task 061 seam: `CoreAncestorStampReconciliationJob.ExecuteAsync(context, checkOnlyBatchId, ct)` (internal). A check-only run is
  report-only for the whole run.
- ArchTest `MigrationGuardConsumerGuardTests` + `MigrationGuardConsumers.baseline.txt` (51 baselined jobs, 12 guarded).
- Test helper `tests/unit/Sprk.Bff.Api.Tests/TestInfrastructure/TestMigrationGuard.cs`.

## Decisions and deviations

1. **Constants.** Task 012's constants exist on the branch: `LandingColumns.ImportBatch`, `LandingColumns.Source`,
   `LandingColumns.SourceMigrationValue` (`Spaarke.Dataverse/Bulk/SourceKey.cs`); the guard uses them. "Content not migrated" has no
   code constant: `MigrationGuard.ContentNotMigratedColumn = "sprk_contentnotmigrated"`, taken from
   `docs/data-model/onboarding-landing-contract.md` (task 012).
2. **Statuses.** Task 011's `ImportBatchStatus`, including Baselining 100000010. Every status but Released and RolledBack suppresses
   (Failed too). RolledBack lifts suppression by owner decision 2026-12-14; see "Review amendments" below.
3. **Deployment order: tolerant interactive reads (owner decision 2026-12-14; replaces "no tolerant read").** The BFF carrying
   this task may deploy before task 012 is applied. The interactive reads that select task 012's columns ask a metadata probe
   first (`Spaarke.Dataverse/Onboarding/LandingColumnProbe`, one `Attributes(LogicalName=...)` / `RetrieveEntity` question per
   column) and leave an absent column out of the select, so the read answers and maps the row as "no batch" (the pre-016
   behaviour). Until task 012 lands the guard is **inert** on those paths: it sees no batch, suppresses nothing, and the
   background consumers below (which still select the columns) fail visibly and retry. Probe cache: a present column is
   remembered for the life of the process; an absent one for 5 minutes only (`LandingColumnProbe.AbsentRecheck`), so applying task
   012 is seen without a restart (a process-long "absent" would leave the guard inert after the schema it guards had landed). A
   probe that faults answers "present" and is not cached (fail closed: the column is selected, as before). Read verdicts are in
   "Review amendments, part B" below. Task 022 still assumes tasks 011 and 012 are applied; it is no longer a deploy gate for this BFF.
4. **Check-only seam on CoreAncestor only.** RecordRepairPassJob has no report-only mode, so a bypass there would write; it gets no
   seam. The CoreAncestor seam forces report-only. Task 061 should use the CoreAncestor seam.
5. **Rule 1 counts calls per consumer.** TodoGenerationService asks through its own helper, so the ArchTest requires four
   `IsSuppressedAsync("Rule N"` calls (Rules 1, 2, 3, 5); RecordRepairPassJob requires two (scheduled and on-demand scans);
   AppOnlyDocumentAnalysisJobHandler requires its `SuppressedReasonCode` branch.
6. **RAG handler extra read.** One retrieve of two columns per RAG index job (a Service Bus job, not an interactive path), so the
   NFR-04 stop did not apply. The handler wraps the read (review fix, below): a fault fails the job retryably, and a row that no
   longer exists completes it quietly. Left to the outer catch, a Dataverse fault is a permanent error there (poisoned).
7. **Suppressed jobs write no processed marker**, so an index or profile requested after release still runs.
8. **Test fakes.** `Issue3657_UnindexedDocumentCatchUpTests.FakeDataverse.ToEntity` now treats a column the row never had as absent
   (it threw before), as Dataverse does. Existing hand-built consumers get `TestMigrationGuard.Native()` (no batch, no read), so
   their behaviour is unchanged.

## Verification

- Seeding proof (rule 1): replaced the guard call in `CommunicationThreadFilingSweepJob` with `MigrationSuppression.None`; rule 1
  failed with "CommunicationThreadFilingSweepJob (...CommunicationThreadFilingSweepJob.cs) must ask MigrationGuard for each filed
  email: found 0 guard call(s), expected at least 1". The file was restored from a copy.
- Fail-before proof: with `GetSuppressionAsync` and `GetContentSuppressionAsync` short-circuited to "not suppressed", 28 of the 35
  new tests failed (every consumer test and every suppression test of `MigrationGuardTests`; the 7 that passed assert the
  not-suppressed cases). Restored from a copy. The handler's suppressed-result test fails on the old handler by construction: a
  non-permanent failed result was retried (`JobStatus.Failed`).
- Commands and counts: see the report to the main session (build with `-warnaserror`, full ArchTests, filtered BFF unit tests).

## Not done (left for the main session or the owner)

- **Signals and rules subsystem test (acceptance item 5): unmet.** Signals is guarded by task 041; EvaluateActionJobHandler is in PR
  #4263. Escalation E-1.
- **Publish-size delta and the PR's Placement Justification:** not measured (the brief forbade it here). The main session measures
  it at PR time. Placement: the guard is in `Spaarke.Dataverse/Onboarding` beside the batch model it reads (shared by the BFF and the
  onboarding job), and the BFF consumers ask it; no new package or endpoint.
- **Owner decisions E-2 to E-5** (access reconcilers, Rule 2 after release, invoices, RecordSyncJob): decided 2026-12-14 and applied
  in part C (below). The two watermark/starvation notes: see the consumer note.
- **Pending coordination:** EvaluateActionJobHandler (#4263), MembershipReconciliationJob and PlaybookSchedulerJob (#1507, #4196).
  Guard them after those PRs merge; PR #4263's new `RecalculationJobHandler` will fail rule 2 on merge until classified.
- Full BFF unit suite not run (brief).

## Review amendments (2026-12-14, part A)

- **RolledBack counts like Released (owner decision 2026-12-14).** This amends the POML constraint "Released is cached for the life
  of the process": Released **and RolledBack** are cached for the life of the process. A rolled-back batch's surviving rows are not
  suppressed (the old comment "its rows are deleted then" was false: a rollback does not delete every row). Both statuses are
  terminal for the guard (the only move out of either is Released to RolledBack, and neither suppresses), so the process-long cache
  is safe. A migrated event (`sprk_source` = 4) stays suppressed whatever its batch's status. The POML itself is not edited.
- **Failed verdict: not final, stays suppressed, 60 s cache.** `ImportBatchStateMachine` allows Failed to Loading
  (an approval-conditioned move, "a failed load resuming"), so a Failed batch can load again and later release. Rows may have landed
  before the failure, so Failed stays suppressed. Because it is not final it uses the 60 s cache like every other non-terminal
  status, so a resumed batch is seen within a minute. (Failed to RolledBack is not an allowed move.)
- **RAG handler no longer poisons on a guard row fault.** The guard's row read (`GetRowSuppressionAsync`) used to throw into the
  handler's outer catch, where a `FaultException` is not a transient type, so the job was poisoned (dead-lettered) and the
  index-failed bell rang on a native document. Now: a fault is a retryable `JobOutcome.Failure` (telemetry
  `migration_guard_unreadable`); an ObjectDoesNotExist fault (typed code, via `RecordContainerResolver.IsRecordNotFoundInChain`)
  completes the job quietly, logged with the document id, with no index call and no bell. The earlier statement "a row read that fails
  is retried as usual" was wrong for faults.
- **`sprk_externalidentifier` removed from `MigrationGuard.LandingTables`** (owner dropped it from R1, Q-O5, 2026-12-10). `ColumnsFor`
  returns no columns for it, so `RecordRepairPassJob.BuildScanQuery` no longer selects `sprk_importbatch` on that table (it still
  sweeps the table: it is in `RecordTableRules`). `scripts/dataverse/Setup-OnboardingLandingSchema.ps1` is part C's.
- **IndexingWorkerHostedService** note corrected (see the consumer note): it calls `IFileIndexingService.IndexFileAppOnlyAsync`
  directly; it does not dispatch to the RAG handler. The ArchTest baseline does not list it (the ArchTest does not discover it), so
  there is no baseline reason to change.

## Review amendments (2026-12-14, part B)

**Tolerant reads and the verdict for every read that d17e5c8dd4 changed to select a task 012 column**

| Read | Path | Verdict |
|---|---|---|
| `GetDocumentAsync` (`DataverseServiceClientImpl`): `sprk_importbatch`, `sprk_contentnotmigrated` | interactive (document GET, and the profile/index pipeline reads it) | **Made tolerant.** `LandingProbe.PresentAsync` per column; `DocumentReadColumns(guardColumns)` is the column set; the mapper already reads an absent column as no batch / false. |
| Event list and single-event reads (`DataverseWebApiService`: `EventListSelect`, `EventGetSelect`, via `QueryEventsCoreAsync` / `GetEventAsync`): `_sprk_importbatch_value` | interactive (events list and detail; Todo Rules 1 and 3 read the same list) | **Made tolerant.** `EventUrlForEnvironmentAsync` strips the column from `$select` when `sprk_event.sprk_importbatch` is absent; `MapToEventEntity` already tolerated its absence. `sprk_source` is not task 012's column (it predates it); only the value 4 is new. |
| `CoreAncestorStampReconciliationJob` scan | scheduled job | **Already tolerant**: adds the guard columns only where its column probe reports them (`host.Contains`). |
| `TodoGenerationService` Rule 2 (`sprk_matter` batch lookup) and Rule 5 (`sprk_event` batch lookup) | scheduled job | **Made tolerant (2026-12-25, access review; was "fails visibly, acceptable").** Both rules ask `PresentColumnsForAsync`, select those columns and filter on them (`MigrationGuard.LeaveOutSuppressed`). Rule 4 already did; Rules 1 and 3 read through the tolerant event list above. |
| `BulkRagIndexingJobHandler` `$select` | Service Bus bulk sweep (admin / scheduled) | **Made tolerant (2026-12-25, access review; was "fails visibly, acceptable").** The `$select` names the present columns only. |
| `UnindexedDocumentCatchUpJob` query | scheduled job | **Made tolerant (2026-12-25, access review; was "fails visibly, acceptable").** Selects and filters on the present columns only (`LeaveOutSuppressed`, with the content rule). |
| `RecordRepairPassJob.BuildScanQuery` (landing tables) | scheduled job | **Made tolerant (part D, 2026-12-15; was "fails visibly, acceptable").** `ScanAsync` asks `guard.PresentColumnsForAsync(table)` and hands it to `BuildScanQuery`, so before task 012 the scan omits the guard columns and the pass keeps repairing the landing tables instead of reporting a failed scan (Error) on every run. Present columns: unchanged. |
| `CommunicationThreadFilingSweepJob` email columns | scheduled job | **Made tolerant (2026-12-25, access review; was "fails visibly, acceptable").** `SweepFilingAsync` hands the present columns to `BuildEmailQuery`. |
| `EmailArchiveCommunicationLinkSweepJob.BuildCandidateQuery` | scheduled job | **Made tolerant (2026-12-25, access review; was "fails visibly, acceptable").** `SweepAsync` hands the present columns to `BuildCandidateQuery`, which selects the batch lookup when it is one of them. |
| `RagIndexingJobHandler` via `MigrationGuard.GetRowSuppressionAsync` (retrieves the two guard columns of the document) | Service Bus per-document index job | **Background job; fails visibly and is retried; acceptable, but the widest effect: OPEN QUESTION for the owner.** A fault is a retryable `JobOutcome.Failure` (part A), so until task 012 is applied every per-document RAG index job fails, is retried, then dead-lettered. Not made tolerant here (it is in `MigrationGuard`, outside part B's list). A one-line follow-up makes it tolerant: treat a `DataverseSchemaFaults.IsMissingColumnFault` for either column as "no batch". |

**Background reads (2026-12-25, access review).** "Fails visibly and is retried" is withdrawn for every row above (part C changed the RAG index job): in an environment
without task 012 it stops work that runs today. A background read selects and filters on the present columns only. A probe that faults
still answers "present", so the read holds the rows back, or fails where the column is absent; it never reads an import unguarded.

**A flag without a batch (2026-12-25).** `sprk_source` = 4 and `sprk_contentnotmigrated` still hold a row back with no import batch; to be
narrowed once the batch lookup is fixed on the row. Such a row has its own reason code, `onboarding.migration_guard.flag_without_batch`,
when the batch column was read and is empty. Reported by: the catch-up (`flagWithoutBatch`, one count query per run, because its query
leaves the rows out), `TodoGenerationService` (the same count, logged), `RecordRepairPassJob` and `CoreAncestorStampReconciliationJob`
(`suppressedFlagWithoutBatch`), and the bulk RAG sweep (the code in its log line).

**Column-set tests (review F2).** `MigrationGuardColumnSetTests` (event list select and `MapToEventEntity`, `RecordRepairPassJob.BuildScanQuery`,
`EmailArchiveCommunicationLinkSweepJob.BuildCandidateQuery`), `TolerantLandingReadTests` (`GetDocumentAsync` column set and mapper, event
reads, probe-once), `LandingColumnProbeTests`, `TodoGenerationServiceTests.RunGenerationPass_Rule2AndRule5Queries_SelectTheGuardsColumns`
(through the `RetrieveMultipleAsync` seam: the queries are built inside the rules), and in `BulkRagIndexingJobHandlerIndexRequestTests`
the `$select`, the JSON parse of the batch lookup and "content not migrated in a Released batch is not indexed (even on ForceReindex)".

## Review amendments (2026-12-15, part C: owner decisions and reconciliation)

- **RAG per-document read is tolerant (closes part B's open question).** `GetRowSuppressionAsync` asks `LandingColumnProbe` (through the
  new `PresentColumnsForAsync`) and retrieves only the guard columns the table has; none present means "not suppressed" and no row is
  read. So before task 012 every RAG index job proceeds as it did before task 016 (no retry, no dead-letter). With the columns present
  the behaviour is unchanged. Tests: `MigrationGuardTests` (absent, partly present, present; one metadata read per table) and
  `RagIndexingJobHandlerTests.ProcessAsync_MigrationGuard_WhereTask012sColumnsAreAbsent_IndexesAsBefore`.
- **E-4 invoices (2026-12-14).** `sprk_invoice` gets the `sprk_importbatch` lookup only (task 012's script, per-table spec; no source
  key). `MigrationGuard.LandingTables` includes `sprk_invoice` with that one column. Guarded: TodoGenerationService **Rule 4** (the
  invoice query adds the lookup where present; a suppressed invoice is skipped before the approver read and any to-do) and
  **EligibleApproverRefreshJob** (the portion query's invoice link adds the lookup where present; a suppressed approval is skipped
  before any resolve, stored-approver read or write; count `suppressed`; log: approval id and reason code). Both reads are tolerant.
- **E-5 RecordSyncJob (2026-12-14).** Guarded: for matter, project, contact and invoice the sync selects `_sprk_importbatch_value`
  where present and does not index a suppressed record (debug log: type, id and code; an info line with the count). **Watermark
  consequence:** the watermark still passes a skipped record, so the scheduled sync never revisits it after release; task 062 queues a
  resync of the batch's matters on Released (added to 062's POML notes). Exception: a record whose batch status cannot be read (the
  guard fails closed, `onboarding.migration_guard.batch_unreadable`) holds the watermark just before it, so a transient fault never drops a record for good.
  The resync in 062 should also cover the batch's projects, contacts and invoices (the sync skips them too); recorded for 062.
- **E-2 access reconcilers (2026-12-14).** Stay unguarded. Verdict `not-guarded (owner decision E-2: access must be correct from
  landing; sends nothing)` in the baseline and the consumer note. The ArchTest accepts `not-guarded (owner decision ` only as a
  prefix, so a bare "not-guarded" fails (controls: must-fire and must-not-fire).
- **Q-O5.** `sprk_externalidentifier` removed from the script's `$Targets`; data-model docs and notes/012 fixed.

**Reads changed in part C and their verdicts** (as part B's table)

| Read | Path | Verdict |
|---|---|---|
| `MigrationGuard.GetRowSuppressionAsync` (RAG index job) | Service Bus per-document index job | **Made tolerant** (above). |
| TodoGenerationService Rule 4 invoice query | scheduled job | **Made tolerant** (`PresentColumnsForAsync`). |
| `EligibleApproverRefreshJob` portion query (invoice link) | scheduled job | **Made tolerant** (`PresentColumnsForAsync`). |
| `RecordSyncJob` Web API `$select` (matter, project, contact, invoice) | scheduled job | **Made tolerant** (`PresentColumnsForAsync`). |
| `RecordRepairPassJob.BuildScanQuery` on `sprk_invoice` (new: `ColumnsFor` now returns the lookup) | scheduled job | **Made tolerant in part D** (as part B's row for the other landing tables): until the E-4 lookup is applied the invoice scan omits it and invoices are repaired as before. |

## Review amendments (2026-12-15, part D: re-check findings)

- **F1 (tests did not build their service).** `EligibleApproverResolverTests.Job()` now registers `TestMigrationGuard.Native()`; the five "103 ..." tests build again.
  No other hand-built or DI-built consumer lacked the guard (the other `TodoGenerationService` tests resolve it through `SetDataverseForTest`
  paths that do not reach it; every constructor site was checked, the unit project builds and the affected suites are green).
- **F2 (the admin records-index sync bypassed E-5).** `DataverseIndexSyncService` (bulk, incremental, single record; reachable from
  `RecordMatchingAdminEndpoints`) writes the same index as `RecordSyncJob` and now asks the guard through the two helpers `RecordSyncJob`
  uses: `RecordSyncJob.WithGuardColumnsAsync` (tolerant batch-lookup select) and `RecordSyncJob.DropSuppressedAsync` (suppression drop; one
  copy, internal, beside `WriteBatchAsync`, the other thing both writers share). A record of an unreleased batch is not indexed by any
  admin sync; a single-record sync of one logs the id and the reason code at Information. A batch whose status cannot be read is not
  indexed either (fail closed). There is no watermark on the admin path, so `HoldAt` is unused there; after release an admin re-sync (task
  062's resync can use it) indexes the record as before. `DataverseIndexSyncService` takes `MigrationGuard` in both constructors.
- **K2 (RecordSync unreadable visibility).** `RecordSyncCounts.UnreadableBatch` counts records left out because their batch status could
  not be read, apart from the unreleased ones (which 062's release resync indexes); it is in the run's result JSON and in
  `JobRunResult.ErrorMessage` (the run's message field; the run still succeeds). The info log is split: the unreleased line is unchanged,
  the unreadable line says the next sync reads those records again (the old line said 062's resync indexes them, which is wrong for them).
  `SyncEntityAsync(entity, ct)` (public virtual) now delegates to an internal overload that takes the run's counts; `RunSyncCycleAsync` calls
  the overload. Nothing overrides `SyncEntityAsync`.
- **K2 (RecordRepairPassJob scan tolerant).** See the part B and part C rows above: `BuildScanQuery` takes the present guard columns.
- **K4 test gaps.** `BuildScanQuery` for `sprk_invoice` (lookup only); a released approval is read and processed in
  `EligibleApproverRefreshJobMigrationGuardTests`.
- **Pre-existing failure, not this task's.** `SecureChildOwnershipAiToolTests.RefileCore_ARowFiledUnderTheBatch_StillNeedsAppendToOnIt`
  (`036a finding D (must not fire) ... sprk_processingjob`) fails the same way at 9ec6ae2537 (the base of this branch) and here: "Expected
  outcome.Denied not to be <null> because sprk_processingjob.sprk_importbatch files the row under the batch." It lies in task 036a's files; not fixed.

## Follow-ups

- **E-3 Rule 2 Budget Alert after release.** It fires on a released imported matter even when that matter is baselined or Don't
  Monitor. Tasks 041 and 045 own the fix (the baseline / monitoring policy); no code here.
- **062 resync scope** (from E-5): resync the batch's projects, contacts and invoices as well as its matters.

## Publish size (BFF, NFR-01)

Measured 2026-12-15 from fresh worktrees, Release publish, Compress-Archive Optimal: 3d0f9aa56f (before 016) 45,164,717 B; 165372061d (016 merged) 45,186,957 B. Delta +22,240 B; 185 files each side. Total 43.1 MB, under the 55 MB review line. No new package.

