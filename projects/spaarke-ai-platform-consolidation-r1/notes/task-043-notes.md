# Task 043 notes: index retry and catch-up sweep (FR-21, #3657)

Status for the caller: acceptance criteria 1-6 and 8 are met. **Criterion 7 (re-index a document whose profile completed after its last index) is NOT built: no existing column can tell the order, so per the owner's rule the work stopped there and this note reports it.** Options are in "Criterion 7: blocked".

## What changed

- `Services/Ai/PostUploadIndexingEnqueuer.cs`
  - `EnqueueIfApplicableAsync`: when the inline index attempt returns a failure or throws and the request names a document, `QueueRetryJobAsync` queues one app-only `RagIndexing` job through the existing `EnqueueAppOnlyIfApplicableAsync`, then sets `sprk_searchindexqueuedon` (producer-side lifecycle stamp, never the completion fields). The caller's result is unchanged (`Failed`, same reason), so Compose's `ComposeProfileDispatcher.Indexing` and the upload are unaffected. The retry never throws.
  - Retry key: `rag-index-{drive}-{item}-version-retry-{correlationId}` (a fresh id when the caller sent none). Source in the payload: `PostUploadIndexRetry`. 5 s budget for the enqueue and the stamp together, on its own token (a client that disconnected is not the reason the retry is lost; a slow queue cannot slow the upload by more than 5 s).
  - No document id: no retry (a queued job reads app-only and needs the row; the catch-up has no row to find). Logged and left, as before.
  - Failure logs (the inline failure, the inline throw, the retry outcomes, and the shared app-only enqueue failure) now carry document, drive and item ids, source, correlation id and the exception type name only. No file name, no exception message, no exception object (ADR-015).
- `Services/Ai/Jobs/UnindexedDocumentCatchUpJob.cs` (new). `IScheduledJob` `unindexed-document-catch-up`, cron `20 * * * *`, registered with `AddScheduledJob`, **Enabled=false by default**. Selection (one paged Dataverse query): active, drive id and item id set, `sprk_searchindexcompletedon` empty, created at or before now minus `GraceMinutes` (60), and `sprk_searchindexqueuedon` empty or older than `RetryAfterHours` (24); oldest first; 200 per page by cookie; at most 5000 rows read; at most `MaxDocumentsPerRun` (50, clamped 1-1000) jobs queued. Each document goes through `IPostUploadIndexingEnqueuer.EnqueueAppOnlyIfApplicableAsync` with key discriminator `catchup` (so a second run over the same state sends the same key), then `sprk_searchindexqueuedon` is set. Seam skips (empty, too large, no-text type) are counted per reason, not queued, and use no cap slot. One heartbeat per attempt (EventId 9657). Throws only when a retry could finish the work (Dataverse unreadable; the queue refused the first job of the run); a later refusal ends the run with a message and the next tick revisits the rest. Skips the whole run (and says why) when disabled, no tenant, AI search absent, or `Indexing:PostUploadEnqueueEnabled` is false. Not a continuation or a durable runner: it holds no state across runs and enqueues only the existing `RagIndexing` job type.
- `Infrastructure/DI/AnalysisServicesModule.cs`: options bind and `AddScheduledJob<UnindexedDocumentCatchUpJob>` after the stale-index job (`GetValue("Enabled", false)`).
- `appsettings.template.json`: `UnindexedDocumentCatchUp` section (Enabled false, MaxDocumentsPerRun 50, GraceMinutes 60, RetryAfterHours 24). That file and `docs/data-model/sprk_document-search-index-lifecycle.md` (below) were also being edited by the task 033 session, so they were left out of the main commit (`e03f5f2552`); 033 then committed (`e584b3e4f3`) with only its own hunks, leaving these two sections as the only uncommitted change in each file, and they went in a second commit (see the report).
- `Services/Ai/PublicContracts/RelocatedFileIndexing.cs`: comment only. `IndexBffUploadedDocumentAsync` already enqueues the app-only job and returns `Pending` when the enqueue is refused; the comment now says the catch-up repeats the refused enqueue.
- `docs/data-model/sprk_document-search-index-lifecycle.md`: new section "Documents never indexed (#3657)".
- Tests (compiled into `Sprk.Bff.Api.Tests`, advisory Tier 2): `tests/integration/regression/Issue3657_PostUploadIndexRetryTests.cs` (13) and `Issue3657_UnindexedDocumentCatchUpTests.cs` (26 cases).

## PR states (step 1)

