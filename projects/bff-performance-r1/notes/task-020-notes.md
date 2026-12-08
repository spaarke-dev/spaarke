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
    signal) instead of archiving an .eml with the attachments missing.
  - K2: if the process dies between the .eml create and the copies, a redelivery finds the .eml archived and makes no copies
    (the inline path is equally best-effort here).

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
