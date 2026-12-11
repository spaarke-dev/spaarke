# Task 020 — post-send job parity (notes)

Status: completed (see the POML `<status>`). Rigor FULL. Parity table: `notes/p1-tail-parity.md`.

## Decisions

- No stage of the tail needs the caller's token (escalation trigger 1 not fired); today's deferred senders are unchanged
  (trigger 2 not fired). Detail in the parity table.
- The job keeps using `ArchiveExistingAsync`, extended with one optional argument (`archiveSentAttachments`) instead of a
  second archive method (root §11: extension over a new component). Null = the on-demand route, unchanged.
- The payload gains two members with defaults (`ArchiveAttachments`, `ThreadId`), so a job queued before the deploy still
  deserializes and runs as before.
- The payload is built by `CommunicationService.PostSendPayloadFor` (extracted from `TryEnqueuePostSendAsync`, no behaviour
  change) so the parity tests run the production payload, and task 021 reuses it.
- Requester shape: already equal (`(null, caller oid)` on both sides); now proven by test rather than changed.

## Conflict check (2026-12-08)

- No open PR changes `Services/Communication/**` or its tests.
- PR #3907 (word-add-in task 158) is MERGED to master but not in `work/bff-performance-r1`. It edits `ArchiveExistingAsync`'s
  row read and the same `ArchiveToSpeAsync(...)` call this task extends (drops `filedCommunication:`), plus both inline archive
  calls. Merging master into the project branch will give a one-line textual conflict on that call: keep master's form and
  add `sent?.Attachments, sent?.Sources` (named `sentAttachments:` / `sentSources:`).
- intake-pipeline-r1 branches (`work/spaarke-intake-pipeline-r1*`) are unmerged local branches; not inspected further.

## Review (self code-review + adr-check; independent adversarial review pending for the coordinator)

- ADR-004: payload carries ids and flags only (no bytes); every stage stays repeatable; the archive bell is unchanged (marker
  before create). Copies run only in the call that archived the .eml; a race that the re-check catches still reaches the copy
  pass, where ConflictBehavior.Fail on the deterministic path refuses a second file, so no second document is written.
- ADR-052: app-only throughout (the send's own app-only download behind the pointer check); no caller token in the job.
- ADR-007: bytes read and copies written through SpeFileStore only.
- Root §11: no new component; `ArchiveExistingAsync` extended, `PostSendPayloadFor` extracted (no behaviour change).
- Known limits (K-class, no defect on a real path today; task 021 decides):
  - K1: the job re-reads the attachments from their source documents seconds after the send. If a source is deleted or moved
    in between, the read fails, the job retries, and the final failure raises the archive bell (D-216, owner-accepted
    signal) instead of archiving an .eml with the attachments missing. (Review fix: the job now reads the recorded version of
    each attachment, see "Review fixes".)
  - K2 (superseded by the review fixes): the copies now run on `CancellationToken.None`, and a redelivery that finds the .eml
    archived creates the copies still missing. Only a crash inside one copy's upload-then-row pair can still leave that one
    copy's file without a row (the next run's upload refuses the existing name, logged).

## Results

- Build: BFF and test project build, 0 warnings.
- Tests: `CommunicationPostSendTests` + `BudgetInquiryEmailFilingTests`: 91/91 pass (first run 3 failed: the harness's
  container resolver could not decide an attached source's container, so the copy step skipped; fixed in the harness with
  the same pointer world `OutboundAttachmentArchiveTests` uses).
- Publish size (`dotnet publish -c Release`, zipped with Compress-Archive): master d2b48b089e 44,258,973 bytes (186 files);
  this branch at a04d02c5ac 44,159,574 bytes (186 files). Delta -99 KB, which comes from master's 123 newer commits; this task
  adds no package or file (source-only change). Under the 55 MB review line.
- Regression sweep (`FullyQualifiedName~Communication|BudgetInquiry|AssignTask|Decision`): 7520 passed, 0 failed, 4 skipped.

## Test scope

One parity test per case (attachments + ArchiveToSpe [both send modes], D-217 filed send, thread [row threaded / explicit
thread left unstamped], user-mode final failure bell, redelivery). The thread test's second row covers the new `ThreadId`
member (otherwise untested behaviour). Harness additions: source documents, attachment-row query, ConflictBehavior upload.

## Review fixes (2026-12-08, owner decision #archive-pin)

Findings F1 (+3, +5), F4 and K3 of the independent review. Deferral is still off; task 021 switches it on.

