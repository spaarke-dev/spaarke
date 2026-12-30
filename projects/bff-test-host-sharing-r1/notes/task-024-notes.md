# Task 024 notes — Api.Office no-target save, entity search, matter type (three classes, 35 tests)

Branch `claude/ths-p2-024` (from master `75b7978ab2`, Phase 1 and close-out #4104 merged). Rigor FULL (tests/**). Copy of the pilot
(`task-010-notes.md`). No change under `src/**` (`git diff --stat origin/master -- src` is empty in every commit), none under
`OfficeEndpointsContractTests.cs`, `OfficeQuickCreateContractTests.cs`, any shared fixture under `data-mutation/OfficeVersionSave/`,
`host-budget.json`, `TASK-INDEX.md`, any POML or `current-task.md`.

## 1. Fixture design per class

All three fixtures are public sealed classes in the converted class's own file (a class cannot name its own nested type as the
argument of its base class, CS0146). Each derives from `OfficeTestWebAppFactory`, implements `ISharedHostFixture`, and calls the base
`EnableSharedHost(SharedHost)` (ownership double, distributed cache and memory cache are reset before every test). Each class derives
from `SharedHostTest<TFixture>` and takes the fixture as `IClassFixture`.

| Class | Tests | Fixture | What a test states |
|---|---|---|---|
| OfficeSaveNoTargetContainerContractTests | 16 | `NoTargetSaveFactory` (was a private nested class used per test; now the class fixture) | `Fixture.UseCaller(caller, arrangeTarget?, securableRoots?)` before its first request |
| OfficeEntitySearchAuthorizationContractTests | 11 | `OfficeEntitySearchHost` | `ClientFor(dataverse, resolveCaller)` sets two strict slots and returns the client |
| OfficeMatterTypeLookupContractTests | 8 | `OfficeMatterTypeLookupHost` | `ClientWith(dataverseClient)` sets the optional override; two tests never set it |

### NoTargetSaveFactory
- The `Mock<IDataverseService>` is created with the fixture (not in `ConfigureWebHost`), because a test states its arrangement before its
  first request builds the host. `ResetRecordings` (registered with the shared host, runs in `BeginTest`) calls `Reset()` and re-applies the
  defaults (`TestConnectionAsync`, `CreateDocumentAsync`, the `CreateProcessingJobAsync` payload recorder), then clears the three
  `ConcurrentBag`s and `RestampQueue.Children`.
- Caller identity: a strict `Slot<CallerChoice>`. One auth scheme (`TestGuidOid`, as before) is always registered and made the default; its
  handler subclasses `TestAuthHandler` and, for `NonResolvable`, returns the base handler's own answer (oid `test-user-oid`), otherwise the
  same claims with a GUID oid as the old `GuidOidAuthHandler` issued. A request made before `UseCaller` throws `SlotNotSetException`.
- `securableRoots: true` sets an optional override of `ISecurableEntityRegistry` (a fresh live-shaped mock, built per test). Unset, the host
  registers what the old per-test host registered for the other tests: the base factory's registry, read from the registration in place
  (`RegisteredDefault.Of`). The registry is scoped in production (`Program.cs:67`) and every consumer is scoped, so the override is registered
  scoped and read per request. Each test that sets it asserts the swap took effect through the container the save lands in or the refusal
  code (`SecureMatterContainer`, `container_ancestor_stale`, `container_ancestor_ambiguous`): none of those results is possible without it.

### OfficeEntitySearchHost
Strict `Slot<IImpersonatedCommunicationQuery>` and `Slot<ICallerSystemUserResolver>` (proxies registered once; both interfaces public). The
strict app-only `DataverseWebApiClient` double is a constant of the host, built once. The paging test, which built three hosts, now makes
three requests on one host; `ClientFor` re-states both slots per request. No cache is involved in the search path.

### OfficeMatterTypeLookupHost
Optional override of `DataverseWebApiClient` (`Slot<DataverseWebApiClient>`; unset = the registered default, `RegisteredDefault.Of`). Not a
strict slot, because `Get_OfficeMatterTypes_WhenUnauthenticated_Returns401` and `Get_Entities_IsStillTheSearchRoute_NotAReferenceList`
left the client at its default on the old host, and the second one resolves `OfficeSearchService` (which needs the client) so a strict slot
would fail it. The production client is a singleton (`SpeAdminModule.cs:76`); its only consumer on these routes is the scoped
`OfficeSearchService`, so the override is registered scoped and read per request (the default is therefore built per scope when unset; it is
never called in the two tests that leave it unset).

