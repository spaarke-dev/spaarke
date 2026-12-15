# MigrationGuard consumers (task 016, FR-19)

> Written 2026-12-13 by task 016. Discovery: Grep over `src/server/api/Sprk.Bff.Api` for `IJobHandler`, `IScheduledJob`,
> `BackgroundService` and Service Bus processors, plus the readers of the landing tables. The job list below matches
> `tests/Spaarke.ArchTests/MigrationGuardConsumerGuardTests.cs` (`Guarded`) and `MigrationGuardConsumers.baseline.txt` exactly: every
> type the ArchTest discovers has one row here. Rows marked "(not discovered)" are hosted services or services that the ArchTest's
> discovery does not see (no `IJobHandler`, `IScheduledJob` or Service Bus processor field); they are listed for completeness.

## Discovery result

- 10 guarded consumers (under the POML's 25-consumer stop line).
- Every FR-19 subsystem has a consumer: Communication (the two sweeps), notifications and reminders (TodoGenerationService Rules 1
  and 3; PlaybookSchedulerJob pending), To Do (TodoGenerationService), document profile and index (AppOnly, RAG, bulk, catch-up),
  reconcile (CoreAncestor, RecordRepairPass; MembershipReconciliationJob pending), Signals and rules evaluation (Signals through
  task 041; EvaluateActionJobHandler pending). No STOP was needed for the count or for coverage.
- Landing tables (task 012, `docs/data-model/onboarding-landing-contract.md`): `sprk_organization`, `contact`, `sprk_matter`,
  `sprk_project`, `sprk_event`, `sprk_communication`, `sprk_document`. `sprk_invoice` is not one, and neither is
  `sprk_externalidentifier` (the owner dropped it from R1, Q-O5, 2026-12-10).

## Open-PR check (2026-12-13)

`gh pr list --state open` (35 PRs), then `gh api --paginate repos/spaarke-dev/spaarke/pulls/<n>/files` for each:

| PR | Branch / project | Consumer files it touches | Effect here |
|---|---|---|---|
| #4263 | work/spaarke-rules-engine-r1 | `Services/Rules/Evaluation/EvaluateActionJobHandler.cs`, `RecordCreation/RecordCreationService.Repair.cs` (not edited: the pass guards before calling Repair); adds `RecalculationJobHandler` | EvaluateActionJobHandler `pending-coordination (PR #4263)`. The new handler will fail rule 2 on merge until classified (intended). |
| #1507 | ontology task 131b | `Services/NotificationService.cs`, `Services/Ai/Membership/MembershipReconciliationJob.cs`, `Services/Ai/PlaybookSchedulerJob.cs` | Both jobs `pending-coordination (PR #1507)`. NotificationService is a sink, not a job. |
| #4196 | fix(ai) QueryDataverse node | `Services/Ai/PlaybookSchedulerJob.cs`, `Spaarke.Dataverse/DataverseWebApiService.cs` (lines ~1077-1290) | PlaybookSchedulerJob pending. This task edits DataverseWebApiService in another region (the event select near line 399 and the event mapper near line 2278); expect a clean merge. |
| #3963, #935 | other | ArchTests csproj, `tests/Spaarke.ArchTests/SourceScan.cs` | Neither file is edited here. |

## Guarded consumers

| Type | File | Entry method | Table(s) | How the facts arrive | On suppression |
|---|---|---|---|---|---|
| TodoGenerationService | `Services/Workspace/TodoGenerationService.cs` | `RunGenerationPassAsync` (Rules 1, 2, 3, 5) | sprk_event (1, 3, 5), sprk_matter (2) | Event list select gains `_sprk_importbatch_value` (`DataverseWebApiService.EventListSelect`); Rule 2 and 5 queries add `MigrationGuard.ColumnsFor` | `skipped++`, logged with rule, table, id and reason code |
| AppOnlyAnalysisService | `Services/Ai/AppOnlyAnalysisService.cs` | `AnalyzeDocumentAsync` | sprk_document | `GetDocumentAsync` column set gains `sprk_importbatch`, `sprk_contentnotmigrated` | Returns `AppOnlyDocumentAnalysisResult.Suppressed`; no status write, download, AI call or field write |
| AppOnlyDocumentAnalysisJobHandler | `Services/Ai/Jobs/AppOnlyDocumentAnalysisJobHandler.cs` | `ProcessAsync` | sprk_document (through the service) | The service's result | Completes the job: no retry, no re-index, no processed marker (a request after release still runs) |
| RagIndexingJobHandler | `Services/Jobs/Handlers/RagIndexingJobHandler.cs` | `ProcessAsync` / `IndexAsync` | sprk_document | `GetRowSuppressionAsync`: one retrieve of the two guard columns per job (background, not interactive) | Completes the job, nothing indexed, no processed marker. A row read that faults fails the job retryably (not poisoned, no bell); a row that no longer exists completes it quietly |
| BulkRagIndexingJobHandler | `Services/Ai/Jobs/BulkRagIndexingJobHandler.cs` | `ProcessSingleDocumentAsync` | sprk_document | OData `$select` gains `_sprk_importbatch_value,sprk_contentnotmigrated` | Counted skipped (also under ForceReindex) |
| UnindexedDocumentCatchUpJob | `Services/Ai/Jobs/UnindexedDocumentCatchUpJob.cs` | `HandleAsync` | sprk_document | Query column set | Not queued, not stamped; counted in `notQueuedReasons` under the reason code |
| CoreAncestorStampReconciliationJob | `Services/Dataverse/CoreAncestorStampReconciliationJob.cs` | `FindStaleAsync` (from `ExecuteAsync`) | landing children it stamps (sprk_event, sprk_communication) | Scan columns gain the guard columns the host has | Not reported or repaired; `suppressed` count. Seam: `ExecuteAsync(context, checkOnlyBatchId, ct)` for task 061 |
| RecordRepairPassJob | `Services/RecordCreation/RecordRepairPassJob.cs` | `RunTableAsync`, `RunOnDemandTableAsync` | every landing table it sweeps | `BuildScanQuery` adds `ColumnsFor(table)` | Not repaired; `suppressed` count |
| CommunicationThreadFilingSweepJob | `Services/Communication/CommunicationThreadFilingSweepJob.cs` | `SweepFilingAsync` | sprk_communication | `BuildEmailQuery` columns | Not reconciled; `filing.suppressed` |
| EmailArchiveCommunicationLinkSweepJob | `Services/Communication/EmailArchiveCommunicationLinkSweepJob.cs` | `SweepAsync` | sprk_document (email archives) | `BuildCandidateQuery` adds `sprk_importbatch` | Not linked; `archives.suppressed` |

Batch status reads are cached (Released and RolledBack for the process, other statuses 60 s), so a sweep adds at most one read per
batch per minute. A rolled-back batch does not suppress (owner decision 2026-12-14); a migrated event stays suppressed.
No guarded consumer is on a hot interactive path: all are jobs or the app-only profile service called from jobs.

## TodoGenerationService rules, post-release verdicts

| Rule | Reads | While unreleased | After release |
|---|---|---|---|
| 1 Overdue event | sprk_event | suppressed | A migrated event (`sprk_source` = 4) never fires. An imported non-history event fires as native. |
| 2 Budget alert | sprk_matter > 85 % | suppressed | **Fires** on a released imported matter, even if baselined or Don't Monitor. Escalated, E-3. No policy check added. |
| 3 Due soon | sprk_event | suppressed | As Rule 1. |
| 4 Invoice pending | sprk_invoice In Review | not guarded (no landing lookup) | **Fires** on an imported In Review invoice regardless of baseline or Don't Monitor; the current import rule lands invoices inactive or Approved. Escalated, E-4. |
| 5 Assigned event | sprk_event | suppressed | As Rule 1. |

## Baseline verdicts (not guarded)

| Type | Namespace | Verdict | Reason |
|---|---|---|---|
| SecureChildReconciliationJob | Services.Access | escalated | E-2 (access must fail closed) |
| SecureChildShareReconciliationJob | Services.Access | escalated | E-2 |
| SecureRootInheritanceJob | Services.Access | escalated | E-2 |
| AssignedAccessReconciliationJob | Services.ExternalAccess | escalated | E-2 |
| IdentityLinkReconciliationJob | Services.ExternalAccess | escalated | E-2 |
| EligibleApproverRefreshJob | Services.Finance | escalated | E-4 (post-release: Pending approval portions on imported In Review invoices) |
| RecordSyncJob | Services.Jobs | escalated | E-5 (watermark sync) |
| EvaluateActionJobHandler | Services.Rules.Evaluation | pending-coordination (PR #4263) | open PR |
| MembershipReconciliationJob | Services.Ai.Membership | pending-coordination (PR #1507) | open PR |
| PlaybookSchedulerJob | Services.Ai | pending-coordination (PR #1507, PR #4196) | open PRs; its notification playbooks are being retired by ontology 131 |
| SignalEvaluationTriggerHandler | Services.Signals | guarded-by-compiler-term (task 041) | Signals not edited here |
| SignalReevaluationJob | Services.Signals | guarded-by-compiler-term (task 041) | Signals not edited here (SignalEvaluator is their shared reader) |
| AssignTaskEmailJobHandler, GateDecisionRecordJobHandler, RecordProcedureDecisionJobHandler, TodoAssigneeOwnerReconciliationJob | Services.Signals | not-a-consumer | user actions or sprk_todo (not landing) |
| SpeContainerMembershipSyncJob | Services.Access | not-a-consumer | users and teams only |
| DeletedDocumentIndexSweepJob, MatterTypeIndexSyncJob, StaleIndexNameReindexJob | Services.Ai.Jobs | not-a-consumer | act only on existing chunks or product index stamps |
| InvoiceSubmissionRerunJobHandler | Services.Ai.Jobs | not-a-consumer | sprk_invoice |
| MembershipJunctionUpdaterHost | Services.Ai.Membership | not-a-consumer | product-write events |
| CommunicationJobProcessor, CommunicationPostSendJobHandler, InboundPollingBackupService | Services.Communication | not-a-consumer | user sends, new Graph mail |
| EmailDocumentFilingAlignmentJob | Services.Communication | not-a-consumer | rows the product mirror marked |
| CoreAncestorRestampJobHandler | Services.Dataverse | not-a-consumer | queued by product writes or interactive reads |
| DanglingRegardingPairReportJob | Services.Dataverse | not-a-consumer | report only |
| DocumentContainerMigrationJob, RelocationReleaseRetryJobHandler | Services.Documents | not-a-consumer | admin-run, product-started |
| ExternalAccessReconciliationJob, FlaggedUserPlacementJob, GrantExpiryReminderJob, NoAccessShareReconciliationJob, SecureRecordIsolationCensusJob | Services.ExternalAccess | not-a-consumer | grants, users, census |
| StoredFileReconcileJob, RecordRuleSetRetireJob | Services.Finance | not-a-consumer | not landing tables |
| IntakeEngineCompletionJobHandler, IntakeEngineCompletionProcessor, IntakeEngineTimeoutJobHandler, IntakeRunJobHandler | Services.Intake | not-a-consumer | a user's intake run |
| AssignedAccessCreateGrantJobHandler, BillingRuleDraftJobHandler, EbillingNotificationJobHandler, IncomingCommunicationJobHandler, InvoiceAttachmentClassificationJobHandler, InvoiceIndexingJobHandler, InvoiceParentRollupJobHandler, InvoiceSubmissionProcessingJobHandler | Services.Jobs.Handlers | not-a-consumer | user requests, new mail, invoices |
| InsightsIngestJobHandler | Services.Jobs.Insights | not-a-consumer | no landing table |
| ServiceBusJobProcessor | Services.Jobs | not-a-consumer | dispatcher; each handler carries its own verdict |
| DemoExpirationJob | Services.Registration | not-a-consumer | demo registrations |
| SpeDashboardSyncService | Services.SpeAdmin | not-a-consumer | SPE admin data |

Not discovered by the ArchTest (no job interface or processor field), recorded for completeness: ProfileSummaryWorker (calls
AppOnlyAnalysisService, guarded there), UploadFinalizationWorker (creates documents), IndexingWorkerHostedService (calls
`IFileIndexingService.IndexFileAppOnlyAsync` directly, `IndexingWorkerHostedService.cs:180`; it does not dispatch to the RAG handler.
Not a consumer: its queue holds only Office add-in uploads and the indexing stage `ProfileSummaryWorker` queues after profiling a
document the add-in just created, never a migrated row, and the profile stage is guarded in `AppOnlyAnalysisService`), IncomingCommunicationProcessor and MailboxDeltaReconciliationService (new Graph mail), NotificationService (a sink, in
PR #1507), SignalEvaluator (Signals), ITodoGraphSyncHandler (no caller).

## Escalations (owner decisions; no policy check added)

- **E-1 Signals and rules subsystem test.** The FR-19 acceptance item asks for a suppressed-row test per subsystem. Signals is task
  041's and the rules evaluator is in PR #4263, so this task has no test for that subsystem.
- **E-2 Access reconcilers left unguarded.** SecureChild*, SecureRootInheritance, AssignedAccess and IdentityLink reconciliation
  correct ownership and sharing. Skipping an imported row would leave it wrongly owned or shared while it is visible, which conflicts
  with "security fails closed". Also flag M-ON-9: on release, these jobs see the whole batch at once (stampede).
- **E-3 Rule 2 Budget Alert after release** fires on an imported matter even when baselined or Don't Monitor.
- **E-4 Invoices.** Rule 4 and EligibleApproverRefreshJob read sprk_invoice, which has no batch lookup; an imported In Review invoice
  would get a to-do and Pending approval portions regardless of baseline or Don't Monitor.
- **E-5 RecordSyncJob** syncs the records index by watermark. Guarding it would skip unreleased rows and the watermark would pass them,
  so they would never be indexed after release; not guarding it indexes unreleased imported matters. Needs a design decision.
- **Starvation risk (UnindexedDocumentCatchUpJob).** Suppressed documents stay in the job's filter (they are not stamped). It scans at
  most 5,000 rows per run, oldest first; a very large unreleased batch with old `createdon` values could fill that window run after run
  until release. Not observed; noted for task 022 / 061.
- **RecordRepairPassJob watermark.** Rows skipped while unreleased are behind the watermark after release and are not revisited by the
  scheduled pass; the bulk writer applies the create-time rules itself (task 015), and the admin on-demand run (052c) can sweep the
  batch's `createdon` window after release.
