# Task 033 notes — Api.Memory and Integration.Workspace one host per class

Branch `claude/ths-p3-033` (base `057873fd8d`). Rigor FULL (tests/**). Commits: `90001205f2` (Workspace fixtures get a shared-host mode),
`fc08dadd20` (the three classes converted + ratchet entries). No file under `src/**` changed; no seed was ever committed.
The earlier agent was stopped by machine crashes; this run re-measured everything below on the committed code (no earlier numbers reused).

## 1. Fixture design per class

| Class | Class fixture | What it does |
|---|---|---|
| `PinnedMemoryEndpointsContractTests` | `PinnedMemoryEndpointsTestFixture` (shared mode built in; `ISharedHostFixture`) | One host. `BeginTest` resets `RepositoryMock`, empties a `ResettableDistributedCache` and the host's `IMemoryCache`. The old per-test `WithWebHostBuilder` only varied the caller's claims (with/without `tid`): `PinnedMemoryFakeAuthHandler` is now registered once and reads the header `X-Test-Omit-Tid` per request (`CreateAuthenticatedClientWithoutTenantClaim` sends it). `PinnedMemoryAuthOptions` removed (dead). CreateHost throws if built twice (no `WithWebHostBuilder` on a shared host). |
| `WorkspaceLayoutEndpointContractTests` | `WorkspaceLayoutSharedHost : WorkspaceLayoutTestFixture` (new, in the class's file) | One host. The old tests built `WorkspaceLayoutTestFixture.WithX(...)` (one host per scenario). Each `WithX` now has an `internal static ...Scenario(...)` twin returning the `Action<Mock<IGenericEntityService>>` it applied; `WithX` = `new(XScenario(..))` (unchanged behaviour for the other consumers). A shared-host test calls `_fixture.UseScenario(...Scenario(..))`. `BeginTest` resets `EntityServiceMock` (so a test that applies none sees an unprogrammed Dataverse, as a fresh host did) and the caches. |
| `WorkspaceEndpointsContractTests` | `WorkspaceSharedHost : WorkspaceTestFixture` (new, in the class's file) | One host. `GetPortfolio_CalledTwice`/`GetHealthMetrics_*` used a private `new WorkspaceTestFixture()` for an empty cache: the shared host empties its caches before each test. `CreateSummaryReaderClient` swapped `IAccessDataSource` through `WithWebHostBuilder`: now an optional override slot (`AccessDataSource`, unset = the registered descriptor via `RegisteredDefault.Of<IAccessDataSource>`, set = `CallerAccessSeam.ReaderOfEverything()`). Every test that calls it asserts a status only the swap produces (200, or the 400 reached only after the rights check). |

`WorkspaceTestFixture` gains `EnableSharedHost(SharedHostFixture)`
(resettable distributed cache, memory-cache clear, double-build guard). It is a no-op unless a derived fixture calls it, so the ~25 other
consumers (`: WorkspaceTestFixture`, `IClassFixture<WorkspaceTestFixture>`) keep their per-test host and public constructor.
All three classes derive from `SharedHostTest<TFixture>` (FR-11).

## 2. Deviations from the POML

- POML lists only the three test files and the ratchet file; the two fixture files `tests/unit/Sprk.Bff.Api.Tests/Integration/Workspace/WorkspaceTestFixture.cs`
  and `WorkspaceLayoutTestFixture.cs` also changed (shared mode; scenario twins). They are not owned by another task; per-test constructors and `WithX` factories keep their behaviour.
- `WorkspaceLayoutEndpointContractTests` is not in the `WithWebHostBuilder` ratchet (it used per-scenario fixtures, not `WithWebHostBuilder`): nothing to remove for it.
- No test, assertion, `[Theory]` row or attribute changed; no test added.
- `tests/.reliability-registry.json` has no entry for these classes: nothing deleted, nothing added.

## 3. Numbers (one run each; machine shared, so test-seconds are noisy)

Command (both trees): `dotnet test tests/unit/Sprk.Bff.Api.Tests/ --no-build --filter "FullyQualifiedName~<Memory class>|...<Layout class>|...<Endpoints class>" --logger trx`, `SPRK_TEST_HOST_LEDGER=<tsv>`. Before = base `057873fd8d` (worktree `ths-p3-033-seedbase`), after = this branch.

| Class | Tests before / after | Names identical | bff hosts before / after | Test-seconds before / after |
|---|---|---|---|---|
| PinnedMemoryEndpointsContractTests | 15 / 15 | yes | 15 / 1 | 105.6 / 7.1 |
| WorkspaceLayoutEndpointContractTests | 23 / 23 | yes | 14 / 1 | 96.8 / 7.6 |
| WorkspaceEndpointsContractTests | 34 / 34 | yes | 6 / 1 | 50.6 / 66.8 |
| Wall (TRX start-finish, three classes) | 72 / 72 | | 35 / 3 | 134.5 / 96.8 |

Hosts: counted from the ledger `start` lines of kind `bff` per class (14/6/15 before — the budget today — and 1/1/1 after); `Compare-TestHostBudget.ps1` verdict PASS on both.
WorkspaceEndpoints test-seconds rose only because of one test: `AiSummary_MissingEntityType_Returns400WithFieldError` took 57.8 s in the after run (the known real-HTTPS call
from a test host to test.search.windows.net / test.openai.azure.com, #2460; not changed here). It is the same class of stall as the 14.7 s / 10.1 s tests before. Without it the class is ~9 s.

## 4. Leak check (`Invoke-TestLeakCheck.ps1 -Class <three FQNs> -NoBuild`, on this branch)

72 tests compared; passed in all three runs (normal, reversed, each alone): 72; failed in all three: 0; DIFFERENT: 0.
**VERDICT: IDENTICAL**, exit 0. (Run with `pwsh -Command "& script -Class 'a','b','c'"`: with `pwsh -File` a comma list is passed as one string and the script reports "no tests matched".)

## 5. Must-fire seeds (applied in throwaway worktrees `ths-p3-033-seedbase` (base) and `ths-p3-033-seedconv` (this branch); never committed; described here in words)

| # | Seed | Failing before | Failing after | Identical |
|---|---|---|---|---|
| S1 | `Api/Memory/PinnedMemoryEndpoints.cs:611` the missing-`tid` 401 guard made unreachable (`tid ??= string.Empty; if (IsNullOrWhiteSpace(tid) && tid.Length > 0)`) | `PinnedMemoryEndpointsContractTests.ListPins_MissingTidClaim_Returns401` | same | yes |
| S2 | `Services/Workspace/WorkspaceLayoutService.cs` `MaxUserLayouts` 10 -> 100 (max-layouts guard weakened) | `WorkspaceLayoutEndpointContractTests.CreateLayout_MaxLayoutsReached_Returns409Conflict` | same | yes |
| S3 | `Services/Workspace/WorkspaceLayoutService.cs:933` `ClearUserDefaultsAsync` returns early always (skipped write of the previous default) | `WorkspaceLayoutEndpointContractTests.CreateLayout_SetAsDefault_ClearsPreviousDefault` | same | yes |
| S4 (informational) | `Services/Workspace/PortfolioService.cs:160` portfolio cache read disabled | none (72 pass) | none | yes (0 = 0; no test of these classes notices a disabled read, before or after) |

## 6. Keeps-own-host tests

None. No test asserts about host start-up; no deferrals (no test keeps a second host because another factory lacks a shared mode).

## 7. Ratchet entries removed (`WithWebHostBuilderRatchetTests.cs`; blank lines kept)

- `tests/integration/contract/Api/Memory/PinnedMemoryEndpointsContractTests.cs` (1, "033")
- `tests/integration/contract/Integration/Workspace/WorkspaceEndpointsContractTests.cs` (1, "033")

Proposed host-budget rows: `notes/host-budget/033.md` (all three classes -> default 1, rows deletable). `host-budget.json` not edited.

## 8. Final checks and runs

- Folder run (`Sprk.Bff.Api.Tests.Api.Memory.`, `Sprk.Bff.Api.Tests.Integration.Workspace.`, plus every class that derives from or uses `WorkspaceTestFixture` / `WorkspaceLayoutTestFixture`, 73 class names incl. Ontology, SpeAdmin, UnifiedAccessControl, Signals, ExternalAccess, Office filing parity, Communication DirectUnfile): 709 passed, 0 failed, 0 skipped.
- Full `dotnet test tests/Spaarke.ArchTests/`: 3396 passed, 0 failed (includes the WithWebHostBuilder ratchet, SharedHostProcessLocalGuardTests and the SharedHostTest derivation guard).
- `dotnet format whitespace . --folder --verify-no-changes --include <the six changed .cs files>`: clean (exit 0).
- `git diff --stat 057873fd8d -- src`: empty. No LFS corpus failures in these runs.
- Build: `dotnet build tests/unit/Sprk.Bff.Api.Tests/` 0 warnings, 0 errors.
- The leak-check was run once; the "each test alone" leg took ~40 min on the shared machine.
