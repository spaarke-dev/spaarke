# Task 031 notes — Api.Documents email identity family

Branch `claude/ths-p3-031`, from master `08442ed1c0` (Phases 1 and 2, tasks 030 and 032 and the #2460 guard merged). Only files under `tests/` and this
project's `notes/` changed; `git diff --stat origin/master -- src` is empty. Machine shared and slow (up to two other conversion agents).

## Fixture design per class

All seven classes derive `SharedHostTest<TFixture>` and take their host as `IClassFixture`. They use task 032's `DocumentIdentityTestWebAppFactory`
shared mode (`Use(spe, entities, access, probe?)`, strict `Spe`/`Entities`/`AccessSource` slots, optional `Probe`) unchanged. Four derived fixtures live in a new file,
`tests/integration/contract/Api/Documents/DocumentEmailIdentityHosts.cs` (not in the POML's file list; new fixtures only, no existing fixture file touched):

| Class | Fixture | Hosts |
|---|---|---|
| `DocumentEmailOwnSlotReadCheckContractTests` | `DocumentEmailOwnSlotHost` (new; review F3) | 1 |
| `DocumentEmailIdentityContractTests` | `DocumentEmailIdentityNarrowingHost` (new) | 1 |
| `DocumentEmailIdentitySavedAttachmentsContractTests`, `...SavedAttachmentCountsContractTests`, `...SameNameDocumentNamesContractTests` | `DocumentEmailIdentityChildrenHost` (new, derives the narrowing host) | 1 each |
| `DocumentEmailIdentityStandaloneAttachmentsContractTests` (both partial files) | `DocumentEmailIdentityChildrenHost` | 1 |
| `DocumentEmailIdentitySavedAttachmentsBatchTests` | `DocumentEmailIdentityBatchHost` (new, derives the children host) | 1 |

- `DocumentEmailOwnSlotHost`: the shared mode of task 032's factory with its `Probe` registered **strictly**. Every test of the class replaced the caller-rights probe, so an unset probe throws
  `SlotNotSetException` instead of falling back to the host's own fail-closed probe, and none of its rows needs an optional-slot exception. It `RemoveAll<CallerRecordAccessProbe>()` and registers
  `AddScoped(_ => Probe.Current)` in its own `ConfigureWebHost` (after the base's); `DocumentIdentityTestWebAppFactory` (task 032's file) is not edited. A host configured differently is a second class fixture, not an FR-05 case.
- `DocumentEmailIdentityNarrowingHost`: `Narrowing`, an **optional override** `Slot<StatedNarrowing>` (caller mode + app-only world). The old per-test host stated a caller
  (`WithWebHostBuilder(... AddStatedNarrowingCaller ...)`) in only 4 tests of `DocumentEmailIdentityContractTests` and 3 theories (8 rows) of the standalone class; the rest kept the
  host's registrations. Unset, the three services a statement replaces (`ISystemUserIdentityResolver`, `ICallerSystemUserResolver`, `InternalRouteDocumentNarrowing`) answer as registered,
  read with `RegisteredDefault.Of<T>(services)`. Set, they are what `AddStatedNarrowingCaller` registers (built once into a private collection, read at call time). The identity resolver
  is a singleton, so it forwards through a small private `CurrentIdentityResolver` (precedent: `CurrentIdentity` in `OfficeQuickCreateMakersContactHost`; the only other forwarder, in
  `OfficeVersionSaveOptionalSwapsHost`, is private to its file and typed to another service, and that file is not ours to edit). Recorded, not changed: this private forwarder is
  listed on #4138 for a later consolidation of the per-file forwarders. `StatedNarrowing` (mode + world) is its own small type, not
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

## Optional-slot overrides (owner exception recorded in `decisions.md`)

Entry: `notes/decisions.md`, "2026-12-13 - Optional-slot exception: task 031 DocumentEmailIdentityContractTests rows" (owner, in chat on 2026-12-13: "Approve exception").

**`DocumentEmailOwnSlotReadCheckContractTests` needs no exception.** Every test of the class replaced the probe, so `DocumentEmailOwnSlotHost` takes it as a strict slot (review F3): an unset probe throws
`SlotNotSetException`. Its six rows, including `EmailDocumentMirroredRelatedSlot_IsNeverReadAsItsOwn_TheCardComesFromTheCommunication`, therefore need no swap proof.

**`DocumentEmailIdentityContractTests` keeps the base factory's optional `Probe` override** (most of its 22 tests never stated a probe, so the per-test host kept the base's own probe). A throwaway control (default probe
always, `Probe` slot ignored) fails exactly the 3 rows that prove the swap: `ResolveEmail_ForACapturedArchive_ShowsTheCommunicationsRecord_WhenTheCallerMayReadIt`,
`ResolveEmail_ForAnEmailDocumentWithItsOwnSlot_ShowsIt_OnTheCallersRead_WithoutReadingTheCommunication` and `ResolveEmail_WhenTheDisplayReadTimesOutOutsideTheCaller_Returns200_WithTheCardsDisplayFieldBlank`.
Eight rows (7 tests) pass with or without the swap and are the named exception (the per-row reasons are in the `decisions.md` entry):

- `ResolveEmail_ForACapturedArchive_WhenTheCallerMayNotReadTheRecord_Returns200WithoutTheCard` (2 rows: `None`, `Write | AppendTo`): sibling `..ShowsTheCommunicationsRecord_WhenTheCallerMayReadIt` proves the swap; seed S3 shows the guard is live.
- `ResolveEmail_ForACapturedArchive_WhenTheAccessCheckThrows_Returns200WithoutTheCard`: seed S5 (the catch removed).
- `ResolveEmail_ForACapturedArchive_WhenTheCommunicationCannotBeRead_Returns200WithoutTheCard_Withheld` and `ResolveEmail_WhenTheCommunicationReadTimesOutOutsideTheCaller_Returns200WithoutTheCard_NotA500`: strict empty probe, never reached.
- `ResolveEmail_ThroughTheCommunication_WhenCallerLacksRead_AnswersLikeNoMatch_NeitherReadsTheCommunicationNorAsksTheProbe` and `ResolveEmail_ThroughAnInternalOnlyCommunication_ForAFlaggedExternalCaller_AnswersLikeNoMatch`: probe `Times.Never`; seed S4 shows the refusal guard is live.
- `ResolveEmail_ThroughAnInternalOnlyCommunication_ForAnInternalCaller_StillResolves` (the `Narrowing` override): it states an INTERNAL caller as the must-not-fire control of its external sibling and the host's all-visible default gives the same answer;
  the sibling `..ForAFlaggedExternalCaller_AnswersLikeNoMatch` proves the `Narrowing` swap (`world.Calls == 1`).

In every case the per-test host behaved the same before the conversion. Every other test that sets `Narrowing` asserts the swap (a hidden document left out, the narrowing's own 403, `world.Calls`).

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
Hosts before: 26 for the 22 tests of `DocumentEmailIdentityContractTests` and 3 for the 2 batch tests (a second host per test in the helpers); 5 for the 6 saved-attachments tests
(`DocumentEmailIdentitySavedAttachmentsContractTests`; the 6 tests / 6 hosts row is the Counts class).

`DocumentEmailIdentityContractTests` after = 26.3 s because one test,
`ResolveEmail_ThroughAnInternalOnlyCommunication_ForAnInternalCaller_StillResolves`, takes 21.4 s (26.1 s before the conversion). Not a conversion effect and not a rate limit (no route here has `RequireRateLimiting`; see below).
Pre-existing, reported, not changed here. Cause (review): the test reaches the host's real `CallerRecordAccessProbe`, which tries a real credential exchange (Managed Identity at IMDS `169.254.169.254`, then an MSAL
on-behalf-of call to `login.microsoftonline.com`) and fails closed; the wait is those network attempts. It was 26 s before the conversion. Recorded on issue #2460.

## Rate limiters

The identity routes sit in `MapGroup("/api/documents").RequireAuthorization()` with no `RequireRateLimiting` policy (`FileAccessEndpoints.cs`), so no per-user limiter state is shared across the tests of a host.
The most requests one class sends to its host is 26 (`DocumentEmailIdentityContractTests`: 22 tests, plus a second request in 4 of them); none is rate-limited, so no per-test oid is needed.
The six tests that make two requests: in `DocumentEmailIdentityContractTests`, `ResolveEmail_WhenCallerLacksReadOnTheNewestCopy_AnswersByteForByteLikeNoMatch_AndReadsNoMore`,
`ResolveEmail_ThroughTheCommunication_WhenCallerLacksRead_AnswersLikeNoMatch_NeitherReadsTheCommunicationNorAsksTheProbe`, `ResolveEmail_ThroughAnInternalOnlyCommunication_ForAFlaggedExternalCaller_AnswersLikeNoMatch`
and `ResolveEmail_WhenTheAccessSourceFaultsForAMatchedCopy_Returns503_ByteEqualToTheDataverseOutage_NeverNotSaved`; in `DocumentEmailIdentityStandaloneAttachmentsContractTests`,
`SavedEmailTheCallerMayNotRead_AnswersExactlyAsNoSavedEmail_WithoutItsChildren`; in `DocumentEmailIdentitySavedAttachmentsBatchTests`, `EveryChildReadable_IsCheckedInOneCall_HoweverManyChildrenThereAre`.

## Leak check (`scripts/quality/Invoke-TestLeakCheck.ps1 -Class <FQN> -NoBuild`, converted tree)

All seven: `VERDICT: IDENTICAL - normal, reversed and each test alone give the same outcome for every test (0 failed in all three runs)`.

## Seeded production regressions (throwaway worktrees at `08442ed1c0` and at `91d49765c9`, both removed with `Remove-WorktreeSafe.ps1`; never committed)

Each run with the seven classes on the unconverted tests (before) and on the converted ones (after); failing lists identical, compared by class and test name. S5 was added in the review round (base `08442ed1c0`, after = `0c9a2b5e86`, which includes the strict-probe host); it is the evidence for the `WhenTheAccessCheckThrows` row of the owner exception.

| Seed (src file, one line) | Failing before | Failing after | Identical | Tests |
|---|---|---|---|---|
| S1 `Api/Filters/DocumentEmailIdentityFilter.cs`, `NamesOf`: `counts[name] = counts.TryGetValue(name, out var count) ? count + 1 : 1;` becomes `... ? count : 1;` (a name is never counted past 1) | 6 | 6 | yes | 3 of `...SameNameDocumentNamesContractTests`, 2 of `...SavedAttachmentCountsContractTests`, `...StandaloneAttachmentsContractTests.NoSavedEmail_ASaveOneRowAndACapturedRepeat_AreCountedUnderTheAttachmentsOwnName` |
| S2 `Api/Filters/DocumentEmailIdentityFilter.cs`, `ReadSavedAttachmentsAsync` per-child loop: `if (decision.IsAllowed)` becomes `if (decision.IsAllowed \|\| !IsSystemFailure(decision))` (a child the caller may not read is named) | 12 | 12 | yes | Counts `..DoesNotCountADocumentTheCallerMayNotRead`; Batch `AChildTheCallerMayNotRead_FallsBackToOneCheckPerChild_AndIsLeftOut`; SavedAttachments `ResolveEmail_LeavesOutAChildTheCallerMayNotRead`; Standalone: `NoSavedEmail_LeavesOutAStandaloneAttachmentTheCallerMayNotRead`, 3 rows of `NoSavedEmail_ExternalCaller_LeavesOutA...AndNamesTheShownOne`, 3 of `SavedEmail_ExternalCaller_LeavesOutA...KeepsTheShownOnes`, 2 of `..._WhenTheNarrowingFaults_NeverNames...` |
| S3 `Api/FileAccessEndpoints.cs`, `CallerMayReadDerivedRecordAsync`: `return (rights & AccessRights.Read) == AccessRights.Read;` becomes `return true;` | 5 | 5 | yes | `DocumentEmailIdentityContractTests.ResolveEmail_ForACapturedArchive_WhenTheCallerMayNotReadTheRecord_Returns200WithoutTheCard` (2 rows); OwnSlot: `EmailDocumentOwnSlot_WhenTheCallerMayNotReadTheRecord_IsWithheld_...` (2 rows), `ADocumentSavedUnderAnArchive_WithOnlyAParentLink_...IsWithheld` |
| S4 `Api/Filters/DocumentEmailIdentityFilter.cs`, `InvokeAsync`: `{ StatusCode: StatusCodes.Status403Forbidden }` becomes `{ StatusCode: StatusCodes.Status418ImATeapot }` (a refused match is no longer folded into "not saved") | 5 | 5 | yes | ContractTests: `..ForAFlaggedExternalCaller_AnswersLikeNoMatch`, `..WhenCallerLacksRead_AnswersLikeNoMatch_NeitherReadsTheCommunicationNorAsksTheProbe`, `ResolveEmail_WhenCallerLacksReadOnTheNewestCopy_AnswersByteForByteLikeNoMatch_AndReadsNoMore`, `..WhenTheAccessSourceFaultsForAMatchedCopy_Returns503_ByteEqualToTheDataverseOutage_NeverNotSaved`; Standalone `SavedEmailTheCallerMayNotRead_AnswersExactlyAsNoSavedEmail_WithoutItsChildren` |
| S5 `Api/FileAccessEndpoints.cs`, `CallerMayReadDerivedRecordAsync`: the `try`/`catch (Exception ex) when (!ct.IsCancellationRequested)` removed (a probe that throws now escapes) | 2 | 2 | yes | `DocumentEmailIdentityContractTests.ResolveEmail_ForACapturedArchive_WhenTheAccessCheckThrows_Returns200WithoutTheCard`; `DocumentEmailOwnSlotReadCheckContractTests.EmailDocumentOwnSlot_WhenTheAccessCheckFails_IsWithheld` |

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
- Review round (2026-12-13, `0c9a2b5e86` + notes): the seven classes plus `Issue975_ProblemJsonContentTypeTests` with `SPRK_TEST_HOST_LEDGER`: 67 passed, 0 failed, 1 `bff` host per class (including `DocumentEmailOwnSlotReadCheckContractTests` on
  `DocumentEmailOwnSlotHost`). Leak check on `DocumentEmailOwnSlotReadCheckContractTests`: IDENTICAL (6 tests passed in normal, reversed and each-test-alone runs). Full `tests/Spaarke.ArchTests/`: 3396 passed, 0 failed (11 m 23 s, machine loaded).
  Build 0 warnings, 0 errors. The whitespace format check (`--folder --verify-no-changes`) on the two changed `.cs` files: clean.
- `dotnet format whitespace . --folder --verify-no-changes --include <the nine changed .cs files>`: clean.
- `git diff --stat origin/master -- src` empty; no Stopwatch / DateTime.UtcNow / Task.Delay / mutex / fixed port / temp path added; no assertion, test name, `[Theory]` row or attribute changed.
- Note: Git Bash `sed -i` stripped the CR of the CRLF files on this machine; files were restored to CRLF with a script before committing (`git ls-files --eol` shows `w/crlf`).
