# Task 013 notes — OfficeVersionSave suggested filing and collision family

Branch `claude/ths-p1-013` (base `6f20dc6d60`, the pilot #4041 merged). Rigor FULL (tests/**). Four classes, no change under `src/**`.

## 1. Fixture design per class (copied from the pilot, task 010)

No fixture file was added or changed: each class takes one of the three the pilot left.

| Class | Fixture (class fixture, `SharedHostTest<T>` + `IClassFixture<T>`) | What each test sets |
|---|---|---|
| `OfficeCreateCollisionTests` (9) | `OfficeVersionSaveSharedHost` | `Fixture.UseWorld(world)` where `using var factory = new OfficeVersionSaveTestWebAppFactory(world)` was; `factory.CreateClient()` → `Fixture.CreateClient()`. The test still builds its own `OfficeVersionSaveWorld` (seeded before or after, as before). |
| `OfficeTypedNameCollisionTests` (5) | `OfficeVersionSaveSharedHost` | Same. One test builds `new OfficeVersionSaveWorld { FailDownloads = true }`; `UseWorld(world)` takes that world, so the initializer is unchanged. |
| `OfficeCollisionDocumentNarrowingTests` (8) | `OfficeVersionSaveNarrowingHost` | The nested `Host` takes the fixture (as `OfficeAttachmentContentDuplicateTests.Host` does): `UseNewWorld()`, a fresh `NarrowingState` set on `Fixture.Narrowing`, its own client. `AppOnly` and `Mode` forward to that state. `Dispose` disposes the client only. |
| `OfficeSaveConfirmsSuggestedFilingTests` (35) | `OfficeVersionSaveCaptureHost` | `Host(..)` became an instance method: `Fixture.UseWorld(world ?? new …)`, `Fixture.Communications.Set(dataverse.Object)`, `Fixture.Capture.Set(new CaptureArrangement(capture, dataverse.Object, resolver, store.Probe.Object, null, null))`. It returns the fixture, and the 26 `using var factory = Host(` became `var factory = Host(`. The enricher Graph and the log recorder are `null`, which is what the old host did (default `OfficeEmailEnricher`, no extra logger). |

Per-test state: the world (set per test), the ownership double, `IDistributedCache` and `IMemoryCache` (reset by the base shared mode, `BeginTest()`), the capture and communication slots (unset before each test, set by the test). A test that calls no `Host(..)` (the five `ConfirmedByTheSave_*` tests) takes no host and builds none.

`OfficeCreateCollisionTests` and `OfficeTypedNameCollisionTests` had no `WithWebHostBuilder` (they used the per-test factory constructor), so they had no ratchet entry.

## 2. Deviations from the POML

1. None in scope, files or behaviour. `UseWorld(world)` is used instead of `UseNewWorld()` in the two collision classes only to keep the old `var world = new OfficeVersionSaveWorld(..)` lines (and the `FailDownloads` initializer) untouched.
2. Process slip, fixed before the commit: my first `sed`/`perl` edits wrote LF into four files that are CRLF (`dotnet format` reported ENDOFLINE on every line). I restored CRLF and re-ran `dotnet format whitespace … --verify-no-changes` (clean) before committing; the diff shows only the intended lines.
3. `OverTheWire_ARefusedOrFaultedConfirm_StillSaves_AndReports_FiledUnconfirmed` (suggested filing) calls `Host(..)` three times inside one test (one loop pass per refusal). Each pass now re-sets the world and the slots on the same host instead of building a new one. The caches are reset between tests, not between passes; the three posts carry no idempotency header, so `IdempotencyFilter` keys them on a hash of the (identical) body; a replay from that cache would skip the handler and leave the pass's new world with no document request, which line 172 (`CreatedDocumentRequests.Should().ContainSingle()…RelatedCommunicationId…`) would fail. Each pass also has its own world, communication id and slots, so a stale state from an earlier pass fails the test rather than passing it (review K1/K2). The test passes and the leak check is identical. Stated as a known limit.

## 3. Evidence

### Numbers (TRX + ledger, same machine, shared desktop with two other conversion agents)

| Class | Tests before / after | Names identical | Hosts before / after | Test-seconds before / after |
|---|---|---|---|---|
| OfficeCollisionDocumentNarrowingTests | 8 / 8 | yes | 8 / 1 | 64.6 / 28.9 |
| OfficeCreateCollisionTests | 9 / 9 | yes | 9 / 1 | 69.4 / 28.7 |
| OfficeSaveConfirmsSuggestedFilingTests | 35 / 35 | yes | 33 / 1 | 155.8 / 31.9 |
| OfficeTypedNameCollisionTests | 5 / 5 | yes | 5 / 1 | 52.3 / 33.3 |
| **Total** | 57 / 57 | yes (`diff` of sorted class+name lists is empty) | 55 / 4 | 342.1 / 122.8 |

Wall for the four classes in one `dotnet test`: 206.3 s → 92.1 s from the TRX `Times` (155 s → 33 s as `dotnet test` prints "Duration"). An earlier after-run, made while the seed builds were running, gave 82.3 s / 30 s. 24 of the 33 hosts of `OfficeSaveConfirmsSuggestedFilingTests` served no request before. All 57 pass before and after; none of the four classes needs the LFS corpus.

The "after" test-seconds are dominated by one test per class: the first test builds the class host and, with four class hosts starting at once on a loaded machine, takes 28-31 s (`build ms` 11.7 s in the ledger); every other test takes 0.4-3.4 s. (The pilot saw 6-13 s per class on a quieter machine.)

### Leak check (`scripts/quality/Invoke-TestLeakCheck.ps1 -Class <FQN> -NoBuild`, one run per class)

| Class | Compared | Passed in all three | Failed in all three | DIFFERENT | Verdict |
|---|---|---|---|---|---|
| OfficeCollisionDocumentNarrowingTests | 8 tests (4 methods) | 8 | 0 | 0 | IDENTICAL |
| OfficeCreateCollisionTests | 9 | 9 | 0 | 0 | IDENTICAL |
| OfficeTypedNameCollisionTests | 5 | 5 | 0 | 0 | IDENTICAL |
| OfficeSaveConfirmsSuggestedFilingTests | 35 tests (30 methods) | 35 | 0 | 0 | IDENTICAL |

No LFS-corpus exclusions.

### Must-fire seeds

Each seed was applied in a throwaway worktree (`ths-p1-013-seed`, detached at the base `6f20dc6d60`), built, run over the four classes and restored with `git restore src` (`git status --short src` empty after every run). "Before" = the unconverted test files of the base; "after" = the four converted files copied into the same worktree. Patches are not committed (conversion-procedure §4); each is described below. The throwaway worktree was removed with `Remove-WorktreeSafe.ps1`.

| Seed | Patch (one line) | Failing before | Failing after | Lists equal |
|---|---|---|---|---|
| S1 | `OfficeService.cs` ~l.1352: the create upload's default `ConflictBehavior.Fail` → `Replace` (the collision check removed; task 025) | 21 | 21 | yes |
| S2 | `OfficeService.cs` ~l.2381: `if (holdsSameContent == true)` → `!= false` (an unreadable existing file is treated as identical: the fail-safe reversed; task 054) | 1 | 1 | yes |
| S3 | `OfficeEndpoints.CallerMaySeeDocumentAsync` (last statement): drops the external narrowing call, so only Read decides (task 188 r4c F1, reverted guard) | 6 | 6 | yes |
| S4 | `ReconciledEmailFiling.ConfirmIfFiledToTheSavesRecordAsync` ~l.330: the caller's Write check `(rights & Write) != Write` → `rights == None` (a caller with Read only may confirm; task 140, reverted guard) | 2 | 2 | yes |

**S1** failing tests (before = after, 21):
- `Task 188 r4c (F1): a collision with a document the narrowing hides is the no-Read refusal - no name, no id, no version retry - and writes nothing(case: "internal-only-communication")`
- `Task 188 r4c (F1): a collision with a document the narrowing hides is the no-Read refusal - no name, no id, no version retry - and writes nothing(case: "lookup-fault")`
- `Task 188 r4c (F1): a collision with a document the narrowing hides is the no-Read refusal - no name, no id, no version retry - and writes nothing(case: "narrowing-fault")`
- `Task 188 r4c (F1): a collision with a document the narrowing hides is the no-Read refusal - no name, no id, no version retry - and writes nothing(case: "own-restricted")`
- `Task 188 r4c (F1): a collision with a document the narrowing hides is the no-Read refusal - no name, no id, no version retry - and writes nothing(case: "restricted-parent")`
- `Task 188 r4c (F1): must not fire - an external caller's collision with a document the narrowing shows names it`
- `Task 188 r4c (F1): must not fire - an internal caller's collision names the document and offers the version retry; no narrowing call, no app-only read`
- `OfficeCreateCollisionTests.ColliderCreateSave_UnderAnExistingDocumentsName_RefusesBeforeAnyBytesMove_LeavingItsFileAndVersionUnchanged`
- `OfficeCreateCollisionTests.CollisionChoice_WhenTheUserDismissesItInsteadOfRetrying_HasWrittenNothingAndCreatedNoDocumentRow`
- `OfficeCreateCollisionTests.CollisionRetry_KeepBothWithAllowRename_UploadsUnderAGraphChosenName_AndLeavesTheOriginalUntouched`
- `OfficeCreateCollisionTests.CollisionRetry_SaveAsNewVersionOfTheResolvedExistingDocument_WritesANewVersion_NeverASecondRow`
- `OfficeCreateCollisionTests.Collision_WhenTheCallerCanReadTheCollidingDocument_NamesIt_SoTheyCanSeeWhatTheyWouldWriteInto`
- `OfficeCreateCollisionTests.Collision_WhenTheCallerCannotReadADocumentFiledElsewhere_WithholdsItsIdentityAndOffersNoVersionRetry`
- `OfficeCreateCollisionTests.Collision_WhenTheCallerCannotReadTheCollidingDocument_WithholdsItsNameAndItsId`
- `OfficeCreateCollisionTests.Collision_WhenTheReadableCollidingDocumentIsFiledToADifferentRecord_IdentifiesItForOpen_ButOffersNoVersionRetry`
- `OfficeCreateCollisionTests.ThreeCreatesOfBThenAThenB_UnderTheSameNameAndTarget_NeverCorruptsOrLosesB`
- `OfficeTypedNameCollisionTests.ByteIdenticalTypedNameEmailSave_UnderAnExistingDocumentsName_IsResolvedToAReplace_NotARefusal`
- `OfficeTypedNameCollisionTests.ImmutableNameCollisionRefusal_OffersNoVersionSaveRetry_BecauseOnlyDocumentSavesHonourExistingDocumentId`
- `OfficeTypedNameCollisionTests.ImmutableNameCollision_WhenTheExistingFileCannotBeRead_IsRefused_AndOverwritesNothing`
- `OfficeTypedNameCollisionTests.ImmutableNameCollision_WithNoOwningDocument_IsStillReclaimed_NotRefused`
- `OfficeTypedNameCollisionTests.TwoDifferentEmails_UnderTheSameTypedName_LeaveTheFirstEmailsFileIntact_AndRefuseTheSecond`

**S2** failing tests (before = after, 1):
- `OfficeTypedNameCollisionTests.ImmutableNameCollision_WhenTheExistingFileCannotBeRead_IsRefused_AndOverwritesNothing`

**S3** failing tests (before = after, 6):
- `Task 188 r4c (F1): a collision with a document the narrowing hides is the no-Read refusal - no name, no id, no version retry - and writes nothing(case: "internal-only-communication")`
- `Task 188 r4c (F1): a collision with a document the narrowing hides is the no-Read refusal - no name, no id, no version retry - and writes nothing(case: "lookup-fault")`
- `Task 188 r4c (F1): a collision with a document the narrowing hides is the no-Read refusal - no name, no id, no version retry - and writes nothing(case: "narrowing-fault")`
- `Task 188 r4c (F1): a collision with a document the narrowing hides is the no-Read refusal - no name, no id, no version retry - and writes nothing(case: "own-restricted")`
- `Task 188 r4c (F1): a collision with a document the narrowing hides is the no-Read refusal - no name, no id, no version retry - and writes nothing(case: "restricted-parent")`
- `Task 188 r4c (F1): must not fire - an external caller's collision with a document the narrowing shows names it`

**S4** failing tests (before = after, 2):
- `OfficeSaveConfirmsSuggestedFilingTests.OverTheWire_ARefusedOrFaultedConfirm_StillSaves_AndReports_FiledUnconfirmed`
- `OfficeSaveConfirmsSuggestedFilingTests.WhenTheCallerMayNotWriteTheCommunication_ItIsLeftUnconfirmed`



### Keeps own host

None. No test in these classes asserts on start-up.

### Ratchet entries removed (`tests/Spaarke.ArchTests/WithWebHostBuilderRatchetTests.cs`)

Reason, citation and row removed; the blank lines around them kept:
- `OfficeCollisionDocumentNarrowingTests.cs` (1, "013")
- `OfficeSaveConfirmsSuggestedFilingTests.cs` (1, "013")

### Reliability registry

`tests/.reliability-registry.json` has no entry for any test of these classes, so nothing was removed and none added.

### Host budget

Proposal for task 019: `notes/host-budget/013.md` (4 rows → 1 host each, i.e. delete the rows). `host-budget.json` is not edited.

### Conflict check

Open PRs touching `OfficeVersionSave/**` or `Api/Office/**`: #3987 (word-add-in-r1). None of its files is one of the four classes, the ratchet file or a fixture file; it edits `OfficeEndpointsContractTests.cs` (the factory) and `OfficeEmailDocumentCommunicationLinkTests*.cs`, neither of which this task touches. Announced in the coordinator's shared note (start only; the PR and merge lines are the main session's).

## 4. Runs

- Build of `tests/unit/Sprk.Bff.Api.Tests` (before tree, then conversion tree): 0 warnings, 0 errors.
- Before and after TRX + ledger runs of the four classes (57 tests each, all passing).
- Leak check × 4 classes (above).
- Seeds: 4 seeds × (before + after) = 8 build + test runs, in the throwaway worktree.
- `dotnet test tests/Spaarke.ArchTests/`: **3324 passed, 0 failed** (includes the ratchet, `SharedHostDerivationGuardTests` and `SharedHostProcessLocalGuardTests`).
- Folder run `--filter FullyQualifiedName~DataMutation.OfficeVersionSave`: **303 passed, 0 failed, 0 skipped** (4 m 13 s; includes the four converted classes, the pilot classes and every other OfficeVersionSave class). No LFS-corpus failures.
- `dotnet format whitespace . --folder --verify-no-changes --include <the 5 changed .cs files>`: clean (exit 0).
- `git diff --stat origin/master -- src`: empty in every commit.

## 5. Not done here

- The CI shard verdict on the PR, the PR itself and the coordinator's PR/merge lines: the main session.
- `tasks/TASK-INDEX.md`, the POML status and `current-task.md` (the brief forbids editing them).
