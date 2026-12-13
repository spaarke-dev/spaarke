# bff-performance-r1 — implementation plan

> **Status: Complete (2026-12-13).** Every task is done; results in [notes/results-2026-12.md](notes/results-2026-12.md).

> Phase numbers follow task ids (Phase 1 = 01x …); the execution order is the wave plan in TASK-INDEX.md, not the phase number.
> Source: [spec.md](spec.md) (2026-12-08). Design and rulings: [design.md](design.md). Tasks: [tasks/TASK-INDEX.md](tasks/TASK-INDEX.md).

## 1. Executive Summary

- **Purpose:** bring the Create-wizard Finish from ~54 s to ≤ 15 s (≤ 20 s when the email attaches the wizard files), and
  remove the `by-regarding` poll as the top BFF route.
- **Scope:** P1–P9 (closed). Out of scope as listed in spec.md.
- **Effort:** about 12–16 days of task work, in a 3-week execution timebox. Measured savings decide whether tail items run
  (stop rules).

## 2. Architecture Context

- **BFF** (`src/server/api/Sprk.Bff.Api`, .NET 10 Minimal API): the send path in `CommunicationService` and its queued tail in
  `CommunicationPostSendJobHandler` (ADR-004 job on the BFF Service Bus processor); the RAG indexing job `RagIndexingJobHandler`
  through `IPostUploadIndexingEnqueuer`; the document attach endpoint in `Api/DataverseDocumentsEndpoints.cs`; the
  request-scoped caches `RecordOwnerLookupCache` and `CallerMetadataReadMemo`; the Meter classes in `Telemetry/`.
- **Shared client** (`@spaarke/ui-components`): `EntityCreationService` and each Create wizard's Finish sequence;
  `useRegardingPoll`; plus `Spaarke.Notifications` (a mirror of the bell kind) and `Spaarke.AI.Widgets` (Analysis wizard consumer).
- **Constraints:** queued work runs app-only and stays idempotent (ADR-052, ADR-004); SPE goes through `SpeFileStore` (ADR-007);
  the caches keep configuration data at request or run scope and never authorization decisions (ADR-009); concretes and
  feature modules (ADR-010); Fluent v9 and consumer-visible tests (ADR-012, ADR-038).
- **Integration points:** the DEV deploy gate in the uac-r2 session; uac-r2 reviews of P3 and P6; field-mapping-r1's baseline.

## 3. Implementation Approach

Four workstreams with one measurement spine:

| Workstream | Items | Notes |
|---|---|---|
| W4 Budget guard | P8 | Lands early, so later items show their effect as lower call counts |
| W3 Shared reads | P5 (spike), P6, P7, P9 (BFF) | P6 follows P1 (same file); P6 and P7 near access → uac-r2 review for P6 |
| W1 Communications send | P1 | Job parity first, then the send path |
| W2 Wizard Finish | P2, P3, P4, P9 (client) | P2 BFF → P2 client → P3 helper → P3 sequences; P4 after P1 |

**Critical path:** 020 (job parity) → 021 (send defers) → 010 (owner-lookup scope) → 004 (send-stage metrics) → 040 (deploy) →
041 (measure). The client path 030 → 031 → 032 → 033 runs alongside it.

**Hot files (serialised by dependency):** `CommunicationService.cs` (021 → 010 → 004); `EntityCreationService.ts` (031 → 032 → 033).

## 4. WBS

### Phase 0 — Baseline and guard — tasks 001–005

- **Objectives:** a measured starting point, and a regression guard.
- **Deliverables:** `notes/baseline-2026-12.md` (Finish with and without attachments, send stages, `by-regarding` 7-day
  stats); a route-agnostic call profile; budget tests per hot route with a ratchet baseline; step-timing histograms; the P5
  spike note.
- **Inputs:** candidate 66 on dev; App Insights read access. **Outputs:** baseline, tests, metrics. **Dependencies:** none (004 follows 010).

### Phase 1 — Shared reads (P6, P7, P5/P9 BFF) — tasks 010–012

- **Objectives:** the repeated reads within one request/run go away.
- **Deliverables:** `RecordOwnerLookupCache` widened to send/job-run scope (uac-r2 review); `CallerMetadataReadMemo` in the chat
  tool handlers; one Document Intelligence client; a manual poll loop only if the spike shows ≥ 0.5 s.

### Phase 2 — Communications send (P1) — tasks 020–021

- **Objectives:** the send returns after the inline steps (~4–5 s), and the tail runs in the job with the same results.
- **Deliverables:** job archive parity (ArchiveToSpe rule, D-217, requester shape, redelivery); the send path defers for every
  interactive send after the attachment rows, with the thread inline, the inline fallback, and the response fields null when queued; docs.
- **Dependencies:** R1 (recorded).

### Phase 3 — Wizard Finish (P2, P3, P4) — tasks 030–034

