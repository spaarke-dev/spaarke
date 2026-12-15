# Test diet — bff-performance-r1 (task 090 step 2)

**Run date:** 2026-12-10. **Branch:** `work/bff-performance-r1`. **Method:** `/test-diet` (ADR-038 §7, bans B1 to B17, touch-radius
expansion, A1 fitness-function rule, 2026-10-12 grandfathering). The skill's own file name is `test-diet-report.md`; this project
keeps the report as `test-diet-report.md` at the coordinator's request.

**Scope:** every test file added or changed by the project: PR #3999 (`git diff a575733be4^1 a575733be4`) plus the unmerged commits
(`git log --no-merges origin/master..HEAD`). 35 `.cs` files under `tests/` (7 are helpers, the baseline JSON is not a test) and 24
client test files (jest, plus one test helper). Mechanical scan over all `.cs` files for B-ban markers (Mock-heavy, `NonPublic` reflection,
`GetRequiredService`, `ArgumentNullException`, `NotThrow`, names without `{Method}_{Scenario}_{Result}`): 0 odd names; marker hits
listed below. The registry `tests/.reliability-registry.json` lists none of the touched tests.

## Summary

| Class | Count | Action |
|---|---:|---|
| MAINTAIN, written by the project, at a KEEP path | 28 tests in 6 files (plus 3 helpers and the baseline JSON) | kept |
| MAINTAIN, written by the project, were NOT at a KEEP path | 3 test files (23 tests) + 1 helper | moved with `git mv` (below) |
| FITNESS FUNCTION (ArchTests; 2 new, 1 modified) | 3 files, 15 tests | kept |
| MAINTAIN, pre-existing files the project modified (swept; listed under "Maintain" and "Marker hits") | the rest of the 35 files | kept |
| SCAFFOLDING (client) | 1 test | deleted |
| AMBIGUOUS (swept, written by another project) | 2 tests | left; reasoned below |
| ORPHAN / DETACHED / PATH-VIOLATION left open | 0 | none |

No test that is the only proof of an acceptance criterion was deleted.

## Applied changes

### Moved to a KEEP path (path violation: added after 2026-10-12 under `tests/unit/Sprk.Bff.Api.Tests/`, outside the KEEP folders)

| From | To | Tests | Why keep |
|---|---|---:|---|
| `Services/Ai/Handlers/ChatToolMetadataReadsTests.cs` | `tests/unit/domain/Ai/ChatToolMetadataReadsTests.cs` | 8 | FR-07 acceptance: one metadata read per request, as the caller, never across requests, failure not kept |
| `Services/Ai/TextExtractorDocIntelPollTests.cs` | `tests/unit/domain/Ai/TextExtractorDocIntelPollTests.cs` | 10 | FR-05 poll loop: fast window, Retry-After, cancel, timeout, failure surfaces |
| `Telemetry/StepTimingTests.cs` | `tests/unit/domain/Telemetry/StepTimingTests.cs` | 5 | FR-08: one duration with route, step and outcome; cancelled is not failed; a throwing listener never fails the work |
| `Telemetry/StepTimingCapture.cs` (helper) | `tests/unit/domain/Telemetry/StepTimingCapture.cs` | helper | used by the seam and data-mutation step-timing tests |

Namespaces are unchanged. All four folders compile into `Sprk.Bff.Api.Tests` (`..\domain\**` and the unit project itself), and
the shared-host guards already scan both places, so no guard or project file changes.

### Deleted

| File:test | Class | Why |
|---|---|---|
| `src/client/shared/Spaarke.UI.Components/src/services/sdap/__tests__/SdapApiClient.test.ts` : `exposes no indexFile method — indexing is queued server-side on attach` (and its empty `describe('indexing')`) | SCAFFOLDING (B8/B11: pins that a deleted method stays absent, through an `as unknown as Record` cast) | The wizards' "no index request" behaviour is pinned where it matters: `CreateEventWizard.noIndexRequest`, `uploadOrchestrator.test` ("sends no rag/index-file request"), the Create wizard `finishOverlap` tests. The compiler already refuses a caller of the deleted method. Whole file otherwise kept (11 tests). |

## Maintain, written by the project (kept at the KEEP path)

| File | KEEP path | Tests | Why maintain |
|---|---|---:|---|
| `tests/integration/data-mutation/RouteBudgets/RouteCallBudgetTests.cs` | integration/data-mutation | 6 | SC-7: call-count budgets for attach and send, plus controls that a violation is reported and an at-baseline run is not |
| `tests/integration/data-mutation/RouteBudgets/RouteCallBudgets.cs`, `route-call-budgets.json` | data-mutation (helper, ratchet baseline) | — | the reviewed baseline the budget tests read |
| `tests/integration/data-mutation/Signals/RouteCallProfile.cs`, `RouteCallProfileTests.cs` | data-mutation | 3 | the profile is the measurement tool of the budgets; tests pin boundary/operation reporting and duplicate-read detection |
| `…/RecordOwnership/SecureChildOwnershipAiToolTests.RouteCallBudget.cs` | data-mutation | 2 | budgets for matter and document create through the child-records route |
| `…/Communication/CommunicationPostSendTests.StepTimings.cs` | data-mutation | 5 | a throwing metrics listener never fails the send or the job (FR-08 safety) |
| `…/Communication/CommunicationPostSendTests.ArchivePin.cs` | data-mutation | 10 | issue #4044: item-bound pin, container check first, no exception text in details, redelivery cases |
| `…/Communication/CommunicationPostSendTests.cs` (modified, pre-existing file) | data-mutation | 56 (project added the pin, parity and failure cases) | job parity with the inline tail, archive, bell, redelivery |
| `tests/integration/seam/RecordCreation/RecordCreationServicePipelineSeamTests.StepTimings.cs` | integration/seam | 2 | one duration per pipeline step; a throwing listener does not change the create |
| `tests/Spaarke.ArchTests/RequestMetadataScopeCallerGuardTests.cs` | ArchTests (fitness function, with must-fire and must-not-fire controls) | 6 | only listed callers open the request metadata scope |
| `tests/Spaarke.ArchTests/RequestOwnerLookupCacheCallerGuardTests.cs` | ArchTests | 3 | only the named routes and the job build an owner lookup cache |
| `tests/Spaarke.ArchTests/DecisionCommitTeamWriteGuardTests.cs` (modified) | ArchTests | 6 | guard stays; scan and controls |

