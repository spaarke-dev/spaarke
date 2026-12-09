# Task 010 notes — widen RecordOwnerLookupCache to the send and its job run

Spec FR-06. Rigor FULL, opus @ high. Run as a parallel sub-agent on a throwaway branch reset to `work/bff-performance-r1`
(3ce03a60c8). Per the parallel-run rules, `current-task.md` and `TASK-INDEX.md` are not edited here; the coordinator updates them.

## Conflict check (hot path `Services/Communication/**`)

- The parallel task-021 fix round edits `CommunicationService.cs` around the enqueue and inline-fallback code. This task does not
  touch those regions. The inline-fallback calls (`ArchiveOutboundAttachmentsAsync`, inline `EnrichAsync`,
  `WriteParticipantIndexAsync` in the fallback tail) keep their current arguments, so they read as before (known limit 1).
- Open PR #3987 also edits `EmailDocumentFilingMirror.CreateFiling.cs`. This task adds one property (`OwnerLookups`) and passes it
  to two existing calls. The two changes may conflict textually, but they do not overlap in meaning. Coordinator: merge in either
  order and keep both.

## Lookup map: before → after

These are the business-unit and team configuration reads the owner resolver makes for each owner question.

- **R1:** the Secure Record business unit, by its configured name.
- **R2:** the Secure Record owner team, by business-unit name and team name.
- **R4:** a business unit's default owner team, by business-unit id.

The acting user's own row (R7) and "can this team be the Secure owner" (R3) are still not cached, as on master.

| Scope | Owner questions | Before | After |
|---|---|---|---|
| Send request: email (`POST /api/communications/send`), with 2 attachments | Communication row, each attachment row, thread create | No cache: R1 and R4 once per question | `RecordOwnerLookupCache.ForRequest(httpContext)`: R1, R2 and R4 once per request |
| Post-send job run (`CommunicationPostSend`) | Thread (server senders), `.eml` document (owner + CreateFiling owner + share sync), attachment documents and secure copies, enrichment review rows, participant rows | No cache: once per question (the archive asks R1/R2 for each document and share sync) | `RecordOwnerLookupCache.ForJobRun()`: R1, R2 and R4 once per run |

Measured in `Task010_OneSend_AsksItsOwnerConfigurationOnceInTheRequest_AndOnceInTheJobRun`, replaying each question's cache with a
counting R4 read: see Results.

Who carries the cache:
- **Request:** `SendCommunicationRequest.OwnerConfigurationReads`, set by the route for email sends only. It is `[JsonIgnore]` and
  `internal`, so a request body cannot set it.
- **Job run:** an explicit `ownerLookups` parameter.

The request cache reaches `ResolveOutboundOwnerAsync`, `CreateAttachmentRecordsAsync` (both modes) and the thread create
(`ThreadResolutionRequest.OwnerLookups`). The run's cache reaches the thread resolve, `ArchiveExistingAsync` (which carries it to
`.eml`, `CreateFiling` + `SyncChildAsync`, attachment copies and secure copies), `EnrichAsync` (review rows) and
`WriteParticipantIndexAsync`.

Route budget: `communication-send.dataverse` goes from 22 to 10. That is task 021's measured value (22 → 10 Dataverse calls per
request). The route budget test fakes the owner resolver (`RecordOwnershipResolverDouble`), so this task's owner-read reduction
does not show in that count; the count stays 10 after this change.

## Decisions

