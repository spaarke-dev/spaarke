# Task 020 notes — Api.Office quick-create factory shared mode and contract tests

Branch `claude/ths-p2-020` (base `b5b356aade`, Phase 1 merged). Rigor FULL (tests/**). Worktree `C:\code_files\spaarke-worktrees\ths-p2-020`;
throwaway seed worktree `ths-p2-020-seed` (detached, removed after the evidence runs; no seed was ever committed).

## 1. Design

**`OfficeQuickCreateTestWebAppFactory`** (in `OfficeQuickCreateContractTests.cs`, the file task 020 owns) is unsealed and implements
`ISharedHostFixture`. It keeps its **public parameterless constructor** (one host, one set of doubles, per test), so the five other
consumer families (021: Adapter/Fields/Project/InvoiceTargetRefusal; 041: `OfficeQuickCreateSourceFieldSecurityTests`; 040:
`AssignedAccessWriterTriggerTests`; 034: `RecordCreatorPersonStampTests`; 042: `OfficeInvoiceLegsRouteRetirementTests`) compile and run unchanged.

Shared mode is a **protected constructor `(HostMode.Shared)`**, for the same reason as `OfficeVersionSaveSharedHost`: xUnit needs a class
fixture with one public constructor, and the per-test constructor is already the public one. It calls the base
`EnableSharedHost(SharedHost)` (ownership double, distributed cache, memory cache) and registers one more reset, `ResetDoubles`:

- The four Moq mocks (`Entities`, `FieldMappings`, `CallerResolver`, `AccessProbe`) are the **same objects for the life of the host**
  (the host registers them once; `CallerRecordAccessProbe` is a class, so a `Slot<T>` could not forward it). `ResetDoubles` calls
  `Mock.Reset()` on each (setups and recorded invocations gone), then `ApplyDefaults()`.
- `ApplyDefaults()` is the old constructor body: empties `PrivilegeQuestions`, puts the three default privileges back into
  `HeldPrivileges`, re-applies the `Entities` defaults (the matter/project parent read, `AnswersRecordTypeCatalog`) and the `AccessProbe`
  privilege answer, and builds a **new** `CallerRead` (`MappingSourceCallerReadDouble`) and `CallerDataverse`
  (`OfficeCallerDataverseDouble`; they hold the test's rows, switches and request log and have no clear). Neither double file was edited.
- The host's `IDataverseUserClient` is registered as a forwarder in shared mode: a never-unset `Slot<IDataverseUserClient>` (not created
  through `CreateSlot`, so `BeginTest` does not unset it; `ApplyDefaults` sets it to the new `CallerDataverse`). The per-test host registers
  `CallerDataverse` itself, as before. The ownership double uses the same never-unset forwarder pattern in the base factory (task 010).
- Every quick-create asks for all of these, in every test, so none of them is a strict slot: a test that never touches one still needs
  the default. Slots the old per-test host did not have do not exist.

**`OfficeQuickCreateSharedHost`** (sealed, empty, same file) is the class fixture for a class that needs nothing more
(`OfficeQuickCreateContractTests`).

**`OfficeQuickCreateContractTests`** takes `IClassFixture<OfficeQuickCreateSharedHost>` and derives from `SharedHostTest<…>`. Its 31
`using var factory = new OfficeQuickCreateTestWebAppFactory();` lines became `var factory = Fixture;` (the helpers keep taking
`OfficeQuickCreateTestWebAppFactory`); nothing else in the test bodies changed.

**`OfficeQuickCreateMembershipPublishTests`** uses a nested fixture `PublishHost : OfficeQuickCreateTestWebAppFactory` that registers the one
extra seam its old per-test `WithWebHostBuilder` swapped: `Slot<IMembershipEventPublisher> Publisher` (strict: both tests set it in
`Arrange(..)`, the previous test's recorder is never reachable), registered once through `Publisher.Proxy`. `Arrange(..)` now sets the slot
and returns the fixture instead of building a derived host. The publish runs inside the request (the owner is known, so there is no read-back,
and the default publisher is the no-op `NullMembershipEventPublisher`), so no background work outlives a test; the test's own `Task.Delay`
settle window is unchanged.

**`OfficeCallerDataverseDoubleTests`** is **not converted** (deviation 1).

## 2. Deviations from the POML

1. `OfficeCallerDataverseDoubleTests` was left as it is. It starts **no host** (ledger before: 0; no budget row; no ratchet entry): its two
   tests that construct `OfficeQuickCreateTestWebAppFactory` only read the mocks and the double on it and never call `CreateClient()`/`Services`.
   There is nothing to share, and a shared fixture would only add a `SharedHostTest` base to a class that builds no host. Its 57 tests
   still pass (run below). It is listed in `host-budget/020.md` with 0 hosts.
2. All four mocks are reset and reused (`Mock.Reset()` then `ApplyDefaults`) (the §2 recipe, "Mock created once by the fixture"); the two stateful caller doubles are
   replaced per test. The task text lists "slots for per-test doubles/worlds". Slots are used only for the two seams that are swapped
   (`IDataverseUserClient`, `IMembershipEventPublisher`); the four mocks cannot be slots (one is a class; the others are registered once and
   configured through the fixture the test reads).
3. `OfficeEndpointsContractTests.cs` was not touched (PR #4112, open, edits it; task 023 owns it). `OfficeQuickCreateSharedHost` therefore lives
   in `OfficeQuickCreateContractTests.cs`, beside the factory it is the fixture of.
4. No seed patch is committed; the four seeds are described in words in §3.

## 3. Evidence

Same machine, shared desktop, other agents running. Ledger = `SPRK_TEST_HOST_LEDGER`, counted with `Compare-TestHostBudget.ps1`.

### Numbers (TRX + ledger; the three classes in one `dotnet test --no-build --filter`)

| Class | Tests before / after | Names identical | Hosts before / after | Test-seconds before / after |
|---|---|---|---|---|
| OfficeQuickCreateContractTests | 39 / 39 | yes | 35 / 1 | 291.5 / 16.8 |
| OfficeQuickCreateMembershipPublishTests | 2 / 2 | yes | 2 / 1 | 29.6 / 13.0 |
| OfficeCallerDataverseDoubleTests (unchanged) | 57 / 57 | no, see below | 0 / 0 | 0.4 / 0.4 |
| **Total** | 98 / 98 | | 37 / 2 | 321.5 / 30.2 |

Wall (TRX `Times`, one `dotnet test` of the three classes): **322 s → 70 s** (`dotnet test` reported duration 4 m 52 s → 17 s). All 98 passed in
both runs. None of the classes needs the LFS corpus.

Names: the sorted per-class test-name lists of the two converted classes are identical (`diff` empty). The only differing names are two
`OfficeCallerDataverseDoubleTests.AnUnscriptedQuestion_Throws_NamingTheRequest(path: …)` rows whose `[Theory]` data embeds a random `Guid`
(`Guid.NewGuid()` in the class's own member data, unchanged by this task); same method, same row count (57 tests in both runs).

### Leak check (`scripts/quality/Invoke-TestLeakCheck.ps1 -Class <FQN> -NoBuild`, run once per converted class)

| Class | Methods / results | Passed in all three | Failed in all three | DIFFERENT | Verdict |
|---|---|---|---|---|---|
| OfficeQuickCreateContractTests | 33 methods, 39 results | 39 | 0 | 0 | IDENTICAL |
| OfficeQuickCreateMembershipPublishTests | 2 methods, 2 results | 2 | 0 | 0 | IDENTICAL |

No LFS-corpus exclusions: no test of these classes fails in any run. (The reversed and each-alone runs also cover the reset of
`HeldPrivileges`: the privilege tests that clear or remove one are followed, in one order or the other, by tests that need the defaults.)

### Must-fire seeds (described here; patches never committed — conversion-procedure §4)

Each seed was applied to `src/**` in the throwaway worktree, once with the unconverted test files (before) and once with the converted ones (after),
and the three classes were run. `git status --short -- src` was empty in the throwaway worktree after every run; `git diff --stat origin/master -- src`
is empty in the project worktree.

| Seed | Patch | Failing before | Failing after | Lists equal |
|---|---|---|---|---|
| S1 (skipped write) | `RecordCreationService.cs:2495`: the owner membership publish also requires `table != "sprk_matter"` (a matter's event is never published) | 1 | 1 | yes |
| S2 (wrong status) | `OfficeEndpoints.cs:2052`: the missing-required-field `ValidationProblem` answers 422 instead of 400 | 3 | 3 | yes |
| S3 (owner not stamped) | `RecordCreationService.cs:1807`: the `ownerid@odata.bind` write is removed | 7 | 7 | yes |
| S4 (reverted guard) | `QuickCreateSourceAccessFilter.cs:239`: `if (holds)` -> `if (holds \|\| privilege.Length > 0)` (the Create-privilege check always passes) | 6 | 6 | yes |

**S1** (before = after):
- `OfficeQuickCreateMembershipPublishTests.Post_Matter_PublishesOneOwnerAddedEvent_CarryingTheOwnerTeamTheWriteBound`

**S2** (before = after):
- `OfficeQuickCreateContractTests.Post_Matter_WithBlankName_Returns400ProblemDetails_AndCreatesNothing(name: "")`
- `OfficeQuickCreateContractTests.Post_Matter_WithBlankName_Returns400ProblemDetails_AndCreatesNothing(name: "   ")`
- `OfficeQuickCreateContractTests.Post_Matter_WithHalfASourceContext_Returns400_AndCreatesNothing`

**S3** (before = after):
- `OfficeQuickCreateContractTests.Post_Matter_NameOnly_Returns201_NotA400_OwnedByCallersTeam_AndWarnsAboutTheType`
- `OfficeQuickCreateContractTests.Post_Matter_WhenTheTypeCheckFails_CreatesWithoutTheType_AndWarnsDistinctly`
- `OfficeQuickCreateContractTests.Post_Matter_WithMatterType_Returns201_SetsTypeAndOwner_NoSearchIndex_AndLeavesTheNumberToThePlatform`
- `OfficeQuickCreateContractTests.Post_Matter_WithSourceContextAndProfile_AppliesEveryRule_ButNeverTheProtectedFields`
- `OfficeQuickCreateContractTests.Post_Matter_WithSourceContextButNoProfile_IsAGracefulNoOp_AndStillCreatesWithOwner`
- `OfficeQuickCreateContractTests.Post_Matter_WithUnknownMatterType_Returns201_WithoutTheType_AndWarns`
- `OfficeQuickCreateMembershipPublishTests.Post_Matter_PublishesOneOwnerAddedEvent_CarryingTheOwnerTeamTheWriteBound`

**S4** (before = after):
- `OfficeQuickCreateContractTests.Post_QuickCreate_ForwardsTheCallersOwnBearerTokenToThePrivilegeQuestion`
- `OfficeQuickCreateContractTests.Post_QuickCreate_WhenTheCallerLacksTheTablesCreatePrivilege_Returns403_AndCreatesNothing(entityType: "matter", privilege: "prvCreatesprk_Matter")`
- `OfficeQuickCreateContractTests.Post_QuickCreate_WhenTheCallerLacksTheTablesCreatePrivilege_Returns403_AndCreatesNothing(entityType: "project", privilege: "prvCreatesprk_Project")`
- `OfficeQuickCreateContractTests.Post_QuickCreate_WhenThePrivilegeCheckThrows_FailsClosed_AndCreatesNothing`
- `OfficeQuickCreateContractTests.Post_QuickCreate_WithNoBearerToken_Returns403_AndCreatesNothing(entityType: "matter")`
- `OfficeQuickCreateContractTests.Post_QuickCreate_WithNoBearerToken_Returns403_AndCreatesNothing(entityType: "project")`

## 4. Keeps its own host

None. No converted test asserts on host start-up. No test keeps a second host for another factory's sake (no deferral).

## 5. Ratchet entries removed (`tests/Spaarke.ArchTests/WithWebHostBuilderRatchetTests.cs`)

- `OfficeQuickCreateMembershipPublishTests.cs` (1, "020"): reason, citation and row removed; the blank lines around it kept.

`OfficeQuickCreateContractTests.cs` and `OfficeCallerDataverseDoubleTests.cs` had no entry. The 021 entries (`OfficeQuickCreateAdapterContractTests.cs`,
`OfficeQuickCreateFieldsContractTests.cs`) are untouched.

## 6. Reliability registry

`tests/.reliability-registry.json` has no entry for any of the three classes; nothing removed, nothing added.

## 7. Host budget

Proposal for task 029: `notes/host-budget/020.md` (the ContractTests and MembershipPublish rows go to the default 1; the unlisted
`OfficeCallerDataverseDoubleTests` stays at 0).

## 8. Runs

- `dotnet test tests/Spaarke.ArchTests/`: **Passed 3409, failed 0** (includes the `WithWebHostBuilder` ratchet with the entry removed, the derivation guard and the process-local guard).
- `dotnet format whitespace . --folder --verify-no-changes --include <the 3 changed .cs files>`: exit 0 (the files are CRLF as checked out).
- Folder run (`Api.Office.` namespace plus the classes outside it that use `OfficeQuickCreateTestWebAppFactory` through its unchanged per-test
  constructor: `OfficeQuickCreateSourceFieldSecurityTests`, `AssignedAccessWriterTriggerTests`, `RecordCreatorPersonStampTests`,
  `OfficeInvoiceLegsRouteRetirementTests`): **Passed 725, failed 0, skipped 7** (the 7 skips are the pre-existing `[Skip]`s in `OfficeEndpointsContractTests`), 15 min 58 s on the shared desktop.
- Open PRs that touch these files (conflict-check): #4112 edits `OfficeEndpointsContractTests.cs` only (task 023's file, not edited here). None
  touches the three classes or the ratchet.

## 9. Not done

- `tasks/TASK-INDEX.md`, POML status and `current-task.md` were not edited (the brief reserves them for the main session). No PR was opened.
- The shared-note announcements (conversion-procedure §0.3, §6) are for the main session.

## Review (opus adversarial, 2026-12-11)

- **F4 (fixed):** deviation 2 said three of the four mocks are reset; `ResetDoubles` resets all four. Corrected.
- **K2 (known limit, no real path):** in shared mode the base factory's virtual `EmailFiling` (PR #3987) is created once per host and
  not reset. No quick-create consumer reads or seeds it, and the quick-create route never reads `sprk_communication`. If a shared-mode
  consumer ever seeds it, add `Register(() => EmailFiling = new())` to the protected shared constructor.
- Clean: no assertion, row, attribute or test count changed; per-test reset covers the four mocks, both caller doubles, Ownership and
  caches; consumers of the per-test constructor (021, 034, 040, 041, 042 and `OfficeCallerDataverseDoubleTests`) are unaffected.
