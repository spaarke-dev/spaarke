# bff-performance-r1 - AI Implementation Specification

> **Status**: Ready for Implementation
> **Created**: 2026-12-08
> **Source**: design.md (rulings R1–R3 recorded 2026-12-08), `notes/assessment-verification.md` (binding corrections),
> `docs/assessments/bff-performance-2026-12.md` (evidence)
> **Portfolio**: [Project #3918](https://github.com/spaarke-dev/spaarke/issues/3918) · Epic [#425](https://github.com/spaarke-dev/spaarke/issues/425)

## Executive Summary

The Create-record wizards' Finish takes ~54 s on dev (MAT-000120: 51 s server, ~3 s client), and a 5-second timeline poll is
the largest consumer of BFF server time. This project makes the Finish ≤ 15 s (≤ 20 s when the email attaches the wizard
files) and removes that poll load by fixing a closed list of measured causes (P1–P9) at existing seams. It is a
**performance project with a 3-week execution timebox and stop rules**, not a code-quality program.

## Scope

### In Scope

Closed list. Adding an item needs the owner's OK with measured evidence and a saving (§ Stop rules).

- **P1** — Interactive email sends finish their post-send work (`.eml` archive, enrichment, participant index,
  communication-arrived) in the existing queued `CommunicationPostSend` job. (R1)
- **P2** — Create-wizard file indexing runs in the existing app-only `RagIndexing` job, enqueued by the document attach
  endpoint; a final failure reaches the uploader as one bell. (R2)
- **P3** — The Create wizards' Finish overlaps independent client steps (per-file chains, the email sends), keeping result
  order.
- **P4** — The `by-regarding` timeline poll backs off when idle and pauses while a modal owns the screen. (R3)
- **P5** — Spike only: Document Intelligence polling (Retry-After); build only if it saves ≥ 0.5 s per extraction.
- **P6** — Widen the existing `RecordOwnerLookupCache` to the send's repeated business-unit/team lookups.
- **P7** — Repeated caller-token metadata reads on interactive routes go through `CallerMetadataReadMemo`.
- **P8** — Per-route call-count budget guard (ratchet) and step timings emitted as metrics.
- **P9** — Small no-ruling items, shipped with the first task that touches their file.

### Out of Scope

- **Refactoring for its own sake**: no renames, file splits, style or "while I'm here" clean-ups. A defect found on the way is
  fixed if it is in a touched path (root `CLAUDE.md` §8.5), otherwise filed and reported — never silently absorbed into scope.
- **New infrastructure**: no new cache service, queue, job type, deployable, package or Dataverse column.
- **Access-model changes**: anything that changes who can see or do what goes to unified-access-control-r2 (uac-r2).
- **The record-create pipeline itself** (pre-create reads, inline grant, post-create step parallelism, attach-route access
  window; assessment §4.6): owned by field-mapping-server-write-path-r1 / uac-r2.
- **Routes measured but not traced** (`external/notifications`, `records/{table}/{id}/family`, the Office suggestion route,
  MCP p95): a follow-up trace each, after this project.
- **The nightly App Insights p95 alert** (P8's production signal): filed as a follow-up; it needs a CI identity that reads
  App Insights, which is new infrastructure (owner, 2026-12-08).
- **Enrichment concurrency** (the R1 fallback): not built, because R1 = yes.
- **Double text extraction** by the queued Document Profile job (background, not user-visible).
- Production load testing, Azure scaling, SKU or infrastructure changes.
- Test-suite growth beyond what each item needs plus P8's guard.

### Affected Areas

BFF (`src/server/api/Sprk.Bff.Api`):
- `Services/Communication/CommunicationService.cs` — `SendAsync` (~`:2496`), `SendAsUserAsync` (~`:3016`), the
  `DeferPostSend` gate (~`:2548`), `TryEnqueuePostSendAsync` (~`:4760`), `ArchiveToSpeAsync` (~`:3989`) — P1, P6
- `Services/Communication/CommunicationPostSendJobHandler.cs` — job stages, archive bell (D-216) — P1
- `Services/Communication/Models/SendCommunicationRequest.cs` (`DeferPostSend`, ~`:205`) — P1
- `Services/Communication/CommunicationEnrichmentService.cs` — P1 (moves into the job; no behaviour change)
- `Api/DataverseDocumentsEndpoints.cs` — `AttachDocumentFileAsync` (`MapPost("/{id}/file")` ~`:264`, handler ~`:1015`) — P2
- `Services/Ai/IPostUploadIndexingEnqueuer.cs`, `PostUploadIndexingEnqueuer.cs` (`EnqueueAppOnlyIfApplicableAsync`) — P2
- `Services/Jobs/Handlers/RagIndexingJobHandler.cs` — final-failure bell — P2
- `Services/NotificationService.cs`, `Services/Notifications/Envelopes/NotificationKind.cs` — P2 bell kind
- `Services/Ai/TextExtractorService.cs` (`CreateDocIntelClient` ~`:103`, waits ~`:866`, ~`:1096`) — P5, P9
- `Services/Dataverse/RecordOwnershipResolver.cs` (`RecordOwnerLookupCache` ~`:317`) — P6
- `Infrastructure/Dataverse/CallerMetadataReadMemo.cs` and the caller-token metadata sites in assessment §3.2 (chat tool
  handlers `Services/Ai/Handlers/Dataverse*RecordHandler.cs`, `EmailDraftToolHandler.cs`, `GridOverviewHandler.cs`) — P7
- `Services/RecordCreation/RecordCreationService.cs` (`StepTrace` ~`:2729`), `Telemetry/*Telemetry.cs` — P8 metrics

Shared client (`src/client/shared/Spaarke.UI.Components/src`):
- `services/EntityCreationService.ts` — per-file helpers, indexing call, stale comment (~`:211-214`) — P2, P3, P9
- `components/CreateMatterWizard/matterService.ts` (Finish ~`:184`, sends ~`:378-399`) and the Project, Event, Work
  Assignment and To Do wizard Finish sequences — P3
- `components/CommunicationTimeline/hooks/useRegardingPoll.ts` (and tests under `CommunicationTimeline/__tests__/`) — P4
- `src/client/shared/Spaarke.Notifications/src/types.ts` — mirror of the new bell kind — P2
- Consumer: `src/client/shared/Spaarke.AI.Widgets/.../CreateAnalysisWizardWidget.tsx` (~`:801-815`), `SummarizeAnalysisStep.tsx` — P3

Tests: `tests/integration/data-mutation/Signals/DecisionCommitCallProfile.cs` (generalised for P8), `tests/unit/Sprk.Bff.Api.Tests/`.

## Requirements

### Functional Requirements

1. **FR-01 (P1, R1)**: Every interactive email send (`POST /api/communications/send`, shared-mailbox and user mode, with or
   without attachments, new or into an existing thread) returns after the inline steps the response needs: send, Internet-
   Message-Id, `sprk_communication` create and stamp, attachment rows, and the **thread step** (resolve/create). The rest of
   the post-send tail (`.eml` archive, attachment-document archive, enrichment, participant index, communication-arrived) runs
   in the existing `CommunicationPostSend` job.
   - Acceptance:
     - The enqueue happens **after** the attachment rows exist; a send with attachments archives an `.eml` that contains them.
     - The job archives exactly the attachments the send sent: the payload carries their document ids in send order and the
       file version of each, and the job reads those versions, not the attachment rows. A version that cannot be read raises
       the existing archive-failed bell instead of archiving different bytes (owner 2026-12-08, `notes/decisions.md#archive-pin`).
     - The job's archive behaviour matches the inline path: the attachment-document pass runs only when the inline path would
       run it (`ArchiveToSpe` rule, including the D-217 auto-archive of a filed send that creates the `.eml` alone).
     - A sent message is never shown without a thread: the row has its thread before the response returns.
     - The response keeps `archivedDocumentId` and `archivalWarning`; both are null when the tail was queued; when the
       enqueue fails, the existing bounded inline fallback runs and fills them as today.
     - A final archive failure in the job raises the existing single archive bell to the sender (D-216); no second bell on
       redelivery.
     - The job runs app-only (ADR-052). Any tail step that needs the caller's token stays inline; the user-mode requester
       shape is carried so ownership and the bell recipient match the inline path.
     - Server senders that set `DeferPostSend` today (Assign Task, budget inquiry, decision send-email / send-reminder) behave
       exactly as before.
     - Negative: no tail stage runs twice for one send (inline and queued); a send whose enqueue fails is not left without
       its tail.
     - Server time of the send on dev ≤ 6 s (MAT-000120 shape).

2. **FR-02 (P2, R2)**: The document attach endpoint (`POST /api/v1/documents/{id}/file`) enqueues the existing app-only RAG
   indexing job for the document it just linked, through `IPostUploadIndexingEnqueuer.EnqueueAppOnlyIfApplicableAsync` with
   the document id; the Create wizards and the Document Upload wizard stop calling `POST /api/ai/rag/index-file`
   (Document Upload wizard added by owner decision 2026-12-08, `notes/decisions.md#upload-wizard`).
   - Acceptance:
     - The job stamps the same four document fields the inline route stamps (`sprk_searchindexed` and tracking fields).
     - On the job's final failed delivery, **one** bell goes to the person who uploaded the file, at most one per document
       (marker before create, as the archive bell does). The bell uses a new notification kind, mirrored in
       `Spaarke.Notifications`.
     - The Finish result no longer contains a per-file indexing warning; nothing about indexing is silent: success stamps the
       fields, final failure bells.
     - Every wizard that uses the shared helper changes together, and the Document Upload wizard too (it attaches through
       the same route); "Send to Index" is unchanged.
     - If the attach route cannot queue the job (fault or short timeout), the uploader gets the same bell at once; the attach
       response is unchanged and the attach never waits long on the queue (`notes/decisions.md#enqueue-fail`).
     - Negative: an attach that fails does not enqueue; a redelivered job does not double-index or double-bell.

3. **FR-03 (P3)**: The Create wizards' Finish runs independent steps concurrently.
   - Acceptance:
     - Each file's upload → document create → attach chain runs concurrently with the others, with a small cap (2–3).
     - Results (`uploadedFiles`, `createdDocumentIds`, per-file warnings) keep input order; the Analysis wizard's primary
       document (`[0]`) is the first file the user chose.
     - `onProgress` reports completed steps out of total, monotonically (redefined from `current: i+1`); every consumer's
       progress display still reads correctly.
     - `/analyze` calls are issued concurrently after the documents exist (P9 item).
     - An email that attaches no wizard file starts as soon as the record exists; one that attaches wizard files starts after
       the documents it attaches exist (never after indexing).
     - Create Matter's "distribute summary" and "send email" sends run concurrently when both are chosen.
     - `discoverNavProps('sprk_document')` runs during the uploads (P9 item).
     - All consumers change together: Create Matter, Project, Event, Work Assignment, To Do, and the Analysis wizard widget
       in `Spaarke.AI.Widgets`; their existing tests stay green, plus a 3-file test per changed sequence.
     - uac-r2 reviews concurrent document create/attach under one new parent before merge.

4. **FR-04 (P4, R3)**: `useRegardingPoll` backs off when idle and pauses while a modal owns the screen.
   - Acceptance:
     - After several consecutive unchanged polls the interval grows to ~30 s; a change in the returned list, the page
       regaining focus/visibility, or a user action on the timeline resets it to 5 s.
     - Change detection compares the returned list (no new BFF field unless needed; any new field is a §11 row).
     - Polling pauses while a modal owns the screen, including a Dataverse dialog (e.g. a Create wizard opened with
       `navigateTo`) in another frame, and resumes with an immediate poll when it closes.
     - The 7-day dev server-minutes of `by-regarding` drop so it is no longer the top route.
     - Sequenced after FR-01 (the thread stays inline, so a new message is visible on the next poll).
     - Negative: a hidden tab still pauses as today; a new message arriving while backed off appears within the backed-off
       interval or at once on focus.

5. **FR-05 (P5, spike)**: Read the Document Intelligence service's Retry-After on dev for real extractions; implement a manual
   poll loop under the same timeout token only if it saves ≥ 0.5 s per extraction. Acceptance: a short note with the measured
   Retry-After values and the decision; code only if the threshold is met.

6. **FR-06 (P6)**: The send's repeated owner/team-of-BU and by-name business-unit/team lookups read through the existing
   `RecordOwnerLookupCache`, with its scope widened to one send (inline part) and one job run (queued part).
   - Acceptance: no second cache mechanism; not-found and ambiguous results are never kept; the lookups for one send drop from
     today's repeats (4× owning team, 2×/archive by-name) to one each; uac-r2 reviews before merge.

7. **FR-07 (P7)**: Repeated caller-token entity-metadata reads on interactive routes (the chat tool handlers first) use
   `CallerMetadataReadMemo`. Acceptance: one read per table per request; the reads stay under the user's token (a table the
   user cannot see still fails before any write); never `MetadataService` for these sites.

8. **FR-08 (P8)**: Per-route budget guard and step timings.
   - Acceptance:
     - `DecisionCommitCallProfile` is generalised into a route-agnostic call profile counting Dataverse, Graph and Service
       Bus calls at the faked boundaries.
     - One budget test per hot route: matter create, document create, attach, send. Each asserts calls ≤ recorded budget and
       **zero duplicate metadata reads** per request.
     - Must-fire control (one extra `EntityDefinitions(` read fails) and must-not-fire control (current code passes).
     - Ratchet baseline: counts recorded per route; a PR may lower them, and raising one needs the baseline change in the
       same PR.
     - Create-pipeline step timings and the send stages are emitted as histograms with route/step dimensions on an existing
       `Telemetry/*Telemetry.cs` Meter class (no new Meter type unless no existing class fits; then a §11 row).

9. **FR-09 (P9)**: Small items ship with the first task that touches their file, never deployed alone: `discoverNavProps
   ('sprk_document')` during uploads; concurrent `/analyze`; one Document Intelligence client held by `TextExtractorService`;
   stale OBO comments in `PostUploadIndexingEnqueuer` (class remarks) and `EntityCreationService.ts` (~`:211-214`).

### Non-Functional Requirements

- **NFR-01**: Create Matter Finish (two files + email, dev) ≤ 15 s click-to-result without attachments; ≤ 20 s when the email
  attaches the wizard files.
- **NFR-02**: `POST /api/communications/send` server time ≤ 6 s on dev for the MAT-000120 shape.
- **NFR-03**: `by-regarding` is no longer the top route by 7-day server time on dev.
- **NFR-04**: The timeline poll cadence (NFR-07 of its owning spec) is amended to: 5 s active, backing off to ~30 s when idle,
  paused under a modal and when hidden. The owning document is updated in the same PR as FR-04.
- **NFR-05**: No new infrastructure, job type, endpoint, package or Dataverse column (§ Out of Scope).
- **NFR-06**: Publish-size delta measured against a fresh master build on every BFF task (root `CLAUDE.md` §10; < +5 MB).
- **NFR-07**: No new HIGH CVE.
- **NFR-08**: Public repository: commits, PRs, issues and notes describe behaviour, never a security weakness.
- **NFR-09**: Every behaviour change has a test that fails before and passes after (ADR-038); queued paths are tested for
  redelivery (idempotency).

## Technical Constraints

### Applicable ADRs

- **ADR-004** — Job contract: queued work as `IJobHandler`, idempotent under at-least-once, CorrelationId propagated.
- **ADR-007** — SPE only through `SpeFileStore`.
- **ADR-009** — Caching: `RequestCache`-style within-request de-dupe; short TTLs for security data; never cache
  authorization decisions.
- **ADR-010** — DI minimalism: concretes; no interface without a seam; registrations in feature modules.
- **ADR-012** — Shared components: Fluent v9, types exported, React 19 + PCF-safe where consumed by PCF; tests for consumer-
  visible behaviour.
- **ADR-028** — Auth: OBO only inside the request; app-only via managed identity.
- **ADR-038** — Testing strategy.
- **ADR-052** — Workload placement: queued work stays on the existing BFF job path; the caller's token never leaves the request.

### MUST Rules (from ADRs)

- ✅ MUST keep every queued handler idempotent per unit of work, under redelivery (ADR-004, ADR-052).
- ✅ MUST propagate CorrelationId from the send / attach request into the job (ADR-004).
- ✅ MUST run queued work app-only; a step that needs the caller's token stays in the request (ADR-052, ADR-028).
- ✅ MUST route SPE reads/writes through `SpeFileStore` (ADR-007).
- ✅ MUST keep cached owner/team lookups to configuration data with request/run scope; never keep not-found/ambiguous (ADR-009).
- ✅ MUST use Fluent v9 and semantic tokens in any UI change (ADR-012, ADR-021).
- ❌ MUST NOT place document bytes in a job payload (ADR-004).
- ❌ MUST NOT add a new job type, queue, cache service, endpoint, package or column (design §2.2).
- ❌ MUST NOT use `MetadataService` (app-only, shared) for reads that must run under the caller's token (verification §4.8).
- ❌ MUST NOT cache authorization decisions (ADR-009).
- ❌ MUST NOT add a hand-rolled timer `BackgroundService` (ADR-052).

### Existing Patterns to Follow

- Deferred send tail: `TryEnqueuePostSendAsync` + `CommunicationPostSendJobHandler` (archive bell with marker-before-create,
  `ArchiveBellKeyFor`).
- App-only indexing enqueue: `IPostUploadIndexingEnqueuer.EnqueueAppOnlyIfApplicableAsync` callers, e.g.
  `Services/Communication/CommunicationEnrichmentService.cs` (~`:402`), `Workers/Office/UploadFinalizationWorker.cs` (~`:1751`).
- Bell: `NotificationService.CreateNotificationAsync` (CAPABILITY-INDEX row 19); new kind in
  `Services/Notifications/Envelopes/NotificationKind.cs`, mirrored in `Spaarke.Notifications/src/types.ts`.
- Request-scoped memo: `CallerMetadataReadMemo.RequestScope.Of(httpContext)` (`Api/ChildRecordEndpoints.cs` ~`:326`);
  `RecordOwnerLookupCache.ForRequest(httpContext)` (~`:328`) and per-run `new RecordOwnerLookupCache()`
  (`Services/Access/SecureChildReconciler.cs` ~`:1804`).
- Metrics: `Telemetry/CommunicationTelemetry.cs` (Meter + duration histograms).
- Call counting: `tests/integration/data-mutation/Signals/DecisionCommitCallProfile.cs`.
- Poll hook tests: `CommunicationTimeline/__tests__/CommunicationTimeline.characterize.poll.test.ts`.

## Placement & New Components (per CLAUDE.md §10 / §11)

### Hot-Path Declaration

Canonical copy in `design.md` §6:

```xml
<hot-path-declaration>
  <bff-api>YES — Services/Communication (CommunicationService post-send path, CommunicationPostSendJobHandler, enrichment), Services/Ai (TextExtractorService polling, PostUploadIndexingEnqueuer, metadata reads in chat tool handlers), Api/Ai/RagEndpoints (index-file), Services/Dataverse metadata callers. No Program.cs or module registration changes planned.</bff-api>
  <spaarke-ai>NO — shared library only (src/client/shared/Spaarke.UI.Components: EntityCreationService, Create*Wizard Finish sequences, CommunicationTimeline useRegardingPoll); consumers rebuild.</spaarke-ai>
  <ci-workflows>YES — P8 adds a nightly latency check through the existing .github/actions/quality-alert mechanism.</ci-workflows>
  <skill-directives>NO</skill-directives>
  <root-CLAUDE-md>NO</root-CLAUDE-md>
</hot-path-declaration>
```

> Note: after the 2026-12-08 P8 clarification the nightly check is a follow-up, so this project is not expected to touch CI
> workflows; `Api/DataverseDocumentsEndpoints.cs` (attach) is an additional BFF hot path for P2. design.md's declaration is the
> owner's; the pipeline reports the difference rather than editing it.

**Placement Justification** (`.claude/constraints/bff-extensions.md` §A): every change stays in the BFF and the shared client
library, inside existing request handlers, existing `IJobHandler`s (`CommunicationPostSend`, `RagIndexing`) and existing shared
client code. Queued work stays on the existing BFF Service Bus job path (ADR-052 host = BFF job processor, ADR-004): the work is
short, already implemented there, and reads SPE/Dataverse app-only. No new deployable. Publish-size ceiling (≤ 60 MB) applies
per task.

### New Components (§11 three-question gate)

Searches and candidates: `notes/reuse-scan.md`.

| New component | Existing overlap (`notes/reuse-scan.md`) | Can extend instead? | Cost-of-doing-nothing (concrete failure) |
|---|---|---|---|
| Notification kind for "file could not be indexed" (P2 bell) | `NotificationService.CreateNotificationAsync`; `NotificationKind.cs`; archive bell in `CommunicationPostSendJobHandler` | Yes — a new value in the existing enum, sent through the existing service; no new service | A queued index that fails three times leaves the file unsearchable with no message to anyone (verification "queued indexing fails silently") |
| Idle backoff + change detection in `useRegardingPoll` (P4) | `useRegardingPoll.ts:51` (setInterval + visibilitychange, no backoff); sibling `useThreadPoll.ts` | Yes — options inside the existing hook; no new hook | 23,561 calls / 208 server-min per week on dev at 5 s, the top BFF route, scaling with every open record page |
| "Modal owns the screen" signal for the poll (P4) | None found: no modal context/registry in `SprkModal/` or `src/client/shared` (searches in reuse-scan) | No existing signal to extend; implemented inside the hook as a page-focus/visibility signal, which also covers `navigateTo` dialogs in another frame | The poll keeps running at full rate under every open wizard (seen throughout the MAT-000120 window) |
| Route-agnostic call profile (P8, test infrastructure) | `DecisionCommitCallProfile.cs:35`; private counting fakes in auth tests | Yes — generalise `DecisionCommitCallProfile` instead of a new counter | No regression guard: a later change can re-add duplicate metadata reads or serial calls without any test failing |
| Step-timing histograms (P8) | `Telemetry/CommunicationTelemetry.cs:80` and sibling Meter classes; private `StepTrace` at `RecordCreationService.cs:2729` | Yes — instruments on an existing Meter class fed from `StepTrace` | Step timings exist only as Debug log lines; the next latency regression needs another manual trace to locate |

All other items are modify-only.

## ADR Tensions (per CLAUDE.md §6.5)

> No ADR tensions surfaced at design time. All listed ADRs (above) apply
> without exception. This section may be updated if tensions emerge during
> implementation.

Compliance decisions recorded so they are not re-opened: ADR-052 — the post-send job stays app-only, and any tail step that
needs the caller's token stays inline (FR-01); ADR-009 — P6 widens an existing request/run-scoped configuration cache, keeps
no negative results and caches no authorization decision; verification §4.8 — caller-token metadata reads use the request
memo, never the shared app-only `MetadataService`.

## Success Criteria

1. [ ] Create Matter Finish (two files + email, no attachments) ≤ 15 s on dev — Verify by: App Insights trace of a Finish after
   the deploy carrying P1–P3, compared with the post-candidate-66 baseline.
2. [ ] Same Finish with the email attaching both files ≤ 20 s — Verify by: App Insights trace.
3. [ ] `POST /api/communications/send` ≤ 6 s server time — Verify by: App Insights request duration.
4. [ ] A sent message appears on the record timeline with its thread on the next poll; the archived `.eml` (with attachments)
   appears shortly after — Verify by: integration tests + a dev hand check.
5. [ ] A final indexing failure produces exactly one bell to the uploader; success stamps the four fields — Verify by:
   job-handler tests incl. redelivery.
6. [ ] `by-regarding` is no longer the top 7-day route — Verify by: App Insights route statistics one week after the deploy.
7. [ ] Call-count budget tests green with must-fire/must-not-fire controls and a ratchet baseline — Verify by: CI.
8. [ ] P5 decision recorded with measured Retry-After values — Verify by: note in `notes/`.
9. [ ] uac-r2 review recorded for P3 (concurrent create/attach) and P6 — Verify by: review notes linked in the PRs.
10. [ ] Exit: §1 targets met on dev, or every item done or dropped with a reason, within 3 weeks of the first task — Verify by:
    wrap-up task.

## Dependencies

### Prerequisites

- DEV BFF candidate 66 (`5e9f2c610c`: create-latency fix `8489a2081b` + Service Bus sender cache `3c611e76a2`) deployed by
  uac-r2, and field-mapping-r1's re-timed create on dev after it — the measured baseline for this project.
- Rulings R1–R3 (recorded in design.md §3).

### External Dependencies

- **uac-r2 session**: DEV deploy gate (deploys only from a master SHA the owner names there); review of P3 concurrent
  create/attach and P6.
- **field-mapping-server-write-path-r1**: owns the record-create pipeline; its re-timing is the baseline.
- **word-add-in-r1 task 158**: changes create-time filing — check overlap before P3.
- **Communications owners**: P1 touches the send path every channel uses.

## Owner Clarifications

| Topic | Question | Answer | Impact |
|-------|----------|--------|--------|
| P4 scope (2026-12-10) | Extend P4 to `CommunicationConversationPanel`, the measured source of the `by-regarding` load? | Yes (owner, after task 041) | FR-04 covers the panel; task 035; `notes/decisions.md#p4-panel` |
| R1 send tail | May interactive sends (incl. attachments, threads) finish post-send work in the queued job? | Yes, all interactive sends, under P1's four constraints (2026-12-08) | FR-01; fallback not built |
| R2 indexing | May wizard indexing move to the app-only background job? | Yes; enqueued by the attach endpoint; failure must not be silent | FR-02 |
| R3 poll | May the 5 s poll back off when idle and pause under a modal? | Yes, back off and pause under a modal | FR-04, NFR-04 |
| P2 failure surface | How does a final queued indexing failure reach the user? | One bell to the uploader on final failure, at most one per document | New notification kind (§11 row) |
| P1 contract | Is "fields kept, null when queued, existing archive bell on failure" the accepted visibility? | Yes; no new response field | Non-breaking response |
| P8 scope | What does P8 deliver here? | Call-count guard + step-timing metrics; the nightly App Insights alert is a follow-up | No CI-to-Azure identity in this project |
| P3 two sends | Is overlapping "distribute summary" + "send email" part of P3? | Yes, inside P3 | FR-03 |

## Assumptions

- **Baseline**: the first execution task re-measures the Finish on dev after candidate 66 (with and without attachments),
  reusing field-mapping-r1's re-timed create where available — affects every target comparison.
- **NFR-07 owner doc**: located during planning — `projects/messaging-communication-app-r1/spec.md` NFR-07 ("~5s poll; bound
  BFF load … tune/monitor"); amended in FR-04's PR — affects FR-04.
- **Modal signal**: page focus/visibility is a sufficient "modal owns the screen" signal for Dataverse dialogs; an in-page
  `SprkModal` is covered by the same signal only if it moves focus out of the timeline's document — if not, the hook takes an
  explicit `paused` option from its host — affects FR-04.
- **User-mode tail**: no post-send tail step needs the caller's token (the tail reads/writes Dataverse and SPE app-only);
  if one does, it stays inline (FR-01) — affects the P1 saving in user mode, which is unmeasured.
- **Concurrency cap**: 3 per-file chains — affects FR-03; adjusted if uac-r2 review or tests show contention.

## Unresolved Questions

- [ ] None blocking. P5's build decision waits on its spike (FR-05). Follow-up issues to file at the end: nightly p95 alert,
  traces of the three untraced routes.

---

*AI-optimized specification. Original design: design.md*
