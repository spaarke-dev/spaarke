# MigrationGuard consumers (task 016, FR-19)

> Written 2026-12-13 by task 016; updated 2026-12-15 (part C: owner decisions E-2 to E-5, Q-O5). Discovery: Grep over `src/server/api/Sprk.Bff.Api` for `IJobHandler`, `IScheduledJob`,
> `BackgroundService` and Service Bus processors, plus the readers of the landing tables. The job list below matches
> `tests/Spaarke.ArchTests/MigrationGuardConsumerGuardTests.cs` (`Guarded`) and `MigrationGuardConsumers.baseline.txt` exactly: every
> type the ArchTest discovers has one row here. Rows marked "(not discovered)" are hosted services or services that the ArchTest's
> discovery does not see (no `IJobHandler`, `IScheduledJob` or Service Bus processor field); they are listed for completeness.

## Discovery result

- 12 guarded consumers the ArchTest discovers (under the POML's 25-consumer stop line), and one it does not (DataverseIndexSyncService, section "Guarded, not discovered by the ArchTest").
- Every FR-19 subsystem has a consumer: Communication (the two sweeps), notifications and reminders (TodoGenerationService Rules 1
  and 3; PlaybookSchedulerJob pending), To Do (TodoGenerationService), document profile and index (AppOnly, RAG, bulk, catch-up),
  reconcile (CoreAncestor, RecordRepairPass; MembershipReconciliationJob pending), Signals and rules evaluation (Signals through
  task 041; EvaluateActionJobHandler pending). No STOP was needed for the count or for coverage.
- Landing tables (task 012, `docs/data-model/onboarding-landing-contract.md`): `sprk_organization`, `contact`, `sprk_matter`,
  `sprk_project`, `sprk_event`, `sprk_communication`, `sprk_document`, and `sprk_invoice` with the `sprk_importbatch` lookup only
  (owner decision E-4, 2026-12-14). `sprk_externalidentifier` is not one (the owner dropped it from R1, Q-O5, 2026-12-10).

## Open-PR check (2026-12-13)

`gh pr list --state open` (35 PRs), then `gh api --paginate repos/spaarke-dev/spaarke/pulls/<n>/files` for each:

| PR | Branch / project | Consumer files it touches | Effect here |
|---|---|---|---|
| #4263 | work/spaarke-rules-engine-r1 | `Services/Rules/Evaluation/EvaluateActionJobHandler.cs`, `RecordCreation/RecordCreationService.Repair.cs` (not edited: the pass guards before calling Repair); adds `RecalculationJobHandler` | EvaluateActionJobHandler `pending-coordination (PR #4263)`. The new handler will fail rule 2 on merge until classified (intended). |
| #1507 | ontology task 131b | `Services/NotificationService.cs`, `Services/Ai/Membership/MembershipReconciliationJob.cs`, `Services/Ai/PlaybookSchedulerJob.cs` | Both jobs `pending-coordination (PR #1507)`. NotificationService is a sink, not a job. |
| #4196 | fix(ai) QueryDataverse node | `Services/Ai/PlaybookSchedulerJob.cs`, `Spaarke.Dataverse/DataverseWebApiService.cs` (lines ~1077-1290) | PlaybookSchedulerJob pending. This task edits DataverseWebApiService in another region (the event select near line 399 and the event mapper near line 2278); expect a clean merge. |
| #3963, #935 | other | ArchTests csproj, `tests/Spaarke.ArchTests/SourceScan.cs` | Neither file is edited here. |

## Merge of master (2026-12-22)

Master merged 2026-12-23: `ReminderSweepJob` and `ReminderDeliveryJobHandler` (rules engine task 412) are `not-a-consumer` for the same reason as `MissSweepJob`: both read through `ReminderQuery`, which returns only Tasks with the engine stamps and the BFF's own app as creator.

`IpFactsChangedJob` (spaarke-ip-module-r1, 2026-12-27) is `not-a-consumer`: it starts only from change request rows the application wrote for a person's change of an IP right, IP rights are not a landing table, and it ships off.

PR #4263 is on master. `MissSweepJob` and `RecalculationJobHandler` are `not-a-consumer`: both select only Tasks the rules engine wrote (engine stamps, which contract row 1 refuses on a load, and the BFF's own app as creator); recalculation writes no landing row. **Owed:** `EvaluateActionJobHandler` is now editable here, so its `pending-coordination` line must become a verdict, agreed with spaarke-rules-engine-r1.

## Guarded consumers

| Type | File | Entry method | Table(s) | How the facts arrive | On suppression |
|---|---|---|---|---|---|
| TodoGenerationService | `Services/Workspace/TodoGenerationService.cs` | `RunGenerationPassAsync` (Rules 1, 2, 3, 4, 5) | sprk_event (1, 3, 5), sprk_matter (2), sprk_invoice (4) | Event list select gains `_sprk_importbatch_value` (`DataverseWebApiService.EventListSelect`); Rule 2 and 5 queries add `MigrationGuard.ColumnsFor`; Rule 4 adds `PresentColumnsForAsync("sprk_invoice")` (tolerant) | `skipped++`, logged with rule, table, id and reason code; Rule 4 skips before the approver read |
| AppOnlyAnalysisService | `Services/Ai/AppOnlyAnalysisService.cs` | `AnalyzeDocumentAsync` | sprk_document | `GetDocumentAsync` column set gains `sprk_importbatch`, `sprk_contentnotmigrated` | Returns `AppOnlyDocumentAnalysisResult.Suppressed`; no status write, download, AI call or field write |
| AppOnlyDocumentAnalysisJobHandler | `Services/Ai/Jobs/AppOnlyDocumentAnalysisJobHandler.cs` | `ProcessAsync` | sprk_document (through the service) | The service's result | Completes the job: no retry, no re-index, no processed marker (a request after release still runs) |
| RagIndexingJobHandler | `Services/Jobs/Handlers/RagIndexingJobHandler.cs` | `ProcessAsync` / `IndexAsync` | sprk_document | `GetRowSuppressionAsync`: one retrieve of the guard columns the table has, per job (tolerant since part C: none present, no read, not suppressed) | Completes the job, nothing indexed, no processed marker. A row read that faults fails the job retryably (not poisoned, no bell); a row that no longer exists completes it quietly |
| BulkRagIndexingJobHandler | `Services/Ai/Jobs/BulkRagIndexingJobHandler.cs` | `ProcessSingleDocumentAsync` | sprk_document | OData `$select` gains `_sprk_importbatch_value,sprk_contentnotmigrated` | Counted skipped (also under ForceReindex) |
| UnindexedDocumentCatchUpJob | `Services/Ai/Jobs/UnindexedDocumentCatchUpJob.cs` | `HandleAsync` | sprk_document | Query column set | Not queued, not stamped; counted in `notQueuedReasons` under the reason code |
| CoreAncestorStampReconciliationJob | `Services/Dataverse/CoreAncestorStampReconciliationJob.cs` | `FindStaleAsync` (from `ExecuteAsync`) | landing children it stamps (sprk_event, sprk_communication) | Scan columns gain the guard columns the host has | Not reported or repaired; `suppressed` count. Seam: `ExecuteAsync(context, checkOnlyBatchId, ct)` for task 061 |
| RecordRepairPassJob | `Services/RecordCreation/RecordRepairPassJob.cs` | `RunTableAsync`, `RunOnDemandTableAsync` | every landing table it sweeps | `BuildScanQuery` adds `PresentColumnsForAsync(table)` (tolerant: before task 012 the scan omits the columns and the pass keeps repairing) | Not repaired; `suppressed` count |
| CommunicationThreadFilingSweepJob | `Services/Communication/CommunicationThreadFilingSweepJob.cs` | `SweepFilingAsync` | sprk_communication | `BuildEmailQuery` columns | Not reconciled; `filing.suppressed` |
| EmailArchiveCommunicationLinkSweepJob | `Services/Communication/EmailArchiveCommunicationLinkSweepJob.cs` | `SweepAsync` | sprk_document (email archives) | `BuildCandidateQuery` adds `sprk_importbatch` | Not linked; `archives.suppressed` |
| EligibleApproverRefreshJob | `Services/Finance/EligibleApproverRefreshJob.cs` | `RefreshOneAsync` (from `ExecuteAsync`) | sprk_invoice (through the approval's invoice link) | The invoice link gains `PresentColumnsForAsync("sprk_invoice")` (tolerant; aliased `inv.sprk_importbatch`) | Skipped before any resolve or write; `suppressed` count; logged with approval id and reason code (E-4) |
| RecordSyncJob | `Services/Jobs/RecordSyncJob.cs` | `SyncEntityAsync` | sprk_matter, sprk_project, contact, sprk_invoice | `$select` gains `_sprk_importbatch_value` where `PresentColumnsForAsync` reports it (tolerant; `WithGuardColumnsAsync`) | Not indexed (`DropSuppressedAsync`); the watermark passes it (task 062 resyncs on Released); an unreadable batch holds the watermark before the record and is counted apart (`unreadableBatch` in the result, and in the run's message) (E-5) |

Batch status reads are cached (Released and RolledBack for the process, other statuses 60 s), so a sweep adds at most one read per
batch per minute. A rolled-back batch does not suppress (owner decision 2026-12-14); a migrated event stays suppressed.
No guarded consumer is on a hot interactive path: all are jobs or the app-only profile service called from jobs (and the admin records-index sync below, an on-demand admin call).

## Guarded, not discovered by the ArchTest

`MigrationGuardConsumerGuardTests` discovers `IJobHandler`, `IScheduledJob` and Service Bus processors only, so a guarded consumer that is none of them has no row in `Guarded` or in the baseline. It is listed here, and its tests are its proof.

| Type | File | Entry methods | Table(s) | How the facts arrive | On suppression |
|---|---|---|---|---|---|
| DataverseIndexSyncService | `Services/RecordMatching/DataverseIndexSyncService.cs` (reached from `Api/Admin/RecordMatchingAdminEndpoints.cs`) | `BulkSyncAsync`, `IncrementalSyncAsync`, `SyncRecordAsync` (all through `FetchAndTransformRecordsAsync` or the single read) | sprk_matter, sprk_project, contact, sprk_invoice (the records index's types that carry the lookup) | The same two helpers `RecordSyncJob` uses, so there is one copy: `RecordSyncJob.WithGuardColumnsAsync` adds `_sprk_importbatch_value` where `PresentColumnsForAsync` reports it (tolerant), and `RecordSyncJob.DropSuppressedAsync` drops the suppressed records of each page | Not indexed. The single-record sync logs the record id and the reason code (Information) and returns; a batch whose status cannot be read is skipped too (fail closed; run it again). No watermark on this path. After release an admin sync indexes the record as before: task 062's release resync can call this path (a bulk or incremental sync of the batch's types) as well as the job. Tests: `Issue3655_RecordsIndexOneWriterTests` (bulk, incremental, single; released, unreleased, unreadable, absent column) |

## TodoGenerationService rules, post-release verdicts

| Rule | Reads | While unreleased | After release |
|---|---|---|---|
| 1 Overdue event | sprk_event | suppressed | A migrated event (`sprk_source` = 4) never fires. An imported non-history event fires as native. |
| 2 Budget alert | sprk_matter > 85 % | suppressed | **Fires** on a released imported matter, even if baselined or Don't Monitor (E-3: tasks 041 and 045 own the fix; see 016-migration-guard.md "Follow-ups"). No policy check added. |
| 3 Due soon | sprk_event | suppressed | As Rule 1. |
| 4 Invoice pending | sprk_invoice In Review | suppressed (E-4: the invoice's `sprk_importbatch`) | **Fires** on a released imported In Review invoice regardless of baseline or Don't Monitor; the current import rule lands invoices inactive or Approved. |
| 5 Assigned event | sprk_event | suppressed | As Rule 1. |

## Baseline verdicts (not guarded)

| Type | Namespace | Verdict | Reason |
|---|---|---|---|
| SecureChildReconciliationJob | Services.Access | not-guarded (owner decision E-2: access must be correct from landing; sends nothing) | skipping an imported row could leave it wrongly owned |
| SecureChildShareReconciliationJob | Services.Access | not-guarded (owner decision E-2: access must be correct from landing; sends nothing) | skipping could leave an imported row shared wrongly |
| SecureRootInheritanceJob | Services.Access | not-guarded (owner decision E-2: access must be correct from landing; sends nothing) | skipping leaves imported children un-inherited |
| AssignedAccessReconciliationJob | Services.ExternalAccess | not-guarded (owner decision E-2: access must be correct from landing; sends nothing) | same access concern |
| IdentityLinkReconciliationJob | Services.ExternalAccess | not-guarded (owner decision E-2: access must be correct from landing; sends nothing) | an imported contact skipped stays unlinked |
| EvaluateActionJobHandler | Services.Rules.Evaluation | pending-coordination (PR #4263) | open PR |
| MembershipReconciliationJob | Services.Ai.Membership | pending-coordination (PR #1507) | open PR |
| PlaybookSchedulerJob | Services.Ai | pending-coordination (PR #1507, PR #4196) | open PRs; its notification playbooks are being retired by ontology 131 |
| SignalEvaluationTriggerHandler | Services.Signals | guarded-by-compiler-term (task 041) | Signals not edited here |
| SignalReevaluationJob | Services.Signals | guarded-by-compiler-term (task 041) | Signals not edited here (SignalEvaluator is their shared reader) |
| OnboardingBaselinePassJobHandler | Services.Onboarding | not-a-consumer | task 045: the baseline pass is about a batch's rows before they count, and writes only closed Signals; the Signal rules that read the rows carry task 041's term |
| OnboardingBaselineCatchUp | Services.Onboarding | not-a-consumer | task 045: starts SignalReevaluationJob, which has its own verdict; reads no landing row |
| AssignTaskEmailJobHandler, GateDecisionRecordJobHandler, RecordProcedureDecisionJobHandler, TodoAssigneeOwnerReconciliationJob | Services.Signals | not-a-consumer | user actions or sprk_todo (not landing) |
| SpeContainerMembershipSyncJob | Services.Access | not-a-consumer | users and teams only |
| DeletedDocumentIndexSweepJob, MatterTypeIndexSyncJob, StaleIndexNameReindexJob | Services.Ai.Jobs | not-a-consumer | act only on existing chunks or product index stamps |
| InvoiceSubmissionRerunJobHandler | Services.Ai.Jobs | not-a-consumer | queued only by a product action on an invoice, never by an import load (E-4 guards the scheduled invoice readers) |
| MembershipJunctionUpdaterHost | Services.Ai.Membership | not-a-consumer | product-write events |
| CommunicationJobProcessor, CommunicationPostSendJobHandler, InboundPollingBackupService | Services.Communication | not-a-consumer | user sends, new Graph mail |
| EmailDocumentFilingAlignmentJob | Services.Communication | not-a-consumer | rows the product mirror marked |
| CoreAncestorRestampJobHandler | Services.Dataverse | not-a-consumer | queued by product writes or interactive reads |
| DanglingRegardingPairReportJob | Services.Dataverse | not-a-consumer | report only |
| SystemAlertSweepJob | Services.SystemAlerts | not-a-consumer | counts failed queue messages, writes only `sprk_systemalert` |
| DocumentContainerMigrationJob, RelocationReleaseRetryJobHandler | Services.Documents | not-a-consumer | admin-run, product-started |
| ExternalAccessReconciliationJob, FlaggedUserPlacementJob, GrantExpiryReminderJob, NoAccessShareReconciliationJob, SecureRecordIsolationCensusJob | Services.ExternalAccess | not-a-consumer | grants, users, census |
| StoredFileReconcileJob, RecordRuleSetRetireJob | Services.Finance | not-a-consumer | not landing tables |
| IntakeEngineCompletionJobHandler, IntakeEngineCompletionProcessor, IntakeEngineTimeoutJobHandler, IntakeRunJobHandler | Services.Intake | not-a-consumer | a user's intake run |
| DurableRunJobHandler | Services.Ai.DurableWorkflows.Runner | not-a-consumer | a workflow run a person started over documents that person chose |
| RecordPrefillJobHandler | Services.Records.Jobs | not-a-consumer | pre-fills a user's Copilot draft from the files they attached (PR #4566); reads and writes the draft only, no Dataverse row |
| ContractEngineTimeoutJobHandler, ContractReviewJobHandler | Services.Ai.ContractEngine | not-a-consumer | a contract review a signed-in user started on one document (`StartAsCallerAsync`, `StartRedlineAsCallerAsync`); writes run records only |
| AssignedAccessCreateGrantJobHandler, BillingRuleDraftJobHandler, IncomingCommunicationJobHandler | Services.Jobs.Handlers | not-a-consumer | user requests, new mail |
| EbillingNotificationJobHandler, InvoiceAttachmentClassificationJobHandler, InvoiceIndexingJobHandler, InvoiceParentRollupJobHandler, InvoiceSubmissionProcessingJobHandler | Services.Jobs.Handlers | not-a-consumer | queued only by a product action on an invoice, never by an import load (E-4 guards the scheduled invoice readers) |
| InsightsIngestJobHandler | Services.Jobs.Insights | not-a-consumer | no landing table |
| IpWizardRunCompletionJobHandler | Services.Ip | not-a-consumer | reads and links only the rights of its own wizard run (family and run key); a load of the IP tables is refused. Judge it again before the IP tables open to loads (slice 4f) |
| CandidateResumeJob | Services.Rules.Execution.Intake | not-a-consumer | reads docket candidates only, rows this application created with its own seal and payload, and finishes the confirmation a person stored in one; acts on no landing row; ships off |
| RenewalCheckJob | Services.Rules.Sweeps.RenewalCheck | not-a-consumer | compares rights with their renewal rows and Tasks and writes only sprk_renewalcheck, its own table; it starts no evaluation, changes no landing row and tells nobody. Decide again when tasks 405m and 405o give it something to raise; ships off |
| OdpPollerJob | Services.Rules.Connectors.Odp | not-a-consumer | reads IP rights, not a landing table (a load of the IP tables is refused), and acts on no landing row; ships off. Judge it again before the IP tables open to loads (slice 4f) |
| TsdrPollerJob | Services.Rules.Connectors.Tsdr | not-a-consumer | reads IP rights, not a landing table (a load of the IP tables is refused), and acts on no landing row; ships off. Judge it again before the IP tables open to loads (slice 4f) |
| ServiceBusJobProcessor | Services.Jobs | not-a-consumer | dispatcher; each handler carries its own verdict |
| DemoExpirationJob | Services.Registration | not-a-consumer | demo registrations |
| SpeDashboardSyncService | Services.SpeAdmin | not-a-consumer | SPE admin data |

Not discovered by the ArchTest (no job interface or processor field), recorded for completeness: ProfileSummaryWorker (calls
AppOnlyAnalysisService, guarded there), UploadFinalizationWorker (creates documents), IndexingWorkerHostedService (calls
`IFileIndexingService.IndexFileAppOnlyAsync` directly, `IndexingWorkerHostedService.cs:180`; it does not dispatch to the RAG handler.
Not a consumer: its queue holds only Office add-in uploads and the indexing stage `ProfileSummaryWorker` queues after profiling a
document the add-in just created, never a migrated row, and the profile stage is guarded in `AppOnlyAnalysisService`), IncomingCommunicationProcessor and MailboxDeltaReconciliationService (new Graph mail), NotificationService (a sink, in
PR #1507), SignalEvaluator (Signals), ITodoGraphSyncHandler (no caller).

## Escalations and owner decisions (decided 2026-12-14 unless marked open)

- **E-1 Signals and rules subsystem test (OPEN).** The FR-19 acceptance item asks for a suppressed-row test per subsystem. Signals is
  task 041's and the rules evaluator is in PR #4263, so this task has no test for that subsystem. It waits for task 041 and PR #4263.
- **E-2 Access reconcilers left unguarded.** SecureChild*, SecureRootInheritance, AssignedAccess and IdentityLink reconciliation
  correct ownership and sharing. Skipping an imported row would leave it wrongly owned or shared while it is visible, which conflicts
  with "security fails closed". Also flag M-ON-9: on release, these jobs see the whole batch at once (stampede). **Decided:** they
  stay unguarded; access must be correct from landing, and they send nothing.
- **E-3 Rule 2 Budget Alert after release** fires on an imported matter even when baselined or Don't Monitor. **Decided:** tasks 041
  and 045 own the fix; no code in task 016 (016-migration-guard.md "Follow-ups").
- **E-4 Invoices.** Rule 4 and EligibleApproverRefreshJob read sprk_invoice, which had no batch lookup. **Decided:** task 012 adds the
  `sprk_importbatch` lookup to sprk_invoice (lookup only); Rule 4, EligibleApproverRefreshJob and RecordSyncJob skip an invoice of an
  unreleased batch. After release an imported In Review invoice still gets a to-do and Pending approval portions.
- **E-5 RecordSyncJob** syncs the records index by watermark. **Decided:** guarded; the watermark passes a skipped record, so the
  scheduled sync never revisits it; task 062 queues a resync of the batch's matters on Released (062 POML notes). The batch's projects,
  contacts and invoices are skipped too, so the resync should cover them (follow-up for 062). A record whose batch status cannot be read
  holds the watermark before it.
- **Scans with a cap (settled 2026-12-25, PR #4695).** UnindexedDocumentCatchUpJob and TodoGenerationService (Rules 1, 2, 3 and 5) leave the
 suppressed rows out in the query (`MigrationGuard.LeaveOutSuppressed`), so an import does not use up their cap; the per-row answer still
 decides. **Limit:** BulkRagIndexingJobHandler still reads its first N rows without a cursor, so suppressed documents WITH a file could
 crowd out newer ones. Its scheduled run is off by default and R1 documents carry no file. Settle it before an import loads documents
 with files while that run is on. TodoGenerationService Rule 4 has no filter in its query either (its per-row answer still holds):
 an import creates no invoices today; settle it before one does.
- **RecordRepairPassJob watermark.** Rows skipped while unreleased are behind the watermark after release and are not revisited by the
  scheduled pass; the bulk writer applies the create-time rules itself (task 015), and the admin on-demand run (052c) can sweep the
  batch's `createdon` window after release.