**F1 — the job archives exactly the attachments that were sent.**
- Payload: new member `SentAttachments` = `[{ DocumentId, VersionId }]` in send order (ids and version ids only, ADR-004),
  default null, so a job queued earlier still reads. Built by `PostSendPayloadFor(..., sentAttachments)`; the send passes its
  attachment sources from `TryEnqueuePostSendAsync`.
- How the version is recorded: `DownloadAndBuildAttachmentsAsync(recordVersions: request.DeferPostSend)` reads the file's
  current Graph driveItem version id (`SpeFileStore.GetCurrentVersionIdAsync`, app-only) before the content download and
  again after it. Equal → that id is recorded; moved or unreadable → null (the send never fails for it). Unreachable until 021
  lifts the `DeferPostSend` guard for attachments (see p1-tail-parity note 1).
- How it is read: `ArchiveExistingAsync(..., sentAttachments)` → `DownloadAndBuildAttachmentsAsync(pinnedVersionIds: …)` →
  `ReadPinnedVersionAsync`. Graph refuses the CURRENT version's content through the versions API, so: still current → read the
  file and check the version again after the read (ids only move forward); otherwise → `SpeFileStore.DownloadFileVersionAsync`.
  Not recorded, or the version is gone → 409 `ATTACHMENT_VERSION_UNAVAILABLE` → the job's existing poisoned path → the
  archive bell (D-216) at once, and nothing archived. Other read faults stay retryable (502), then the bell.
- The attachment rows are no longer read by the job (closes finding 3: missing rows; finding 5: order ties). The send already
  applied the 35 MB limit to these exact versions, so it is not re-applied against today's file size.
- Root §11 for SpeFileStore: no new method — `GetCurrentVersionIdAsync` and `DownloadFileVersionAsync` already exist (app-only,
  used by the document version route and Compose). Only change: `GetCurrentVersionIdAsync` is now `virtual`, as its sibling
  `DownloadFileVersionAsync` already is, so the module-boundary test double can substitute it. Existing: both methods.
  Extension: reused as-is. Cost of doing nothing: the job's tests cannot model a file that changed after the send.

**F4 — the copies run on `CancellationToken.None` and complete on redelivery.** `ArchiveSentAttachmentCopiesAsync` runs the
copy step on None (as inline `afterSendCt`). On a redelivery that finds the .eml archived (also when another archive finished
meanwhile), it counts the existing copy documents per name (`sprk_document`, source type Email Attachment, related to the
communication) and `ArchiveOutboundAttachmentsAsync(existingCopies)` creates only the missing ones, keeping the stored names of
the skipped ones reserved so the rest get the names the first run would have given them. The misleading comment and K2 are
fixed.

**K3** — a literal pre-020 payload JSON (no `ArchiveAttachments`, `ThreadId`, `SentAttachments`) runs as before.

