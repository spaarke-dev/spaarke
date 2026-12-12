# BFF and Create-wizard Finish performance assessment (2026-12)

> **Status:** assessment only — no code, deploy or Dataverse change was made. For owner review.
> **Trigger:** `projects/field-mapping-server-write-path-r1/notes/create-latency-design-2026-12-07.md` §4 recommends a wider
> assessment, because the matter create (8.96 s) is the smaller part of the Create Matter wizard's Finish.
> **Evidence:** dev App Insights (BFF), read-only, for the MAT-000120 Finish on 2026-12-07 17:07:37–17:08:28Z, plus 7-day route
> statistics; code at origin/master `8489a2081b` (2026-12-07). Line numbers drift; re-grep before use.
> **Labels:** *measured* = from App Insights; *code* = read directly in source; *inferred* = estimated from code and call counts,
> not traced. Savings are estimates unless marked measured.

> **Verified 2026-12-07 — read this first.** An independent top-tier review checked this assessment against the code
> (`projects/bff-performance-r1/notes/assessment-verification.md` on branch `work/bff-performance-r1`). Corrections:
> - **4.1** holds, with four constraints: keep the thread step inline (a message with no thread is not shown on the record's
>   timeline), move the enqueue after the attachment rows, match the inline archive behaviour, keep an archive failure visible.
>   Saving ~14 s.
> - **4.2** holds; the identity question is already settled in code (with a document id, the inline route reads the file
>   app-only). A queued failure must stay visible to the user.
> - **4.3**: ~4.5–5 s, not 5–7 s. Results must keep input order (the Analysis wizard reads the first file/document as primary).
> - **4.5 is wrong as written**: the SDK waits for the longer of the polling interval and the service's Retry-After, so a shorter
>   interval does nothing. Spike the Retry-After value first; little or no gain once 4.2 lands.
> - **4.6**: "~1 s per document" is unsupported (`sprk_document` has no autonumber step).
> - **4.7 is wrong as written**: `RecordOwnerLookupCache` already caches these reads per request; widen it, do not add a second cache.
> - **4.8 is wrong for the chat tool handlers**: they read under the user's token on purpose; use `CallerMetadataReadMemo`, never
>   the app-only `MetadataService`.
> - **Overall**: after the top three fixes, expect **~12–13 s without attachments and ~16–18 s with them** (not 10–14 s). Client
>   time outside the trace adds ~3 s to today's 51 s.

## 1. Summary

The wizard Finish for MAT-000120 took **about 51 s** of wall time, end to end. The create fix merged on 2026-12-07 (8489a2081b,
3c611e76a2) removes about 5 s of that. Three changes at existing seams would bring a two-file Finish with an email to roughly
**10–14 s** (inferred; the upper figure when the email attaches the wizard files):

1. **Send:** run the post-send tail (thread, `.eml` archive, AI enrichment, participant index) in the existing
   `CommunicationPostSend` job for every send, not only for server senders. **~15 s** of the 19.2 s send is that tail, and
   ~10 s of it is enrichment with two LLM calls run one after the other (measured).
2. **Indexing:** the wizard indexes each file inside a request (`POST /api/ai/rag/index-file`, ~4 s each, in series). Queue it
   as the app-only RAG indexing job, which the platform already uses elsewhere. **~8 s** (measured).
3. **Client ordering:** the Create wizards run every per-file step, indexing and the email send strictly in series. Per-file
   pipelines do not depend on each other, and the send never waits on indexing. **~5–7 s** for two files, more with more files
   (inferred).

BFF-wide, the largest single consumer of server time is not the wizard: a 5-second client poll of
`GET /api/communications/by-regarding` made **23,561 calls and used 208 server-minutes in 7 days** (measured), three times the
next route. The sweep also found an SDK default (Document Intelligence polls every 2 s), BU and team lookups by name repeated
several times inside one request, and ~20 uncached entity-metadata reads outside the create path's request memo.

**Recommendation:** one project, `bff-performance-r1`, with four workstreams (§6). Item 1 needs a communications owner ruling;
item 2 needs a ruling on async indexing (the premise that forced it inline has been superseded, §4.2).

