# Task 012 notes - OfficeVersionSave email re-save and email save family

Branch `claude/ths-p1-012` (base `6f20dc6d60`, master with the pilot merged). Rigor FULL (tests/**). Eight classes, 46 tests.

## 1. Fixture design

All eight classes derive from `SharedHostTest<TFixture>` and take the fixture as `IClassFixture<TFixture>`. Each test takes a fresh world
(`Fixture.UseNewWorld()` / `Fixture.UseWorld(w)`); the base shared mode (task 010) resets the ownership double, the distributed cache and the
memory cache before every test. No class calls `WithWebHostBuilder`.

| Class | Fixture | What a test sets on it |
|---|---|---|
| OfficeEmailReSaveFinalizationPendingTests | `OfficeVersionSaveSharedHost` (010) | world with `WorkersFinishInstantly = false`; `Fixture.MarkFinalizationProcessedAsync` |
| OfficeEmailReSaveNotStoredTests | `OfficeVersionSaveSharedHost` | world only |
| OfficeEmailReSaveReadsNoBytesTests | `OfficeVersionSaveSharedHost` | world only |
| OfficeEmailSaveNamingTests | `OfficeVersionSaveSharedHost` | world only |
| OfficeEmailReSaveFailClosedTests | `OfficeVersionSaveOptionalSwapsHost` (new) | `Fixture.Authorization` (faulting `IAuthorizationService`) in one test; a loop test resets the shared host between its two passes |
| OfficeEmailReSaveAddsAttachmentsTests | `OfficeVersionSaveOptionalSwapsHost` | `Fixture.Probe` (read-only `CallerRecordAccessProbe`) in one test |
| OfficeEmailSaveMessageKeyTests | `OfficeVersionSaveOptionalSwapsHost` | `Fixture.EmailCapture` (capture service + resolver + communications + probe) in one test |
| OfficeEmailSentDateTests | `OfficeVersionSaveOptionalSwapsHost` | `Fixture.EnricherGraph` through the class's `Host(world, graph)` helper |

**`OfficeVersionSaveOptionalSwapsHost`** (new file, sealed, derives from `OfficeVersionSaveTestWebAppFactory`, calls base `ConfigureWebHost` first).
Five optional override slots (probe, authorization service, enricher Graph, email capture, communication store; the last two added in the
consolidation with task 011, see section 2 item 7). Unlike `OfficeVersionSaveCaptureHost`, an unset slot does NOT
throw: the registration falls back to what the per-test host had when the test did not swap the seam. That is needed because in these classes a
single test (or two) swaps a seam and the rest use the default. The fallback is read from the registration in place when the fixture's
`ConfigureTestServices` runs (`Registered<T>(services)`: factory, instance, or `ActivatorUtilities` over the implementation type), so the
fixture follows the base factory if it changes.
- Probe, authorization service, enricher, capture service and filing are registered scoped. The capture service was a singleton in production
  and in the old per-test MessageKey host; it is scoped here as in `OfficeVersionSaveCaptureHost` (its only consumer, `OfficeService`, is scoped).
  With no swap, `ActivatorUtilities` builds one per request (stateless).
- The existing derived fixtures (`OfficeVersionSaveCaptureHost`, `OfficeVersionSaveNarrowingHost`) are unchanged: other tasks and word-add-in-r1
  derive from them. `OfficeVersionSaveCaptureHost` was not reusable: it throws when its capture slot is unset and wires
  `ICommunicationDataverseService`, which `OfficeEmailSaveMessageKeyTests` never replaced.
- Order inside a test is kept: a swap is set after the saves that ran on the unswapped host (the first save, then the swap, then the re-save),
  which is the order the per-test derived host gave.

## 2. Deviations from the POML

1. **New file** `tests/integration/data-mutation/OfficeVersionSave/OfficeVersionSaveOptionalSwapsHost.cs` (see above).
2. **`ReSave_ForAnEmlRefiledSince_AddsNothing_InEitherLinkFamily`** runs its scenario twice in one test, each pass on its own host before. Both passes
   use the same idempotency keys (`first-save`, `refiled`), so the shared host's caches must be empty between passes. The class has a private
   `ResetSharedHost()` (`Fixture.SharedHost.EndTest(); Fixture.SharedHost.BeginTest(GetType().FullName)`): the documented begin/end pair, run
   mid-test, then `UseNewWorld()`. Assertions and loop are unchanged.
3. **Ratchet**: all four entries (AddsAttachments, FailClosed, MessageKey, SentDate; each count 1, "012") are removed; the other four classes had none.
4. **Unused usings** removed where the `WithWebHostBuilder` code left them (`Microsoft.AspNetCore.TestHost`, DI, DI.Extensions, Mvc.Testing, ExternalAccess).
5. `TASK-INDEX.md`, POML status and `current-task.md` are not edited (coordinator instruction); POML step 8 is left to the main session.
6. The shared note got a "starting" line; the PR and merge lines are left to the main session.
7. **Optional override slots depart from FR-03 / CAPABILITY-INDEX row 68**: an unset override slot falls back to the registered default (the
   pilot's strict `Slot<T>` throws when unset); this needs the owner's OK (asked in the PR). The fixture states the rule in its class remark:
   optional slots are only for seams the old per-test host left at their default, and every test that sets one asserts the swap's effect. Its
   members are documented "override (unset = the host's default registration)".
8. **Consolidation with task 011** (decision: `OfficeVersionSaveOptionalSwapsHost` is the single optional-swap fixture; task 011's two fixtures
   `OfficeVersionSaveEnricherHost` and `OfficeVersionSaveRealCaptureHost` are removed in 011): added the optional `Communications` slot
   (`ICommunicationDataverseService`, a singleton forwarder, task 011's `FallbackForwarder` moved in as a private class; its unset default is
   `Registered<ICommunicationDataverseService>(services)`, the registered descriptor, not a hard-coded `IDataverseService`), and made the filing
   parts of `EmailCaptureArrangement` optional (`Resolver`, `Communications`, `Probe` default null; all three or none, else
   `InvalidOperationException`). With all three the `ReconciledEmailFiling` is swapped as before (every existing `EmailCapture` setter keeps its
   behaviour: capture AND filing); with the capture service alone the filing stays the production one, which is what the
   `OfficeEmailAttachmentsAddReviewTests` per-test host did.

## 3. Evidence

All runs on the shared desktop, with two other conversion agents running; numbers are relative. Same filter (the eight classes) before and after,
`dotnet test --no-build`, TRX + `SPRK_TEST_HOST_LEDGER`.

| Class | Tests before / after | Names identical | Hosts before / after | Test-seconds before / after |
|---|---|---|---|---|
| OfficeEmailReSaveAddsAttachmentsTests | 7 / 7 | yes | 8 / 1 | 110.1 / 24.0 |
| OfficeEmailReSaveFailClosedTests | 10 / 10 | yes | 12 / 1 | 131.0 / 24.9 |
| OfficeEmailReSaveFinalizationPendingTests | 5 / 5 | yes | 5 / 1 | 88.4 / 24.6 |
| OfficeEmailReSaveNotStoredTests | 4 / 4 | yes | 4 / 1 | 69.9 / 23.1 |
| OfficeEmailReSaveReadsNoBytesTests | 2 / 2 | yes | 2 / 1 | 56.0 / 22.2 |
| OfficeEmailSaveMessageKeyTests | 6 / 6 | yes | 6 / 1 | 90.1 / 23.6 |
| OfficeEmailSaveNamingTests | 7 / 7 | yes | 7 / 1 | 101.1 / 24.0 |
| OfficeEmailSentDateTests | 5 / 5 | yes | 3 / 1 | 60.2 / 22.1 |
| **Total** | 46 / 46 | `diff` of sorted (class, name, outcome) lists empty | 47 / 8 | 706.7 / 188.5 |

Wall for the eight classes in one `dotnet test`: TRX 170.9 s -> 69.9 s; `time` 2 m 54 s -> 1 m 17 s. All 46 pass before and after; none needs the LFS corpus.
(The after test-seconds are about 24 s per class because the eight hosts start at once, in parallel, inside each class's first test.)
Hosts before: AddsAttachments 7 + the read-only derived host; FailClosed 10 tests + the second pass of the loop test + the faulting derived host;
SentDate 3 `Host(..)` tests (the two enricher tests start none).

### Leak check (`scripts/quality/Invoke-TestLeakCheck.ps1 -Class <FQN> -NoBuild`, one run per class, run on the conversion commit)

| Class | Compared | Passed in all three | Failed in all three | DIFFERENT | Verdict |
|---|---|---|---|---|---|
| OfficeEmailReSaveAddsAttachmentsTests | 7 | 7 | 0 | 0 | IDENTICAL |
| OfficeEmailReSaveFailClosedTests | 10 | 10 | 0 | 0 | IDENTICAL |
| OfficeEmailReSaveFinalizationPendingTests | 5 | 5 | 0 | 0 | IDENTICAL |
| OfficeEmailReSaveNotStoredTests | 4 | 4 | 0 | 0 | IDENTICAL |
| OfficeEmailReSaveReadsNoBytesTests | 2 | 2 | 0 | 0 | IDENTICAL |
| OfficeEmailSaveMessageKeyTests | 6 | 6 | 0 | 0 | IDENTICAL |
| OfficeEmailSaveNamingTests | 7 (6 methods) | 7 | 0 | 0 | IDENTICAL |
| OfficeEmailSentDateTests | 5 | 5 | 0 | 0 | IDENTICAL |

No LFS exclusions. The finalization "processed" marks written by `OfficeEmailReSaveFinalizationPendingTests` are the state the reset must clear:
the class's tests use distinct header keys, but the marks live under the same `ITenantCache` the next test reads, and the three runs agree.
The loop test in FailClosed reuses its keys across the two passes, and `ResetSharedHost()` is what makes the second pass see an empty cache.

### Must-fire seeds (patches not committed, conversion-procedure section 4)

Each seed was applied in a throwaway worktree (`ths-p1-012-seed`, removed afterwards): once at the base commit (unconverted tests), once after
checking out this branch's `tests/` into it; `src/**` restored (`git checkout -- src`) after every run; `git status --short src` was empty each time.
Each seed fails only its target class; the lists before and after are equal.

**S1** - `OfficeService.AuthorizeEmailAttachmentAddAsync` (OfficeService.cs ~l.2160): the catch for a faulting access decision builds `IsAllowed = true` instead of `false`. The re-save access check fails OPEN (reverted fail-closed guard, task 138).

Failing before = after (1 of 46), only in `OfficeEmailReSaveFailClosedTests`:
- `ReSave_WhenTheAccessDecisionFaults_IsRefused_AndQueuesNothing`

**S2** - `EmailAttachmentAddPlanner` (~l.521): `var young = <job age> < MaxSaveDuration` becomes `var young = false`, so a re-save never sees the matched job's worker as still running (reverted pending guard, task 138 item H).

Failing before = after (2 of 46), only in `OfficeEmailReSaveFinalizationPendingTests`:
- `ReSave_WhileAnAddJobsWorkerHasNotFinished_AddsNothing_EvenThoughTheFirstSavesMarkIsSet`
- `ReSave_WhileTheFirstSavesWorkerHasNotFinished_AddsNothing_AndQueuesNothing`

**S3** - `OfficeEmailEnricher` (~l.150 and ~l.199): Graph's `sentDateTime` is ignored in the full fetch (`sentDate = request.Email.SentDate`) and in the light read (`return request`). The saved email is dated by the client's value again (task 132).

Failing before = after (3 of 46), only in `OfficeEmailSentDateTests`:
- `EmailSave_WhenGraphReportsSentDateTime_ItIsTheRowsEmailDate_TheEmlDate_AndTheNamesPrefix`
- `EmailSave_WhenTheClientSentTheBody_StillTakesTheMailboxsSentDateTime`
- `Enrich_WhenGraphReportsOnlyTheSentTime_StillReplacesTheRequestsSentDate`

**S4** - `OfficeEmailEnricher.GenerateEmlNames` (~l.587): returns `(documentName, documentName)`, so a system-derived name is stored without its unique suffix (skipped suffix, task 046).

Failing before = after (3 of 46), only in `OfficeEmailSaveNamingTests`:
- `EmailSave_WithABlankTypedDocumentName_FallsBackToTheSubject_WithTheUniqueSuffix_Issue2416`
- `SystemNamedEmailSave_SuffixesOnlyTheStoredFile_AndKeepsTheDocumentNameReadable`
- `TwoSystemNamedEmailSaves_WithTheSameSubjectAndDate_ToTheSameContainer_ProduceTwoDistinctFiles`

**S5** - `OfficeEmailEnricher` (~l.463): the `message.MessageId = ...` assignment is turned into a discard, so the stored `.eml` carries a generated Message-ID instead of the RFC id (task 121).

Failing before = after (1 of 46), only in `OfficeEmailSaveMessageKeyTests`:
- `EmailSave_WithBothKeys_WritesTheMessageIdHeader_AndQueuesTheRfcId`

### Review results

- K4 (an unset override slot falls back instead of throwing): kept as a known limit. It is the only way these classes can run default tests and
  swap tests on one host; the rule and the "every setter asserts its effect" requirement are in the class remark.
- K4 (`ResetSharedHost()`, the mid-test `EndTest`/`BeginTest` pair in `OfficeEmailReSaveFailClosedTests`): kept private to that class; no shared
  helper was added.
- Both reviews found no defect.

## 4. Keeps its own host

None. No test of these classes asserts on start-up.

## 5. Ratchet entries removed (`tests/Spaarke.ArchTests/WithWebHostBuilderRatchetTests.cs`)

Reason, citation and row removed (3 lines each, the surrounding blank lines kept): `OfficeEmailReSaveAddsAttachmentsTests.cs`,
`OfficeEmailReSaveFailClosedTests.cs`, `OfficeEmailSaveMessageKeyTests.cs`, `OfficeEmailSentDateTests.cs` (each `(1, "012")`).

## 6. Reliability registry

`tests/.reliability-registry.json` has no entry for any of these classes; nothing removed, nothing added.

## 7. Host budget

Proposal for task 019: `notes/host-budget/012.md` (8 rows -> 1 host each, i.e. delete the rows).

## 8. Final checks

- `dotnet test tests/unit/Sprk.Bff.Api.Tests/ --no-build --filter FullyQualifiedName~DataMutation.OfficeVersionSave` (the whole folder, 303 tests): passed 303, failed 0.
- `dotnet test tests/Spaarke.ArchTests/`: passed 3324, failed 0 (ratchet, derivation guard and process-local guard included).
- `dotnet format whitespace . --folder --verify-no-changes --include <the 9 changed/new .cs files + the ratchet file>`: exit 0.
- `git diff --stat origin/master -- src` is empty. No assertion, `[Fact]`, `[Theory]`, `[InlineData]` or `[Trait]` line changed.
- No `Stopwatch`, `DateTime.UtcNow`, `Task.Delay`, fixed port, named mutex/semaphore/event, memory-mapped file or fixed temp path added.

## 9. Overlap and notes for the main session

- Open PR #3987 (word-add-in-r1 task 155) also edits `OfficeEmailSentDateTests.cs` (the only open-PR overlap found among the eight files and the
  ratchet file). This task's change there is local: the usings, the class header and constructor, the three `Host(..)` call sites and the `Host` helper.
- The Office factory file `OfficeEndpointsContractTests.cs` is not touched here (PR #3987 does edit it).