- #3860: **merged** 2026-12-08 17:25 UTC. Comments and docs only on `PostUploadIndexingEnqueuer.cs` and `IPostUploadIndexingEnqueuer.cs` (plus `.claude/constraints/auth.md` and `sdap-auth-patterns.md`); no contract change, so escalation trigger 2 does not fire. My edits avoid the class remarks and the comment above "Dispatch via Service Bus". This branch is behind origin/master, so the first merge or rebase onto master still needs a look at those two files.
- #1507: **open**, base `task/ontology-131-retire-notification-playbooks`. It edits `AnalysisServicesModule.cs`; my insert is a block after the stale-index registration, away from the notification code it deletes.
- `/conflict-check` was not run (the PR owner runs it before the PR).

## Escalation triggers

1. App-only handler 403 on OBO uploads: **does not fire.** Since task 171 `FileIndexingService.IndexFileAsync` reads app-only whenever the request names a document, so the queued job reads the file exactly as the inline attempt did (`.claude/constraints/auth.md` task 171 lines 86-88). The retry is limited to requests that name a document for that reason. No user token is persisted, no guest app added.
2. #3860 contract change: does not fire (above).
3. ArchTest rejects the new job: see Checks (green).

## Criterion 7: blocked (needs an owner decision)

The rule: find "profile completed after last index" from an existing column; if none can tell the order, stop and report instead of adding a column. None can.

- The server-side profile writers (`AppOnlyAnalysisService`: `UpdateDocumentFieldsAsync` writes the profile columns, then `UpdateSummaryStatusAsync(Completed)` writes `sprk_filesummarystatus`) stamp **no date**. `DocumentProfileOutputMapper` writes names and summary text only; the Dataverse client mapping (`DataverseServiceClientImpl` ~1298-1332) has no date column for the profile; `AppOnlyDocumentAnalysisJobHandler` keeps Redis markers only.
- `sprk_filesummarydate` exists on `sprk_document` but only the browser client writes it (`DocumentRecordService.ts:246`), so it is empty for the app-only paths (external, Console, email, Office) that criterion 7 is about.
- `modifiedon` is bumped by every write, including the index stamp itself and any user edit, so it cannot say which of the two writes came last.
- `sprk_filesummarystatus` says the profile finished, not when.
- Re-checked on the resume (2026-12-08, after the restart): no C# in `src/`, no plugin, no solution workflow or flow writes `sprk_filesummarydate`; the only writer is `DocumentRecordService.ts` (browser). The date columns on `sprk_document` are `CreatedOn`, `ModifiedOn`, `sprk_CheckedInDate`, `sprk_CheckedOutDate`, `sprk_ClassificationDate`, `sprk_CreatedDateTime`, `sprk_EmailDate`, `sprk_FileSummaryDate`, `sprk_invoicedatehint`, `sprk_invoicereviewedon`, `sprk_LastHeartbeatUTC`, `sprk_LastModifiedDateTime`, `sprk_searchindexcompletedon`, `sprk_SearchIndexedOn`, `sprk_searchindexqueuedon`; none other is written by a profile writer.
- **A second reason a stamp comparison would be inexact even with `sprk_filesummarydate` filled in.** `FileIndexingService` reads the party names from the row after chunking and BEFORE the embeddings and the batch write (`ReadPartyNamesAsync`, then `IndexDocumentsBatchAsync`); the handler stamps `sprk_searchindexcompletedon` after that. A profile that lands between the row read and the completion stamp (the embedding time, seconds to a minute) has a date EARLIER than the completion stamp, so "profile date later than completion stamp" calls the document current while its chunks carry empty party lists. The order that matters is "profile written after the index READ the row", and no column holds the read time. Only a re-index queued by the profile's own completion (option 1) closes that window.

