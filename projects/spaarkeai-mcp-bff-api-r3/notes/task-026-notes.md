# Task 026 notes — spaarke_commit_record_create (FR-06, FR-15 b) + owner decision #4249

(Written by the task-execute run, an implementer sub-agent in the shared worktree. Per the brief: no merge of origin/master, no commit,
no TASK-INDEX / POML status edit, no publish-size measurement. The main session commits, measures publish size and sends uac-r2 the PR.)

## Part 1 — #4249: no file names in upload logs (owner decision, option A)

**Change.** `Infrastructure/Graph/UploadSessionManager.cs` (shared SDAP upload code). Every log line, trace tag and exception message on
the upload paths (`UploadSmallAsync` → `UploadSmallCoreAsync`, `UploadSmallToStagingAsUserAsync` (same core), `CreateUploadSessionAsync`,
the uncalled `UploadChunkAsUserAsync`) now carries the drive/container id, item id, size and extension instead of the path or file name:
- trace tag `filePath` → `fileExtension`;
- logs no longer pass the exception object (Graph's error text can echo the path): they log the exception type and Graph's message
  with the path and file name (plain and URL-escaped) replaced by `[file name]` (`WithoutFileName`);
- exception messages: 409 → `SpaarkeStorageException("A file with this name already exists in this location.", 409, code, inner)`;
  412/423/429 exceptions name `new item in container {id}` instead of the path; 403/400/5xx messages are scrubbed the same way.
- Unchanged: every exception TYPE, status and error code, the conflict behaviour, the retry-after, the inner exception.
- Helpers (same file): `ExtensionOf` (".pdf" or "(none)"), `WithoutFileName`, `UploadTargetIn`, `GraphMessageOf`, `SizeOf`.

**Regression test.** `tests/integration/regression/Issue4249_UploadLogsCarryNoFileNameTests.cs` (10 tests): a sentinel file name through
success, the 409 collision and six Graph errors (403, 400, 412, 413, 423, 429; Graph's error text itself names the file), the staging
upload and the upload-session create, over a real `GraphServiceClient` on a scripted handler subclass (no `Mock<HttpMessageHandler>`).
It asserts the name is in no formatted line, structured property, scope, activity tag or exception `Message` (not `ToString()`: the
attached inner Graph exception may carry Graph's own text — see the residual below), and that the drive/container, item, size and
extension ARE logged. Fail-before: 10/10 failed on the old file; 10/10 pass now. Review round: the extension is now logged only from a
closed list of file types (`.smith` in "J.Smith" would have been a piece of the name); any other tail is `(other)` — 2 more tests, failed
before the fix, pass after (12 in the file).

**Blast radius (for the PR).** `UploadSessionManager` is shared by every SPE upload: the Console wizards (OBO upload routes), chat
attachments, the Office add-ins (`OfficeStorageUploader`), Compose save, communication/email ingest, and task 022's staged save. Callers of
the changed messages were checked:
- OBO upload routes map the 409 through `ex.ToProblemDetails()` (detail = the redacted message): the new text still reads correctly.
- `OfficeStorageUploader` stores the 409 message in the Office job's error: still correct, now without the name.
- The shared client `UploadOperation.ts` builds its own "A file named … already exists" text on a 409 (it never reads the server detail),
  so the Console's visible message is unchanged.
- No code reads `EtagPreconditionFailedException.ItemId`, `DocumentLockedByWordException`/`GraphThrottledException` targets, or matches
  these messages; the tests that construct these exceptions build their own (`OfficeEndpointsContractTests`, `StagedDocumentPersistServiceTests`).
- Operations impact: upload failures in `UploadSessionManager` no longer carry a stack trace in its own log line (type + scrubbed message
  instead); callers that catch and log the rethrown exception still log it with its stack.

**Residual (K4, out of #4249's scope; file as a follow-up — main session, `/project-defer-issue-tracking`):** the Console upload routes
themselves (`OBOEndpoints.cs` ~119-121, ~298, ~424-426) still log the upload path, and the path is in the request URL (`/files/{*path}`),
so request telemetry carries it. The owner decision names `UploadSessionManager` only; the routes are a separate change. Also: the inner `ODataError`/`ServiceException` is still attached to the
thrown exception, so a caller that logs the exception object (`LogError(ex, …)`, e.g. OBO upload routes, `OfficeStorageUploader`'s
catch-all) could still log Graph's own text if Graph ever includes the name in it. Scrubbing those is a change to each caller.

## Part 2 — task 026: spaarke_commit_record_create

**Files.**
- New `Api/Mcp/LegalOperations/Records/CommitRecordCreateTool.cs` — app-only (`AppOnlyMeta`, visibility `["app"]`), ReadOnly false,
  Destructive false, Idempotent true, title, description 316 characters (≤ 1,024).
- `Api/ChildRecordEndpoints.cs` — the route's request build extracted into `internal static CreateAsCallerAsync(...)` returning
  `CallerCreate(Entity, Outcome?, Problem?)`; `CreateAsync` (the route) calls it and renders exactly as before.
- `Api/Mcp/LegalOperations/Records/RecordToolSupport.cs` — `CreateRefusalError(..., atCommit: false)`: commit wording ("nothing was
  created; the draft is kept"); codes and statuses unchanged.
- Ledger row in `tests/Spaarke.ArchTests/RouteAuthorizationGuardTests.Mcp.RecordsCreate.cs`; pins in `McpHostContractTests` (tools/list) and
  `McpCallerPathTests` (static schema: `action, draftId, idempotencyKey, payload`). No `McpToolAuthorization` change (app-only writes are not
  in `ModelCallableWrites`; `AppOnlyTools` lists read-only tools only).

**Step 1 decision — shared helper, not a reproduction.** `ChildRecordEndpoints.CreateAsCallerAsync` holds the accept-list, secure intent,
`MappingSourceOf` + probe, `OpenCreateAccessWindowAsync`, `CallerMetadataReadMemo.RequestScope.Of`, `RecordOwnerLookupCache.ForRequest`,
`RecordCreationPrincipal.ForCaller(DecisionAccessWindow.Of(http)?.CallerClient(user) ?? user, oid)`. Both the route and the tool call it,
so the per-request memos and the create window stay in `ChildRecordEndpoints.cs` (the guards `RequestMetadataScopeCallerGuardTests`,
`RequestOwnerLookupCacheCallerGuardTests`, `DecisionAccessWindowGuardTests` scan that file). One behavioural nuance: the route's create
window (`using var`) is now disposed when the helper returns rather than at the end of the route method; it is closed before the write by
the service either way (`AccessWindowClosedAtWrite`), and nothing after the helper reads it.

**Escalation trigger 1 judged not fired.** The memos and the window key on `HttpContext.Items` of the request: the MCP tool call is one HTTP
request for one caller, exactly like the route; the window is only opened for the real `DataverseUserClient` (as on the route). The tool
passes no mapping source (the widget has no Associate-To step, task 029 notes) so both tables infer it, as the route does with none named,
and never passes `secure` (out of scope).

**Design decisions (confirm at review).**
1. **Once per DRAFT, not per key (deviation from "idempotent per key").** The McpIdempotency entry is keyed by the draft id (per caller),
   fail closed with a pending entry; the fingerprint is the payload. Reason: a double press sends two keys, and both would read the draft
   (it is deleted only after the file saves) and create two records; keyed by the draft the second press waits/replays. Consequences:
   the same key (or any key) with the same payload returns the first record; another payload after the create is `mcp.idempotency_key_reused`;
   a refusal keeps nothing, so a corrected payload commits. `idempotencyKey` is accepted (optional) and not needed — **029 may send it or not**.
2. **Outcome unknown.** If `CreateAsync` throws (it can only after its fail-closed decision, i.e. around the one app-only write) the draft's
   key keeps `record.create_outcome_unknown` (500) and never creates again; the draft is kept (the user checks, or stages again).
3. **Argument shape (029 must match):** `{ draftId, action?: "commit"|"discard", payload: <Web API object>, idempotencyKey? }`; discard
   refuses `payload`. Result `{ id, number, title, consoleLink, warnings[] }` (id "D" lowercase); discard `{ draftId, discarded: true }`.
4. **Number and title** are read back AS THE CALLER (`RecordToolSupport.ReadCardAsync`, keys number/title); a failed read leaves them null
   (the record stands). Not stored in the retry entry (no field value in the cache); a replay reads them again.
5. **Warnings** are strings, like the route's: the service's own warnings, then per file "File i of n was not saved (code). Add it from the
   matter record." (or "was saved, but it was not queued … (code)"). No file name in warnings, logs or text (NFR-05); the widget already
   shows the staged names.
6. **Files and the draft delete run with `CancellationToken.None`** once the record exists (as McpIdempotency's remember): the record stands,
   so its files follow it even if the widget went away. Saves are sequential (022: per-request state).
7. **Discard reads first** (`GetAsync`, then `DeleteAsync`): the store's delete does not check the draft's end of life, so an expired draft
   that the cache had not yet dropped would otherwise be "discarded". Discard's retry entry is keyed by the draft id, so a repeated discard by
   the same caller is success; another caller's / tenant's / expired draft is `record.draft_not_found`.
8. The handler passes `persist.SaveAsync` as a delegate to `RunAsync` (as `spaarke_send_email` passes its send), so the tests drive the real
   `StagedDocumentPersistService` through task 022's rig.

**Not measured (escalation trigger 2 open, needs a live run).** NFR-01 (≤ 30 s for a 30 MB, 5-file draft): the saves are sequential uploads
of ≤ 10 MB each plus a document create, attach and two queue sends; no live measurement was possible here. Measure at the deploy point
(task 039 / dev deploy); if it does not fit, the trigger applies (owner decision on moving saves to a job). The commit lock is 5 minutes.

**Known edge — FIXED in fix round 1 (below):** discard used its own retry scope and could delete a draft under a running or finished commit. It now runs through the commit's key. 029 should still disable Cancel while a commit is in flight (the server now refuses it, `mcp.idempotency_in_progress`).

**Review round 1 (adversarial-reviewer, opus) — fixed:**
- F1 cancellation before the create kept the pending entry (outcome unknown for 24 h on a draft nothing was asked of): the draft read no
  longer takes the caller's token, and a cancel before the create returns a failure (the pending entry is forgotten) instead of throwing.
  Test `Commit_CallerCancelledBeforeTheCreate_CreatesNothing_AndLeavesTheDraftCommittable`.
- F1 `ExtensionOf` could log a piece of a name — allow-list (above).
- F1 key-reused / in-progress / unavailable answers said "use a new idempotencyKey"; the key is the draft, so they now use the commit's
  words (codes unchanged). Asserted in the key-reused test.
- F1 every 409 at commit said "could not decide who would own it"; only `OwnerUnresolved` does now, other 409s (`record_number_unavailable`)
  get a conflict text. Test `CommitRefusal_A409_IsWordedForItsKind_WithTheRoutesCode`.
- F4 mapped-field equality was not proven (no source seeded): new seam test
  `tests/integration/seam/RecordCreation/RecordCreationServiceMappingSeamTests.CommitRecordCreateTool.cs` — a project filed under a matter,
  through the route and the tool over the mapping harness's real resolver/probe/engine: both write the inferred `sprk_description`, rows equal.
- Fail-before: with the cancel, extension and 409 fixes reverted, 4 of the 5 new tests failed (the seam test passes on both — it pins the
  shared helper, not a fix); restored, all pass.

## Tests

- `tests/integration/data-mutation/Mcp/Records/CommitRecordCreateToolTests.cs` — tool create equals route create at the app-only write
  (matter and project; fields, owner, mapped values; result shape); files saved to the new record as the caller, linked, indexing queued,
  draft and files deleted; one file failing is a warning; same key replays; a second press with another key creates nothing; refusal then
  corrected payload; same draft other payload is key-reused; create fault is outcome-unknown and never retried; discard + repeated discard.
  `CommitRig` (same file) is the shared world: `RecordCreateHost` (024) + one `StagedSaveRig` (022) per file save.
- `tests/integration/auth/Mcp/Records/CommitRecordCreateAuthTests.cs` — another caller's / tenant's / expired draft → not found, nothing
  written; lost Create privilege and no AppendTo on a bound contact → the route's own reasonCode for the same payload, draft kept; writer-only
  (`sprk_matternumber`) and server-owned (`sprk_containerid`) columns → the route's code; no caller → UserContextRequired (commit and discard);
  app-only + hints; sentinel title and file names absent from every log line/property and from the text and warnings.
- **Seeding proof (caller-bound draft read):** `RecordDraftStore.MetaCacheId`/`FileCacheId` changed to drop the caller's oid →
  `Commit_AnotherCallersDraft_IsDraftNotFound_AndWritesNothing` FAILED (the other caller's commit found the draft and created); restored
  (byte-identical, `git diff` empty) → passes.
- **Fail-before (discard of an expired draft):** before the read-first change, `Commit_AnExpiredDraft_IsDraftNotFound_AndWritesNothing`
  failed (discard answered success); after, it passes.
- Test scope beyond the criteria: double press (decision 1), refusal-then-correct (decision 1), key reuse — each pins a branch of the
  once-per-draft rule.

## Owed
- uac-r2 caller-path review of the PR (POML; send local_94feedd9-4df1-43b0-b64b-8f530ca3626a the PR link) — main session.
- Publish-size delta against a fresh master build — main session (brief: not measured here).
- mcp-r2 file-ownership: covered by the owner's approval in mcp-r2's place (brief); no message sent from this sub-agent.

## Results (final, after review round 1)
- Affected suites (`.Mcp.`, ChildRecord, Issue4249, RecordCreationServiceMappingSeamTests, StagedDocument, UploadSessionManager, Def14,
  OBOEndpoints, OfficeEndpoints, SecureChildOwnership): 3014 passed, 0 failed, 13 skipped. Earlier wide run (Upload/Spe/Compose/
  Communication/DocumentContainer/OBO/Office included): 17150 passed, 0 failed.
- Full ArchTests: 3402 passed, 1 failed — `#2658: no modal ... literal-true open` at `src/client/widgets/spaarke-record-create/src/App.tsx:22`
  (task 029's widget, not this task's files). `SourceScanSnapshotTests` failed once during concurrent edits; passes on re-run.
- Conformance host (`run-conformance.sh`, Git Bash): exit 0, "all failures are expected".
- CVE (`dotnet list ... --vulnerable --include-transitive`): no vulnerable packages. No package change.
- `dotnet format whitespace --verify-no-changes` on every changed C# file: exit 0. BFF and test project build clean.
- Review: one adversarial-reviewer pass (opus); F1–F4 fixed above; K items recorded. No second pass run (tenant-isolation allows two;
  the reviewer found draft isolation sound and the fixes touch no isolation path) — main session may run it at PR.

## Fix round 1 (F1-a, F1-b and the K items)

**F1-a — discard serialised with the commit.** `CommitRecordCreateTool.cs`: discard now runs `McpIdempotency.RunOnceAsync(CommitScope, same per-draft key, failClosed: true, pendingEntry)`; the old `DiscardScope`/`DiscardEntry` are gone. One entry type, `RetryEntry`, gained `Discarded` and `PayloadFingerprint`. Because `RunOnceAsync` answers a fingerprint mismatch as `KeyReused` before it looks at the lock or at what the entry is, every call on a draft (commit and discard) now carries the same draft-wide fingerprint (`DraftFingerprint(wireId)`); the commit's payload fingerprint is kept inside its entry and compared in the commit's replay callback (so "same draft, other values after create" is still `mcp.idempotency_key_reused`, in the commit's words). McpIdempotency itself is unchanged. Answers:
- commit holds the lock (create + file saves): discard is `mcp.idempotency_in_progress`, worded "This draft is being created or discarded, so nothing was discarded"; draft and files untouched, the commit saves every file;
- commit finished with a record (also when its late draft delete failed): `record.already_created` (409) with the number in the text and `partial { id, number, consoleLink }`; nothing deleted. (The deleted-draft case reads the card as the caller; a failed read just leaves the number out.)
- commit outcome unknown, or its writer gone with the entry still pending (lock lapsed or process died): the draft IS deleted and the answer is isError `record.create_outcome_unknown` ("The draft was discarded, but Spaarke could not confirm whether the matter was created...") — 029 should show it as a warning, not as success;
- commit after a discard (also after a discard cut off while pending): `record.draft_not_found`; a repeated discard is success; a discard cut off while pending is finished by the next discard.
- The discard's delete and read use `CancellationToken.None` (a half-run discard would strand its pending entry).
Judgement calls: the in-progress message says "created or discarded" because a double discard collides too; a commit that collides with a running discard gets the same in-progress code. A commit with another payload while a first commit is still pending is now "in progress" (the lock decides) rather than key-reused; after the first finishes it is key-reused as before.

**F1-b.** `CreateAsCallerAsync(..., CancellationToken.None)`: the check just before it still answers a cancel before the create (`record.commit_cancelled`, nothing kept). A cancel during the decide no longer faults the decide into a 24 h outcome-unknown; the one write and the file saves run to their end.

**K items.**
- Idempotency is once per draft: decision row in `decisions.md`; `idempotencyKey` optional and unused.
- Outcome-unknown wording: "Spaarke could not confirm whether the matter was created, and this draft cannot be created again. Check whether the matter was created in Spaarke; to create it, start the create again."
- `NotStarted` is now `record.commit_cancelled` (HTTP 499 `Status499ClientClosedRequest`), no longer `record.draft_store_unavailable`; asserted in the cancel test. 029: treat it as "the request ended; press Create again".
- Concurrency: `Commit_TwoPressesStartedTogether_...` (two commits via `Task.WhenAll`, one create; the other answers in-progress or the replay) and the deterministic overlap `Commit_ASecondPressWhileTheFirstIsSavingFiles_IsInProgress_...` (file save held on a TaskCompletionSource, no sleeps). Both pass on the old code too (the commit lock already existed); they pin it.
- **For uac-r2 (review flag):** the commit payload is checked by `RecordTableRules` (the child-records route's own rules, via `CreateAsCallerAsync`), NOT by `RecordFieldSets`. FR-06 requires the route's request, so the tool accepts any column the route would; `RecordFieldSets` only decides the record type's table and the number/title read-back. If review wants the Copilot create limited to the field-set columns, that is an extra check in the tool (a design call).

**Tests (all in `tests/integration/data-mutation/Mcp/Records/CommitRecordCreateToolTests.cs`; rig gained `HoldFileSaves`/`FileSaveEntered`, `SeedEntryAsync`/`SeedCreatedEntryAsync`, `CancelOnFirstCallerRead`; the app-only writer now honours the token it is given).** Fail-before: with the cancel token passed to `CreateAsCallerAsync` again and discard back on its own (key-less) path, 7 of 20 failed:
`Discard_WhileTheCommitIsSavingFiles_...` (discard answered "The draft was discarded; nothing was created."), `Discard_AfterTheCommitCreatedTheRecord_IsAlreadyCreated_...`, `Discard_AfterACommitThatCreatedTheRecordButKeptTheDraft_DeletesNothing`, `Discard_AfterACommitWhoseOutcomeIsUnknown_...` (answered success "nothing was created"), `Discard_WhenTheCommitsWriterIsGoneWithItsEntryPending_...`, `Commit_CallerCancelsDuringTheDecide_...` (answered `record.create_outcome_unknown`), and `Discard_CallersDraft_...ARepeatedDiscardIsSuccess` (that one only because the key-less stand-in has no repeat memory). Restored: 20/20 pass. Also new and passing before and after: `Commit_AfterADiscard_IsDraftNotFound_...`, the two concurrency tests.

## Fix round 2

**1. Repeated discard after a half-finished discard.** `DiscardAfterEarlierAsync`, `entry.Discarded && entry.IsPending` branch: when the finishing delete answers not-found (`record.draft_not_found`, the draft already gone), the answer is now the normal `DiscardedResult`. Any other failure (store unavailable) is still answered as is. Test `Discard_WhenAnEarlierDiscardDeletedTheDraftButLeftItsEntryPending_IsSuccess` (seeded pending Discarded entry, no draft): failed before (answered `record.draft_not_found`).

**2. Commit lock duration — I did the linked-timeout variant (worst case is not bounded as a whole).** What bounds each call: the caller's Dataverse client (`AddHttpClient<IDataverseUserClient, DataverseUserClient>`, `SpaarkeCore.cs:100`) has no Timeout set, so .NET's 100 s default, no retry; the app-only Dataverse writer is the same; Graph (`GraphApiClient` + `GraphHttpMessageHandler`) is 30 s pessimistic across ALL attempts of one request (`GraphResilience:TimeoutSeconds`, 3 retries inside it). A create plus five saves is dozens of such calls, so the worst case is hours in theory and has no real bound. So:
- `CommitDeadline` = 4 min, a token of its own (NOT linked to the caller: a caller that goes away must still not strand the commit). The create (`CreateAsCallerAsync`) runs on it; the deadline is checked before each file's save (superseded by Fix round 3: a started save no longer takes the deadline token).
- Expiry during the create: the create throws, the existing catch keeps `RetryEntry.UnknownOf`, the answer is `record.create_outcome_unknown` (the one write may have happened). Expiry before a file's save starts: that file and every later one is a warning on the created record ("was not saved because creating the matter took too long. Add it from the matter record."); the record stands and the draft is deleted.
- `CommitLockDuration` 5 -> 15 min, comment with the numbers: after the deadline the tail is AfterCreateAsync, at most one started save, the draft delete and the result's card read (corrected in Fix round 3); realistic tail well under 3 min, so a live commit holds the lock with margin. If something did outlive it, a retry finds the pending entry with the lock gone and answers outcome unknown, never a second create (the commit's own entry replaces the pending one when it ends). Residual: that tail has no hard bound (the 100 s per-call timeouts only), so 15 min is margin, not proof.
- `RunAsync` gained a trailing optional `TimeSpan? commitDeadline` (tests pass a short one; the SDK handler passes none).
Tests: `Commit_TheCreateOutlastsTheDeadline_IsOutcomeUnknown_AndARetryCreatesNothing`, `Commit_AFileSaveOutlastsTheDeadline_IsAWarning_TheRecordStands_AndTheDraftGoes`; both failed before (commit never returns; 30 s `WaitAsync` guard). (Superseded by Fix round 3: both run on a fake clock.)

**3. Cancel tests now exercise the production cache semantics.** The test double `RecordingTenantCache` (`tests/unit/Sprk.Bff.Api.Tests/Services/Records/RecordDraftStoreTests.cs`) gained `HonourCancellation` (set-if-absent and compare-and-delete throw on a cancelled token first, as `TenantCache.cs:332/402`; default off, nothing else uses it) and an `OnSet(resource)` hook. Replaced `Commit_CallerCancelledBeforeTheCreate...` with three tests:
- `Commit_CallerAlreadyCancelled_ThrowsBeforeAnyLockOrPendingEntry_AndALaterCommitSucceeds` (the pre-cancelled call throws `OperationCanceledException`; a later commit with a live token creates once);
- `Commit_CallerAlreadyCancelled_LeavesNoLockOrPendingEntryBehind` (no `LockResource` / `RetryResource` key live; draft intact);
- `Commit_CallerCancelsAfterTheLockAndBeforeTheCreate_IsCommitCancelled_...` (hook cancels as the pending entry is stored: `record.commit_cancelled`, no create attempted, draft committable afterwards).
The old test body with `HonourCancellation = true` fails (the call throws instead of answering `commit_cancelled`), which is why the old test passed only on the ct-ignoring cache.

## Fix round 3

**F1 — a started file save is never cancelled by the deadline.** `CommitRecordCreateTool.SaveFilesAsync` now calls `save(..., CancellationToken.None)`. Cancelling a save in flight could cancel the SPE upload PUT after Graph committed the item and before the reply (`StagedDocumentPersistService.cs:291`), leaving an SPE file with no `sprk_document` (a later manual add then hits 409 `file_name_taken`), and reported the cancellation as `record_not_found` / `upload_failed` rather than "took too long". The `deadline.IsCancellationRequested` check before each file stays: files whose save has not started when the deadline passes get the "took too long" warning; the create still runs on the deadline token (outcome unknown on expiry). Each started save is bounded by its client's timeout (Dataverse 100 s, Graph 30 s across its attempts).
Corrected in the code comments and above: after the deadline the tail is `RecordCreationService.AfterCreateAsync` (restamp, inherited access permission, shares, team and grant enqueues; all on `CancellationToken.None`) plus at most one file save that had already started, then the draft delete and the result's card read. `CommitLockDuration` stays 15 min; it is margin, not proof (no whole-tail bound; a lapse leaves a pending entry that answers outcome unknown on retry, never a second create).

**F2 — deadline tests on a fake clock.** `RunAsync` gained a trailing optional `TimeProvider? time` (the SDK handler `CommitAsync` already received one and now passes it); `CommitDraftAsync` builds `new CancellationTokenSource(commitDeadline, time)`. `CommitRig` holds a `FakeTimeProvider Clock` (passed on every `RunAsync`, so every other test's deadline never fires) and a `CreateEntered` signal. No real-time deadline remains; the `WaitAsync(30 s)` calls are hang guards only (as elsewhere in the file).
- `Commit_TheCreateOutlastsTheDeadline_IsOutcomeUnknown_AndARetryCreatesNothing`: start, wait for `CreateEntered`, `Clock.Advance(CommitDeadline + 1 s)`, outcome unknown; retry creates nothing.
- `Commit_TheDeadlinePassesDuringAFileSave_TheStartedSaveFinishes_TheNextFileIsAWarning_AndTheDraftGoes` (replaces `Commit_AFileSaveOutlastsTheDeadline_...`): two files, file 1's save held on its gate, advance past the deadline, release; file 1 saved (`rig.Saves` has one), file 2 is the single "took too long" warning, one create, draft deleted.
- Fail-before: with `save(..., deadline)` restored, the reworked test failed (`rig.Saves` empty: the held save was cancelled and became an upload-failed warning); with `CancellationToken.None`, 40/40 CommitRecordCreate tests pass.

## Completion (2026-12-13)

Reviews: implementer's opus pass (5 F fixed) + independent opus pass (F1 discard vs in-flight commit, F1 cancellation stranding) + two scoped sonnet re-checks (round 2: K items; round 3: F1 in-flight save cancelled, F2 real-time deadline tests). Gates at commit: BFF build 0/0; affected suites 5,383 passed / 13 skipped; full ArchTests 3,403/3,403; conformance baseline OK. Open: NFR-01 30 s with a 30 MB 5-file draft needs a live DEV run (039); uac-r2 caller-path review at PR (RecordTableRules vs RecordFieldSets on the commit payload); OBO route path logging filed as #4270.
