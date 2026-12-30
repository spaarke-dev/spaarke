# Task 023 notes — Api.Office version-save consumers and base factory file

Branch `claude/ths-p2-023` (base `b5b356aade`, Phase 1 merged). Rigor FULL (tests/**). Nothing under `src/**` changed
(`git diff --stat origin/master -- src` is empty). Commit `9fe2419dfb` (the six test files below); this notes file and
`host-budget/023.md` are a second commit.

## 1. Fixture design (per class)

Five classes copy `OfficeVersionSaveRevertTests` exactly: `IClassFixture<OfficeVersionSaveSharedHost>` and
`SharedHostTest<OfficeVersionSaveSharedHost>`, a constructor that passes the fixture to the base, and per test
`var world = Fixture.UseNewWorld();` in place of `new OfficeVersionSaveWorld()` + `using var factory = new OfficeVersionSaveTestWebAppFactory(world)`;
`factory.CreateClient()` became `Fixture.CreateClient()`, `factory.Services` became `Fixture.Services`. No test body, assertion, test name,
`[Fact]`, `[Theory]` row or `[Trait]` changed. None of them needed a seam beyond what the shared mode resets, so no derived fixture and no
change to the base factory file's types.

| Class | Fixture | Resets it relies on | Notes |
|---|---|---|---|
| `OfficeVersionSaveContractTests` (in `OfficeEndpointsContractTests.cs`) | `OfficeVersionSaveSharedHost` | world | 11 methods / 13 results; its remark ("a fresh factory per test") was updated to say one shared host |
| `OfficeSaveAddInWireContractTests` (same file) | `OfficeVersionSaveSharedHost` | world, idempotency replays | the pane posts header keys (`revision-2`, `attempt-0`, ...) and body keys: `r3` is sent twice inside one test, which is the replay the test asserts; the reset keeps it from reaching the next test |
| `OfficeSaveSpineIdempotencyContractTests` (same file) | `OfficeVersionSaveSharedHost` | world, idempotency replays | reuses the header keys `one-header` and `outlook-header`; the `IdempotencyFilter` cache entries (distributed cache) are emptied between tests by the reset |
| `OfficeSaveDocumentStampContractTests` | `OfficeVersionSaveSharedHost` | world | `using ...TestInfrastructure.SharedHost;` added |
| `OfficeSubmissionEmailSaveContractTests` | `OfficeVersionSaveSharedHost` | world | the tests call `IOfficeSubmissionEmailSave` / `IOfficeService` through `Fixture.Services`, never an HTTP request (the ten "0-req" hosts of the baseline). The static `SaveAsync(OfficeVersionSaveTestWebAppFactory factory, ...)` helper keeps its parameter and is handed `Fixture`. Seven test sites, ten hosts before (the `NotASubmissionSave` theory has four rows) |
| `OfficeEndpointsContractTests` | unchanged (`IClassFixture<OfficeTestWebAppFactory>`, per-class already) | n/a | see §2 deviation 1 |

**EmailFiling.** `OfficeVersionSaveTestWebAppFactory.EmailFiling` is `World.EmailFiling`, so each test's `UseNewWorld()` gives it a
fresh `OfficeEmailFilingFacts`; nothing seeded by one test reaches the next. The shared mode of the base factory was not changed
(`OfficeEndpointsContractTests` itself never seeds `EmailFiling`).

**Base factory file.** `OfficeTestWebAppFactory`, `TestAuthHandler`, `ResettableDistributedCache`, `OfficeVersionSaveWorld`,
`OfficeVersionSaveTestWebAppFactory` and `OfficeVersionSaveSharedHost` are untouched: task 010 already gave them everything this task
needs. Only the three version-save classes in that file changed.

## 2. Deviations from the POML

1. **`OfficeEndpointsContractTests` was not converted.** The POML says its two `WithWebHostBuilder` sites move to slots/identity. It has
   none: it is already `IClassFixture<OfficeTestWebAppFactory>` (one host per class), and its only extra hosts are two
   `new OfficeJobOwnershipTestWebAppFactory()` (`Get_OfficeJobStatus_WhenCallerOwnsTheJob_Returns200`,
   `Get_OfficeJobStream_ReturnsSSEContentType`). That factory is defined in `OfficeEndpointAuthorizationContractTests.cs`, which task 025
   owns and which has no shared mode. This is a **deferral (until task 025 merges), not FR-05** (task 014 review F2): neither test asserts anything
   about start-up. The class keeps its two hosts; a comment at each site says so; the host-budget row stays at 2 (`host-budget/023.md`).
   **This POML criterion (at most one host for OfficeEndpointsContractTests) is not met in this PR.** Review F3: task 025 may not edit
   this file and task 029 may not change tests, so the move is a task 023 follow-up PR after 025 merges (issue #4133,
   `notes/defer-issues.md`).
2. **No ratchet entry to remove.** `WithWebHostBuilderRatchetTests.cs` has no entry for any of the six files (`OfficeEndpointsContractTests.cs`
   mentions the method only in comments, inventory rows 94-95 "comment (not a call)"). The ratchet file is unchanged.
3. **No reliability-registry entry** exists for any of the six classes, so none was deleted.
4. **Process slips (no effect on results).** The first before-seed run used a build-success test that read too few lines of build output and
   skipped the test run for S1 and S2; it was stopped, `src/**` restored (clean), the check fixed and all five seeds re-run. lint-staged's own
   pre-commit backup used `git stash` internally (the hook, not a command of mine); it restored cleanly and `git stash list` was not touched.

## 3. Evidence

All runs on the same shared desktop (two other conversion agents running). Counts are the 6 classes in one `dotnet test --no-build`.

### Numbers (TRX + ledger)

| Class | Tests before / after | Names identical | Hosts before / after | Test-seconds before / after |
|---|---|---|---|---|
| OfficeVersionSaveContractTests | 13 / 13 | yes | 13 / 1 | 120.6 / 14.8 |
| OfficeSaveSpineIdempotencyContractTests | 11 / 11 | yes | 11 / 1 | 109.3 / 15.4 |
| OfficeSaveAddInWireContractTests | 5 / 5 | yes | 5 / 1 | 52.4 / 14.5 |
| OfficeSaveDocumentStampContractTests | 9 / 9 | yes | 9 / 1 | 86.4 / 15.3 |
| OfficeSubmissionEmailSaveContractTests | 13 / 13 | yes | 10 / 1 | 60.0 / 15.6 |
| OfficeEndpointsContractTests | 15 / 15 (7 skipped, as before) | yes | 2 / 2 (deferred, #4133) | 35.0 / 28.7 |
| **Total** | 66 / 66 | yes (sorted name+outcome lists `diff` empty) | 50 / 7 | 463.7 / 104.3 |

Wall for the six classes in one `dotnet test`: 158.6 s before, 54.5 s after. Every run: 59 passed, 7 skipped (the pre-existing `[Fact(Skip=...)]`s), 0 failed. None
of the six needs the Git LFS corpus. The ledger also shows one `-` host (the class fixture of `OfficeEndpointsContractTests`), before and after.

### Leak check (`scripts/quality/Invoke-TestLeakCheck.ps1 -Class <FQN> -NoBuild`, one run per class)

| Class | Results compared | Passed in all three | Failed in all three | DIFFERENT | Verdict |
|---|---|---|---|---|---|
| OfficeSaveDocumentStampContractTests | 9 (8 methods) | 9 | 0 | 0 | IDENTICAL |
| OfficeSaveAddInWireContractTests | 5 | 5 | 0 | 0 | IDENTICAL |
| OfficeVersionSaveContractTests | 13 (11 methods) | 13 | 0 | 0 | IDENTICAL |
| OfficeSaveSpineIdempotencyContractTests | 11 (10 methods) | 11 | 0 | 0 | IDENTICAL |
| OfficeSubmissionEmailSaveContractTests | 13 (8 methods) | 13 | 0 | 0 | IDENTICAL |

`OfficeEndpointsContractTests` was not converted, so it was not run through the leak check. No LFS exclusions.

### Must-fire seeds (applied in throwaway worktrees at the base commit and at `9fe2419dfb`; never committed; worktrees removed with `Remove-WorktreeSafe.ps1`)

| Seed | Patch | Failing before | Failing after | Lists equal |
|---|---|---|---|---|
| S1 | `OfficeService.GenerateIdempotencyKey`: the create key no longer carries the content hash (`create-content:{contentHash}` -> `create-content:`), task 039 finding 4 | 1 | 1 | yes |
| S2 | `OfficeDocumentPersistence`: `create.RestrictedBySubmission = true` -> `false`, ebilling-r1 task 095 | 1 | 1 | yes |
| S3 | `OfficeService` Document save: `bytes = stamp.Bytes;` removed, so the unstamped request bytes reach SPE, FR-02 | 5 | 5 | yes |
| S4 | `OfficeService.ResolveVersionTargetAsync`: the OFFICE_018 guard `if (!document.IsNewVersion)` -> `... && document.ExistingDocumentId is null` (never fires), task 023 | 1 | 1 | yes |
| S5 | `OfficeErrorCodes`: `VersionTargetLocked => 423` -> `409` (OFFICE_019 locked item), task 023 | 2 | 2 | yes |

**S1** (before = after):
- `OfficeSaveSpineIdempotencyContractTests.DocumentCreateKey_CarriesTheContentHash`

**S2** (before = after):
- `OfficeSubmissionEmailSaveContractTests.SubmissionSave_CreatesTheEmlLinked_OwnRestrictedNonProvisional_AndMarked_InTheOneCreate`

**S3** (before = after):
- `OfficeSaveAddInWireContractTests.SuccessivePaneRevisions_EachWithItsOwnKey_AreEachWritten_AndAnIdenticalResendIsNot`
- `OfficeSaveDocumentStampContractTests.Post_OfficeSave_DocumentCreate_StampsTheCreatedRowsOwnIdIntoTheStoredBytes`
- `OfficeSaveDocumentStampContractTests.Post_OfficeSave_OfAnAlreadyStampedDocument_LeavesExactlyOneStampPart`
- `OfficeSaveDocumentStampContractTests.Post_OfficeSave_VersionSave_StampsTheTargetDocumentsIdIntoTheNewVersion`
- `OfficeSaveDocumentStampContractTests.Post_OfficeSave_VersionSaveOfAnUnstampedPreReleaseDocument_Succeeds_AndStampsOnlyTheNewVersion`

**S4** (before = after):
- `OfficeVersionSaveContractTests.Post_OfficeSave_ExistingDocumentIdWithIsNewVersionFalse_Returns400Office018_AndWritesNothing`

**S5** (before = after):
- `OfficeSaveAddInWireContractTests.PaneRetryAfterALockedRefusal_WithTheNextAttemptKey_WritesTheVersion`
- `OfficeVersionSaveContractTests.Post_OfficeSave_VersionSave_WhenTheItemIsLocked_Returns423Office019_AndCreatesNoRow`

Each seed fails only tests of the six classes; `git status --short src` was empty after every run in both throwaway trees.

## 4. Keeps its own host

None (FR-05). One deferral: the two `OfficeJobOwnershipTestWebAppFactory` hosts of `OfficeEndpointsContractTests` (task 023 follow-up after 025 merges, #4133).

## 5. Ratchet entries removed

None: no entry existed for these files (§2 deviation 2).

## 6. Host budget

Proposal: `notes/host-budget/023.md` (five classes to 1 host, i.e. delete the rows; `OfficeEndpointsContractTests` stays at 2 until the 023 follow-up, #4133).

## 7. Runs

- **Folder run** (`dotnet test tests/unit/Sprk.Bff.Api.Tests/ --no-build`, filter `Sprk.Bff.Api.Tests.Api.Office.` + `Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave.`; this includes
  every other consumer of the unchanged per-test constructor in those two folders, `OfficeEndpointAuthorizationContractTests` and the quick-create classes): 1046 results, **1039 passed, 0 failed, 7 skipped** (the pre-existing
  `[Fact(Skip)]`s of `OfficeEndpointsContractTests`), 12.8 min on the shared desktop. No LFS-corpus failure appeared in these folders.
- **`dotnet test tests/Spaarke.ArchTests/`**: **3409 passed, 0 failed** (includes the `WithWebHostBuilder` ratchet, the `SharedHostTest` derivation guard and the process-local guard).
- **`dotnet format whitespace . --folder --verify-no-changes --include <the 3 changed .cs files>`**: exit 0.
- Build: `dotnet build tests/unit/Sprk.Bff.Api.Tests/` 0 warnings, 0 errors (the type-check of the changed files).
- Consumers outside those folders (RecordOwnership, DocumentModifiedByPerson, regression `Issue1038_`/`Issue1084_`/`Issue1086_`/`Issue975_`, `TestInfrastructure.*`) were not re-run: the factory types
  and the per-test constructor are unchanged by this task, so they build and behave as before.

## 8. Review (opus adversarial, 2026-12-11)

- **F3 (fixed by re-assignment):** the two job-ownership hosts were deferred to task 025, which may not edit `OfficeEndpointsContractTests.cs`
  (task 029 may not change tests either). Now a task 023 follow-up after 025 merges: issue #4133, `notes/defer-issues.md`, comments at
  both sites.
- **F4 (fixed):** the host-budget proposal and these notes named 025 as the owner and treated the class as out of scope; corrected, and
  §2 now says the POML's criterion for that class is not met in this PR.
- **K1 (known limit, pre-existing):** `OfficeEndpointsContractTests` uses `IClassFixture<OfficeTestWebAppFactory>` without shared-host
  resets (Ownership, EmailFiling, caches carry over). No test in the class seeds them today. The 023 follow-up moves the class to
  `SharedHostTest` with a reset fixture.