Options (not built; the choice is the owner's):
1. **Recommended: make the profile job re-queue the index itself.** After `UpdateSummaryStatusAsync(Completed)` on the app-only path, call `IPostUploadIndexingEnqueuer.EnqueueAppOnlyIfApplicableAsync` with a version discriminator (for example `profile-{documentId}`), the same thing the wizard path already does in `TryEnqueueDocumentProfileIndexingAsync`. No new column, no ordering question, exact instead of swept. Task 041's notes list it as its option (a). It touches `AppOnlyAnalysisService` / the handler, which are outside this task's files.
2. Stamp the existing `sprk_filesummarydate` on the server in `UpdateSummaryStatusAsync(Completed)` (code only, existing column), then compare it with `sprk_searchindexcompletedon`. A plain OData filter cannot compare two columns (a QueryExpression or FetchXML column comparison may be possible; not tried), and either way the comparison is blind to a profile that lands between the index's row read and its completion stamp (see above), and to every document profiled before the stamp existed. Not recommended without option 1's event.
3. A `modifiedon` heuristic. Not recommended: false positives on every edit, false negatives when the profile lands seconds after the index.

Until one is chosen, documents indexed before their profile on the app-only paths keep empty `organizations` / `people` on their chunks (task 041's note).

## Deviations and decisions

1. `current-task.md`, `TASK-INDEX.md`, the POML `<status>`, `.claude/**`: not edited (instructed). No message sent to any other session.
2. **Retry key is per attempt** (`retry-{correlationId}`), not the item's key. The handler marks the item's key processed for 7 days after any successful index, so the item's key would turn a retry of a re-saved document into a silent no-op. The catch-up's key is the fixed `catchup` discriminator, as the criterion asks (a second run uses the same key).
3. **`sprk_searchindexqueuedon` is written** by the retry and the catch-up. It is an existing column whose lifecycle meaning is "enqueued, not completed" and which nothing wrote before. Without it a document that can never be indexed would use a cap slot on every run, and a retry still in flight would be queued twice. Throttle: not re-queued for `RetryAfterHours`. No new column.
4. The shared app-only enqueue failure log was changed (it also serves the other app-only callers) so the failure log is ids and exception type only. Success and skip lines of that method still name the file; they are existing lines and not part of this change.
5. `RelocatedFileIndexing.cs` was listed "modify (:215-260)". Its logic needed no change; comment only.
6. Docs: `sprk_document-search-index-lifecycle.md` is not in the POML's file list. One justification line: it defines `sprk_searchindexqueuedon` and the job now writes it.
7. Tests beyond the stated contract (one-line reasons): cap clamp (0 and 10000) because the cap is the ADR-016 bound; scan-bound test because the bound is the starvation guard; stamp-failure and cancelled-caller-token tests because the retry must never fail or be lost with the upload; blank-correlation-id key test (code-review finding); registration default-off test because "Enabled=false" must hold at the host, not only in the job; heartbeat-once-per-attempt tests (ADR-036 A1 rule 5).

## Known limits (K-class; no fix round)

- K1. Files the seam skips by rule (empty, too large, a type with no text) and rows with a blank pointer are never stamped, so they match every run and use read budget (the stale-index job also leaves such documents with no completion stamp). A run reads at most 5000 rows, oldest first, and reports `scanLimitReached`; if that ever shows, they are crowding out newer documents. A fix needs a "skipped" marker (a new column, excluded) or a mime/size filter in the query that copies the enqueuer's private skip lists. I did not stamp them as queued: the lifecycle doc reads "only queuedon set" as "in flight".
- K2. `RagIndexingJobHandler` returns success without a stamp when the indexer returns `Skipped`. No producer returns that today (`FileIndexingService` skips no container since ebilling task 092), so nothing is affected; if one does, those documents are re-queued every `RetryAfterHours`.
- K3. If the handler indexes a file but the completion stamp write fails (it logs and still returns success), the catch-up re-queues the same key each day and the handler's 7-day marker makes it a no-op until it expires; the next run after that re-indexes and stamps. Self-heals within about 8 days.
- K4. `StaleIndexNameReindexJob` clears the completion stamp and queues a job but does not set `sprk_searchindexqueuedon`, so the catch-up (hourly at :20) can queue a second job for a document whose stale re-index is still in flight. Chunk writes are idempotent; the cost is duplicate embedding. Follow-up (not done, not this task's file): have the stale job stamp queuedon when it queues.
- K5. An inline attempt with no document id (OBO only) is not retried and the catch-up cannot see it.
- K6. The heartbeat prints `skipped=<reason|no>` like the sibling jobs (canonical shape), not a boolean.

## Placement Justification (for the PR; `.claude/constraints/bff-extensions.md`)

- Existing: `PostUploadIndexingEnqueuer` + `RagIndexingJobHandler` (the retry reuses them), `StaleIndexNameReindexJob` / `DeletedDocumentIndexSweepJob` (the shape). No scheduled job selects documents that never got a completion stamp (reuse-scan row 8, owner verdict).
- Extension: retry, yes (extends the existing enqueuer). Catch-up: no existing job can be extended: the stale-index job selects the opposite state, the bulk handler's idempotency skip would make repeats no-ops, and `ScheduledRagIndexingService` is a hand-rolled timer (ADR-052 §1, off by default).
- Host (ADR-052): the BFF on the ADR-036 host. Short, idempotent, bounded per run: one paged Dataverse read, at most the cap of Service Bus sends and Dataverse stamps; the indexing itself stays in the existing queue handler. No endpoint, no project, no package, not a durable runner.
- Cost of doing nothing: a document whose post-upload index attempt fails stays out of search until a user presses Send to Index.
- Publish size: about 450 lines of source and no package, so the delta is a few KB of IL. Not measured with a publish (the 60 MB budget is not at risk); the PR should say "delta under 0.1 MB, not measured by publish".

## Checks

- Intermediate (`--artifacts-path C:\code_files\art043`, now deleted): `Sprk.Bff.Api.Tests` filtered to `Issue3657`, `PostUploadIndexingEnqueuer`, `Issue3492`, `Issue3351`, `RelocatedFileIndexing`, `DocumentContainerRelocator`, `Issue3223`, `Issue3304`, `RagIndexingJobHandler`: 346 passed, 0 failed, 0 skipped. New tests alone: 13 + 26 = 39 passed. Existing `PostUploadIndexingEnqueuerTests`: 32 passed unchanged.
- `dotnet build Sprk.Bff.Api --no-incremental --warnaserror`: 0 warnings, 0 errors.
- `/code-review` (medium) on the six files: 7 findings. Fixed: retry budget cut from 15 s to 5 s; blank correlation id no longer falls back to the item's key; the retry now stamps `sprk_searchindexqueuedon` (stops a double queue with the catch-up). Known limits: K1 (starvation by skipped files, with the blank-pointer nit), K2 (handler skip with no stamp), K6 (heartbeat format). Re-run on the fix scope: the three fixes are covered by new tests; the affected suites were re-run (346 passed).
- `/adr-check`, done by hand against the key table plus `bff-extensions.md` (the skill is not in this session's skill list): ADR-001/052 (BFF host, no timer, no Functions), ADR-004 (identifiers only, per-document key), ADR-010 (no new interface), ADR-013 (stays inside `Services/Ai`, no new CRUD-to-AI dependency), ADR-015 (ids, counts, exception type), ADR-016 (paged, capped, 5 s budget), ADR-036 A1 (scheduled job, lease host, one heartbeat). No violation.
- Resume after the machine restart (2026-12-08, second agent): the uncommitted files were reviewed and rebuilt (`Sprk.Bff.Api.Tests` with `--artifacts-path C:\code_files\art043`, 0 warnings, 0 errors). Filtered run (`Issue3657`, `PostUploadIndexingEnqueuer`, `Issue3492`, `Issue3351`, `RelocatedFileIndexing`, `DocumentContainerRelocator`, `Issue3223`, `Issue3304`, `RagIndexingJobHandler`, `FileIndexingService`, `RegistrationModuleGate`, `ProfilePartyNames`, `ScheduledJob`): 414 passed, 0 failed, 0 skipped. New tests alone: 13 + 26 = 39 passed. No source or test change was needed on the resume; only these notes changed.
- Master check (step 10.6): `origin/master` is 143 commits ahead. It touches `PostUploadIndexingEnqueuer.cs` and `IPostUploadIndexingEnqueuer.cs` with comments only (#3860: the class remarks and the comment above "Dispatch via Service Bus"); this change edits neither place, so a rebase is expected to be clean. `AnalysisServicesModule.cs` is not changed on master; PR #1507 (open, base `task/ontology-131-retire-notification-playbooks`) still lists it.
- `tests/Spaarke.ArchTests`, final run in-repo (Debug, no `--artifacts-path`): 3139 passed, 0 failed, 0 skipped (10 min 19 s). That includes `NoThirdDurableHostGuardTests` and `WorkloadPlacementGuardTests`, so escalation trigger 3 does not fire.
- Not run: live search, dev run of the job (task 044), a publish-size measurement.

## Owed items

- Task 044 (uac-r2): enable `UnindexedDocumentCatchUp` in dev (`UnindexedDocumentCatchUp__Enabled=true`) only on the owner's go, after the first run's size is known (set a low `MaxDocumentsPerRun` first). Notice text for that session: "Task 043 added the unindexed-document catch-up job, off by default. It queues an indexing job for every active document with a file and no `sprk_searchindexcompletedon` older than 60 minutes, at most `MaxDocumentsPerRun` per run, hourly. Turn it on in dev when ready; no schema change, no new column."
- Owner decision on criterion 7 (options above). Until then the task's last acceptance criterion is open, so the POML status and the TASK-INDEX cell are not set to done by this session (they were not editable by it either).
- `AnalysisServicesModule.cs` overlap with PR #1507: this task adds one block after the stale-index registration (about 11 lines); #1507 deletes notification registrations elsewhere in the file. Rebase expected clean; check at merge.
- Follow-up for the stale-index job (K4).
- `/conflict-check` and the PR text (Placement Justification, publish-size line above, K-limits, the rework line below).
- Rework line for the PR: one pass; the three code-review fixes above were the only rework.
