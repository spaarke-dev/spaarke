# bff-performance-r1 — decision log

One entry per decision: date, decision, who, rationale, where it binds. Superseded entries are marked, never deleted.

## 2026-12-08 — R1: queue the post-send tail for all interactive sends {#r1}
- **Who:** owner. **Binds:** FR-01, design.md §3.
- Includes sends with attachments and sends into existing threads, under four constraints: thread step inline, enqueue after
  the attachment rows, archive parity with the inline `ArchiveToSpe` rule, archive failure visible (the existing D-216 bell).
- Rationale: ~14 s of the 19.2 s send is tail work the user does not wait for (verification "Revised savings").
  The fallback (enrichment concurrency) is not built.

## 2026-12-08 — R2: wizard indexing in the app-only background job {#r2}
- **Who:** owner. **Binds:** FR-02.
- Enqueued by the attach endpoint with the document id. Files become searchable a few seconds after Finish. The identity
  question is settled in code (the inline route already reads app-only with a document id).

## 2026-12-08 — R3: back off the `by-regarding` poll and pause it under a modal {#r3}
- **Who:** owner. **Binds:** FR-04, NFR-04; amends NFR-07 of `projects/messaging-communication-app-r1/spec.md`.

## 2026-12-08 — design-to-spec clarifications {#clarifications}
- **P2 failure surface:** one bell to the uploader on the job's final failed delivery, at most one per document (new
  notification kind, mirrored in `Spaarke.Notifications`).
- **P1 contract:** `archivedDocumentId` / `archivalWarning` stay in the response, null when queued; no "queued" flag.
- **P8 scope:** call-count guard (ratchet) + step-timing metrics on an existing Meter. The nightly App Insights p95 alert is a
  follow-up, because it needs a CI read identity (new infrastructure).
- **P3:** overlapping Create Matter's "distribute summary" and "send email" sends is part of P3.

## 2026-12-08 — Task 005: owner approved key use for the Retry-After spike {#d005}
- **Who:** owner. **Binds:** task 005 only.
- The dev Document Intelligence account has no custom subdomain, so identity sign-in is impossible; the owner approved
  reading the account key at run time for one read-only spike on repo fixtures. Result: build the manual poll loop (012).

## 2026-12-08 — Queued archive pins the sent version of each attachment {#archive-pin}
- **Who:** owner (chosen over: keep attachment archives inline; fail closed on any change; accept drift). **Binds:** FR-01,
  tasks 020 (fix round) and 021.
- The send records which attachment documents (ids, send order) and which file version of each it sent; the job archives
  exactly those versions and never reads the attachment rows to decide what to archive. If a recorded version cannot be
  read, the job raises the existing archive-failed bell (D-216) instead of archiving different bytes.
- Rationale: the archived `.eml` is the record of what the recipient received; an edit between send and job must not change it.

## 2026-12-08 — Document Upload wizard also relies on the queued index {#upload-wizard}
- **Who:** owner (chosen over a request flag that skips queueing for that wizard). **Binds:** FR-02 (amended), task 031.
- The attach route queues indexing for every first attach; the Document Upload wizard drops its inline `index-file` call
  like the Create wizards, and gets the failure bell. Avoids indexing each upload twice. Send to Index is unchanged.

## 2026-12-08 — Attach-time enqueue failure is shown to the uploader {#enqueue-fail}
- **Who:** coordinator, applying R2 "failure not silent"; reported to the owner. **Binds:** FR-02, task 030 fix round.
- If the attach route cannot queue the index job (fault or a short timeout), the uploader gets the same document-index-failed
  bell at once; the attach response is unchanged. Tenant for queued indexing = the caller's tenant, as the inline route did.

