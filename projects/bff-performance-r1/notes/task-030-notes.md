# Task 030 — Attach endpoint enqueues app-only indexing; failure bell

Rigor FULL (bff-api, endpoints, .cs). Model Opus @ high. Steps directional. Parallel run: progress kept here and in the
POML status only (current-task.md and TASK-INDEX.md belong to the coordinating session).

## Step 1 — PR #3860 and the pointer check

- PR #3860 is MERGED to master but was not on `work/bff-performance-r1`. Its two BFF files
  (`IPostUploadIndexingEnqueuer.cs`, `PostUploadIndexingEnqueuer.cs`) were taken from master verbatim (they differed from
  the branch only by that PR), then this task's edits were made on top, so the docs agree with #3860 and the merge is clean.
- Pointer check for a just-attached document with no parent: `FileIndexingService.IndexFileAppOnlyAsync` calls
  `RecordContainerResolver.IsDocumentPointerContainerAllowedAsync(documentId, drive, item)`. The attach writes the pointer
  AND the bound item copy (`sprk_graphitemidbound`) in one update, after verifying the file sits in the derived container
  and the caller created the row and uploaded the item. Interim rule: binding matches, item creator == row creator.
  Strict rule: derived container. Neither reads the parent. The parent is decided in the job from the row (#1510).
  Escalation trigger 1 does not fire.
- Uploader (escalation trigger 2): the attach route refuses unless the caller (validated token oid) created the row and
  uploaded the item, so the caller IS the uploader. The route puts that oid in the job payload (`UploaderObjectId`); the job
  resolves it to the enabled systemuser at bell time (`NotificationService.ResolveSystemUserIdAsync`, as the archive bell's
  #3261 path). Data written by the BFF from a validated token: trigger 2 does not fire.

## Decisions

- The endpoint queues through the ADR-013 facade `IRelocatedFileIndexing.IndexBffUploadedDocumentAsync` (path C), not
  `IPostUploadIndexingEnqueuer` directly: the endpoint is CRUD code and `ADR013_PostUploadIndexingEnqueuerGuardTests`
  refuses the enqueuer outside `Services.Ai.*` / DI. The facade already wraps the same enqueuer for the other BFF upload
  routes; its request gained two optional fields (`UploaderObjectId`, `CallerTenantId`). No new interface.
- Tenant parity: the inline `index-file` route writes chunks under the caller's token tenant; the facade used the configured
  tenant. The attach route passes the validated token's tenant (`CallerTenantId`); every other caller keeps the config value.
- Enqueue only on a FIRST attach (`!AlreadyAttached`). A same-file replay returns before Graph is read, so it has no file
  name; its first attach queued the index, and the idempotency key `rag-index-{drive}-{item}` dedups anyway.
- File name and size come from the Graph read the attach already makes (`PointerAttachResult` gains two optional fields;
  no extra call). The extractor picks the format from the extension, so the name is required.
- The enqueue runs with `CancellationToken.None`: once the pointer is stamped a client disconnect must not leave the file
  unqueued. A thrown enqueue is logged at Warning and the attach still returns 200.
- Bell only when the payload names a document AND an uploader — only the attach route sets the uploader, so bulk/background
  re-index jobs (StaleIndexNameReindexJob, relocation, Office, email) never bell anyone.
- Final failure = the condition `ServiceBusJobProcessor` dead-letters on: `Poisoned`, or `Failed` with `job.IsFinalDelivery`.
- Bell marker `rag-index-bell:{documentId:N}` (7 days, as the archive bell), set before `CreateNotificationAsync`.
- The kind reaches the bell through a new optional `kind` parameter on `NotificationService.CreateNotificationAsync`, which
  writes the wire value into the appnotification's `data` JSON as `kind`. `NotificationKind` was a spine-only taxonomy;
  the new value sits in a new BELL section (no envelope, no outbox row). Client mirror: `BELL_NOTIFICATION_KINDS`.
- Bell text (fixed, names no record/file/content): title "A file you added could not be made searchable", body "The file is
  saved, but search and AI features cannot find it yet. Use Send to Index on the document to try again." Category
  `documents` (as the archive bell). No link (a link would need the rights probe the archive bell uses; not required here).
- Transition (until task 031): the wizards still call `index-file` inline, so a wizard file is indexed inline AND by the
  job. The job's index replaces the item's chunks (stale-tail trim, #3304): no duplicate chunks, only repeated work.

## Step 4 — four fields

`RagIndexingJobHandler` stamps `SearchIndexCompletedOn`, `SearchIndexed`, `SearchIndexedOn`, `SearchIndexName`
(`GetDefaultIndexName()`), the same four as `RagEndpoints` index-file. Covered by the existing
`ProcessAsync_SuccessfulIndexing_DualWritesNewAndLegacySearchIndexFields`; the attach payload goes through the same code.

## Tests (one per criterion; extras justified)

- `DocumentContainerRelocatorTests.PostDocumentFileRoute_ASuccessfulAttach_QueuesOneAppOnlyIndex_WithTheDocumentAndTheUploader` — AC1.
- `...PostDocumentFileRoute_ARefusedAttach_QueuesNothing` — AC4 (refused attach).
- `...PostDocumentFileRoute_AnEnqueueFault_DoesNotFailTheAttach` — AC4 (enqueue failure).
- `RagIndexingJobHandlerTests.FinalFailure_OfAnAttachQueuedIndex_BellsTheUploaderOnce_MarkerFirst` — AC3. Extra rows:
  delivery 2 (non-final → no bell: "exactly one on the final delivery") and no uploader (other producers never bell).
- `RagIndexingJobHandlerTests.FinalFailure_Redelivered_SendsNoSecondBell` — AC5.
- `EnvelopeSerializationTests.NotificationKind_RoundTrip...` new row — AC7 (wire value).
- AC2: existing dual-write test. AC6: existing attach/authorization tests unchanged and passing.
- `RelocatedFileIndexingTests.AnAttachedDocument_BecomesOneAppOnlyRagIndexingJob_...` — AC1 end to end through the facade
  into the real enqueuer (payload: document id, no parent, caller tenant, uploader). Extra, justified: the endpoint tests
  mock the facade, so this is the only proof the two new fields reach the job payload.
- Constructor change: 4 existing test files pass a `NotificationService` to `RagIndexingJobHandler` (no assertion change).

## Known limits

- K2: if the first attach's enqueue fails (Service Bus down) a same-file replay does not re-queue; the file is unindexed
  until Send to Index. Logged at Warning by the enqueuer. After task 031 removes the inline call this is the only silent
  path; flagged to the coordinator as an open question (an enqueue-failure surface would change the attach response).
- K4: `ResolveSystemUserIdAsync` folds a lookup fault into "no user"; on the final delivery that logs an Error and sends
  no bell (no retry is left in any case).

## Results (2026-12-08)

- `dotnet build` Sprk.Bff.Api.Tests (includes the BFF): 0 warnings, 0 errors.
- Scoped tests (RagIndexingJobHandler, DocumentContainerRelocatorTests, EnvelopeSerializationTests, RelocatedFileIndexingTests,
  DocumentModifiedByPersonWriteTests, VersionSaveAiRefreshSeamTests, NotificationService, PostUploadIndexingEnqueuer,
  PostUploadFollowUp, DataverseDocumentsEndpoints): 305 passed, 0 failed.
- Spaarke.ArchTests (full suite, incl. ADR013_PostUploadIndexingEnqueuerGuardTests): 3093 passed, 0 failed.
- `dotnet list package --vulnerable --include-transitive`: no vulnerable packages (no package added).
- Spaarke.Notifications: tsc OK, jest 5 suites / 31 tests, eslint clean.
- TASK-INDEX.md step 8 not done here: the coordinating session owns TASK-INDEX.md in this parallel run.
- Reviews: self code-review and adr-check (ADR-004, ADR-008, ADR-010, ADR-013 path C, ADR-052) done in-session; the
  independent adversarial review is pending for the coordinator.
- Publish size (Release, framework-dependent, zipped Optimal, fresh short-path worktrees): master d2b48b089e 42.21 MB, this commit b61ecc27e6 42.12 MB, delta -0.09 MB (-97,915 bytes). The branch base is work/bff-performance-r1, so the figure is branch-vs-master; this task adds no package.