## 2. The Finish, measured (MAT-000120, dev, 2026-12-07)

Client sequence: `src/client/shared/Spaarke.UI.Components/src/components/CreateMatterWizard/matterService.ts` (`createMatter`, from `:184`), helpers in
`src/client/shared/Spaarke.UI.Components/src/services/EntityCreationService.ts`. Every step is awaited in series; there is no
`Promise.all` in either file (code).

| Start (Z) | Call | Server ms | Notes |
|---|---|---:|---|
| 17:07:37.0 | `POST /api/v1/child-records/sprk_matter` | 8,963 | Analysed in the create latency design; fix merged, not yet re-timed on dev |
| 17:07:46.7 | `PUT /api/obo/records/…/files/…` (file 1) | 1,196 | Graph PUT 648 ms; ~0.5 s Dataverse/container resolution before it |
| 17:07:48.0 | `PUT …/files/…` (file 2) | 843 | |
| 17:07:49.4 | `POST /api/v1/child-records/sprk_document` (doc 1) | 2,977 | ~0.9 s pre-create, PATCH 433 ms, ~1.3 s of 9 sequential SDK calls post-create, new Service Bus sender 270 ms |
| 17:07:52.9 | `POST /api/v1/documents/{id}/file` (attach 1) | 2,048 | ~1.6 s of ~11 sequential Dataverse calls around one 237 ms Graph read |
| 17:07:55.0 | `POST …/child-records/sprk_document` (doc 2) | 2,304 | |
| 17:07:57.4 | `POST …/documents/{id}/file` (attach 2) | 1,386 | |
| 17:07:59.2 | `POST /api/documents/{id}/analyze` ×2 | 372, 363 | Already queued (202); fine |
| 17:08:00.4 | `POST /api/ai/rag/index-file` (file 1) | 4,303 | Document Intelligence 2,123 ms (one 2 s poll wait), embeddings 343 ms, search 134 ms, ~1.0 s Dataverse preamble |
| 17:08:04.7 | `POST /api/ai/rag/index-file` (file 2) | 3,929 | |
| 17:08:08.9 | `POST /api/communications/send` | 19,197 | Breakdown below |
| 17:08:28.1 | Finish complete | | **≈ 51 s total** |

Every call also paid a CORS preflight round trip: preflight caching is set (`Infrastructure/DI/CorsModule.cs:161`, 10 min), but
the cache is per URL and these URLs carry record ids and file names, so each preflights once. Small (one round trip each), noted
for completeness.

### 2.1 `POST /api/communications/send` (19.2 s), measured

This send ran in shared-mailbox mode (`CommunicationService.SendAsync`, `Services/Communication/CommunicationService.cs:2605-2949`;
the user-mode twin is `SendAsUserAsync`, `:3016-3360`, with the same stages).

| Stage | Window (Z) | ms | Needed for the response? |
|---|---|---:|---|
| Auth, sender account, systemuser, record build, owning-team resolve | 08.88–09.84 | ~960 | Yes |
| Tracking-footer key from Key Vault (cold cache; 10 min TTL, `Tracking/TrackingTokenSigner.cs:36`) | 09.85–10.44 | ~590 | Yes (cached most sends: 16 fetches in 7 days) |
| Graph `sendMail` | 10.53–10.77 | 235 | Yes |
| Internet-Message-Id lookup in Sent Items (2 lookups with a wait) | 10.77–11.95 | ~1,180 | Yes (stamped on the row) |
| Send-count update, `sprk_communication` create, Message-Id stamp | 11.95–13.00 | ~1,050 | Yes |
| **Response could return here** | | **≈ 4,100** | |
| Thread resolve and create | 13.00–13.85 | ~850 | No |
| `.eml` archive: accounts re-read, BU/team lookups by name ×8, SPE upload 412 ms, `sprk_document` create and update | 13.85–16.62 | ~2,770 | No |
| Analysis job enqueue (new sender) | 16.62–16.90 | ~280 | No |
| **Enrichment** (`CommunicationEnrichmentService.cs:220-268`): RAG enqueue ~490, email-propose LLM 1,325, **email-create-task LLM 6,409**, comms-policy, gate-decision enqueue ~300 | 16.90–26.78 | **~9,880** | No |
| Participant index (2 creates) and communication-arrived fan-out | 26.78–28.07 | ~1,290 | No |