1. **A job run uses `ForJobRun()` (the request rule), not `new RecordOwnerLookupCache()`.** The POML says "`new
   RecordOwnerLookupCache()` per job run". But a pass cache keeps "not found" and refusals for R1 and R4, which breaks the POML's own
   ADR-009 constraint and acceptance criterion: "never keeps not-found or ambiguous". `ForJobRun()` is a static factory on the
   existing class (`new(requestScoped: true)`). It adds no new class, service, DI registration or cache entry. The rule is stricter
   than a pass cache. It is flagged for uac-r2 below.
2. **Email sends only.** The route hands the cache over only for `CommunicationType.Email`, the same condition as task 021's
   deferral flags. Other send types read as before.
3. **Enrichment overload.** `ICommunicationEnrichmentService` gains an `EnrichAsync` overload that takes the cache. It is a default
   interface method that forwards to the existing overload, so other implementations and the existing callers (incoming
   processing, the inline fallback) are unchanged. `CommunicationEnrichmentService` implements the overload, and its old overload
   passes `null`.
4. **Tests sit next to the existing suites**, not under the POML's `tests/unit/Sprk.Bff.Api.Tests/Services/Communication/`. They
   are in `CommunicationPostSendTests` (the send + job harness, which already has the inline/job split) and
   `RecordOwnerLookupCacheTests` (the keep rules). This reuses the existing harnesses instead of copying them.

## Known limits

1. The inline-fallback tail (enqueue failed) keeps its current call arguments, because that region belongs to the 021 fix round.
   There, the `.eml` owner uses the request cache (through `ArchiveToSpeAsync`'s `request.OwnerConfigurationReads`). The fallback's
   attachment documents, enrichment rows and participant rows ask without a cache, as before. Follow-up once the 021 fix lands:
   pass `request.OwnerConfigurationReads` at those three calls.
2. The reply-join path (`ThreadResolver.JoinThreadAsync` / reparent) asks without a cache, as before. It asks one question per
   send.
3. The Direct Messages owner check keeps its own existing verdict cache. It is not widened here (different mechanism, Message sends).
4. The route budget test cannot count owner reads (it fakes the resolver); the counts are proven by the task-010 tests instead.

## §11 justifications (new surface)

| Surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `RecordOwnerLookupCache.ForJobRun()` | `ForRequest`, `new RecordOwnerLookupCache()` | `ForRequest` needs an `HttpContext`; a pass cache keeps not-found (breaks ADR-009 here) | The job either reads R1/R2/R4 per question (FR-06 unmet) or keeps not-found answers |
| `SendCommunicationRequest.OwnerConfigurationReads` | `RecordCreationRequest.OwnerConfigurationReads` (same name, same role) | This is that pattern applied to the send request | The singleton service has no way to see the request's cache |
| `ThreadResolutionRequest.OwnerLookups` | Same as above | Same pattern on the thread request | The thread create reads per send outside the cache |
| `CreateFiling.OwnerLookups` | `RecordOwnershipContext.LookupCache` | Carries the value to the one owner question and share sync inside CreateFiling | The `.eml`/attachment document owner and share sync read per document |
| `ICommunicationEnrichmentService.EnrichAsync(…, ownerLookups, ct)` | `EnrichAsync(…, ct)` | Default interface method forwarding to it, so no implementer changes | Each enrichment review row reads R1/R4 again in the job run |
| Optional `ownerLookups` parameters (service, thread resolver, indexer, enrichment privates) | — | Plumbing only, default `null` = today | — |

## Summary for uac-r2 (coordinator to send; record the answer here)

> **bff-performance-r1 task 010 (FR-06): RecordOwnerLookupCache widened to the email send and its post-send job run.**
>
> **What is reused.** These are the business-unit and team configuration reads the owner resolver already caches for the
> child-records route:
> - R1: the Secure Record business unit, looked up by its configured name.
> - R2: the Secure Record owner team, looked up by (business-unit name, team name).
> - R4: a business unit's default owner team, looked up by business-unit id.
>
> Nothing else is cached. The acting user's row, "can this team be the Secure owner", the restricted-content walk, parent and
> record reads, RetrievePrincipalAccess and every caller-access check are all read as before.
>
> **Key.** R1: the configured name. R2: both configured names. R4: the business-unit id. Each is the same key as today.
>
> **Lifetime.**
> - Request: one HTTP request of `POST /api/communications/send` (email only). The route builds the cache with
>   `RecordOwnerLookupCache.ForRequest(httpContext)` and hands it to the send through a server-only request property.
> - Job run: one delivery of the `CommunicationPostSend` job. The run builds `RecordOwnerLookupCache.ForJobRun()` at its start and
>   drops it at its end. A redelivery builds a new one. Nothing is shared across requests, runs, users or tenants. There is no
>   process or distributed cache.
>
> **What is kept.** Only a found answer is kept (the request rule; `ForJobRun` uses the same rule). These are never kept, so the
> next question reads again:
> - not found
> - an ambiguous name
> - a refusal
> - a fault
> - a cancellation
>
> **Why a cached answer cannot stand in for an access check.**
> - The cached values are configuration rows (which unit and which team are configured), used only to choose an owner for a row
>   the BFF is about to write.
> - No access decision reads the cache. The send's caller checks (record access, sender validation, Direct-pair rules) run in full
>   on every request, before any owner question.
> - The job writes only rows of a send that has already been authorised.
> - Ownership results are unchanged. A test compares owners and writes with and without the caches.
> - The cache's life is one send or one run. The `DecisionCommitTeamWriteGuardTests` scan shows nothing on these paths writes a
>   team or business unit, so an answer cannot go stale inside that life.
>
> **Caller guard.** `RequestOwnerLookupCacheCallerGuardTests` now allows `ForRequest` / `OwnerConfigurationReads =` in
> `ChildRecordEndpoints.cs` and `CommunicationEndpoints.cs` (once each). It allows `ForJobRun()` only in
> `CommunicationPostSendJobHandler.cs` (once).
>
> **Question for you.** The task text said `new RecordOwnerLookupCache()` per job run. We used `ForJobRun()` (the request rule)
> instead, because a pass cache keeps "not found". Please confirm.

**uac-r2 answer:** pending (coordinator to send and record).

## Results

**Measured counts.** `Task010_OneSend_…`: an interactive email send with 2 attachments and `ArchiveToSpe`, in the post-send harness.

- **The request:** 2 owner questions at the resolver, plus the thread create (the thread resolver is a double in this harness).
- **The job run:** 6 owner questions (`.eml`, attachment documents, participant rows).

R4 (default owner team) reads:

| | Request | Job run |
|---|---|---|
| Before | 2 (3 with the thread create) | 6 |
| After | 1 | 1 |

R1 and R2 follow the same per-cache rule. `AJobRun_ThroughTheResolver_…` shows this through the real resolver: 4 questions in one
run read R1 and R4 once (before: 4 each), with the same owner. In a run with no Secure Record unit, R1 is read on every question
(not-found is not kept).

**Route budget.** `communication-send.dataverse` goes from 22 to 10. The 22 → 10 measurement is task 021's (see
`task-021-notes.md`). `RouteCallBudgetTests` pass at 10.

**Build.**
- BFF: 0 warnings, 0 errors.
- `Sprk.Bff.Api.Tests`: 0 errors.
- `Spaarke.ArchTests`: 0 errors.

**Tests.**
- Scoped run: filter `Communication|RouteCallBudget|RecordOwnership|OwnerLookup|ThreadResolver|Enrichment|SecureChildOwnership`,
  7388 tests: 7386 passed, 2 skipped, 0 failed.
- ArchTests: 3129 passed, 0 failed.

**Fail-before.** Three temporary mutations stood in for "before":
- `OwnerConfigurationReads` always null (the send ignores the request's cache).
- The job passes no cache.
- `ForJobRun()` returns a pass cache.

The tests would not compile against the HEAD files, because the new surface would not exist. Against the mutations, 4 of the 5
new tests fail:
- `Task010_OneSend…`: inline questions carried no cache.
- `Task010_TwoJobRuns…`: found `{null}`.
- `AJobRun_Keeps…`: `RequestScoped` was false.
- `AJobRun_ThroughTheResolver…`: R1 and R4 were read per question.

`Task010_TheOwnersAndTheWrites_AreTheSame…` passes both ways, by design: it pins that results are unchanged. After the restore,
all 23 targeted tests pass.

**Test scope.**
- The stated counts: request and job run.
- The not-kept rule: `AJobRun_Keeps…` and the resolver test.
- Two additions, each one line:
  - "same owners and writes with/without": the POML's negative "results identical" criterion.
  - "two runs share nothing": the lifetime claim in the uac-r2 summary.
- Guard controls: the must-fire and must-not-fire cases for the new `ForJobRun` scan, which the enforcement-ladder rule requires.

**Harness change.** In `CommunicationPostSendTests`, the enrichment double now answers both `EnrichAsync` overloads the same
way (the job calls the new one). The participant indexer's resolver double is exposed as `ParticipantOwnership`.

**Self review (independent review pending for the coordinator).**
- ADR-009: request/run scope only; configuration reads only; not-found, ambiguous and refused answers are never kept.
- ADR-010: no DI registration added.
- ADR-004/052: no new background work; the existing job handler gains a local.
- §10: no package added.
- No access check reads the cache.
- `OwnerConfigurationReads` is internal and `[JsonIgnore]`, so a request body cannot set it.
- Steps within a request or run are sequential and share one cancellation token, so the cache's first-reader token is safe.
- No Task.Run or fire-and-forget in `CommunicationService` carries the request's cache past its request.
- No F-class findings open.

rework: none task 010

## Publish size

Method as in task 021: `dotnet publish -c Release` of a `git archive` of each commit (`src/server`, `config`,
`Directory.Build.props`, `global.json`), zipped with `Compress-Archive`.

| Commit | Bytes | Files |
|---|---|---|
| Fresh master 2c7133ef3b | 44,154,941 | 186 |
| Branch base 3ce03a60c8 | 44,278,898 | 186 |
| Task 010 61ade39cdc | 44,279,888 | 186 |

- **This task:** +990 bytes against the branch base. Source only; no package or file added.
- **Against master:** +124,947 bytes (+0.12 MB), the whole project branch so far. That is under the +5 MB line and under the
  55 MB review line.
- **Why the branch base is also measured:** master holds none of the project's earlier tasks, so it alone cannot isolate this
  task's delta.

## uac-r2 review (2026-12-09)

**OK.** The request cache lives in `HttpContext.Items` and is null on an ended request; `ForJobRun()` is a new instance per
delivery, so nothing outlives its request or run. Only found answers are kept (one secure business unit, an owned default team
with a non-empty id, a secure owner team with no refusal); not-found, ambiguous, refused and faulted answers are read again.
Using the request rule for `ForJobRun` instead of the plain constructor is the right call. Keys are configuration only; no access
decision reads the cache. `OwnerConfigurationReads` is internal, init-only and not bindable from a body. The guard allows
`ForRequest` in the send route and `ForJobRun` only in the post-send handler. The planned follow-up (request cache into the
three inline-fallback steps) is approved under the same rule; send uac-r2 that diff when it lands.

Merged onto work/bff-performance-r1 as d68b6cd449 + 01a31b675c (one test-file conflict with the 021 review fixes: both sides'
new tests kept). After the merge: build 0 errors; CommunicationPostSend / RecordOwnerLookupCache / RouteCallBudget /
CommunicationSendContract tests 111/111; ArchTests 3129/3129.
