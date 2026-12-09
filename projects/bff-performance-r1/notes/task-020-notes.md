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
