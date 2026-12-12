# Task 031 notes — Api.Documents email identity family

Branch `claude/ths-p3-031`, from master `08442ed1c0` (Phases 1 and 2, tasks 030 and 032 and the #2460 guard merged). Only files under `tests/` and this
project's `notes/` changed; `git diff --stat origin/master -- src` is empty. Machine shared and slow (up to two other conversion agents).

## Fixture design per class

All seven classes derive `SharedHostTest<TFixture>` and take their host as `IClassFixture`. They use task 032's `DocumentIdentityTestWebAppFactory`
shared mode (`Use(spe, entities, access, probe?)`, strict `Spe`/`Entities`/`AccessSource` slots, optional `Probe`) unchanged. Three derived fixtures live in a new file,
`tests/integration/contract/Api/Documents/DocumentEmailIdentityHosts.cs` (not in the POML's file list; new fixtures only, no existing fixture file touched):

| Class | Fixture | Hosts |
|---|---|---|
| `DocumentEmailOwnSlotReadCheckContractTests` | `DocumentIdentitySharedHost` (task 032, unchanged) | 1 |
| `DocumentEmailIdentityContractTests` | `DocumentEmailIdentityNarrowingHost` (new) | 1 |
| `DocumentEmailIdentitySavedAttachmentsContractTests`, `...SavedAttachmentCountsContractTests`, `...SameNameDocumentNamesContractTests` | `DocumentEmailIdentityChildrenHost` (new, derives the narrowing host) | 1 each |
| `DocumentEmailIdentityStandaloneAttachmentsContractTests` (both partial files) | `DocumentEmailIdentityChildrenHost` | 1 |
| `DocumentEmailIdentitySavedAttachmentsBatchTests` | `DocumentEmailIdentityBatchHost` (new, derives the children host) | 1 |

- `DocumentEmailIdentityNarrowingHost`: `Narrowing`, an **optional override** `Slot<StatedNarrowing>` (caller mode + app-only world). The old per-test host stated a caller
  (`WithWebHostBuilder(... AddStatedNarrowingCaller ...)`) in only 4 tests of `DocumentEmailIdentityContractTests` and 3 theories (8 rows) of the standalone class; the rest kept the
  host's registrations. Unset, the three services a statement replaces (`ISystemUserIdentityResolver`, `ICallerSystemUserResolver`, `InternalRouteDocumentNarrowing`) answer as registered,
  read with `RegisteredDefault.Of<T>(services)`. Set, they are what `AddStatedNarrowingCaller` registers (built once into a private collection, read at call time). The identity resolver
  is a singleton, so it forwards through a small private `CurrentIdentityResolver` (precedent: `CurrentIdentity` in `OfficeQuickCreateMakersContactHost`; the only other forwarder, in
  `OfficeVersionSaveOptionalSwapsHost`, is private to its file and typed to another service, and that file is not ours to edit). `StatedNarrowing` (mode + world) is its own small type, not
  `OfficeVersionSaveNarrowingHost.NarrowingState`, because these tests arrange the world first and then pick the mode that hides a document (`HiddenDocumentCases.Arrange`), and `NarrowingState` owns a get-only world.
- `DocumentEmailIdentityChildrenHost`: `Dataverse`, a **strict** `Slot<IDataverseService>` (the five classes' per-test host replaced `IDataverseService` in every test, so unset throws `SlotNotSetException`).
- `DocumentEmailIdentityBatchHost`: strict `Identity` (`ISystemUserIdentityResolver`) and `Caller` (`ICallerSystemUserResolver`) slots: the batch class replaced both in every test.
  (They would also be unprovable as optional slots: the "one call, however many children" assertion is equal when no swap happens, both counts being 0.) The narrowing it inherits is unused there.

Nothing else is reset: the identity routes read no cache (`IAccessDataSource` is replaced), and each test's doubles live in slots that `BeginTest` unsets.

Arrange changes in the classes: `using var factory/host = ...` became `var ...` (a shared host is never disposed by a test); static helpers that need the fixture became instance methods;
`Host(..)` of the saved-attachments class (used by the counts and same-name classes through `using static`) takes the fixture as its first argument.

### Second-request-in-one-test helpers (same host, doubles restated)

Three places built a second host inside one test; they now make the second request on the same host after re-stating the doubles (`Slot.Set` overwrites):
`NoMatchAnswerAsync` and `DataverseOutageAnswerAsync` (`DocumentEmailIdentityContractTests`; via `BaselineFactory`, which also resets `Probe` and `Narrowing` so the baseline request runs
as it did on a host of its own), and `SavedEmailTheCallerMayNotRead_AnswersExactlyAsNoSavedEmail_WithoutItsChildren` (standalone class; `Host(..)` resets `Narrowing` when a call states none).
The assertions are unchanged and still compare two answers; `Batch` does the same with `Run` twice. `using (var host = ...) { }` blocks around a shared host were turned into plain locals (disposing would dispose the shared host).

## Deviations from the POML / brief

1. New file `DocumentEmailIdentityHosts.cs` (fixtures only). No existing fixture file, no Office file, no `DocumentIdentityTestWebAppFactory`, no `host-budget.json` was edited.
2. No test keeps its own host (no start-up assertions), so nothing carries `// Keeps its own host:`; no deferrals.
3. The old `ExternalCaller(..)` helper kept its signature (`factory, mode, world`) and now states the slot instead of deriving a host.

## Probe override: candidates for the same named owner exception as task 032 (NOT assumed granted)

Every test that sets the optional `Probe` of `DocumentIdentitySharedHost` must assert something only the swap produces. A throwaway control (default probe always, `Probe` slot ignored) fails exactly these 4 tests, which are the rows that prove the swap:
`ResolveEmail_ForACapturedArchive_ShowsTheCommunicationsRecord_WhenTheCallerMayReadIt`, `ResolveEmail_ForAnEmailDocumentWithItsOwnSlot_ShowsIt_OnTheCallersRead_WithoutReadingTheCommunication`,
`ResolveEmail_WhenTheDisplayReadTimesOutOutsideTheCaller_Returns200_WithTheCardsDisplayFieldBlank` (all `DocumentEmailIdentityContractTests`) and `EmailDocumentMirroredRelatedSlot_IsNeverReadAsItsOwn_TheCardComesFromTheCommunication` (`DocumentEmailOwnSlotReadCheckContractTests`).
The other 12 rows that set a probe pass with or without the swap (the host's fail-closed default withholds the card, or the probe is asserted never asked):

- `DocumentEmailIdentityContractTests`: `ResolveEmail_ForACapturedArchive_WhenTheCallerMayNotReadTheRecord_Returns200WithoutTheCard` (2 rows: `None`, `Write | AppendTo`),
  `..._WhenTheAccessCheckThrows_Returns200WithoutTheCard`, `..._WhenTheCommunicationCannotBeRead_Returns200WithoutTheCard_Withheld` (strict empty probe),
  `ResolveEmail_WhenTheCommunicationReadTimesOutOutsideTheCaller_Returns200WithoutTheCard_NotA500` (strict empty probe),
  `ResolveEmail_ThroughTheCommunication_WhenCallerLacksRead_AnswersLikeNoMatch_NeitherReadsTheCommunicationNorAsksTheProbe` (probe `Times.Never`),
  `ResolveEmail_ThroughAnInternalOnlyCommunication_ForAFlaggedExternalCaller_AnswersLikeNoMatch` (probe `Times.Never`; its narrowing swap IS proven by `world.Calls == 1`).
- `DocumentEmailOwnSlotReadCheckContractTests`: `EmailDocumentOwnSlot_WhenTheCallerMayNotReadTheRecord_IsWithheld_WithNothingOfTheRecordInTheAnswer` (2 rows),
  `EmailDocumentOwnSlot_WhenTheAccessCheckFails_IsWithheld`, `ADocumentSavedUnderAnArchive_WithOnlyAParentLink_WhenTheCallerMayNotReadTheRecord_IsWithheld`,
  `NonEmailDocumentOwnSlot_IsShown_WithoutAskingTheProbe` (strict empty probe).

Seed S3 shows the guards behind the rows with a probe answer are live (the 5 rows that read a probe answer fail when the production check is removed); it does not show the override reaches the route.
Same reasons as task 032: sibling rows on the same slot prove the swap; the per-test hosts had the same property. **Alternative if the owner prefers no exception**:
`DocumentEmailOwnSlotReadCheckContractTests` replaced the probe in every test, so a derived fixture with a strict probe slot would fit it (every row then needs no swap proof). That is a change to the
task 032 design ("reuse, do not redesign"), so it was not done here.

Narrowing optional override: every test that sets it asserts the swap (a hidden document left out, the narrowing's own 403, `world.Calls`), except
`ResolveEmail_ThroughAnInternalOnlyCommunication_ForAnInternalCaller_StillResolves`: it states an INTERNAL caller as the must-not-fire control of its external sibling, and the host's all-visible
default gives the same answer, so it cannot itself show the swap (candidate for a named owner exception, not assumed).

## Before / after (one run of the seven classes, ledger `SPRK_TEST_HOST_LEDGER`, `--no-build`, 2026-12-12)

BEFORE on the unconverted tree (master `08442ed1c0`), AFTER on the converted tree (`91d49765c9`). 65 passed, 0 failed in both; class + method + outcome name lists identical (`diff` empty).

| Class | Tests before / after | Hosts before | Hosts after | Test-seconds before | Test-seconds after |
|---|---|---|---|---|---|
| `DocumentEmailIdentityContractTests` | 22 / 22 | 26 | 1 | 156.7 | 26.3 |
| `DocumentEmailIdentityStandaloneAttachmentsContractTests` | 19 / 19 | 20 | 1 | 105.8 | 4.9 |
| `DocumentEmailIdentitySavedAttachmentCountsContractTests` | 6 / 6 | 6 | 1 | 37.9 | 4.8 |
| `DocumentEmailOwnSlotReadCheckContractTests` | 6 / 6 | 6 | 1 | 38.3 | 4.8 |
| `DocumentEmailIdentitySavedAttachmentsContractTests` | 6 / 6 | 5 | 1 | 32.8 | 4.8 |
| `DocumentEmailIdentitySameNameDocumentNamesContractTests` | 4 / 4 | 4 | 1 | 26.9 | 4.8 |
| `DocumentEmailIdentitySavedAttachmentsBatchTests` | 2 / 2 | 3 | 1 | 20.2 | 4.7 |
| Total | 65 / 65 | 70 | 7 | 418.6 | 55.1 |

Wall (TRX first start to last finish): 167.2 s before, 32.1 s after (`dotnet test` duration 2 m 36 s before, 26 s after). The first test of each class pays the host build (about 4.7 s).
Hosts before: 26 for 22 tests of `DocumentEmailIdentityContractTests` and 3 for the 2 batch tests (a second host per test in the helpers); 6 for 6 saved-attachments tests.

`DocumentEmailIdentityContractTests` after = 26.3 s because one test,
`ResolveEmail_ThroughAnInternalOnlyCommunication_ForAnInternalCaller_StillResolves`, takes 21.4 s (26.1 s before the conversion). Not a conversion effect and not a rate limit (no route here has `RequireRateLimiting`; see below).
Pre-existing; the cause was not investigated (the test runs the real stated-caller resolvers with an internal caller; one of its reads probably waits on a timeout). Reported, not changed.

## Rate limiters

The identity routes sit in `MapGroup("/api/documents").RequireAuthorization()` with no `RequireRateLimiting` policy (`FileAccessEndpoints.cs`), so no per-user limiter state is shared across the tests of a host.
The most requests one class sends to its host is about 25 (22 tests, plus a second request in 3 of them); none is rate-limited, so no per-test oid is needed.

## Leak check (`scripts/quality/Invoke-TestLeakCheck.ps1 -Class <FQN> -NoBuild`, converted tree)

All seven: `VERDICT: IDENTICAL - normal, reversed and each test alone give the same outcome for every test (0 failed in all three runs)`.

## Seeded production regressions (throwaway worktrees at `08442ed1c0` and at `91d49765c9`, both removed with `Remove-WorktreeSafe.ps1`; never committed)

Each run with the seven classes on the unconverted tests (before) and on the converted ones (after); failing lists identical, compared by class and test name.

| Seed (src file, one line) | Failing before | Failing after | Identical | Tests |
|---|---|---|---|---|
| S1 `Api/Filters/DocumentEmailIdentityFilter.cs`, `NamesOf`: `counts[name] = counts.TryGetValue(name, out var count) ? count + 1 : 1;` becomes `... ? count : 1;` (a name is never counted past 1) | 6 | 6 | yes | 3 of `...SameNameDocumentNamesContractTests`, 2 of `...SavedAttachmentCountsContractTests`, `...StandaloneAttachmentsContractTests.NoSavedEmail_ASaveOneRowAndACapturedRepeat_AreCountedUnderTheAttachmentsOwnName` |
| S2 `Api/Filters/DocumentEmailIdentityFilter.cs`, `ReadSavedAttachmentsAsync` per-child loop: `if (decision.IsAllowed)` becomes `if (decision.IsAllowed \|\| !IsSystemFailure(decision))` (a child the caller may not read is named) | 12 | 12 | yes | Counts `..DoesNotCountADocumentTheCallerMayNotRead`; Batch `AChildTheCallerMayNotRead_FallsBackToOneCheckPerChild_AndIsLeftOut`; SavedAttachments `ResolveEmail_LeavesOutAChildTheCallerMayNotRead`; Standalone: `NoSavedEmail_LeavesOutAStandaloneAttachmentTheCallerMayNotRead`, 3 rows of `NoSavedEmail_ExternalCaller_LeavesOutA...AndNamesTheShownOne`, 3 of `SavedEmail_ExternalCaller_LeavesOutA...KeepsTheShownOnes`, 2 of `..._WhenTheNarrowingFaults_NeverNames...` |
| S3 `Api/FileAccessEndpoints.cs`, `CallerMayReadDerivedRecordAsync`: `return (rights & AccessRights.Read) == AccessRights.Read;` becomes `return true;` | 5 | 5 | yes | `DocumentEmailIdentityContractTests.ResolveEmail_ForACapturedArchive_WhenTheCallerMayNotReadTheRecord_Returns200WithoutTheCard` (2 rows); OwnSlot: `EmailDocumentOwnSlot_WhenTheCallerMayNotReadTheRecord_IsWithheld_...` (2 rows), `ADocumentSavedUnderAnArchive_WithOnlyAParentLink_...IsWithheld` |
| S4 `Api/Filters/DocumentEmailIdentityFilter.cs`, `InvokeAsync`: `{ StatusCode: StatusCodes.Status403Forbidden }` becomes `{ StatusCode: StatusCodes.Status418ImATeapot }` (a refused match is no longer folded into "not saved") | 5 | 5 | yes | ContractTests: `..ForAFlaggedExternalCaller_AnswersLikeNoMatch`, `..WhenCallerLacksRead_AnswersLikeNoMatch_NeitherReadsTheCommunicationNorAsksTheProbe`, `ResolveEmail_WhenCallerLacksReadOnTheNewestCopy_AnswersByteForByteLikeNoMatch_AndReadsNoMore`, `..WhenTheAccessSourceFaultsForAMatchedCopy_Returns503_ByteEqualToTheDataverseOutage_NeverNotSaved`; Standalone `SavedEmailTheCallerMayNotRead_AnswersExactlyAsNoSavedEmail_WithoutItsChildren` |

S2 also covers the stated narrowing (the 8 external-caller rows run through the optional `Narrowing` override and fail the same way before and after). Seed patches are described in words only.

## Ratchet and other registries

- `tests/Spaarke.ArchTests/WithWebHostBuilderRatchetTests.cs`: removed the four entries for `DocumentEmailIdentityContractTests.cs`, `...SavedAttachmentsBatchTests.cs`, `...SavedAttachmentsContractTests.cs`, `...StandaloneAttachmentsContractTests.cs` (each 1, owner 031); blank lines kept.
- `tests/.reliability-registry.json`: no entries for these classes, nothing deleted, nothing added.
- `tests/unit/Sprk.Bff.Api.Tests/host-budget.json`: not edited; proposed rows in `host-budget/031.md` (all seven rows can go to the default of 1).

## Runs

- Build (unconverted and converted): 0 warnings, 0 errors.
- Folder run, `--filter "FullyQualifiedName~Sprk.Bff.Api.Tests.Api.Documents.|FullyQualifiedName~Issue975_ProblemJsonContentTypeTests"` (the whole Documents namespace, the 032 classes and the other consumer of `DocumentIdentityTestWebAppFactory`): 150 passed, 0 failed.
  `DocumentIdentityTestWebAppFactory` itself was not changed, so no other consumer is affected. No Git LFS corpus test is in these folders.
- `dotnet test tests/Spaarke.ArchTests/` (full): 3396 passed, 0 failed (4 m 44 s).
- `dotnet format whitespace . --folder --verify-no-changes --include <the nine changed .cs files>`: clean.
- `git diff --stat origin/master -- src` empty; no Stopwatch / DateTime.UtcNow / Task.Delay / mutex / fixed port / temp path added; no assertion, test name, `[Theory]` row or attribute changed.
- Note: Git Bash `sed -i` stripped the CR of the CRLF files on this machine; files were restored to CRLF with a script before committing (`git ls-files --eol` shows `w/crlf`).
