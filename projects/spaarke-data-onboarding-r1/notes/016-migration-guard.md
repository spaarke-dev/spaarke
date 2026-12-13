# Task 016: MigrationGuard, consumer checks and ArchTest (notes)

> 2026-12-13. Worktree `spaarke-wt-onboarding-016`, branch `work/onboarding-016-migration-guard` (from 9ec6ae2537). All changes are
> uncommitted, for the main session to review and commit. Consumer table: `notes/migration-guard-consumers.md`.

## What was built

- `Spaarke.Dataverse/Onboarding/MigrationGuard.cs`: `MigrationGuard`, `MigrationGuardRow`, `MigrationSuppression`. Registered as a
  singleton in `GraphModule.cs` (with `TryAddSingleton(TimeProvider.System)`).
- Ten guarded consumers (table in the consumer note), with the facts read from the row each consumer already reads.
- `EventEntity.ImportBatchId` (event list select and mapper), `DocumentEntity.ImportBatchId` / `ContentNotMigrated`
  (`GetDocumentAsync` column set and mapper).
- `AppOnlyDocumentAnalysisResult.Suppressed` and `SuppressedReasonCode`; the job handler completes a suppressed result.
- `GetRowSuppressionAsync` for a job that holds only a row id (RagIndexingJobHandler): one retrieve of the guard columns.
- Task 061 seam: `CoreAncestorStampReconciliationJob.ExecuteAsync(context, checkOnlyBatchId, ct)` (internal). A check-only run is
  report-only for the whole run.
- ArchTest `MigrationGuardConsumerGuardTests` + `MigrationGuardConsumers.baseline.txt` (53 baselined jobs, 10 guarded).
- Test helper `tests/unit/Sprk.Bff.Api.Tests/TestInfrastructure/TestMigrationGuard.cs`.

## Decisions and deviations

1. **Constants.** Task 012's constants exist on the branch: `LandingColumns.ImportBatch`, `LandingColumns.Source`,
   `LandingColumns.SourceMigrationValue` (`Spaarke.Dataverse/Bulk/SourceKey.cs`); the guard uses them. "Content not migrated" has no
   code constant: `MigrationGuard.ContentNotMigratedColumn = "sprk_contentnotmigrated"`, taken from
   `docs/data-model/onboarding-landing-contract.md` (task 012).
2. **Statuses.** Task 011's `ImportBatchStatus`, including Baselining 100000010. Every status but Released suppresses (Failed and
   RolledBack too).
3. **Deployment order: no tolerant read.** The consumers select task 012's columns, so a read fails where they are absent. The BFF
   carrying this task deploys only after tasks 011 and 012 are applied (task 022 already assumes this). The CoreAncestor job adds
   the columns only where its column probe reports them.
4. **Check-only seam on CoreAncestor only.** RecordRepairPassJob has no report-only mode, so a bypass there would write; it gets no
   seam. The CoreAncestor seam forces report-only. Task 061 should use the CoreAncestor seam.
5. **Rule 1 counts calls per consumer.** TodoGenerationService asks through its own helper, so the ArchTest requires four
   `IsSuppressedAsync("Rule N"` calls (Rules 1, 2, 3, 5); RecordRepairPassJob requires two (scheduled and on-demand scans);
   AppOnlyDocumentAnalysisJobHandler requires its `SuppressedReasonCode` branch.
6. **RAG handler extra read.** One retrieve of two columns per RAG index job (a Service Bus job, not an interactive path), so the
   NFR-04 stop did not apply. A failed read fails the job and it retries.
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
- **Owner decisions E-2 to E-5** (access reconcilers, Rule 2 after release, invoices, RecordSyncJob) and the two watermark/starvation
  notes: see the consumer note.
- **Pending coordination:** EvaluateActionJobHandler (#4263), MembershipReconciliationJob and PlaybookSchedulerJob (#1507, #4196).
  Guard them after those PRs merge; PR #4263's new `RecalculationJobHandler` will fail rule 2 on merge until classified.
- Full BFF unit suite not run (brief).