The response carries the communication id, Graph message id, status, sent time and warnings; every stage after the
Message-Id stamp is best-effort in try/catch and can only add a warning (code, `CommunicationService.cs:2793-2949`).

### 2.2 Dependencies between the client steps (code)

- Indexing needs the upload's `driveId`/`itemId`; the document id is optional (`EntityCreationService.ts:231-262`).
- The email depends on the document step only for the wizard files the user kept as attachments: since #3897 the send attaches
  them as the documents just created (`attachWizardFilesToEmail`, `matterService.ts:388`; `EmailComposer/composeOnlySend.ts:99`).
  It never depends on indexing. With no wizard file attached it depends only on the matter. (The MAT-000120 send carried no
  attachments.)
- File *n*'s upload → document create → attach → analyze chain is independent of file *m*'s.
- `discoverNavProps('sprk_document')` (`matterService.ts`, Step 2) can run during the uploads.
- The same serial upload → documents → index → send sequence is in the Project (`CreateProjectWizard/CreateProjectWizard.tsx:792-853`),
  Event (`CreateEventWizard/CreateEventWizard.tsx:439-497`), Work Assignment (`CreateWorkAssignmentWizard/workAssignmentService.ts:490-677`)
  and To Do wizards, all through the shared `EntityCreationService`. A fix in the helper and the sequence reaches all of them.

## 3. BFF-wide sweep

### 3.1 Route cost, last 7 days (measured, dev)

| Route | Calls | p50 ms | p95 ms | Server-min |
|---|---:|---:|---:|---:|
| `GET /api/communications/by-regarding/{entityType}/{id}` | 23,561 | 525 | 851 | **208.5** |
| `GET /api/v1/external/notifications` | 1,627 | 2,215 | 4,028 | 70.4 |
| `POST /mcp/legal-operations/` | 984 | 3 | 6,547 | 40.9 |
| `POST /api/ai/search/` | 228 | 547 | 3,767 | 8.5 |
| `POST /api/ai/rag/send-to-index` | 60 | 3,984 | 9,330 | 4.7 |
| `GET /api/v1/records/{table}/{id}/family` | 18 | 9,389 | 24,544 | 2.9 |
| `GET /api/office/communications/by-message-id/{id}/suggestion` | 17 | 10,179 | 11,905 | 2.3 |
| `POST /api/v1/signals/{signalId}/decision` | 5 | 12,011 | 16,991 | 1.0 |
| `POST /api/v1/child-records/{table}` | 14 | 2,304 | 8,963 | 0.8 |

`by-regarding` is polled by `useRegardingPoll` (`src/client/shared/Spaarke.UI.Components/src/components/CommunicationTimeline/hooks/useRegardingPoll.ts:57`,
default 5,000 ms). It pauses only when the browser tab is hidden (`:68`, `:94`), so it keeps polling under an open wizard (seen
throughout the MAT-000120 window, ~0.35 s server time per poll). `external/notifications` is also polled and runs ~2.2 s per call;
it was not traced here.

### 3.2 Repeated metadata reads outside the request memo (code + measured)

`EntityDefinitions(` appears **53 times in 34 files** of `Sprk.Bff.Api` (grep, master `8489a2081b`; includes comments). Caches
that exist:

| Cache | Where | TTL |
|---|---|---|
| `MetadataService` | `Services/Dataverse/MetadataService.cs` (Redis) | 6 h |
| `CallerMetadataReadMemo` (per request, create path only) | `Infrastructure/Dataverse/CallerMetadataReadMemo.cs`; shared per request at `Api/ChildRecordEndpoints.cs` via `RequestScope` | request |
| Entity-set-name dictionaries | `Spaarke.Dataverse/DataverseWebApiService.cs`, `DataverseServiceClientImpl.cs` | process / 15 min |
| Membership field discovery, constrained fields, decision parameter sources | own `ITenantCache` / `IDistributedCache` entries | 5–60 min |