**Tests (new, `CommunicationPostSendTests`):** pinned version archived after the file changed (.eml and copy); unreadable
version → bell, nothing archived (version gone / not recorded); missing + extra row and send order do not change the .eml;
host stop during the copies → copies complete, redelivery makes no second; run stopped after the first copy → redelivery makes
only the missing one; old payload. Harness: a versioned file store (Graph's current-version refusal modelled), the copy-count
query; the attachment-row query removed (nothing reads it).

**Fail-before proof:** with the old behaviour restored temporarily (row-based selection of current bytes, copy step on the
job's token, no redelivery completion), 6 of the 7 new tests failed — the main one with `Expected h.EmlText … to contain
"QlJJRUYtQllURVM=" because the .eml is the record of what the recipient received` (the job archived the edited bytes). The
old-payload test passed (compatibility, not a behaviour change). Restored, all pass.

**Results:** BFF and test project build, 0 warnings. `CommunicationPostSendTests|BudgetInquiryEmailFilingTests|
OutboundAttachmentArchive|SpeFileStore`: 128/128 pass. ArchTests: 3096/3096 pass. Publish size (`dotnet publish -c Release`
of a `git archive` of each commit, zipped with Compress-Archive): starting tip 3f6e0b9706 43,098,942 bytes (186 files); fix
commit 5f9e1dd362 43,104,901 bytes (186 files). Delta +5,959 bytes (source only; no package or file).

**Left for 021:** the send-side recording becomes live when the guard is lifted; 021 adds the end-to-end test that a deferred
send's payload carries the versions it read. The .eml's attachment file name is the file's current name (content pinned only).
In-memory server attachments cannot be pinned (their sends keep the tail inline).

## PR #3999 review fix (Codex)

**Defect (behaviour).** Two sent attachments share a name. The first run does not make the FIRST one's copy (its placement is
skipped, fail closed, or its upload or row fails; the loop goes on) and makes the SECOND. On redelivery F4's completion counted
the existing copies per own name (`sprk_filename`): one "brief.pdf" copy made the first attachment look done, so it was skipped
again and the second was copied a second time — refused as a name conflict, or a duplicate where the stored name differed. The
first copy was never made. It assumed the copies made are a prefix of the attachments that share a name. Also, a placement skip
in the first run did not reserve its stored name, so the second copy got the plain name and the two runs could disagree on names.

**Change (`CommunicationService.cs` only; no new column or job type, NFR-05).** `ArchiveOutboundAttachmentsAsync` plans every
attachment's stored name (`SpeUploadPath.UniqueFileName`) and document name (`SpeUploadPath.AttachmentDocumentName`, truncated
to 200 characters) up front, in order, for ALL attachments, including the ones later skipped. The upload and `sprk_documentname` use
the planned names. `CountAttachmentCopiesAsync` now reads the existing copies' `sprk_documentname` values as a multiset
(case-insensitive). An attachment is skipped only when a copy with its planned document name exists. Each skip consumes one match, so
identical planned names (the over-200-character case, which writes no suffix) behave as the old count did. The early return when
every attachment has its copy stays. Access, placement, owner and filing logic are unchanged.

**Naming change (deliberate, small).** A repeated name's n-th attachment is now always "name (n).ext", whichever others are
skipped. This applies inline as well. A skipped first copy now leaves the second as "name (2).ext", where before a placement skip
gave it "name.ext".

**Test (new, `CommunicationPostSendTests`):** `Copies_TwoAttachmentsShareAName_TheFirstFailedAndTheSecondWasMade_TheRedeliveryMakesTheFirst_AndNoSecondOfTheSecond`.
Both attachments are named brief.pdf. On run 1 the first copy's upload fails and the second is made as "brief (2).pdf". On
redelivery the first is made as "brief.pdf" with its own bytes, the second is not copied again, and there are exactly 2 copy
uploads. The harness has one more source document with the same file name (not attached by any other test).

**Fail-before proof:** with the previous `CommunicationService.cs` restored temporarily, the new test failed with `Expected
h.AttachmentDocuments.Select(… "sprk_documentname") to be a collection with 2 item(s) because each attachment has its one copy,
by the name its place decides, but {"brief (2).pdf"}`. The two existing `Copies_` redelivery tests passed both before and after.
With the fix restored, everything passes.

**Results:** the test project builds with 0 warnings. `CommunicationPostSend|CommunicationService|Archive|RouteCallBudget|SameName|
SpeUploadPath|SpeFlatUploadPath`: 611/611 pass. ArchTests: 3129/3129 pass.

## Access review (uac-r2, 2026-12-10)

**Fixes**

- Post-send job, archive step: a sent attachment that is gone or has no stored file (`ATTACHMENT_NOT_FOUND`, `ATTACHMENT_MISSING_SPE_REF`) is now a permanent outcome: the job is poisoned on the first delivery and the single archive-failure bell fires at once, with no retries.
- RAG indexing job: the message "Document storage could not be verified" (file not in a container its record may use) is now a permanent failure (dead-lettered at once) rather than retried for five deliveries.

**Known limits (recorded only, no code change)**

- (a) After the 8-second enqueue timeout at the attach endpoint (`DataverseDocumentsEndpoints.cs`, ~line 1151), the uploader may see a "could not be made searchable" bell even though the job was enqueued and then runs.
- (b) To-do attachments are now indexed on first attach with no parent record, so record-scoped search does not find them. Result trimming still applies to what a search returns.
- (c) `archivedDocumentId` and `archivalWarning` in the send response are null on interactive sends now (owner decision); no client reads them.

**Tests and fail-before proof:** `TheJob_ASentAttachmentIsGoneAfterTheSend_BellsAtOnce_WithoutRetries` (two cases, in `CommunicationPostSendTests`) and `ProcessAsync_IndexingFails_StorageNotVerified_ReturnsPoisonedOutcome` (in `RagIndexingJobHandlerTests`). Run against the unfixed source, all three failed with `Expected ... JobStatus.Poisoned, but found JobStatus.Failed`. With the fixes, `CommunicationPostSend|RagIndexing` passes 147/147; the BFF builds with 0 warnings.
