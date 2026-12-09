# Task 021 — defer the post-send tail for interactive sends (notes)

Status: see the POML `<status>`. Rigor FULL (bff-api, .cs). Model opus @ high. Steps directional.

## Conflict check (2026-12-08)

- No open PR (41 checked) changes `Services/Communication/**`, its tests, the route budgets or the communication guide.
- No master commit since the merge base (c73bc9803d) touches those paths. The two local `work/spaarke-intake-pipeline-r1*`
  branches have no diff under `Services/Communication/`.

## What changed

| Step | Before (deferred server senders only) | After |
|---|---|---|
| Who defers | Assign Task, budget inquiry, decision send-email / send-reminder | The same, plus every email through `POST /api/communications/send` (shared mailbox and user mode) |
| Guard | Refused attachments, an explicit thread, server-send options, system mail, non-email | Refuses server-send options, system mail, non-email. Attachments and an explicit thread are allowed (020 made the job read the sent versions and stamp the named thread) |
| Thread step | In the job (fallback: inline) | Interactive: inline before the enqueue (`ResolveThreadInline`); the job finds the row threaded and skips it. Server senders: unchanged (job) |
| Attachment rows | After the archive | Deferred sends: before the enqueue. Inline tail (non-deferred sends): unchanged order |
| Enqueue | After the opt-in read | After the attachment rows and the opt-in read; payload built by `PostSendPayloadFor` with `SentAttachments` |
| Enqueue fails (2 s bound) | Claim the lock, thread, archive, copies, rows, enrichment, index, arrived | The same, without a second thread step for an interactive send (it already ran) |
| Response | `archivedDocumentId`/`archivalWarning` null when queued | Unchanged (no new field) |

- New internal request member `ResolveThreadInline` (JsonIgnore, server-set). §11: **Existing** — `DeferPostSend`. **Extension**
  — turning `DeferPostSend` into an enum would change the three server senders' code; a second flag leaves them untouched.
  **Cost of doing nothing** — either the interactive sends leave the row unthreaded for seconds (not shown by `by-regarding`,
  verification §4.1 item 1), or the decision senders' commit request gains the thread step back (their tests assert it is not
  there).
- The endpoint sets both flags for `CommunicationType.Email`; a Message is not deferred.
- `DownloadAndBuildAttachmentsAsync(recordVersions: request.DeferPostSend)` is now live for interactive sends with attachments.

## Decisions and interpretations

- **Scope of "interactive":** `POST /api/communications/send` only (spec FR-01). Not changed: `POST /api/communications/send-bulk`,
  the MCP `spaarke_send_email` tool (calls `SendAsync` directly), Message sends, system mail, server sends.
- **Opt-in off:** when the sending account's `ArchiveOutgoingOptIn` is false, the response still says
  "Archival skipped: ArchiveOutgoingOptIn is disabled…" while the rest of the tail is queued. That is a fact known in the request
  (no archive is queued), and today's deferred senders already answer it. The acceptance criterion "null when queued" is read as
  "null when the archive is queued". Raised as an open question.
- **Token-bound stages:** none (parity table, task 020). The payload carries ids and flags only.
- **Send latency cost of the version pin:** an interactive send with attachments now makes two extra app-only Graph reads per
  attachment (driveItem version before and after the download). Count it against the 6 s target in task 041.
- **Known limit (from 020):** only the attachment content is pinned; the `.eml` attachment file name is the file's current name.
- **Known limit:** in-memory server attachments have no document; those sends are refused deferral and keep their tail inline.

## Consumers of `archivedDocumentId` / `archivalWarning` (step 5 re-grep)