### Shared helper
`RegisteredDefault.Of<T>` (internal static, bottom of `OfficeSaveNoTargetContainerContractTests.cs`) reads the last registration of a
service. `OfficeVersionSaveOptionalSwapsHost` keeps a private copy of the same lines; that is a shared fixture file this task may not edit
(escalation), so folding the copies into one helper in `TestInfrastructure/SharedHost/` is tracked as #4138 (review F3). CLAUDE.md section 11: not another forwarder; the
override is registered as a factory, no `DispatchProxy`.

## 2. Deviations from the POML and the brief

1. `NoTargetSaveFactory` moved from a private nested class to a top-level public class (same file, same name), so it can be the class fixture.
   Its constructor arguments (`caller`, `arrangeTarget`, `securableRoots`) became the arguments of `Fixture.UseCaller(...)`.
2. The two optional overrides above (securable registry; `DataverseWebApiClient`) are owner-approved only where the old per-test host left the
   service at its default (decisions.md 2026-12-10); that holds for both (see section 1). Asked for confirmation in the PR as the procedure requires.
3. The negative-assertion tests (`Get_AnUnofferedList_Returns404_AndReadsNothing`, three rows) set the Dataverse client override but assert
   `Times.Never` plus a 404, which cannot by itself show the swap took effect. The same setter is shown to take effect by the four other
   tests that set it (`Times.Once` and the rows returned), and seed S5 below makes the unoffered rows fail with the swap in place, before and
   after, so the 404 / `Times.Never` assertions are not vacuous.
4. In the shape of the test bodies, `using var scopedFactory = ... WithWebHostBuilder` / `BuildHost` became `var client = ClientFor(...)` /
   `ClientWith(...)`: arrange only; no assertion line changed except `factory.X` to `Fixture.X`.
5. Attribution trailer is `Claude Opus 5.5`, as the brief gave it.
6. Nothing to remove from `tests/.reliability-registry.json` (no entry for any of the three classes).

## 3. Before / after (one run of the three classes together, 2026-12-11, shared machine)

| Class | Tests before / after | Names identical | Hosts before / after | Test-seconds before / after |
|---|---|---|---|---|
| OfficeSaveNoTargetContainerContractTests | 16 / 16 | yes | 16 / 1 | 83.58 / 6.10 |
| OfficeEntitySearchAuthorizationContractTests | 11 / 11 | yes | 14 / 1 | 70.22 / 5.87 |
| OfficeMatterTypeLookupContractTests | 8 / 8 | yes | 7 / 1 | 30.48 / 5.70 |
| Total | 35 / 35 | yes | 37 / 3 | 184.28 / 17.67 |

Wall (TRX `Times` start to finish, the three classes together): 93.8 s before, 18.0 s after. Ledger: `SPRK_TEST_HOST_LEDGER`, counted with
the `start` lines of kind `bff` per class. Names compared as lists (`diff` of class + test name over the two TRX files: empty). The api-office
shard has about 2,936 CI test-seconds; these classes were 184 of them.

## 4. Leak check (`Invoke-TestLeakCheck.ps1 -Class <FQN> -NoBuild`, one run per class)

| Class | Compared | Passed in all three | Different | Verdict |
|---|---|---|---|---|
| OfficeSaveNoTargetContainerContractTests | 16 | 16 | 0 | IDENTICAL |
| OfficeEntitySearchAuthorizationContractTests | 11 | 11 | 0 | IDENTICAL |
| OfficeMatterTypeLookupContractTests | 8 | 8 | 0 | IDENTICAL |

No test fails in all three runs; no LFS `.docx` corpus test is in these classes.

## 5. Must-fire seeds (FR-09)

Applied in a throwaway worktree at the base commit (`git worktree add --detach`; removed with `Remove-WorktreeSafe.ps1`); each seed once with
the unconverted test files, once with the three converted files copied over them. Only the three classes run. Never committed or pushed;
the repository holds no seed patch (they are described here only). `git status --short src` is empty on the branch.