## 2026-12-08 — Concurrent wizard document chains approved by the access gate {#chains-ok}
- **Who:** uac-r2 (access gate review of task 032, commit 5a8391c808). **Binds:** FR-03, tasks 032 and 033.
- Up to 3 document creates/attaches at once under one parent need no serialising: each post-create step (I-1, I-16, sharee
  mirror, owner decision, membership event) writes only to its own new document, and an upload never provisions a container.
  Cap 3 accepted. Non-gate notes: cap the `/analyze` fan-out too (done in 032's fix round); each chain's failure is reported for
  its own file. Task 033 goes back to uac-r2 before merge.
- **Coordinator (from the 032 review):** 032 runs two phases (all uploads, then all document chains). Joining them into one
  per-file chain (upload → create → attach) is task 033's job; a criterion was added to 033.

## 2026-12-09 — Task 021: archive-off warning and the contract test queue {#d021}
- **Who:** owner. **Binds:** FR-01, task 021 fix round.
- When the sending account has archiving switched off, the send response keeps "Archival skipped…" on a queued send (it is
  accurate: nothing will be archived); null keeps meaning "queued, archive pending". FR-01's "null when queued" reads with
  this exception.
- The API contract test host gets a queue double, so its frozen success body records the queued shape production returns.
- **Coordinator (from the 021 review, fixed in the same round):** a send whose attachment version could not be pinned keeps
  its post-send work inline (the request holds the exact bytes) instead of queuing an archive that cannot succeed; the inline
  fallback stops if the queued job already finished.
- **Coordinator (task 033):** Create Matter's sends keep waiting for the counsel update when counsel is chosen (no UI offers
  counsel today; the cautious order stays).

## 2026-12-09 — Overlapping Finish steps approved by the access gate {#finish-overlap-ok}
- **Who:** uac-r2 (access gate review of task 033, commit 79c468787f). **Binds:** FR-03, task 033.
- Nothing in the overlapped Finish sequences needs to stay in order for access: sibling document creates (including the
  queued `.eml` archive) each decide their own row's access, and the Document Profile writer cannot change access. Project's
  secure-setup hold-back stays; other secure parents fail closed server-side if the client gets ahead. Detail:
  `notes/task-033-notes.md` § uac-r2 review.

## 2026-12-09 — Owner-configuration reads cached per send and per job run, approved by the access gate {#owner-cache-ok}
- **Who:** uac-r2 (access gate review of task 010). **Binds:** FR-06, task 010.
- The existing `RecordOwnerLookupCache` is reused per email-send request (`ForRequest`) and per post-send job delivery
  (`ForJobRun`, request rule: only found answers kept). Configuration keys only; never read by an access decision. Detail:
  `notes/task-010-notes.md` § uac-r2 review.

## 2026-12-10 — P4 extended to the Conversation Panel {#p4-panel}
- **Who:** owner ("Yes, extend P4", after the task 041 results). **Binds:** FR-04, NFR-03, NFR-04, task 035.
- Measured on dev (task 041, `notes/results-2026-12.md` § P4 finding): every `by-regarding` call comes from
  `CommunicationConversationPanel` (fixed 5 s poll on the Matter, Project, Service Request and Work Assignment forms; also
  while hidden). The control task 034 changed is on no form. The panel now polls through `useRegardingPoll` (reuse; one
  optional raw-result option on the hook, no new hook), pauses while its own conversation modal is open, and is deployed to
  dev with the owner's OK.

## #keep-test-matters — 2026-12-10

- Owner: keep the dev test matters MAT-000122 to MAT-000125 until the NFR-03 7-day re-read (on or after 2026-12-17);
  delete them, with their emails and documents, as part of task 090 after that.

## #daily-limit-read-fault — 2026-12-12

- Owner: when the sender account cannot be read, a shared-mailbox send keeps the current behaviour: it goes ahead without the daily
  limit and logs a warning. No code change. ISS-010 / #4167 closed as won't fix.

## #nfr03-no-wait (2026-12-13, owner)

No 7-day wait for NFR-03: dev traffic is too small to rank routes. Judge it on per-form poll behaviour; produce volume with synthetic, read-only load when needed. Result in `notes/results-2026-12.md` § NFR-03 closed: met.


## #keep-test-matters-final (2026-12-13, owner)

Keep test matters MAT-000122..125 and everything linked to them; nothing deleted. Listing (read-only, 2026-12-13): every sprk_matter relationship is RemoveLink, so a matter delete would not remove its emails, threads, documents or decision records. Supersedes the delete-at-090 plan in `#keep-test-matters`.