Reads with no cache found (code; callers not fully traced): `Api/FieldMappings/FieldMappingEndpoints.cs` (one
`ManyToOneRelationships` helper used by 5 sites), `Api/FieldMappings/FieldMappingPushLookups.cs`, `Api/ChildRecordEndpoints.cs`
(entity set and primary id), `Services/Dataverse/OwnedChildWrite.cs`, `Services/Ai/ScopeResolverService.cs`,
`Services/Ai/WorkProductRecordPersister.cs`, and the chat tool handlers `Services/Ai/Handlers/Dataverse{Create,Update,Delete,ReadQuery,Describe}RecordHandler.cs`,
`EmailDraftToolHandler.cs`, `GridOverviewHandler.cs` (10 reads across 7 files). Measured cost per metadata read in the Finish:
90–242 ms (document create, 17:07:49.8–50.7, read `sprk_document` metadata 4 times in one request).

Related repeats inside one send (measured): the owning team of the same business unit was resolved 4 times (09.75, 13.39,
14.92, 27.12) and the "Spaarke Direct Messages" / "Secure Record" business units and teams were looked up by name on every archive
(14.13–14.72, ~0.6 s). These names are configuration and change rarely.

### 3.3 Per-call clients and senders (code)

| Client | Finding | Action |
|---|---|---|
| Service Bus | `ServiceBusSenderCache` (`Infrastructure/Auth/ServiceBusSenderCache.cs`) is merged; the only `CreateSender(` left is inside it (`:111`). Dev was not yet carrying it on 2026-12-07: the Finish created **4 new senders, ~270 ms each** (measured). | Deploy only; confirm "Creating a ServiceBusSender" drops to one per queue per instance |
| Graph OBO | New `GraphServiceClient` per call (`Infrastructure/Graph/GraphClientFactory.cs:453`) over the pooled `IHttpClientFactory` handler, OBO token cached in Redis (55 min). App-only client is a singleton. | None: the object is cheap, the expensive parts are pooled/cached |
| Azure AI Search | Cached per index (`Services/Ai/KnowledgeDeploymentService.cs:35`) | None |
| Document Intelligence | New client per extraction (`Services/Ai/TextExtractorService.cs:851`, `:1084`) | Nit: hold it; the real cost is polling (§3.5) |
| Key Vault (tracking key) | Singleton client, key cached 10 min | None |
| `new HttpClient(` | None in the BFF | None |

### 3.4 Independent awaits in series (code)

- **Create post-create** (`Services/RecordCreation/RecordCreationService.cs:2371-2470`): number read-back (`:2376`), the inline
  grant (`:2425`/`:2438`), I-1 restamp (`:2443`), I-16 (`:2453`) and the sharee mirror (`:2459`) run one after another. The number
  read-back is independent of the rest; I-16 may read I-1's stamp; the mirror takes the owner lookups, not the restamp. The
  design note §3 estimates ~1 s from running the independent ones together. The same pipeline serves every document create
  (measured ~1.3 s post-create per document).
- **Enrichment** (`Services/Communication/CommunicationEnrichmentService.cs:220-268`): nine steps awaited in series, including the
  email-propose (`:242`) and email-create-task (`:249`) LLM calls, which read the same communication and write different
  outputs (proposals vs follow-up tasks). Moot if item 1 queues the whole tail; otherwise ~1.3 s.
- **Attachments in the send** (`DownloadAndBuildAttachmentsAsync`, `CommunicationService.cs:5095`): one document read and SPE
  download per attachment, in a `for` loop.
- **Client** (§2.2): every per-file step and the send.

### 3.5 In-request work that could be queued (code + measured)

