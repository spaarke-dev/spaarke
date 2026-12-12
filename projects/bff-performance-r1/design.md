# bff-performance-r1 — design

> **Status:** design final (2026-12-08). Owner rulings R1–R3 recorded (§3). Next: `/design-to-spec`.
> **Evidence base:** [`docs/assessments/bff-performance-2026-12.md`](../../docs/assessments/bff-performance-2026-12.md) (PR #3914), plus an
> independent top-tier verification of that assessment (`notes/assessment-verification.md`; its corrections are binding).
> **Portfolio**: [Project #3918](https://github.com/spaarke-dev/spaarke/issues/3918) · [Board #2](https://github.com/users/spaarke-dev/projects/2) · Epic [#425](https://github.com/spaarke-dev/spaarke/issues/425) · label `bff-performance-r1` — _registered 2026-12-08_
> **Worktree:** `C:\code_files\spaarke-wt-bff-performance-r1`, branch `work/bff-performance-r1`.

## 1. Goal

Make the Create-record wizards' **Finish** fast enough that a user is not left waiting, and stop the largest avoidable
server load, by fixing a short, closed list of measured causes at shared seams.

| Measure (dev, two files + email, Create Matter) | Today | Target |
|---|---:|---:|
| Finish wall time, click to result, email without attachments | ~54 s (51 s server + ~3 s client) | **≤ 15 s** |
| Finish wall time, email attaching the wizard files | not measured | **≤ 20 s** |
| `POST /api/communications/send` server time | 19.2 s | **≤ 6 s** (thread step stays inline) |
| Record create (`POST /api/v1/child-records/{table}`) | 8.96 s | ≤ 5 s (owned by field-mapping-server-write-path-r1) |
| `by-regarding` poll share of BFF server time (7 days) | 208 min, top route | no longer the top route |

## 2. Scope — what this project is, and what it is not

This is a **performance** project with a fixed fix list. It is **not** a code-quality program. The quality program already
exists (code-quality-program-r3); this project must not become a second one.

### 2.1 In scope (closed list — adding an item needs the owner's OK)

Each item carries the constraints the verification found (`notes/assessment-verification.md`).

| Id | Item | Assessment § | Binding constraints |
|---|---|---|---|
| P1 | Queue the post-send tail for interactive sends (extend `DeferPostSend` + `CommunicationPostSend` job) | 4.1 | Thread step stays inline; enqueue moves after the attachment rows; job archive behaviour matches the inline path's `ArchiveToSpe` rule; archive failure stays visible to the sender |
| P2 | Queue wizard file indexing (app-only `RagIndexing` job) | 4.2 | Enqueued by the attach endpoint with the document id; a failed index is visible to the user, not silent |
| P3 | Overlap independent client steps in the Create wizards' Finish (`EntityCreationService` + each Finish sequence) | 4.3 | Results keep input order (Analysis wizard reads `[0]`); `onProgress` redefined; concurrent create/attach under one parent needs uac-r2 review; covers all consumers incl. `Spaarke.AI.Widgets` |
| P4 | Back off the `by-regarding` poll | 4.4 | Needs change detection and a modal signal; only after P1 keeps the thread inline |
| P5 | Document Intelligence polling — **spike only**: read the service's Retry-After; implement a manual poll loop only if it shows a real saving | 4.5 | Drop if the saving is < 0.5 s per extraction |
| P6 | Widen `RecordOwnerLookupCache` (existing) to cover the send's repeated owner/team lookups | 4.7 | No second cache; never keep not-found/ambiguous; uac-r2 review |
| P7 | Repeated metadata reads on interactive routes through `CallerMetadataReadMemo` | 4.8 | Never `MetadataService` for caller-token reads (chat tool handlers) |
| P8 | Per-route budget guard: call-count tests with ratchet baseline + nightly p95 alert | §5 | Test-only for the call counts |
| P9 | Small no-ruling items, shipped with the first client/BFF task that touches the file: `discoverNavProps('sprk_document')` during uploads; `/analyze` calls concurrently; one Document Intelligence client; stale OBO comments in `PostUploadIndexingEnqueuer` and `EntityCreationService.ts` | verification | Not deployed on their own (saving < 1 s) |

### 2.2 Out of scope (explicit, to prevent drift)

- **Refactoring for its own sake.** Touch only the code a P-item needs. No renames, file splits, style or "while I'm here"
  clean-ups. A defect found on the way is fixed if it is in a touched path (root `CLAUDE.md` §8.5) or filed and reported — never
  silently absorbed into scope.
- **New infrastructure:** no new cache services, queues, job types, deployables, packages or columns. Every item extends an
  existing seam (§11 answers in the assessment).
- **Access-model changes.** Anything that changes who can see or do what goes to unified-access-control-r2 for review; this
  project does not decide it.
- **The record-create pipeline itself** (pre-create reads, inline grant, post-create step parallelism, attach-route access
  window): owned by field-mapping-server-write-path-r1 / uac-r2 (assessment §4.6).
- **Routes measured but not traced** (`external/notifications`, `records/{table}/{id}/family`, the Office suggestion route, MCP
  p95): a follow-up trace each, after this project — not fixes in it.
- **Production load testing, Azure scaling, SKU or infrastructure changes.**
- **Test-suite growth beyond what each item needs** plus P8's guard.

### 2.3 Stop rules

- **Timebox:** 3 weeks of execution from the first task. At the timebox, unfinished items are filed as issues, not extended.
- **Exit:** the §1 targets are met on dev **or** every in-scope item is done or explicitly dropped with a reason.
- **Diminishing returns:** an item whose measured saving after P1–P3 is < 0.5 s per Finish and < 10 server-min/week is dropped.
- **Scope gate:** any new item is proposed to the owner with measured evidence and a saving; without a yes it goes to the
  backlog.

## 3. Owner rulings (recorded 2026-12-08)

| # | Question | Ruling | Effect on scope |
|---|---|---|---|
| R1 | May interactive sends (including with attachments and into threads) finish their post-send work in the queued job? The archived `.eml`/documents and AI suggestions then appear a few seconds after the send returns. | **Yes, all interactive sends**, including sends with attachments and into existing threads, under P1's four binding constraints (thread step inline; enqueue after the attachment rows; archive behaviour matches the inline `ArchiveToSpe` rule; an archive failure stays visible to the sender). | P1 in scope as written. The fallback (enrichment concurrency) is not built. |
| R2 | May wizard indexing move to the app-only background job? Files become searchable a few seconds after Finish instead of at Finish, and an indexing failure is reported later rather than in the Finish result. | **Yes.** The attach endpoint enqueues the existing app-only `RagIndexing` job with the document id. A failed index must reach the user afterwards and must not be silent; the spec defines the mechanism, using an existing surface. | P2 in scope as written. |
| R3 | P4: may the 5 s poll back off when idle (e.g. to 30 s) and pause under a modal? | **Yes, back off and pause under a modal.** Idle backoff to ~30 s after several unchanged polls; reset on a change, on focus or on a user action; pause while a modal owns the screen. NFR-07 is amended to this cadence. | P4 in scope, including change detection and the modal signal. Still sequenced after P1. |

## 4. Workstreams and order

| Order | Workstream | Items | Depends on |
|---|---|---|---|
| 1 | W4 Budget guard | P8 | — (lands first so later items show their effect as counts) |
| 1 | W3 Shared reads | P5 (spike), P6, P7 | P6/P7: uac-r2 review |
| 2 | W1 Communications send | P1 | R1 |
| 2 | W2 Wizard Finish | P2, P3, P4 | R2, R3 |

## 5. Placement justification (root `CLAUDE.md` §10, `bff-extensions.md` §A)

All work stays in the BFF and the shared client library: each item changes existing request handlers, existing `IJobHandler`s
(ADR-004) or existing shared client code. No new deployable, endpoint, job type, package or DI module is planned (ADR-052:
queued work stays on the existing job path). ADRs binding the design: ADR-004 (jobs), ADR-007 (SPE through `SpeFileStore`),
ADR-009 (caching), ADR-010 (DI), ADR-028 (auth), ADR-052 (placement). Publish-size delta is measured per BFF task.

## 6. Hot-path declaration

```xml
<hot-path-declaration>
  <bff-api>YES — Services/Communication (CommunicationService post-send path, CommunicationPostSendJobHandler, enrichment), Services/Ai (TextExtractorService polling, PostUploadIndexingEnqueuer, metadata reads in chat tool handlers), Api/Ai/RagEndpoints (index-file), Services/Dataverse metadata callers. No Program.cs or module registration changes planned.</bff-api>
  <spaarke-ai>NO — shared library only (src/client/shared/Spaarke.UI.Components: EntityCreationService, Create*Wizard Finish sequences, CommunicationTimeline useRegardingPoll); consumers rebuild.</spaarke-ai>
  <ci-workflows>YES — P8 adds a nightly latency check through the existing .github/actions/quality-alert mechanism.</ci-workflows>
  <skill-directives>NO</skill-directives>
  <root-CLAUDE-md>NO</root-CLAUDE-md>
</hot-path-declaration>
```

## 7. Coordination

- **field-mapping-server-write-path-r1:** owns the create pipeline; its 2026-12-07 latency fix is the baseline for §1. DEV BFF
  candidate 66 (`5e9f2c610c`: create fix `8489a2081b` + Service Bus sender cache `3c611e76a2`) was being deployed by uac-r2 at
  ~02:48Z 2026-12-08; field-mapping-r1's re-timed create on dev after that deploy is this project's measured starting point.
- **DEV deploys:** only through uac-r2's gate, from a master SHA the owner names there.
- **unified-access-control-r2:** DEV deploy gate; reviews anything near access (R2's indexing identity, P6's team lookups).
- **email/communication owners:** P1 touches the send path every channel uses.
- **word-add-in-r1 task 158** changes create-time filing; check overlap before P3.
