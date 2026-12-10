# Task 014 notes — OfficeVersionSave remaining save classes and factory tests

Branch `claude/ths-p1-014` (base `6f20dc6d60`, pilot #4041 merged). Rigor FULL (tests/**). Nothing under `src/**` changed
(`git diff --stat origin/master -- src` is empty in every commit). The 010/023 factory file
`OfficeEndpointsContractTests.cs` and the existing derived fixtures are untouched; no new fixture file was needed.

## 1. Fixture design (per class)

All eight converted classes copy `OfficeVersionSaveRevertTests` exactly: `IClassFixture<OfficeVersionSaveSharedHost>` and
`SharedHostTest<OfficeVersionSaveSharedHost>`, a constructor that passes the fixture to the base, and per test
`var world = Fixture.UseNewWorld();` (or `Fixture.UseWorld(new OfficeVersionSaveWorld { .. })` where the test set a property in the
initialiser) in place of `new OfficeVersionSaveWorld()` + `using var factory = new OfficeVersionSaveTestWebAppFactory(world)`;
`factory.CreateClient()` became `Fixture.CreateClient()`, and `factory.Ownership` became `Fixture.Ownership`. No test body, assertion,
test name, `[Fact]` or `[Trait]` changed. None of these classes needed a seam beyond what the shared mode resets, so no derived fixture.

| Class | Fixture | Resets it relies on | Notes |
|---|---|---|---|
| `OfficeSaveSpineIdempotencyTests` | `OfficeVersionSaveSharedHost` | world, idempotency replays (distributed cache) | `Fixture.UseWorld(new OfficeVersionSaveWorld { FailNextDocumentCreate = true })` in one test; two tests reuse the header key `pane-create-key`, but each request body has its own target Guid, so their idempotency keys never collide; the reset is proven by `OfficeSavePointerCheckTests` (C1), not here (review K4) |
| `OfficeAttachmentSaveNamingTests` | `OfficeVersionSaveSharedHost` | world | one test also builds the identity route's host, see §4 |
| `OfficeSavePointerCheckTests` | `OfficeVersionSaveSharedHost` | world, idempotency replays | three tests use header key `first-save` through `FirstSave(..)`, so the leak check exercises the distributed-cache reset (see §3 control C1) |
| `OfficeVersionSaveAiRefreshPayloadTests` | `OfficeVersionSaveSharedHost` | world | |
| `OfficeVersionSaveOneRowTests` | `OfficeVersionSaveSharedHost` | world | |
| `OfficeImmutableSaveFileSafetyTests` | `OfficeVersionSaveSharedHost` | world | `UseWorld(new OfficeVersionSaveWorld { FailDocumentReferenceLookup = true })` in one test |
| `OfficeSaveAsNewDocumentLinkGraduateTests` | `OfficeVersionSaveSharedHost` | world | |
| `OfficeCopyOfCanonicalOwnershipTests` | `OfficeVersionSaveSharedHost` | world, ownership double | the tests set `Fixture.Ownership.AnswerFor` and read `Fixture.Ownership.Requests`; the base shared mode gives each test a fresh double and forwards the registered resolver to it. The fourth test (`DocumentOwnershipOf_..`) builds no host |
| `OfficeVersionSaveFactoryTests` | unchanged | | comments only: both tests keep their own hosts (see §4) |

## 2. Deviations from the POML and the brief

1. **No ratchet entry removed.** Both files of this task that have a ratchet entry keep every per-test `WithWebHostBuilder` site
   (`OfficeAttachmentSaveNamingTests`: the identity route's derived host, 1; `OfficeVersionSaveFactoryTests`: 2). Per procedure §5 the counts stay
   and the two reasons were rewritten to start with `keeps its own host (FR-05):` (commit 2). No other entry changed.
2. **`OfficeAttachmentSaveNamingTests` ends at 2 hosts, not 1.** `TheIdentityRoute_ReportsEachAttachmentSavedOnItsOwn_UnderTheAttachmentsOwnFileName`
   posts to the save route (shared host) and then to `/api/documents/resolve-email-identity` on a second host built by `DocumentIdentityTestWebAppFactory`
   (strict `IGenericEntityService` mock, its own access source, a different SPE double). That factory has no shared mode and is not this task's. The
   save part moved to the shared host. Listed as keeps-own-host with a `// Keeps its own host:` comment.
3. **`OfficeVersionSaveFactoryTests` is not converted** (both tests keep their hosts); the file got three comments. Its hosts stay 3.
4. **Seed S7 fires `OfficeCopyOfCanonicalOwnershipTests`, not `OfficeSaveAsNewDocumentLinkGraduateTests`** (an editable create takes the immutable branch, but the stamp
   makes the stored bytes differ, so no duplicate is found). S9 was added so that class has a seed that fires. Nine seeds in all (the brief asks for three).
5. **No PR, no TASK-INDEX or POML status change, no CI shard check, no shared-note PR/merge lines**: the brief leaves those to the main session. The shared-note "starting" line for 014 was added.
6. **`tests/.reliability-registry.json`**: no entry names any of these classes, so nothing was removed and nothing added.
7. Pester was not needed.

## 3. Evidence

### Numbers (TRX + ledger, same machine, shared desktop with two other conversion agents)

Before = base commit `6f20dc6d60` tests, after = commit `db6a4ab160` (the ratchet commit changes no test code). One `dotnet test --no-build` over the nine classes each time.

| Class | Tests before / after | Names identical | Hosts before / after | Test-seconds before / after |
|---|---|---|---|---|
| OfficeSaveSpineIdempotencyTests | 6 / 6 | yes | 6 / 1 | 40.6 / 5.7 |
| OfficeAttachmentSaveNamingTests | 5 / 5 | yes | 6 / 2 | 40.6 / 8.9 |
| OfficeSavePointerCheckTests | 5 / 5 | yes | 5 / 1 | 37.2 / 8.6 |
| OfficeVersionSaveAiRefreshPayloadTests | 4 / 4 | yes | 4 / 1 | 27.0 / 7.3 |
| OfficeVersionSaveOneRowTests | 4 / 4 | yes | 4 / 1 | 26.7 / 5.8 |
| OfficeImmutableSaveFileSafetyTests | 4 / 4 | yes | 4 / 1 | 28.3 / 8.2 |
| OfficeSaveAsNewDocumentLinkGraduateTests | 3 / 3 | yes | 3 / 1 | 19.8 / 5.6 |
| OfficeCopyOfCanonicalOwnershipTests | 4 / 4 | yes | 3 / 1 | 21.8 / 5.7 |
| OfficeVersionSaveFactoryTests (unchanged) | 2 / 2 | yes | 3 / 3 | 22.6 / 18.5 |
| **Total** | 37 / 37 | yes (`diff` of the sorted class/name/outcome lists is empty) | 38 / 12 | 264.6 / 74.3 |

Wall, the nine classes in one run: 142.7 s before, 25.3 s after. All 37 tests pass in both runs (none needs the LFS corpus). The hosts column comes from
`SPRK_TEST_HOST_LEDGER` counted with the ledger rule of `Compare-TestHostBudget.ps1` (a host a test class built is charged to the class on its stop line).

### Leak check (`scripts/quality/Invoke-TestLeakCheck.ps1 -Class <FQN> -NoBuild`, one run per class)

| Class | Compared | Passed in all three | Failed in all three | DIFFERENT | Verdict |
|---|---|---|---|---|---|
| OfficeSaveSpineIdempotencyTests | 6 | 6 | 0 | 0 | IDENTICAL |
| OfficeAttachmentSaveNamingTests | 5 | 5 | 0 | 0 | IDENTICAL |
| OfficeSavePointerCheckTests | 5 | 5 | 0 | 0 | IDENTICAL |
| OfficeVersionSaveAiRefreshPayloadTests | 4 | 4 | 0 | 0 | IDENTICAL |
| OfficeVersionSaveOneRowTests | 4 | 4 | 0 | 0 | IDENTICAL |
| OfficeImmutableSaveFileSafetyTests | 4 | 4 | 0 | 0 | IDENTICAL |
| OfficeSaveAsNewDocumentLinkGraduateTests | 3 | 3 | 0 | 0 | IDENTICAL |
| OfficeCopyOfCanonicalOwnershipTests | 4 | 4 | 0 | 0 | IDENTICAL |

No LFS-corpus exclusions.

**Control C1 (the idempotency reset is real, and the classes would notice its loss).** In the throwaway worktree, with the converted classes and the line
`sharedHost.Register(() => _distributedCache?.Reset());` of the base factory commented out, the nine classes fail 2 tests (both
`OfficeSavePointerCheckTests`: `Add_WhenTheSavedChildsPointerIsVerified_QueuesTheOtherFile` and
`Add_WhenTheSavedEmlsPointerIsNotVerified_IsRefusedAsNotASavedEmail_AndReadsNoEml`, which reuse the header key `first-save` of an earlier test); with the reset restored all 37 pass. Unlike the pilot's K4, the
reset is therefore proven here and not only read. The factory file in this branch is unchanged.

### Must-fire seeds (FR-09; §4 of the procedure)

Each seed was applied to `src/**` in a throwaway detached worktree (`ths-p1-014-seed`): once with the base tests, once with the converted tests (a `git checkout` of the nine files from the conversion commit), over the nine classes. Seed patches are not committed or pushed;
`git status --short src` was empty after every run. Failing tests are only in the target class, before and after.

| Seed | Patch (in a throwaway worktree, never committed) | Targets | Failing before | Failing after | Lists equal |
|---|---|---|---|---|---|
| S1 | `OfficeService.cs` (name-collision compare, `IsDocumentPointerContainerAllowedAsync(collidingDocumentId, ...)`): the round-72 pointer check is skipped (`&& false` appended to the refusal condition), so the compare reads the colliding document's file app-only even when its pointer is not verified (task 145) | `OfficeSavePointerCheckTests` | 1 | 1 | yes |
| S2 | `OfficeJobQueue.cs` (finalization payload): `VersionSaveJobId = isVersionSave && false ? jobId : null`, so a version save no longer stamps its own job id and the refresh keys collapse back to per-document and per-item (task 029) | `OfficeVersionSaveAiRefreshPayloadTests` | 2 | 2 | yes |
| S3 | `OfficeService.cs` (~l.1542, immutable content-duplicate cleanup): `if (uploadIsTransient || wasContentDuplicate)`, so the just-uploaded item is deleted even when a document points at it (the task 046 guard reverted) | `OfficeImmutableSaveFileSafetyTests` | 3 | 3 | yes |
| S4 | `OfficeJobStatusService.FindExistingAsync`: `view.Status is JobStatus.Cancelled` (Failed dropped), so a retry after a failed save is answered Duplicate with the failed job and writes nothing (task 039 finding 2) | `OfficeSaveSpineIdempotencyTests` | 2 | 2 | yes |
| S5 | `OfficeDocumentPersistence.DocumentOwnershipOf`: `canonicalId != Guid.Empty` became `== Guid.Empty`, so a copy's canonical is no longer a Secure-only parent of the owner question (UAC 194b V-fix 3) | `OfficeCopyOfCanonicalOwnershipTests` | 4 | 4 | yes |
| S6 | `OfficeService.cs` (~l.1182, attachment-only save): the stored file name loses `OfficeEmailEnricher.WithUniqueSuffix(..)`, so a second different attachment with a common name collides again (task 143 review F1 / task 046 (b)) | `OfficeAttachmentSaveNamingTests` | 4 | 4 | yes |
| S7 | `OfficeDocumentPersistence.cs` (~l.312, create): `IsEditableContent(request.ContentType) && false`, so an editable create takes the immutable de-dup branch (`ReconcileAsync`) instead of the canonical identity the caller resolved after the upload (UAC 194b V-fix 3) | `OfficeCopyOfCanonicalOwnershipTests` | 2 | 2 | yes |
| S8 | `OfficeDocumentPersistence.cs` (~l.743, version save): the `GraduateLinkedCopyIfDivergedAsync(target.ItemId!, liveHash, ..)` call is replaced by `Task.CompletedTask`, so a diverged hash-linked copy keeps its link (skipped write; task 028) | `OfficeVersionSaveOneRowTests` | 2 | 2 | yes |
| S9 | `OfficeDocumentPersistence.cs` (~l.415, create): `CanonicalHash = null`, so a new document is not stamped with its content identity (FR-C3 / task 028) | `OfficeSaveAsNewDocumentLinkGraduateTests` | 2 | 2 | yes |

**S1** failing tests (before = after, sorted):
- `OfficeSavePointerCheckTests.ImmutableNameCollision_WhenTheOwningDocumentsPointerIsNotVerified_IsRefused_AndReadsNoFile`

**S2** failing tests (before = after, sorted):
- `OfficeVersionSaveAiRefreshPayloadTests.SuccessiveVersionSaves_EachStampTheirOwnJobId`
- `OfficeVersionSaveAiRefreshPayloadTests.VersionSave_StampsItsOwnJobId_OnTheFinalizationPayload`

**S3** failing tests (before = after, sorted):
- `OfficeImmutableSaveFileSafetyTests.ByteIdenticalTypedNameEmailSave_UnderAHashLinkedCopysName_LeavesThatCopysFileIntact`
- `OfficeImmutableSaveFileSafetyTests.ByteIdenticalTypedNameEmailSave_UnderTheCanonicalsNameInItsContainer_LeavesTheCanonicalsFileIntact`
- `OfficeImmutableSaveFileSafetyTests.DuplicateAttachmentCleanup_WhenTheFileReferenceCannotBeChecked_DeletesNothing`

**S4** failing tests (before = after, sorted):
- `OfficeSaveSpineIdempotencyTests.RetryAfterACreateSaveThatThrewMidway_WithTheSameKey_StartsANewAttempt`
- `OfficeSaveSpineIdempotencyTests.RetryAfterALockedVersionSave_WithTheSameServerKey_StartsANewAttempt_AndWritesTheVersion`

**S5** failing tests (before = after, sorted):
- `OfficeCopyOfCanonicalOwnershipTests.ACopyOfACanonical_IsAskedAgainWithTheCanonicalAsASecureOnlyParent_TheMatterStaysThePrimary`
- `OfficeCopyOfCanonicalOwnershipTests.ACopyOfASecureCanonical_IsCreatedOwnedByTheSecureTeam_AndLinked`
- `OfficeCopyOfCanonicalOwnershipTests.ACopyWhoseCanonicalAwareOwnerIsRefused_IsNotSaved_AndItsUploadIsRemoved`
- `OfficeCopyOfCanonicalOwnershipTests.DocumentOwnershipOf_HoldsTheCanonicalAsASecureOnlyParent_AsTheReconcilerReadsTheWrittenCopy`

**S6** failing tests (before = after, sorted):
- `OfficeAttachmentSaveNamingTests.AttachmentSave_ToARecord_UnderAnExistingDocumentsName_IsStoredUnderItsOwnSuffixedName_AndLeavesThatFileIntact`
- `OfficeAttachmentSaveNamingTests.AttachmentSave_WhoseNameTheSanitizerChanges_IsShownUnderItsOriginalName_AndStoredSanitizedAndSuffixed`
- `OfficeAttachmentSaveNamingTests.TheIdentityRoute_ReportsEachAttachmentSavedOnItsOwn_UnderTheAttachmentsOwnFileName`
- `OfficeAttachmentSaveNamingTests.TwoAttachmentOnlySaves_OfDifferentBytes_WithTheSameFileName_InOneContainer_BothSucceed_UnderDistinctStoredNames`

**S7** failing tests (before = after, sorted):
- `OfficeCopyOfCanonicalOwnershipTests.ACopyOfACanonical_IsAskedAgainWithTheCanonicalAsASecureOnlyParent_TheMatterStaysThePrimary`
- `OfficeCopyOfCanonicalOwnershipTests.ACopyOfASecureCanonical_IsCreatedOwnedByTheSecureTeam_AndLinked`

**S8** failing tests (before = after, sorted):
- `OfficeVersionSaveOneRowTests.VersionSave_OfAHashLinkedCopyWhoseContentDiverged_GraduatesIt_AndDeletesNothing`
- `OfficeVersionSaveOneRowTests.VersionSave_OfAPreReleaseLinkedCopy_WithUnchangedContent_GraduatesIt_BecauseTheStoredBytesGainTheStamp`

**S9** failing tests (before = after, sorted):
- `OfficeSaveAsNewDocumentLinkGraduateTests.SaveAsNewDocument_ByteIdenticalToTheIdentifiedDocument_CreatesOneNewRow_AndIsNeverSuppressed`
- `OfficeSaveAsNewDocumentLinkGraduateTests.SaveAsNewDocument_WithDifferentBytes_CreatesAnUnlinkedDocumentThatIsItsOwnCanonical`


## 4. Keeps its own host

- `OfficeAttachmentSaveNamingTests.TheIdentityRoute_ReportsEachAttachmentSavedOnItsOwn_UnderTheAttachmentsOwnFileName`: the second host is the identity route's, on `DocumentIdentityTestWebAppFactory` (no shared mode, not this task's). Comment `// Keeps its own host:` at `IdentityHost(..)`.
- `OfficeVersionSaveFactoryTests.A_derived_factory_marks_the_finalization_in_the_host_that_saved`: the assertion is about the host a factory derived with `WithWebHostBuilder` builds; a shared host throws on `WithWebHostBuilder`.
- `OfficeVersionSaveFactoryTests.A_stopped_derived_host_is_collected` (and its helper `SaveThroughADerivedHostAndStopIt`): the assertion is that a stopped derived host is collected, so it builds and disposes its own hosts.

## 5. Ratchet (`WithWebHostBuilderRatchetTests.cs`)

No entry removed; no count changed; no entry added. The reasons of `OfficeAttachmentSaveNamingTests.cs` (1, "014") and `OfficeVersionSaveFactoryTests.cs` (2, "014") were rewritten to start with `keeps its own host (FR-05):`. Blank separator lines untouched.

## 6. Host budget

Proposal for the close-out: `notes/host-budget/014.md` (seven rows to delete, `OfficeAttachmentSaveNamingTests` to 2, `OfficeVersionSaveFactoryTests` stays 3).

## 7. Runs

- `dotnet build tests/unit/Sprk.Bff.Api.Tests/`: 0 warnings, 0 errors (before and after the conversion).
- Nine classes, before and after: 37 / 37 pass (§3).
- `dotnet test tests/unit/Sprk.Bff.Api.Tests/ --no-build --filter FullyQualifiedName~DataMutation.OfficeVersionSave` (the whole folder, 303 tests, includes the pilot classes and the classes other tasks have not converted yet): **303 passed, 0 failed, 0 skipped**.
- `dotnet test tests/Spaarke.ArchTests/`: **3324 passed, 0 failed** (includes the `WithWebHostBuilder` ratchet, the SharedHost process-local guard and the SharedHostTest derivation guard).
- `dotnet format whitespace . --folder --verify-no-changes --include <the 10 changed .cs files>`: exit 0.
- Conflict check: no open PR edits any of these files; #3987 edits only `OfficeEndpointsContractTests.cs`, which this task does not touch.

## Review (opus adversarial) and fixes
- F2 fixed: the identity-route host in OfficeAttachmentSaveNamingTests was filed as a permanent FR-05 keep; it is a deferral. The ratchet
  entry is now owned by task 032 (which converts the Api.Documents identity classes and can give DocumentIdentityTestWebAppFactory a
  shared mode), its reason says 'deferred to task 032 (not FR-05)', the code comment no longer says 'Keeps its own host', and
  host-budget/014.md marks the row as deferred.
- K1 accepted: the OfficeVersionSaveFactoryTests keeps are legitimate FR-05 (tests of the derived/stopped host itself).
- K4 fixed in these notes: the idempotency reset is proven by PointerCheck (C1), not by the Spine class.