- **Objectives:** no indexing wait in the Finish; independent steps overlapped; the poll backs off.
- **Deliverables:** the attach endpoint enqueues app-only indexing; a final-failure bell (new notification kind + client
  mirror); the wizards drop `index-file`; an order-preserving bounded-concurrency helper; all Finish sequences (incl. the two
  Matter sends and the Analysis widget); poll backoff, change detection and focus/modal pause; the NFR-07 amendment in
  `projects/messaging-communication-app-r1/spec.md`.
- **Dependencies:** R2 and R3 (recorded); uac-r2 review of concurrent create/attach before P3 merges.

### Phase 4 — Deploy, measure, close — tasks 040, 041, 090

- **Deliverables:** a DEV deploy through the uac-r2 gate (the owner names the master SHA there) and the shared-library consumer
  deploys; re-measurement against the §1 targets and the stop-rule decision; the wrap-up (test-diet, follow-up issues, lessons).

## 5. Dependencies

- **External:** the uac-r2 session (deploy gate, reviews); field-mapping-server-write-path-r1 (create baseline); word-add-in-r1
  task 158 / PR #3907 (email filing, `Services/Communication`); intake-pipeline-r1 (`Services/Communication`); PR #3860
  (docs on app-only enqueue).
- **Internal:** `@spaarke/ui-components` consumers (Create wizards' code pages and widgets) rebuild after the client tasks.

## 6. Testing Strategy

- **Unit / integration (BFF):** a test per behaviour change that fails before and passes after; queued handlers tested for
  redelivery; P8 call-count budgets as the integration guard (ADR-038, `tests/CLAUDE.md`).
- **Shared client:** RTL/Jest per changed sequence, incl. a 3-file Finish with order assertions; poll hook timer tests
  (extend `CommunicationTimeline.characterize.poll.test.ts`).
- **Acceptance:** App Insights traces on dev after the deploy (041); dev hand checks of the timeline, archive and indexing bells.

## 7. Acceptance Criteria

As README "Graduation Criteria". Verify each in 041 (measure) and 090 (wrap-up).

## 8. Risk Register

| Risk | Impact | Mitigation |
|---|---|---|
| Job archive diverges from the inline archive (attachments, D-217, requester) | Wrong or missing archive | Task 020 lands parity with tests before 021 turns deferral on |
| A tail step needs the caller's token in user mode | ADR-052 violation, or a lost step | 021 checks each step; a token-bound step stays inline |
| Concurrent document create/attach under one parent races in post-create steps | Wrong ownership or mirror | Concurrency cap 3; 3-file tests; uac-r2 review before merge |
| Result order changes the Analysis wizard's primary document | Wrong file analysed | Order-preserving helper; an explicit `[0]` test |
| Poll backoff hides a new message | Stale timeline | Reset on focus/action/change; thread stays inline (P1) |
| Overlap with intake-pipeline-r1 / PR #3907 in `Services/Communication` | Merge conflicts | `conflict-check` before 020/021/010/004; small PRs |
| Indexing failure silent | Unsearchable file | Final-failure bell (030), redelivery-safe marker |

## 9. Next Steps

Start with Wave 1 in `tasks/TASK-INDEX.md` (001 baseline, 002 call profile, 005 spike, 011 P7, 020 P1 job parity, 030 P2 BFF).

## Discovered Resources

- **ADRs:** ADR-004 (job contract), ADR-007 (SpeFileStore), ADR-009 (caching), ADR-010 (DI minimalism), ADR-012 (shared
  components), ADR-021 (Fluent v9), ADR-028 (auth), ADR-038 (testing), ADR-052 (workload placement).
- **Skills:** `task-execute`, `code-review`, `adr-check`, `conflict-check`, `fluent-v9-component`, `bff-deploy` (only through the
  uac-r2 gate), `code-page-deploy`, `test-diet`, `project-defer-issue-tracking`.
- **Patterns:** `.claude/patterns/api/background-workers.md`, `.claude/patterns/caching/` (request cache, distributed cache),
  `.claude/patterns/testing/`, `.claude/patterns/webresource/code-page-wizard-wrapper.md`, `.claude/patterns/CAPABILITY-INDEX.md`
  rows 14 (text extraction), 19 (notifications), 20 (SprkModal), 57 (bounded polling).
- **Guides:** `docs/guides/COMMUNICATION-DEPLOYMENT-GUIDE.md`, `docs/guides/communication-user-guide.md`,
  `docs/guides/RAG-ARCHITECTURE.md`, `docs/guides/NOTIFICATIONS-AND-SUGGESTIONS-USER-GUIDE.md`.
- **Reusable code:** see `notes/reuse-scan.md` (one extend target per capability).
- **Constraints:** `.claude/constraints/bff-extensions.md` (§D app-only reads of SPE in background work), `.claude/constraints/agent-cost.md`.

## References

- Assessment: `docs/assessments/bff-performance-2026-12.md` · verification: `notes/assessment-verification.md`
- NFR-07 owner: `projects/messaging-communication-app-r1/spec.md` (NFR-07, poll load)
- Create-latency design: `projects/field-mapping-server-write-path-r1/notes/create-latency-design-2026-12-07.md`
