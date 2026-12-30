# Task 023 notes — RecordPrefill job handler on sdap-jobs (FR-03, FR-10)

## What was built

| File | Change |
|---|---|
| `Services/Records/Jobs/RecordPrefillJobHandler.cs` (new, internal) | ADR-004 `IJobHandler`, `JobTypeName = "RecordPrefill"`, `IdempotencyKey(draftId)` = `record-prefill-{draftId}`, payload record `RecordPrefillPayload(DraftId, TenantId, CallerOid, Kind, EnqueuedAt)`. Flow: payload → owner (tenant + oid) → processed-marker check → owner-keyed lock (job id) → read draft → terminal-stage check → `reading` → read files → `extracting` → `MatterPreFillService` / `ProjectPreFillService.AnalyzeStagedFilesAsync(payloadTenant, payloadOid, files, correlationId)` → outcome mapping → terminal stage + result → processed marker. |
| `Services/Records/Jobs/RecordPrefillQueue.cs` (new, internal) | `QueueAsync(draftId, tenantId, callerOid, correlationId, ct)` → `Queued \| QueueUnavailable`. Writes stage `queued` first (and reads the draft's kind inside that write), then submits one `JobContract` (JobType, SubjectId = draft id, IdempotencyKey from the draft id, MaxAttempts 3). Any submit exception (ServiceBusException, UnauthorizedAccessException, ...) → draft left at `Failed / queue_unavailable`, returns `QueueUnavailable`. |
| `Infrastructure/DI/JobProcessingModule.cs` | Two Scoped registrations beside `AppOnlyDocumentAnalysisJobHandler` (handler as `IJobHandler`, queue concrete). |
| `Api/Workspace/Models/PreFillResponse.cs`, `Services/Workspace/ProjectPreFillService.cs` | See "Deviation 1". |

## Placement (root §10, bff-extensions)

In the BFF, `Services/Records/Jobs`, on the existing `sdap-jobs` queue (ADR-052: queue → ADR-004 `IJobHandler`, host = the BFF job processor). No new package, endpoint, `BackgroundService` or timer; no AI type injected (ADR-013: AI only through the pre-fill services). Component justification (§11) is in the file headers. Publish size: **not measured, +0 package** (main session measures at wave end). `dotnet list ... --vulnerable`: not run, no package added.

## Outcome mapping (closed set; handler returns `Success` for every row)

| Pre-fill answer | Draft stage | Reason code |
|---|---|---|
| matter `ACTION_NOT_CONFIGURED:` prefix / project `OutcomeCode` | `not_configured` | `not_configured` |
| `NO_TEXT` | `nothing_found` | `no_text` |
| `TIMEOUT` | `failed` | `timeout` |
| `EXCEPTION` | `failed` | `exception` |
| `PARSE_FAILED` (not in the POML set; see below) | `failed` | `parse_failed` |
| fields returned | `done`, fields stored (create) or `FileProposals` (update) | — |
| answer with no non-empty field (project) | `nothing_found` | `no_fields` |
| draft has no files | `nothing_found` | `no_files` |
| a file entry gone from the cache | `failed` | `files_missing` |
| text extraction threw | `failed` | `exception` |
| draft missing / expired / not the payload caller's | no write, `Success`, one Information "dropped" line | — |
| store Unavailable | `JobOutcome.Failure` (processor retries); on the final delivery the job also tries to leave the draft at `failed / retries_exhausted` | — |
| cancellation (host stopping) | `JobOutcome.Failure`, no terminal write | — |

Result field keys are the `RecordFieldSets` keys (same on matter and project): `title`, `description`, `type`, `practiceArea`. The pre-fill's assignee names (attorney, paralegal, outside counsel) are dropped: they are not editable in v1 (D-005) and none is Assigned To. For an **update** draft the result is `Proposal.FileProposals` (`RecordDraftChange(key, null, value, File)`), `PreFill.Fields` stays null, a field the user already typed a change for gets no second proposal, and `CurrentValue` is null because the job reads no Dataverse data (042/044 must fill the "old" side from the record they already read).

## Deviations from the POML

1. **`ProjectPreFillResponse` gained `OutcomeCode` (`[JsonIgnore]`, optional last parameter; `Empty(string? outcomeCode = null)`).** Without it a project result cannot tell not-configured / no-text / timeout / exception apart (all were the identical empty response; only the matter response carried a code in `DebugRawAiResponse`), so acceptance criterion 2 was impossible for projects. The code is a fixed word, never model output or an exception message; it is not serialized (test `ProjectPreFillResponse_OutcomeCode_IsNotPartOfTheRoutesJson`), so the Console route's bytes are unchanged. Record equality now includes it, so 6 existing assertions of `ProjectPreFillResponse.Empty()` (ProjectPreFillServiceTests ×5, PrefillParityTests ×1) now name the expected code (which also pins each code). **consolidation-r1 owns these files; they need to see this at PR time.**
2. `QueueAsync` keeps the POML signature; the draft kind comes from the draft inside the stage write (no extra parameter). A draft that is gone or an unavailable draft store is also `QueueUnavailable` (the POML's outcome set is two-valued).
3. Any submit exception, not only `ServiceBusException`, maps to `QueueUnavailable` (a missing sender role is an `UnauthorizedAccessException`; the tool needs one clean path).
4. Terminal-stage check on redelivery (a draft already `done/nothing_found/not_configured/failed` completes without the AI) is on top of the key marker: the marker write can fail after the stage write.
5. Steps 1 (merge origin/master) and 6 (TASK-INDEX, POML status, drift script) and step 5's uac-r2 message were not done: the shared-worktree brief reserves them for the main session.

## Tests

| File | Tests |
|---|---|
| `tests/unit/Sprk.Bff.Api.Tests/Services/Records/Jobs/RecordPrefillJobHandlerTests.cs` | all outcomes × both record types, stage order, tenant/trace from the job, update proposals, expired / deleted / deleted-mid-run, store unavailable (read, result write, final delivery), host stop, extractor throwing, invalid payloads, terminal-stage redelivery, foreign lock, kind mismatch, producer payload (ids + kind + time only, sentinels absent), stage `queued` before submit, queue refusal (2 faults), draft gone, store down, and the ADR-015 log sentinel test over 11 paths (success, not configured, no text, timeout, exception, parse failure, extractor throws, AI throws, expired, store unavailable, queue refused). |
| `tests/integration/tenant/Records/RecordPrefillJobTenantIsolationTests.cs` | foreign oid / tenant / both → quiet drop, nothing read or written, marker untouched; two callers each run on their own files and tenant; queue for a non-owner queues nothing. |
| `tests/integration/regression/Mcp/RecordPrefillJobIdempotencyTests.cs` | redelivery + retry copy run the AI once; marker present → AI skipped, draft untouched; concurrent duplicate while the first runs → AI once; another draft's job is not skipped; a failed attempt that never reached the AI is retried. |
| `tests/unit/.../Records/Jobs/RecordPrefillHarness.cs` | shared set-up (real store, real pre-fill services, real `IdempotencyService`; doubles: cache faults, text extractor, Binding resolver, AI facade, job submission). |

Tests beyond the criteria (one line each): foreign lock / kind mismatch / extractor throw / host stop / final delivery (each a branch of the handler that otherwise ships unproven); `OutcomeCode` not serialized (guards the Console wire format); field keys exist in `RecordFieldSets` (guards drift of the stored keys).

Counts: RecordPrefill-filter 61 tests, 0 failed (60 + the JSON guard). See the report for the wider runs.

### Seeding / mutation proofs (each restored; counts are failures out of 60)

| Mutation | Result |
|---|---|
| `IdempotencyKey` differs per call | 7 failed (marker-present, concurrent duplicate, foreign lock, stage/key assertions) |
| one constant key for all drafts | 2 failed (another draft's job skipped; two callers) |
| tenant `null` passed to the service | 2 failed |
| handler logs `DebugRawAiResponse` | 3 failed (log sentinel: success, ai-throws, parse-failed) |
| terminal-stage check removed | 1 failed |
| project `OutcomeCode` dropped | 5 failed (project mapping rows) |

## ADR-015 / NFR-05 findings (not fixed here)

- `MatterPreFillService.ExtractFieldsViaLinearAsync` and the project twin do `LogError(ex, ...)`: the exception object (message and stack) of the AI call is logged. An Azure OpenAI error message is normally not document content, but a content-filter error can echo input. Task 021's files; the handler itself logs exception TYPE only. Needs filing.
- `RecordDraftStore.Finish` passes the cache exception to the logger (Redis fault text; no draft content). Task 011's file; no action unless the cache can echo keys (it does not carry values).
- `MatterPreFillService.TryParseEntityExtractionFormat`: a response whose JSON root is a string or array (`root.TryGetProperty` on a non-object) throws `InvalidOperationException`, giving an `EXCEPTION` response instead of `PARSE_FAILED`. The job maps both to `failed` so the user sees no difference; same family as the 021 round-2 fixes.
- The matter service answers a well-formed object with no pre-fill field as `PARSE_FAILED`, so the job reports `failed / parse_failed` for it where the project path reports `nothing_found / no_fields`.

## Known limits

- **Store unavailable while writing the result**: the job fails and is retried; the retry runs the AI again (the draft is not terminal and the marker is not set). Bounded by 5 deliveries; on the last one the draft is moved to `failed / retries_exhausted` if the store answers by then.
- A draft left at `reading`/`extracting` by a crash is redelivered after the message lock expires; the lock takeover is the reference handler's (same job id, lock old enough). Until then the widget shows the running stage.
- The staged content type is `application/octet-stream` (021's note): the handler passes it as stored; the pre-fill services never check it (only `ValidateStagedFiles` does, and the job does not call it: the tools validate at stage time, FR-02).
- Hints are not merged with AI values here (FR-04 is the widget's, owner assumption).
- Redis capacity for drafts (decisions.md, OPEN for the owner before deploy 019) is unchanged by this task.

## uac-r2

The caller-path review message (SendMessage local_94feedd9-4df1-43b0-b64b-8f530ca3626a with the PR link) is the main session's; not sent from here. Points for the review: the job takes tenant and oid only from the payload and the store keys on both (a foreign payload finds no draft); no `HttpContext`, token or Dataverse access anywhere in the handler or queue; the payload holds ids and kind only.

## Results and gates (2026-12-13)

- Build: BFF and test project 0 warnings, 0 errors. `dotnet format whitespace --include` clean on all 11 changed `.cs` files.
- `RecordPrefill` filter: 61 passed, 0 failed (handler + queue unit tests incl. theory rows, 3 tenant-isolation, 5 regression). Wider run (`Workspace|PrefillParity|RecordPrefill|Records|DiGraphValidation|Mcp`): 3469 passed, 6 skipped, 0 failed. `Spaarke.ArchTests` full: 3403 passed, 0 failed. DiGraphValidationTests passes (handler and queue resolve).
- Fail-before: the 6 mutations above; `Process_EachPreFillOutcome...` for projects failed before the `OutcomeCode` change by construction (no code to read) and the 6 pre-existing `Empty()` assertions failed when the code was added until they named it.
- code-review (self, step 9.5): no HttpContext/token/Dataverse/`BackgroundService`/AI type in the handler or queue; exception objects never logged by this task's code; every stage write goes through the store's lock; cancellation never writes a terminal stage; the processed marker is written only after the result. adr-check: ADR-004 (JobType constant, idempotent per draft, sdap-jobs), ADR-009 (cache only via the store), ADR-010 (two concrete Scoped registrations), ADR-013 (AI only via the pre-fill services), ADR-015 (ids/counts only; sentinel test), ADR-017 (each stage visible; unavailable store never an unhandled exception), ADR-038 (mocks only at module boundaries; no HttpMessageHandler/IServiceClient mocks; KEEP paths for tenant and regression tests), ADR-052 (no token, no new timer service). Independent adversarial passes (tenant-isolation tag: two) are the main session's.

## Fix round 1 (2026-12-13)

Two adversarial reviews of 023; each item below has a test that failed with that item's change reverted (all other items kept) and passes with it. Fail-before run: 30 failed of 249 in the pre-fill filter with all ten reverted at once; restored, 278/278 pass in the full filter.

| # | Change | Fail-before |
|---|---|---|
| 1 | `RecordPrefillQueue.QueueAsync` writes `Queued` only when `PreFill` is null or already `Queued`; any other stage (reading, extracting, done, nothing_found, not_configured, failed) is left untouched, nothing is submitted, new outcome `RecordPrefillQueueOutcome.AlreadyStarted` (024/042 treat it as success). A `Queued` draft still submits again (the per-draft idempotency key and the handler's lock cover a duplicate job). | `Queue_AgainAfterTheJobRanToDone_KeepsTheResult_AndSubmitsNothing`, `Queue_ForADraftPastQueued_...` x6 rows (Done/Extracting/Failed/NotConfigured/NothingFound/Reading) |
| 2 | Stage write `Unavailable` now also calls `MarkQueueFailedAsync`; that method logs (no content) when the store answers non-Ok, not only on exceptions. | `Queue_WhenTheStageWriteFailsOnce_LeavesTheDraftAtFailedQueueUnavailable_...` (new; one cache write fault, then recovery: draft ends `Failed/queue_unavailable`), `Queue_WhenTheDraftStoreIsUnavailable_...` (extended: asserts the "could not mark draft" line) |
| 3 | Cancellation of the FINAL delivery routes through `FailAsync` (draft `Failed/retries_exhausted`). Non-final cancellation is unchanged (Failure, no terminal write). | `Process_WhenTheHostIsStoppingOnTheFinalDelivery_LeavesTheDraftAtFailedRetriesExhausted` |
| 4 | An update draft with no `Proposal` and fields to store writes `Failed / no_proposal` (new `Reasons.NoProposal`) and the "finished" log line states what was written. A NothingFound/Failed outcome on such a draft is unchanged. | `Process_UpdateDraftWithNoProposal_WritesFailedNoProposal_NotDone` |
| 5 | `Map` is now `internal static`: `null`/`OK` read the fields, `NO_FIELDS` is NothingFound/no_fields, every other code is `Failed / unknown_outcome` (new `Reasons.UnknownOutcome`). `CodeOf` returns `UNKNOWN` for a prefix that is not an upper-case code (was `null` = "has fields"). `PreFillOutcome` is `internal` for the test. | `Map_AnUnknownNonOkCode_...` x3 rows, `CodeOf_...("something unexpected: here")` |
| 6 | **MatterPreFillService:** a response that parsed as JSON (direct parse did not throw) but yields no field after the fallbacks is `NO_FIELDS: <same 500-char tail as before>` instead of `PARSE_FAILED`; new public const `NoFieldsReasonCode`. Truncated / non-JSON stays `PARSE_FAILED`. The handler maps it to NothingFound/no_fields, so matter and project agree. `DebugRawAiResponse` has no reader in `src/client` or `src/solutions` (grep, case-insensitive: no hit), so the Console route's HTTP answer changes only in that debug string. **Test that pinned the asymmetry and was changed:** `MatterPreFillServiceTests.AnalyzeStagedFiles_UnparseableResponse_...` row `parse-failed-no-fields` (expected `PARSE_FAILED`, now `NO_FIELDS`; theory gained `expectedCode`), and the handler theory row `matter / no-fields` (was Failed/parse_failed, now NothingFound/no_fields). | `...parse-failed-no-fields...NO_FIELDS` row, handler `matter/no-fields` |
| 7 | **MatterPreFillService:** `TryParseEntityExtractionFormat` returns null when the root is not an object; **also** `UnwrapRawResponse` (the review named only the first, but a string/array root threw there first: `TryGetProperty` on a non-object throws `InvalidOperationException`) is guarded the same way. Result: `PARSE_FAILED` with the existing no-content diagnostics, no Error log. | `AnalyzeStagedFiles_ResponseRootIsAStringOrArray_ReturnsParseFailed_NotAnException` x4 rows (bare string, bare array, rawResponse around an array, rawResponse around a string), handler `matter/array-root` |
| 8 | **Both pre-fill services:** the AI-call `catch (Exception)` logs `{ExceptionType}` (`ex.GetType().Name`) + request id at the same level (Error); the exception object is no longer passed to the logger. Response codes unchanged (`EXCEPTION: <message>` for matter DebugRawAiResponse, `EXCEPTION` for project). The sentinel tests record the logger's exception now (`ListLogger` entries carry it) and the handler-level log sentinel test covers matter and project AI exceptions (`ai-throws`, `ai-throws-project`) and no longer exempts `ai-throws` from the exception-sentinel check. | `...TheAiCallThrows_LogsTheExceptionTypeOnly...` (matter, project), `Logs_OnEveryPath...(ai-throws)` and `(ai-throws-project)` |
| 9 | **Both pre-fill services:** AI facade not registered (`_prefillAi is null`) is answered right after the no-text check, before any routing call, as the not-configured code (`ACTION_NOT_CONFIGURED: AI features are disabled ...` matter, `ACTION_NOT_CONFIGURED` project) with one Warning line; the job maps it to `not_configured`. It could be told apart without new surface (the optional constructor parameter is already null-able). `RequireAi()` stays as the defensive inside the try. **Test changed:** `MatterPreFillServiceTests.AnalyzeFiles_ActionBound_AiDisabled_ReturnsTheExistingExceptionEmpty_Task065` (pinned `EXCEPTION: Matter pre-fill requires AI features.`) is replaced by `AnalyzeFiles_AiDisabled_ReturnsTheNotConfiguredEmpty_AndCallsNoAi`; a project twin was added. | both unit tests, handler `matter/ai-off` and `project/ai-off` |
| 10 | `RecordPrefillHarness.cs` (with `SharedLogger`, `StageHistoryCache`) moved to `tests/integration/Shared/Records/` (namespace `Sprk.Bff.Api.Tests.Shared.Records`); `RecordPrefillJobHandlerTests.cs` moved to `tests/integration/data-mutation/Records/` (namespace `Sprk.Bff.Api.Tests.Integration.DataMutation.Records`). Both folders are already inside the csproj's `Shared\**` and `data-mutation\**` globs: no csproj edit. The tenant and regression tests' usings were updated. `tests/unit/.../Services/Records/Jobs/` is gone. | n/a (compiles and the same tests run) |

### For consolidation-r1's PR-time review (their files, changed here)

`MatterPreFillService.cs`: `NoFieldsReasonCode` const; AI-off short-circuit to `ACTION_NOT_CONFIGURED`; `NO_FIELDS` for a well-formed answer with no field; non-object root guards in `UnwrapRawResponse` and `TryParseEntityExtractionFormat`; the AI-call catch logs the exception type, not the exception. `ProjectPreFillService.cs`: AI-off short-circuit; the AI-call catch logs the exception type. `MatterPreFillServiceTests.cs` / `ProjectPreFillServiceTests.cs`: `ListLogger` entries gained the exception (tuple third element; existing `Level`/`Message` uses unaffected), the two pinned-behaviour tests above. Behaviour change visible on the Console route: only `DebugRawAiResponse` text (NO_FIELDS vs PARSE_FAILED; ACTION_NOT_CONFIGURED vs EXCEPTION when AI is off; the 503 comment on `RequireAi()` was already untrue, the route returned the empty 200).

### Placement note (POML vs tests/CLAUDE.md)

The POML put the job tests under `tests/unit/Sprk.Bff.Api.Tests/Services/...` (grandfathered, non-KEEP); tests/CLAUDE.md says new test files go under a KEEP path, so the handler tests are now data-mutation (draft stage/result writes) beside the tenant and regression files. tests/CLAUDE.md wins. One residual: the harness uses `RecordingTenantCache`, which lives in task 011's grandfathered `tests/unit/Sprk.Bff.Api.Tests/Services/Records/RecordDraftStoreTests.cs` (same assembly, `using Sprk.Bff.Api.Tests.Services.Records;`). Moving that class to `tests/integration/Shared/` would remove the last dependency of the KEEP-path tests on a non-KEEP file; it is task 011's file, so not done here.

### Known limits (new)

- `Queue_...AlreadyStarted` for a draft left at `Failed/queue_unavailable`: a retry of `QueueAsync` is also AlreadyStarted (stage Failed), so a draft whose queue failed cannot be re-queued by calling the producer again; the user cancels and recreates, or 024/042 may choose to reset the stage first. Per the review brief ("any other stage: change nothing").
- The unchanged write for AlreadyStarted still goes through the store's update, so the draft's `Revision` increments by one; nothing else changes.

## PR 4566 review round (2026-12-23)

- `RecordPrefillHarness.cs` now lives in `tests/unit/Sprk.Bff.Api.Tests/TestInfrastructure/`. `tests/integration/Shared/**` also compiles into Spe.Integration.Tests, Sprk.Bff.Api.IntegrationTests and the control-plane load tests, which cannot build it (CI compile failure at c4f21ed40c).
- AI off (ai-consolidation-r1): DI registers `NullTextExtractor` / `NullWorkspacePrefillAi`, so the null-facade branch never ran. Both services now answer `ACTION_NOT_CONFIGURED` for `FeatureDisabledException` and when the extractor reads none of the file types. Tests use the real Null classes, one case per switch; they fail on the old code.
- File names (uac-r2, F1): `RecordToolSupport.CheckFiles` refuses a name the save would refuse, and a repeated name, as `record.file_invalid`, before the draft is stored. Before, the record was created and the file was lost.
- Client disconnect (uac-r2, K3): ModelContextProtocol 2.3.1 awaits running handlers before the request ends. Stateless `StreamableHttpHandler.HandlePostRequestAsync` holds `await using` on the session; `StreamableHttpSession.DisposeAsync` awaits `ServerRunTask`; `McpSessionHandler.ProcessMessagesCoreAsync` awaits `allHandlersCompleted` in its `finally`. The commit's captured `HttpContext` stays valid. Re-check on an SDK upgrade.