| Work | Where | Existing async path | Measured |
|---|---|---|---|
| Post-send tail (thread, archive, enrichment, participants, arrived) | `CommunicationService.cs:2793-2949`, `:3185-3340` | `CommunicationPostSendJobHandler` (`Services/Communication/CommunicationPostSendJobHandler.cs:58`) via `TryEnqueuePostSendAsync` (`:4760`), used only when `DeferPostSend` is set (`Models/SendCommunicationRequest.cs:205`): internal, set by three server senders, email only, never with attachments, a thread, system mail or server-send options | ~15.1 s |
| Wizard file indexing | `Api/Ai/RagEndpoints.cs:111`, handler `:574-657`; `Services/Ai/FileIndexingService.cs:87-393` | `RagIndexingJobHandler` (`IndexFileAppOnlyAsync`) through `IPostUploadIndexingEnqueuer.EnqueueAppOnlyIfApplicableAsync` — already used by the send's enrichment for the archived `.eml` (seen in the trace at 17:08:17.39) and by analysis persistence | ~8.2 s |
| Document Intelligence wait | `TextExtractorService.cs:866`, `:1096` (`WaitUntil.Completed`) | n/a: the SDK polls on the service's Retry-After. 7 days: 66 analyses, p50 2.2 s, p95 7.3 s; **median gap between polls 2,018 ms** over 110 polls | up to ~1.5 s per extraction |

## 4. Ranked fix list

Saving is per two-file Create Matter Finish with an email unless stated. Each new piece of surface answers root `CLAUDE.md`
§11 (Existing / Extension / Cost of doing nothing). Placement for all: in the BFF (or the shared client library) — every item
changes existing request handlers, existing job handlers or existing shared client code; none adds a deployable (ADR-052: the
queued work stays on the existing `IJobHandler` path, ADR-004).

| # | Fix | Saving | Owner area | Risk |
|---|---|---|---|---|
| 1 | Queue the post-send tail for interactive sends | **~15 s** per send (measured tail) | Communications | Medium |
| 2 | Queue wizard file indexing (app-only job) | **~8 s** (measured) | AI/RAG + shared UI | Medium |
| 3 | Overlap independent client steps in the Finish | ~4.5–5 s (inferred) | Shared UI (`EntityCreationService`, `matterService`) | Low–medium |
| 4 | Back off the `by-regarding` poll | ~150+ server-min/week (inferred), not Finish wall time | Communications UI | Low |
| 5 | Document Intelligence polling (spike first; see verification) | ~0 as written; unknown until Retry-After is read | AI text extraction | Low |
| 6 | Parallel independent post-create steps; access window for attach | ~1 s per create/document, ~1 s per attach (inferred) | field-mapping-server-write-path-r1 / uac-r2 | Medium |
| 7 | Widen the existing `RecordOwnerLookupCache` to the send's repeats | ~0.6–1 s per send (measured repeats) | Communications / Dataverse services; uac-r2 review | Medium |
| 8 | Route repeated metadata reads through `CallerMetadataReadMemo` (never `MetadataService` for caller-token reads) | 90–240 ms per read avoided (measured unit cost); route totals inferred | Dataverse services; AI tool handlers | Low |
| 9 | Deploy the merged sender cache | ~1.1 s per Finish (measured: 4 × 270 ms) | Release | None |
| 10 | Standing per-route latency budget check (§5) | Prevents regression | Quality / tests | Low |

### 4.1 Queue the post-send tail for interactive sends

- **Change:** let `/api/communications/send` (and the user-mode path) use `TryEnqueuePostSendAsync` like the server senders,
  widening what `CommunicationPostSendJobHandler` handles: outbound attachment archiving (`ArchiveOutboundAttachmentsAsync`) and a
  send into an existing thread. Keep inline what the response needs: send, Message-Id, `sprk_communication` create, attachment
  rows if a client reads them back at once. Keep today's inline fallback when the enqueue fails (it is already bounded at 2 s).
- **What to settle first:** why `DeferPostSend` was limited (the doc comment names the exclusions, not the reasons): the job would
  re-read attachment bytes from SPE instead of reusing the request's (this matters: since #3897 a wizard email often carries the
  wizard's files, and attachments are one of today's exclusions); the archived `.eml` and its document appear a few seconds
  later (any UI that opens it right after the send must tolerate that); ordering with the communication-arrived fan-out.
- **§11:** Existing — `CommunicationPostSendJobHandler`, `TryEnqueuePostSendAsync`, `DeferPostSend`. Extension — widen the
  existing flag's eligibility and the existing job's stages; no new job type, endpoint or column. Cost of doing nothing — every
  interactive email send holds the user ~15 s longer than the send itself, and the wizard Finish cannot get near its goal.
- **Fallback if refused:** run email-propose and email-create-task concurrently (~1.3 s) and cache the lookups in item 7.