Client tests (jest, colocated with the source as the client packages do; outside the .NET KEEP-path rule): all 24 files were
scanned by name and test count, and the ones the project wrote or changed substantially were read; all are behaviour tests: `EntityCreationService.concurrentChains` (24: order, cap 3, large file
alone, same-name grouping, progress, `/analyze` cap), the `finishOverlap` tests of the four Create wizards, `TodoWizardDialog.create`,
`CommunicationTimeline.characterize.poll` and `regardingUserAction`, the panel's `CommunicationConversationPanelApp.poll` (9) and
the Document Upload wizard orchestrator tests. `CreateEventWizard.noIndexRequest` (1 test) is kept: it is the Event wizard's only proof of FR-02,
although its sentinel double names a removed method.

## Marker hits, reviewed

| File:test | Marker | Written by | Class | Decision |
|---|---|---|---|---|
| `tests/unit/domain/Dataverse/RecordOwnerLookupCacheTests.cs` : `R7_IsNotCached_TheCacheHasNoActingUserEntry` | B8 (`BindingFlags.NonPublic` reflection) | ISS-010 D1, not this project | AMBIGUOUS (swept) | Left. It pins an access-review condition by member name; the behavioural half ("the user's row is read per question") is in the same file. Convert to a behavioural test in a later owner-led pass. |
| same file : `R3_IsNotCached_NoReaderTakesTheCache` | B8 | ISS-010 D1 | AMBIGUOUS (swept) | Left, as above. |
| `RecordCreationServicePipelineSeamTests.FreshRecordId_CanOnlyBeMadeByItsFactory_NeverFromAGuid_DI183` | B8 reflection | DI-183 (#3372) | structural invariant with a must-fire note | Left. |
| `RouteCallBudgetTests`, `SecureChildOwnershipAiToolTests.RouteCallBudget`, `RecordCreationServicePipelineSeamTests` | `GetRequiredService<>` | project / earlier | used to build the host under test, not asserted on | Not B3: no assertion on resolvability. |
| `ChatToolMetadataReadsTests` (4 `Mock<>`) | B1 candidate | project | MAINTAIN | Moqs sit at the module boundary (`IDataverseUserClient` / HTTP context); 8 tests, each with several behavioural assertions. |

## Verification after the changes

| Run | Result |
|---|---|
| `dotnet test tests/Spaarke.ArchTests` (after the moves) | 3309 passed, 0 failed, 0 skipped (12 m 8 s) |
| `dotnet test tests/unit/Sprk.Bff.Api.Tests` filtered to the touched suites (moved tests, step timings, route budgets and call profile, post-send, RAG indexing, send contract baseline, attach contract, owner lookup cache, server send) | 277 passed, 0 failed |
| the three moved .NET files alone | 30 passed (the name filter also matches sibling suites) |
| `npx jest src/services/sdap/__tests__/SdapApiClient.test.ts` in `Spaarke.UI.Components` | 11 passed (12 before the deletion) |

Net change: 1 test deleted, 4 files moved (23 tests), 0 files deleted. The sweep of pre-existing modified files (e.g.
`DocumentContainerRelocatorTests`, `RelocatedFileIndexingTests`, `RagIndexingJobHandlerTests`, `CommunicationServiceServerSendTests`,
`DocumentModifiedByPersonWriteTests`) was mechanical (names, Mock count, reflection and wiring markers) and found nothing beyond the
marker hits above.

## Addendum 2026-12-13 — tests added after this report (task 023)

Task 023 (PR #4166, merged `8599517c8b`) added three tests to `tests/unit/Sprk.Bff.Api.Tests/Services/Communication/CommunicationServiceTests.cs`,
a file that existed before the project (the "pre-existing files the project modified" row above):
`SendAsync_WithInvalidSenderAndAttachments_RefusesBeforeReadingAnyAttachment`, `SendAsync_WithSenderAtDailyLimitAndAttachments_RefusesBeforeReadingAnyAttachment`
and `SendAsync_UserModeCallerNotEnabledWithAttachments_RefusesBeforeReadingAnyAttachment` (review fix `c80a029053`).

| Verdict | Reason |
|---|---|
| MAINTAIN, kept in place | Behaviour tests of a rule the code must keep (a refused sender gets no attachment download); each failed on the old order and passes on the new one (`notes/task-023-notes.md`). No B1–B17 ban hit: real service under test, boundary fakes only, behavioural assertions. Same rule as the other project additions to pre-existing files: not moved. |
