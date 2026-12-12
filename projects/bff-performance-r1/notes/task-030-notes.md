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

## Review fixes (2026-12-08)

Findings from the independent review of f9b7e55b4f + 6ea4e2851d, each fixed in scope.

- **F1 — parent cleared on a first index.** An attach-queued job with no parent, for a document row that names no record,
  replaced the chunks' parent with none, racing the wizard's own inline index of the same new file that kept the parent the
  wizard sent (the #3299 behaviour). Fix: an additive payload flag `FirstIndex` (`RagIndexingJobPayload`, carried by
  `UploadedDocumentIndexRequest` → `PostUploadIndexingRequest`; default false, old payloads unchanged), set only by the attach
  route. With it, the job replaces the parent only when the payload names one or the row names a record (a fail-closed "none"
  about a named record still clears); a row that names nothing leaves the parent alone. Every other producer keeps #3223.
- **F1 — attach could wait minutes on the queue.** The enqueue ran with `CancellationToken.None` and the SDK's default
  retries. Now it is bounded by `DataverseDocumentsEndpoints.AttachIndexEnqueueTimeout` (8 s; its own timer plus
  `WaitAsync`, not the request's token, so a client disconnect still does not stop it). Per decision #enqueue-fail, a fault, a
  "not queued" outcome or the timeout sends the uploader the `DocumentIndexFailed` bell at once (same fixed text, same
  `rag-index-bell:{doc}` marker set first, so a later job failure does not bell again), itself bounded by the same 8 s. The
  attach still answers 200 with the same body. The bell code moved to `RagIndexingJobHandler.RaiseIndexFailedBellOnceAsync`
  (internal static), shared by the job and the route; no new service.
- **F1 (low) — bell for a deleted document.** On the bell path the job now reads the row once
  (`IDocumentDataverseService.GetDocumentAsync`): gone (null) → no bell and no marker; a read fault does not prove it is
  gone, so the bell still goes.
- **K1 — missing tests** added: the bell on the poisoned branch; a same-file replay queues nothing and bells nobody.
- **Test hosts.** 030 added a required `IRelocatedFileIndexing` to the attach route, but the two HTTP hosts of that route
  (`DocumentFileAttachContractTests`, `RouteCallBudgetTests.AttachHost`) did not register it, so their attach requests
  answered 500 ("No service for type IRelocatedFileIndexing"). Both now register it and the two bell dependencies
  (`IIdempotencyService`, `NotificationService`); the budget host uses the REAL facade over the REAL enqueuer, so the job is
  counted at its Service Bus boundary.
- **Baseline edit (reviewed).** `route-call-budgets.json` `document-attach.serviceBus` 0 → 1: the one `RagIndexing` job task
  030 adds (`PostUploadIndexingEnqueuer.EnqueueAppOnlyIfApplicableAsync` → `SubmitJobAsync`). It was the only violation;
  Dataverse (7), Graph (1) and the metadata counts are unchanged.

Tests (one per finding):
- `RagIndexingJobHandlerTests.AFirstIndex_OfADocumentThatNamesNoRecord_LeavesTheParentAlone` (3 rows: first index + row names
  nothing → no replace; first index + row names a record → replace; no flag → #3223 unchanged).
- `RagIndexingJobHandlerTests.FinalFailure_ForADocumentThatNoLongerExists_SendsNoBell`, `...PoisonedIndex_OfAnAttachQueuedFile_BellsTheUploaderOnce`.
- `DocumentContainerRelocatorTests.PostDocumentFileRoute_AnEnqueueFault_DoesNotFailTheAttach_AndBellsTheUploader` (throws /
  answers not-queued), `..._AnEnqueueThatDoesNotAnswer_TimesOut_AndBellsTheUploader` (200 + bell within the bound),
  `..._AnEnqueueFault_AfterTheDocumentWasBelled_SendsNoSecondBell`, `..._ASameFileReplay_QueuesNothing`; the success test also
  checks `FirstIndex`. `RelocatedFileIndexingTests` checks the flag reaches the job payload.
- Fail-before proof: with the old behaviour put back in place (replace always, no existence read, no bell on enqueue failure,
  flag not sent) 6 of the new/changed tests fail (the F1 parent row, the deleted-document bell, both enqueue-fault rows, the
  timeout, the flag on the success test); with the fixes all pass. The poisoned-bell, replay and already-belled tests pass on
  both (coverage of behaviour that was already right). Under the true old code the timeout test could not finish at all (no bound).

Results:
- Sprk.Bff.Api.Tests build: 0 warnings, 0 errors. Scoped run (RagIndexingJobHandler*, EnvelopeSerializationTests,
  DocumentContainerRelocatorTests, RelocatedFileIndexingTests, DocumentModifiedByPersonWriteTests, VersionSaveAiRefreshSeamTests,
  RouteCallBudgetTests, DocumentFileAttachContractTests, PostUploadIndexingEnqueuer, NotificationService, PostUploadFollowUp,
  DataverseDocumentsEndpoints): 333 passed, 0 failed. Before these fixes `RouteCallBudgetTests` attach failed (500, see above).
- Spaarke.ArchTests: 3096 passed, 0 failed.
- Publish size vs the starting tip 3f6e0b9706 (Release, same worktree, zipped Optimal): 44,166,267 → 44,169,572 bytes,
  delta +3,305 bytes (+0.003 MB). No package added.

Known limits:
- K2: when the enqueue times out but the message did reach the queue, the uploader may get the bell although the job later
  indexes the file. Accepted by decision #enqueue-fail (a short bound beats a silent gap); the bell text tells them to use Send
  to Index, which is harmless on an indexed file.
- K4: `ResolveSystemUserIdAsync` still folds a lookup fault into "no user" (no bell, an Error log), on both paths.