### 4.2 Queue wizard file indexing

- **Change:** the wizard stops awaiting `POST /api/ai/rag/index-file` per file; the indexing is enqueued as the app-only
  `RagIndexing` job (through `IPostUploadIndexingEnqueuer.EnqueueAppOnlyIfApplicableAsync`), either by the attach endpoint after
  the document is linked or by one client call that only enqueues.
- **Why it was inline:** `Services/Ai/PostUploadIndexingEnqueuer.cs` (class remarks) records that in 2026-06 the app-only job could
  not read user-uploaded SPE files, so indexing moved into the OBO request, accepting a 5–10 s wait. That premise has since been
  superseded: `.claude/constraints/bff-extensions.md` §D now requires background work to read SPE files app-only after verifying
  the document pointer (task 171, 2026-10-06), and the send path already enqueues app-only indexing for archived mail. Confirm with
  the owner of that rule before relying on it.
- **Check before building:** that the job writes the same `sprk_searchindexed` and tracking fields the inline path writes
  (`RagEndpoints.cs:~644-657`); that search freshness of a few seconds is acceptable for a just-created matter; whether the
  DocumentUploadWizard and "Send to Index" paths should follow (same helper).
- **§11:** Existing — `RagIndexingJobHandler`, `IPostUploadIndexingEnqueuer`. Extension — call the existing enqueue from the
  wizard path. Cost of doing nothing — ~4 s per uploaded file in every Create wizard Finish.

### 4.3 Overlap independent client steps

- **Change** (in `EntityCreationService` and each wizard's Finish sequence): run each file's upload → document → attach →
  analyze chain concurrently with a small cap (2–3), discover `sprk_document` nav props during the uploads, and start the email
  send as soon as what it attaches exists: at once when no wizard file is attached, after the document step (not after indexing)
  when one is. Keep the result's per-file warnings exactly as today.
- **Risk:** concurrent child creates under one new parent — check the post-create steps (restamp, sharee mirror, membership event)
  for races on the parent; this is the main reason to cap concurrency and test with 3+ files. Shared helper, so the Work
  Assignment and Document Upload flows change too (their tests must stay green).
- **§11:** no new surface: reorders awaits in existing functions. Cost of doing nothing — Finish time grows linearly with files
  (~5.5 s per file today).

### 4.4 Back off the `by-regarding` poll

- **Change** in `useRegardingPoll`: back off when nothing changes (e.g. 5 s → 30 s after several unchanged polls, reset on change,
  focus or a user action), and pause while a modal surface owns the screen. The communication-arrived event already exists
  server-side; push is a later option, not needed for the first step.
- **§11:** no new surface (a hook option). Cost of doing nothing — the single largest share of BFF server time and Dataverse API
  calls on dev; it scales with every open record page in production.

### 4.5 Poll Document Intelligence faster

- **Change** at `TextExtractorService.cs:866` and `:1096`: start with `WaitUntil.Started` and wait with a shorter polling interval
  (e.g. 500 ms), keeping the same total timeout; hold one client instead of creating one per call.
- **Risk:** more GET calls against the Document Intelligence rate limit (one per 500 ms per in-flight analysis); stay well inside it.
- **§11:** no new surface. Cost of doing nothing — every extraction (inline and in jobs) waits for a 2 s poll the result usually
  did not need.

### 4.6 Post-create and attach (owned by the create's projects)

- Run the independent post-create steps together (design note §3, ~1 s), and apply the merged access window and single-flight
  reads to the attach route, whose ~11 sequential Dataverse calls repeat the caller-access questions the document create just
  asked. Any change to access ordering needs uac-r2's review, as the create fix did. Not a new project's work; listed so it is not
  lost.

### 4.7 Cache configuration lookups in the send

- **Change:** the business-unit/team-by-name resolutions and the owning-team-of-BU resolution used by archive and participant
  writes read through a short-TTL tenant cache (the pattern `comm:accounts:send-enabled` already uses, 5 min).
- **§11:** Existing — `ITenantCache` entries like `comm:accounts:send-enabled`. Extension — the same cache for these lookups.
  Cost of doing nothing — ~0.6–1 s of repeated identical reads per send, and the same reads on every queued tail after item 1.

### 4.8 Route uncached metadata reads through `MetadataService`

- **Change:** entity-set / primary-id / relationship reads in the sites listed in §3.2 use `MetadataService` (Redis, 6 h) or the
  existing entity-set dictionaries. Chat tool handlers first (interactive, 10 reads in 7 files).
- **§11:** Existing — `MetadataService`. Extension — callers use it; no new service. Cost of doing nothing — 90–240 ms per
  uncached read on interactive routes, repeated per call.

### 4.9 Deploy the merged sender cache

No code. When the next uac-r2 candidate carries 3c611e76a2, the Finish loses ~1.1 s and the "Creating a ServiceBusSender" log line
should appear once per queue per instance, not per send.

## 5. Standing per-route latency budget check

Following root `CLAUDE.md` §16's enforcement ladder, strongest mechanism first:

1. **Type / lint:** not applicable — latency is not a property of a line of code.
2. **Test guard (CI and the `Stop` hook): call-count budgets.** Generalise the test harness's `DecisionCommitCallProfile`
   (`tests/integration/data-mutation/Signals/DecisionCommitCallProfile.cs`, which already counts every Dataverse call per decision
   step at the faked module boundaries) into a route-agnostic profile, and add one budget test per hot route: matter create,
   document create, attach, index-file, send. Each asserts (a) the number of Dataverse, Graph and Service Bus calls is at or below a
   recorded budget and (b) **zero duplicate metadata reads** in one request. Counts are deterministic, so the test cannot flake on
   timing. Ships with a must-fire control (a fake that issues one extra `EntityDefinitions(` read fails) and a must-not-fire
   control (today's code passes), and a ratchet baseline: today's counts are recorded per route; a change may lower them, never
   raise them without updating the baseline in the same PR, where review sees it.
3. **Production signal: wall-clock budgets.** Emit the create pipeline's step timings (`RecordCreationService.cs:2729`
   `StepTrace`, today a Debug log line) as an App Insights metric with route and step dimensions, and add the same trace to the send
   stages. A nightly query compares each budgeted route's p95 with a checked-in budget file (e.g. `create matter ≤ 5 s`,
   `send ≤ 5 s`, `index-file ≤ 5 s`) and opens a `quality-alert` issue through the existing `.github/actions/quality-alert`
   mechanism on breach. This cannot gate a PR (dev timings vary), so it is an alert, not a test.