| Seed | Patch (one line) | Failing before | Failing after |
|---|---|---|---|
| S1 | `OfficeService.cs` (no-target branch): ignore the acting user's business-unit container decision, so the save always lands in the tenant default | `...NoTargetContainerContractTests.PostOfficeSave_WithNoTargetEntity_AndAResolvableCaller_LandsInThatCallersBusinessUnitContainer` | same one |
| S2 | `RecordContainerResolver.cs:1617`: a stale child is refused but never enqueued for re-stamping (skipped write) | `PostOfficeSave_TargetingATodoFiledUnderAReportCard_WithNoCopyOfItsMatter_IsRefusedAsStale_AndUploadsNothing`, `PostOfficeSave_TodoUnderACommunication_WhoseCopyIsStale_IsRefused_UploadsNothing_AndIsEnqueued` | same two |
| S3 | `OfficeEndpoints.cs:1410`: entity search answers an unresolvable caller 401 instead of 403 (wrong status) | `OfficeEntitySearchAuthorizationContractTests.SearchEntities_WhenCallerHasNoDataverseSystemUser_Returns403_AndQueriesNothing` | same one |
| S4 | `OfficeSearchService.cs:539`: reference lists read every row (drop `statecode eq 0`) | `OfficeMatterTypeLookupContractTests`: `Get_OfficeMatterTypes_ReturnsActiveRows_OrderedByName_NoQueryRequired`, `Get_ReferenceList_ReadsItsOwnTable_ActiveRowsOnly` (practice-areas, project-types) | same three |
| S5 | `OfficeSearchService.TryGetReferenceList`: the route offers any table the caller names | `Get_AnUnofferedList_Returns404_AndReadsNothing` (contacts, sprk_matters, systemusers) | same three |

Each seed fails only its target class, before and after, with identical lists.

## 6. Keeps its own host

None. No converted test asserts on start-up and none keeps a second host for want of another factory's shared mode.

## 7. Ratchet entries removed (`WithWebHostBuilderRatchetTests.cs`)

Reason, citation and row removed (blank separator lines kept):
- `OfficeEntitySearchAuthorizationContractTests.cs` (1, "024")
- `OfficeMatterTypeLookupContractTests.cs` (2, "024")

`OfficeSaveNoTargetContainerContractTests.cs` had no entry. The three files now contain no `WithWebHostBuilder`.

## 8. Host budget

Proposal for task 029: `notes/host-budget/024.md` (three rows, 1 host each: delete the rows).

## 9. Runs

- The three classes, before and after: counts above (35 passed each time).
- Api.Office namespace (`FullyQualifiedName~Sprk.Bff.Api.Tests.Api.Office.`), after: **Passed 673, failed 0, skipped 7** (the 7 are the pre-existing
  `[Skip]`s in `OfficeEndpointsContractTests`). `NoTargetSaveFactory` had no consumer outside its file, and the other two classes used the
  unchanged base factory, so no further consumer folder was run.
- `dotnet test tests/Spaarke.ArchTests/`: **Passed 3409, failed 0** (includes the `WithWebHostBuilder` ratchet with the two entries removed, the derivation guard and the process-local guard).
- `dotnet format whitespace . --folder --verify-no-changes --include <the 4 changed .cs files>`: exit 0.

## 10. Noted, not done

- `OfficeVersionSaveOptionalSwapsHost.Registered<T>` duplicates `RegisteredDefault.Of<T>` (section 1).
- No new `Stopwatch`, `DateTime.UtcNow`, `Task.Delay`, fixed port, named mutex/semaphore/event, memory-mapped file or fixed temp path. The
  moved code keeps its existing `DateTimeOffset.UtcNow` in the SPE upload double and the stub token credential (as before).

## Review (opus adversarial, 2026-12-11)

- **F3 (owner approved the exception 2026-12-11, notes/decisions.md):** `Get_AnUnofferedList_Returns404_AndReadsNothing` (3 rows) sets the optional
  `DataverseWebApiClient` override but asserts only a 404 and `Times.Never`, so it does not itself prove the swap (decisions.md
  2026-12-10). No real-path defect: the sibling tests on the same host and slot prove the swap with `Times.Once`, seed S5 shows the 404
  is live (all three rows fail before and after), and the pre-conversion test had the same property. If the owner declines: a strict
  slot whose unset registration is a stub client that throws `SlotNotSetException` on `QueryAsync`.
- **F3 (fixed):** the `Registered<T>` copies (OptionalSwapsHost, 022, 024, 025) had no tracked owner. Now #4138, also recorded in
  `notes/defer-issues.md` on the 023 branch.
- **K1:** `RegisteredDefault.Of<T>` sits in a contract test file that another class compiles against. Covered by #4138.
- **K2:** the scoped override disposes the test's double after each request; no current test needs it to live longer.