Server side: `BudgetInquiryExecutor` (reads `ArchivalWarning` of its own, already-deferred send; unchanged) and
`DecisionActionExecutors` (reads the budget inquiry result's warning; unchanged). No client under `src/` (TypeScript) reads either
field; the MCP send tool does not read them. Escalation trigger 1 not fired.

## Route call budget (`communication-send`)

Measured on the route test (shared mailbox, filed to a matter, no attachments), same request before and after:

| | Dataverse | Graph | Service Bus | Metadata reads |
|---|---|---|---|---|
| Before (branch tip 0a904030a6) | 22 | 1 | 1 (`GateDecisionRecord`, queued by the inline tail) | 0 |
| After | 10 | 1 | 1 (`CommunicationPostSend`; the gate job now comes from the queued tail) | 0 |

The baseline file (`route-call-budgets.json`) is **not** changed: the ratchet allows lower counts, and recording the lower send counts
is task 010's job (the POML assigns it). Task 010 should lower `communication-send.dataverse` to 10 (reason: task 021 queues the tail).

## Tests

New, in `CommunicationPostSendTests` (one per criterion):

| Criterion | Test |
|---|---|
| 1 + 2 (shared mailbox, user mode: returns threaded before archive/enrichment) | `Interactive_ReturnsWithItsThread_BeforeTheArchiveAndEnrichment_WhichTheJobRuns` (theory, both modes) |
| 3 (attachments: queued after the rows; payload carries the versions read; the job's .eml holds them) — also the end-to-end test 020 left | `Interactive_WithAttachments_IsQueuedAfterTheirRows_CarryingTheVersionsItSent_AndTheJobsEmlHoldsThem` |
| 4 (into an existing thread) | `Interactive_IntoAnExistingThread_IsQueued_AndTheRowHasThatThreadOnReturn` |
| 5 + 7a (queue fails: inline once, fields filled; no stage twice) | `Interactive_TheQueueFails_TheTailRunsInlineOnce_AndTheResponseIsFilledAsToday` |
| 6 (null when queued) | asserted in the criterion-1 test |
| 7b (a body cannot set the flags) | `Interactive_ARequestBodyCannotSetTheDeferralFlags` |
| 8 (server senders unchanged) | existing tests, unchanged and passing |

Changed:
- `Deferred_OnAMessage_OrIntoAThread_IsRefusedBeforeAnythingIsSent` → `Deferred_OnAMessage_OrWithServerSendOptions_IsRefusedBeforeAnythingIsSent`.
  Justification: its "into a thread is refused" half asserted the guard FR-01 removes; the server-send case replaces it (the case
  that still keeps its tail inline).
- `RouteCallBudgetTests.CommunicationSend_…`: two assertions that the real route queues `CommunicationPostSend` and creates the
  thread before the enqueue. Justification: the only test that goes through `POST /api/communications/send`, so the only one that
  proves the endpoint sets both flags (review finding 2: without it, dropping `ResolveThreadInline` would pass every test).

**Fail-before proof** (production files reverted to the branch tip, tests kept): 6 of 8 failed — the three guard-refused sends
(`InvalidOperationException: A deferred post-send must be an email with no attachments, thread, …`), the criterion-1 theory
(`Expected h.ThreadCalls to contain a single item because the thread step runs in the request, but the collection is empty`, both
modes), and the route test (no `CommunicationPostSend` job; only `GateDecisionRecord`). The two that passed are negative tests that
hold before and after (the flags were never body-settable; Message and server sends were refused before too).
- Must-fire check for the route assertion: with the endpoint setting `ResolveThreadInline = false`, the route test fails
  (no thread write before the enqueue); restored, it passes.

## Placement and hygiene (root §10)

- Placement: in the BFF, in the existing send path and the existing `CommunicationPostSend` job (ADR-004 queue work, app-only per
  ADR-052). No new endpoint, service, DI registration, package, job type, queue or Dataverse column (NFR-05).
- New surface: one internal request member (`ResolveThreadInline`), justified above (§11).
- No package change, so no new CVE can come from this task.

## Review (independent adversarial review, opus; one full pass) and triage

| # | Finding | Class | Action |
|---|---|---|---|
| 1 | On-demand "Save to SharePoint" of a sent email archives the `.eml` without its attachments (outgoing rows carry no `sprk_graphitemid`); the archive bell points users there | F1, pre-existing, outside the touched path | Filed as ISS-002 in `notes/defer-issues.md`; GitHub issue pending (this run has no GitHub write access) — coordinator to file and link |
| 2 | Nothing tested that the route sets `ResolveThreadInline` | F2 | Fixed: route test asserts the thread write precedes the enqueue; must-fire checked |
| 3 | Build/test/publish-size results missing from notes | F4 | Fixed: see Results |
| 4 | No justification lines for the changed tests | F4 | Fixed: see Tests |
| 5 | The contract test host uses the real `JobSubmissionService` on a fake namespace: every successful route-level email send there now waits the 2 s bound and runs the inline fallback; the frozen success body pins the fallback shape | K2 | Reported (open question): giving that host a queue double changes the frozen success body, which is the owner's call |
| 6 | Opt-in off still answers "Archival skipped…" while the rest is queued | K1 | Open question (see Decisions) |
| 7 | Version pin: a failed version read bells instead of archiving; two extra Graph reads per attachment | K1 (owner decision #archive-pin) | Recorded; count in task 041 |
| 8 | A failed inline thread step is retried by the job, not by the inline fallback | K2 | Same as today's inline behaviour |
| 9 | Cache and queue both failing can let a late job and the fallback both run | K2 | Existing design; durable guards hold |

Self review (code-review + adr-check): ADR-001 (endpoint stays thin: one `with`), ADR-004 (payload ids/flags/versions; idempotent
job unchanged), ADR-010 (no new interface or registration), ADR-052 (job app-only; no caller token leaves the request), ADR-007
(SPE through `SpeFileStore`). No violation.

## Results

- BFF build: succeeded, 0 warnings.
- Regression sweep `FullyQualifiedName~Communication|RouteCallBudget|BudgetInquiry|AssignTask|Decision|SendEmailTool`: 7725 passed,
  0 failed, 4 skipped (before the review-fix route assertion; that test re-run alone: passed).
- ArchTests: 3129/3129 passed.
- Publish size: see "Publish size" below.

## Open questions (for the owner / coordinator)

1. Opt-in off: keep "Archival skipped…" in `archivalWarning` while the rest of the tail is queued (today's behaviour), or null it
   to match the criterion's literal reading?
2. Contract test host (review finding 5): give it a queue double so its frozen success body shows the queued shape (both fields
   null) instead of the fallback shape? That changes a frozen contract body.
3. ISS-002 needs its GitHub issue filed.

## Publish size

`dotnet publish -c Release` of a `git archive` of each commit (`src/server`, `config`, `Directory.Build.props`, `global.json`) at
short paths, zipped with `Compress-Archive`:

- Fresh master 905dd6309f: 44,258,172 bytes, 186 files.
- Task 021 commit 8df2789bbd: 44,278,628 bytes, 186 files.
- Delta +20,456 bytes (+0.02 MB). It includes the whole project branch's difference from master (tasks 001-032 so far), not
  this task alone; this task adds no package or file (source only). Under the 55 MB review line.