4. **Prose:** only the budget values' rationale, in the budget file's header.

Enforced by: (2) a test guard with ratchet baseline; (3) a nightly quality alert.

## 6. Proposal: one project, `bff-performance-r1`

| Workstream | Items | Notes |
|---|---|---|
| W1 Communications send | 1, 7 (fallback: enrichment concurrency) | Needs a communications owner ruling on widening `DeferPostSend` |
| W2 Wizard Finish | 2, 3, 5 | Needs a ruling on async indexing (§4.2); touches the shared `EntityCreationService` |
| W3 Shared reads | 4, 8 | Independent, low risk; can start first |
| W4 Budget guard | 10 | Builds on `DecisionCommitCallProfile`; land early so W1–W3 show their effect in counts |

Items 6 and 9 stay with field-mapping-server-write-path-r1 and uac-r2. `GET /api/v1/external/notifications` (2.2 s p50, polled),
`GET /api/v1/records/{table}/{id}/family` (9.4 s p50) and the Office suggestion route (10.2 s p50) were measured but not traced;
each needs its own trace before a fix is proposed, and could be W3 follow-ups.

**Expected Finish after W1–W2** (inferred, two files, with email, after the merged create fix): create ~4 s, then documents
(~6 s with two files in parallel); the ~4 s send overlaps the documents when it attaches no wizard file (**~10 s**) and follows
them when it does (**~14 s**), down from ~51 s.

## 7. Limits of this assessment

- One traced Finish (MAT-000120) and 7 days of dev statistics; dev load and data are small. Production timings will differ.
- The create fix and the sender cache were merged but not deployed to dev when this was measured.
- Sweep findings marked *code* came from grep and reading, not from tracing every caller; uncached-read sites may have a caching
  caller not found here.
