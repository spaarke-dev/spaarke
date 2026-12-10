# Task 011 notes — OfficeVersionSave email-attachments-add family (nine classes, 48 tests)

Branch `claude/ths-p1-011` (from master `6f20dc6d60`, pilot #4041 merged). Rigor FULL (tests/**). Copy of the pilot (task 010,
`task-010-notes.md`), nothing new in the design. No change under `src/**` (`git diff --stat origin/master -- src` is empty), none
under `OfficeEndpointsContractTests.cs`, `host-budget.json`, `TASK-INDEX.md`, any POML or `current-task.md`.

## 1. Fixture design per class

Seven classes take the pilot's `OfficeVersionSaveSharedHost` unchanged. Each class now derives from
`SharedHostTest<OfficeVersionSaveSharedHost>` and takes the fixture as `IClassFixture`; each test starts with
`var world = Fixture.UseNewWorld();` and `var client = Fixture.CreateClient();` where it had
`new OfficeVersionSaveWorld()`, `using var factory = new OfficeVersionSaveTestWebAppFactory(world)` and `factory.CreateClient()`.

| Class | Tests | Fixture | What it needs beyond the shared host |
|---|---|---|---|
| OfficeEmailAttachmentsAddByDocumentTests | 9 | `OfficeVersionSaveSharedHost` | nothing |
| OfficeEmailAttachmentsAddUnfiledEmlTests | 8 | `OfficeVersionSaveSharedHost` | nothing |
| OfficeEmailAttachmentsAddCommunicationFilingTests | 7 | `OfficeVersionSaveSharedHost` | nothing |
| OfficeEmailAttachmentsAddNamedEmlTests | 5 | `OfficeVersionSaveSharedHost` | nothing |
| OfficeEmailAttachmentsAddQueueOrderTests | 4 | `OfficeVersionSaveSharedHost` | nothing (the queue double runs `World.OnFinalizationSend`, which is per world) |
| OfficeEmailAttachmentsAddContainerRefusalTests | 2 | `OfficeVersionSaveSharedHost` | nothing |
| OfficeEmailAttachmentsAddFilteredPickTests | 1 | `OfficeVersionSaveSharedHost` | nothing (already one host; converted for FR-11 and consistency) |
| OfficeEmailAttachmentsAddSameNameTests | 7 | `OfficeVersionSaveOptionalSwapsHost` (task 012's) | one test reads the mailbox through its own Graph (`Fixture.EnricherGraph`) |
| OfficeEmailAttachmentsAddReviewTests | 5 | `OfficeVersionSaveOptionalSwapsHost` (task 012's) | one test runs the real `EmailUploadCaptureService` over its own communication double (`Fixture.EmailCapture` with the capture service alone, `Fixture.Communications`) |

### `OfficeVersionSaveOptionalSwapsHost` (SameName and Review)

Task 011 first added two fixtures of its own, `OfficeVersionSaveEnricherHost` (SameName) and `OfficeVersionSaveRealCaptureHost` (Review). Task 012
added a third overlapping one, `OfficeVersionSaveOptionalSwapsHost`, and the decision was that it becomes the single optional-swap fixture. This
branch merges `claude/ths-p1-012` and moves both classes onto it; the two 011 fixture files are deleted. The fixture is described in
`task-012-notes.md` §1 and §2 items 7 and 8; what these two classes use:
- SameName sets `Fixture.EnricherGraph` (a `Slot<IGraphClientFactory>`); unset, the enricher is the one the host registers (read from the
  registered descriptor), so the six other SameName tests see the enricher they saw before. `SavedWithChildHolding` became an instance method
  returning `(World, Client, EmlId)`; the old tuple's `Factory` member existed only so each test could dispose the per-test host
  (`using var _ = factory`), which must never happen to a shared fixture.
- Review sets `Fixture.EmailCapture` with an `EmailCaptureArrangement` holding the capture service ALONE (no resolver, communications or probe
  for filing) and `Fixture.Communications` (`Slot<ICommunicationDataverseService>`, a singleton forwarder). The filing stays the production
  `ReconciledEmailFiling`, because the old per-test host never replaced it. Unset, the capture service and the communication store are the
  registered ones (the latter is the host's `IDataverseService` double, by `GraphModule`'s registration, read from the descriptor and not
  hard-coded). The test that ran `WithRealCapture(world, ...)` (a derived host) now calls `WithRealCapture(captured, first, later)`, an instance
  method that builds the same capture service and communication double and sets the two slots.
- The capture service is scoped there (a stateless singleton in `CommunicationModule`); its only consumer, `OfficeService`, is scoped.
- Unlike the pilot's strict `OfficeVersionSaveCaptureHost` (an unset slot throws), these slots are optional overrides: unset means the host's
  default registration. That departure is recorded in `task-012-notes.md` §2 item 7 (needs the owner's OK, asked in the PR). Each setter in
  these two classes asserts the swap took effect: SameName `graph.Reads.Should().BeGreaterThan(0, ...)`, Review `captured.Should().ContainSingle(...)`.

No existing shared fixture file was edited by this task (`OfficeVersionSaveCaptureHost.cs`, `OfficeVersionSaveNarrowingHost.cs`,
`OfficeEndpointsContractTests.cs`); `OfficeVersionSaveOptionalSwapsHost.cs` arrives by the merge of task 012. This task adds no fixed port,
named mutex or semaphore, memory-mapped file, fixed temp path, `Stopwatch`, `DateTime.UtcNow` or `Task.Delay`.

## 2. Deviations from the POML

1. No new fixture file. The branch first added two (`OfficeVersionSaveEnricherHost`, `OfficeVersionSaveRealCaptureHost`; the POML lists none, and the
   seams could not be added to the shared files), then consolidated: it merges task 012's `OfficeVersionSaveOptionalSwapsHost`, moves SameName and
   Review onto it, and deletes the two files. The fixture's unset-slot rule (fall back to the registered default) departs from FR-03 /
   CAPABILITY-INDEX row 68; see `task-012-notes.md` §2 item 7.
2. `OfficeEmailAttachmentsAddFilteredPickTests` has one test and so already started one host; it is converted for FR-11 only.
   It has no `host-budget.json` row.
3. Seed S1 was rewritten once (see §4).
4. Attribution trailer is `Claude Opus 5.5`, as the brief gave it.
5. Review results (both reviews found no defect): F2 x2, the two 011 fixtures overlapping task 012's and the pilot's with three different rules
   for an unset slot, fixed by the consolidation above; K1 kept as a known limit (the optional-override fixture departs from the strict-slot
   rule, owner's OK asked in the PR).
6. The branch was behind `origin/master` by 26 commits when the brief was written; it was fast-forwarded (`git merge --ff-only`) before any
   change so that `git diff origin/master -- src` is empty.

## 3. Numbers (TRX + ledger, one run each of the nine classes together, same machine, shared desktop)

Before = unconverted tree at `6f20dc6d60`; after = branch HEAD. Test-seconds are the sum of the TRX `duration` per class. Ledger hosts are the
`bff` host starts per class from `SPRK_TEST_HOST_LEDGER` (counted with the `Compare-TestHostBudget.ps1` rule: a host a test-class
constructor built is charged to the class on its stop line; no host was left without a class).

| Class | Tests before / after | Names identical | Hosts before / after | Test-seconds before / after |
|---|---|---|---|---|
| OfficeEmailAttachmentsAddByDocumentTests | 9 / 9 | yes | 9 / 1 | 96.4 / 22.0 |
| OfficeEmailAttachmentsAddCommunicationFilingTests | 7 / 7 | yes | 7 / 1 | 87.3 / 21.4 |
| OfficeEmailAttachmentsAddContainerRefusalTests | 2 / 2 | yes | 2 / 1 | 41.7 / 18.4 |
| OfficeEmailAttachmentsAddFilteredPickTests | 1 / 1 | yes | 1 / 1 | 29.8 / 17.0 |
| OfficeEmailAttachmentsAddNamedEmlTests | 5 / 5 | yes | 5 / 1 | 70.9 / 20.6 |
| OfficeEmailAttachmentsAddQueueOrderTests | 4 / 4 | yes | 4 / 1 | 64.8 / 19.8 |
| OfficeEmailAttachmentsAddReviewTests | 5 / 5 | yes | 5 / 1 | 73.7 / 20.3 |
| OfficeEmailAttachmentsAddSameNameTests | 7 / 7 | yes | 7 / 1 | 87.3 / 22.0 |
| OfficeEmailAttachmentsAddUnfiledEmlTests | 8 / 8 | yes | 8 / 1 | 92.5 / 22.1 |
| **Total** | 48 / 48 | yes (`diff` of the sorted class + display-name lists is empty) | 48 / 9 | 644.4 / 183.6 |

Wall for the nine classes in one `dotnet test` (TRX `Times` start to finish): 132.4 s before, 61.5 s after. `dotnet test`'s own
"Duration" line says 1 m 36 s before and 22 s after. The after run overlapped two seed builds on the same machine (see §5), so its wall
carries start-up noise; the per-class test-seconds are the steadier figure. A second after-run on a quiet machine (all 48 passing, nine hosts): TRX wall 38.2 s, `dotnet test` Duration 10 s, 86.3 test-seconds in total (ByDocument 10.4, CommunicationFiling 10.2, ContainerRefusal 8.6, FilteredPick 8.1, NamedEml 9.6, QueueOrder 9.4, Review 9.4, SameName 10.3, UnfiledEml 10.3); the before-run has no quiet-machine counterpart (it was taken under the same shared load as the first after-run). Every run had all 48 passing; none of the nine classes
needs the Git LFS `.docx` corpus, so there are no LFS exclusions.

## 4. Leak check

`Invoke-TestLeakCheck.ps1 -NoBuild -Class <the nine FQNs>` in one invocation (normal, reversed with `SPRK_TEST_ORDER=reverse`, each of the
47 methods alone; 48 results because the `QueueOrder` theory has two rows):

| Compared | Passed in all three | Failed in all three | DIFFERENT | Verdict |
|---|---|---|---|---|
| 48 tests, all nine classes | 48 | 0 | 0 | IDENTICAL |

Per class, each of the nine classes' tests is among the 48 and passed in all three runs (test counts as in §3). No LFS-corpus exclusions.
The first attempt (`pwsh -File ... -Class a,b,c`) passed the nine names as one string and the script answered "no tests matched"
(exit 2); the run above passes them as an array.

## 5. Must-fire seeds (conversion-procedure §4)

Each seed was applied in a throwaway worktree of its own and never committed: `ths-p1-011-seed-base` at `6f20dc6d60` (the unconverted
tests) and `ths-p1-011-seed-conv` at the conversion HEAD, each built and run over the nine classes, `src/**` restored after every run
(`git status --short src` empty each time), both worktrees removed with `Remove-WorktreeSafe.ps1` at the end. Each seed is one change to
one file under `src/server/api/Sprk.Bff.Api/Services/Office/`.

| Seed | Change | What it reverts | Failing before | Failing after | Lists equal |
|---|---|---|---|---|---|
| S1 | `OfficeService.cs` l.2059: the add's container guard `if (!string.Equals(currentContainer, plan.DriveId, ...))` gets `&& currentContainer is null` | the container refusal is dropped: an add into another container goes through | 3 | 3 | yes |
| S2 | `OfficeService.cs` l.1054 / l.1092: the `_jobs.RecordAsync(jobRecord ...)` that records `Completed / AttachmentsQueued` moves from before `QueueUploadFinalizationAsync` to after it | the queue order (task 141) | 3 | 3 | yes |
| S3 | `EmailAttachmentAddPlanner.cs` l.463: `CommunicationId = requestEmail is null ? null : CommunicationOf(filing)` becomes `null` | the children are no longer linked to the `.eml` row's own communication | 2 | 2 | yes |
| S4 | `EmailAttachmentAddPlanner.IsFiledToNoRecord` l.1016: `.All(...)` becomes `.Any(...)` | the unfiled-`.eml` rule (task 143): an `.eml` filed to a record reads as filed to none | 26 | 26 | yes |

S1 was first written against the planner's own pointer check (`EmailAttachmentAddPlanner.cs` l.384, `&& itemId is null`). It changed nothing
(0 failing on the base): that check only reports a pointer it cannot verify, and the refusal the container tests assert comes from the
`OfficeService` guard above. The run was discarded and S1 rewritten as in the table; the table's numbers are from the rewritten seed on
both trees. Only that one base run was repeated.

Failing tests (each list is the same before and after):

**S1** (3 failing, before = after):
- `OfficeEmailAttachmentsAddContainerRefusalTests.AddNamingARecord_RefusedByTheContainerGuard_KeepsTheRecordWording`
- `OfficeEmailAttachmentsAddContainerRefusalTests.AddWithNoRecord_RefusedByTheContainerGuard_SaysTheEmailsDocumentsAreKeptElsewhere_WithoutMentioningARecord`
- `OfficeEmailAttachmentsAddReviewTests.Add_WhenTheRecordsContainerIsNotTheEmls_Is403_AndWritesNothing`

**S2** (3 failing, before = after):
- `OfficeEmailAttachmentsAddQueueOrderTests.Add_RecordsTheQueuedState_BeforeItQueuesTheWorkersMessage`
- `OfficeEmailAttachmentsAddQueueOrderTests.Add_WhoseWorkerFinishesBeforeTheSaveReturns_KeepsTheWorkersOutcome(workerStatus: 2, workerStage: "AttachmentsAdded")`
- `OfficeEmailAttachmentsAddQueueOrderTests.Add_WhoseWorkerFinishesBeforeTheSaveReturns_KeepsTheWorkersOutcome(workerStatus: 3, workerStage: "AttachmentsIncomplete")`

**S3** (2 failing, before = after):
- `OfficeEmailAttachmentsAddReviewTests.Add_LinksTheChildrenToTheEmlRowsOwnCommunication_AndRunsNoCapture`
- `OfficeEmailAttachmentsAddReviewTests.Add_ToAMailboxCapturedEml_MatchesThroughItsOwnCommunication_AndRefusesAnotherEmail`

**Re-run after the consolidation** (`74030a97ea`, SameName and Review on `OfficeVersionSaveOptionalSwapsHost`): seed S3 applied in a throwaway worktree (`ths-p1-011-seed-conv`, removed with `Remove-WorktreeSafe.ps1`, never committed): the nine classes fail 2 of 48, the same two tests as the S3 list above (both `OfficeEmailAttachmentsAddReviewTests`): identical to the before-list.

**S4** (26 failing, before = after):
- `OfficeEmailAttachmentsAddByDocumentTests.Add_NamingAFileTheStoredEmailDoesNotHold_ReportsItNotStored_AndNeverCreatesItFromTheRequest`
- `OfficeEmailAttachmentsAddByDocumentTests.Add_NamingASavedNameAndAnUnsavedOne_QueuesOnlyTheUnsavedOne_NeverASecondChild`
- `OfficeEmailAttachmentsAddByDocumentTests.Add_NamingOnlySavedNames_AddsNothing_AndAnswersWithTheSavedEmail_WritingNothing`
- `OfficeEmailAttachmentsAddByDocumentTests.Add_NamingTheSavedEmail_WithNoJobUnderTheKey_QueuesExactlyTheTickedOnes_UnderTheExistingEml`
- `OfficeEmailAttachmentsAddByDocumentTests.Add_WhenTheStoredEmailCannotBeRead_IsARetryableRefusal_AndWritesNothing`
- `OfficeEmailAttachmentsAddByDocumentTests.Add_WithoutNames_Is400_AndWithoutARecordUnderAFiledEml_IsRefused_AndWritesNothing`
- `OfficeEmailAttachmentsAddCommunicationFilingTests.AnEmlsOwnLink_Wins_OverItsCommunication`
- `OfficeEmailAttachmentsAddContainerRefusalTests.AddNamingARecord_RefusedByTheContainerGuard_KeepsTheRecordWording`
- `OfficeEmailAttachmentsAddFilteredPickTests.Add_OfAHashOnlyAFilteredSameNamePartHas_IsReportedNotStored_AndQueuesOnlyTheOtherPick`
- `OfficeEmailAttachmentsAddNamedEmlTests.Add_ToAnEmlWhoseRowKeysItselfDifferently_QueuesTheChildrenWithTheRowsMessageId_NotTheRequests`
- `OfficeEmailAttachmentsAddNamedEmlTests.Add_WhoseRequestCarriesAnotherConversationId_QueuesTheChildrenWithTheRowsConversationIndex`
- `OfficeEmailAttachmentsAddNamedEmlTests.SameAddRepeated_UnderTheSameHeader_AfterItsChildWasRemoved_ReachesTheServiceAndQueuesTheAddAgain`
- `OfficeEmailAttachmentsAddQueueOrderTests.Add_RecordsTheQueuedState_BeforeItQueuesTheWorkersMessage`
- `OfficeEmailAttachmentsAddQueueOrderTests.Add_WhoseQueueThrows_DoesNotLeaveTheJobCompletedOrQueued_AndAnswersTheGenericSaveError`
- `OfficeEmailAttachmentsAddQueueOrderTests.Add_WhoseWorkerFinishesBeforeTheSaveReturns_KeepsTheWorkersOutcome(workerStatus: 2, workerStage: "AttachmentsAdded")`
- `OfficeEmailAttachmentsAddQueueOrderTests.Add_WhoseWorkerFinishesBeforeTheSaveReturns_KeepsTheWorkersOutcome(workerStatus: 3, workerStage: "AttachmentsIncomplete")`
- `OfficeEmailAttachmentsAddReviewTests.Add_LinksTheChildrenToTheEmlRowsOwnCommunication_AndRunsNoCapture`
- `OfficeEmailAttachmentsAddReviewTests.Add_NamingAnAttachmentNoSaveCreates_ReportsItNotSaveable_NeverNothingToAdd`
- `OfficeEmailAttachmentsAddReviewTests.Add_ToAMailboxCapturedEml_MatchesThroughItsOwnCommunication_AndRefusesAnotherEmail`
- `OfficeEmailAttachmentsAddSameNameTests.Add_OfAHashNoStoredPartHas_IsReportedNotStored_AndQueuesNothing`
- `OfficeEmailAttachmentsAddSameNameTests.Add_OfTheOtherCopy_QueuesExactlyItsOwnPick`
- `OfficeEmailAttachmentsAddSameNameTests.Add_OfTheSavedCopy_AddsNothing_AndQueuesNothing`
- `OfficeEmailAttachmentsAddSameNameTests.Add_OfTwoIdenticalFiles_OneSaved_QueuesTheSecond`
- `OfficeEmailAttachmentsAddSameNameTests.Add_WhenTheSavedChildCannotBeRead_IsARetryableRefusal_AndQueuesNothing`
- `OfficeEmailAttachmentsAddUnfiledEmlTests.AddWithNoRecord_UnderAnEmlFiledOnlyThroughItsRelatedMatter_IsRefused`
- `OfficeEmailAttachmentsAddUnfiledEmlTests.AddWithNoRecord_UnderAnEmlFiledToAMatter_IsRefused_AndQueuesNothing`

## 6. Keeps its own host

None. No test in the nine classes asserts on host start-up, so there is no `// Keeps its own host:` comment and no
`host-budget/011.md` exception.

## 7. Ratchet entries removed (`tests/Spaarke.ArchTests/WithWebHostBuilderRatchetTests.cs`)

Reason, citation and row removed; the blank separator lines are kept (task 010 §9, F4-2):
- `OfficeEmailAttachmentsAddReviewTests.cs` (1, "011")
- `OfficeEmailAttachmentsAddSameNameTests.cs` (1, "011")

The other seven classes had no entry. No other entry changed and none was added.

## 8. Reliability registry and host budget

- `tests/.reliability-registry.json` has no entry for any of the nine classes (or any `OfficeVersionSave` test), so nothing was removed and
  nothing was added.
- Host budget proposal for task 019: `notes/host-budget/011.md` (eight rows to delete; FilteredPick never had one).

## 9. Runs

| Run | Command (filter) | Result |
|---|---|---|
| Before (nine classes, ledger + TRX) | `--no-build --filter FullyQualifiedName~DataMutation.OfficeVersionSave.OfficeEmailAttachmentsAdd` on the unconverted tree | 48 passed |
| After (same) | same filter on the branch | 48 passed |
| Leak check | `Invoke-TestLeakCheck.ps1 -NoBuild`, nine classes | IDENTICAL, 48 / 0 / 0 |
| Seeds S1–S4, base and conversion | the same filter, in the throwaway worktrees | lists equal (§5) |
| Folder | `--no-build --filter FullyQualifiedName~DataMutation.OfficeVersionSave` | 303 passed, 0 failed, 0 skipped (5 m 7 s) |
| ArchTests | `dotnet test tests/Spaarke.ArchTests/` | see §10 |
| Format | `dotnet format whitespace . --folder --verify-no-changes --include <the 12 changed .cs files>` | exit 0 |

## 10. ArchTests

`dotnet test tests/Spaarke.ArchTests/`: **3324 passed, 0 failed, 0 skipped** (5 m 14 s), including `WithWebHostBuilderRatchetTests` with the two entries removed, `SharedHostProcessLocalGuardTests` and the `SharedHostTest` derivation guard.

## 11. Things noticed, not changed

- `OfficeVersionSaveWorld` and the shared factories are used unchanged. The `WithWebHostBuilder` ratchet still lists every other
  per-test site in the Office folder for tasks 012–014.
- A class that derives its own fixture from `OfficeVersionSaveTestWebAppFactory` must call the base `ConfigureWebHost` first and register
  its slots with `SharedHost.CreateSlot<T>()` (the pilot rule). `OfficeVersionSaveOptionalSwapsHost` does. The pilot's
  `OfficeVersionSaveCaptureHost` is strict (an unset slot throws); it does NOT fall back to a default, unlike the optional fixture used here.
