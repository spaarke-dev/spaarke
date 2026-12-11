# Task 025 notes — Api.Office authorization, communications, generate-profile, hermeticity

Branch `claude/ths-p2-025` (base `75b7978ab2`, Phase 1 and its close-out #4104 merged). Rigor FULL (tests/**). Nothing under `src/**` changed
(`git diff --stat origin/master HEAD -- src` is empty). The Office base factory file `OfficeEndpointsContractTests.cs` (task 023) and
`OfficeQuickCreateContractTests.cs` (task 020) are untouched; the four test files below are the only code files changed.

## 1. Fixture design (per class)

| Class | Fixture | What the fixture resets before each test (`SharedHostTest` -> `BeginTest()`) | Per-test state the test sets |
|---|---|---|---|
| `OfficeEndpointAuthorizationContractTests` (8 tests) | new `OfficeJobOwnershipSharedHost : OfficeJobOwnershipTestWebAppFactory, ISharedHostFixture` | base shared mode (`EnableSharedHost`: ownership double, distributed cache, memory cache); `OfficeServiceMock.Reset()`; the `IOfficeService` override slot unset | the five job-ownership tests call `Fixture.UseOfficeServiceMock()` and set up the mock; the three others (two unauthenticated, retired job id) run on the host's own `IOfficeService` |
| `CommunicationsEndpointsContractTests` (9) | new `OfficeCommunicationsSharedHost : OfficeCommunicationsTestWebAppFactory, ISharedHostFixture` | `EntityServiceMock.Reset()`; `UserClientMock.Reset()` + the empty-page default programmed again (what the constructor does); `Rung.Reset()`; `IDistributedCache` (new `ResettableDistributedCache`, as the base Office factory) and `IMemoryCache` cleared | tests program `SetupUserQuery(..)` / mocks as before; the three unauthenticated tests send `X-Test-Unauthenticated` on their own client |
| `OfficeGenerateProfileContractTests` (9) | new `OfficeGenerateProfileSharedHost : OfficeGenerateProfileTestWebAppFactory, ISharedHostFixture` | base shared mode + the factory's existing `Reset()` (grants, queued jobs, refusal, `OnSubmit`, recorded facade calls) | grants/refusal as before; the facade-unavailable test keeps its own host (below) |
| `OfficeTestHostHermeticityTests` (3) | unchanged (`IClassFixture<OfficeTestWebAppFactory>`) | | comment only, see §4 |

All three shared fixtures are derived, sealed classes with one public constructor (xUnit needs that); the base factories keep their public
per-test constructors and do **not** implement `ISharedHostFixture`, so their other consumers need no change and the derivation guard does not
apply to them (`CommunicationsDelegatedAuthFailureContractTests` still takes `OfficeCommunicationsTestWebAppFactory` as a plain class fixture;
`OfficeGenerateProfilePendingContractTests` / `OfficeGenerateProfileJobRowContractTests` still derive from `OfficeGenerateProfileTestWebAppFactory`
and call its `Reset()` themselves; `OfficeEndpointsContractTests` still builds `OfficeJobOwnershipTestWebAppFactory` per test).

### Optional override slot: `IOfficeService` (owner-approved shape, conversion-procedure §2)

Only where the old per-test host left the service at its default: the unauthenticated and retired-job tests ran on the plain
`OfficeTestWebAppFactory`, whose `IOfficeService` is the real one; the five ownership tests ran on `OfficeJobOwnershipTestWebAppFactory`, which
always replaced it with a Loose mock. In shared mode the host registers `IOfficeService` once as
`sp => _officeService.IsSet ? _officeService.Current : registered(sp)`, where `registered` is built from the registered descriptor in place
(`Registered<IOfficeService>(services)`, never a hard-coded double). Every test that takes the mock asserts a status only the mock can produce
(403, 200, 403 for no recorded owner). In per-test mode the slot is a standalone `Slot<IOfficeService>` set to the mock in the constructor, so
that mode is unchanged.

**Deviation from "reuse the existing mechanism":** `OfficeVersionSaveOptionalSwapsHost.Registered<T>` is private in a Phase 1 shared fixture file
(changing it is an escalation), so `Registered<T>` is copied (15 lines) into `OfficeJobOwnershipTestWebAppFactory`. Both can fold into one helper
when the base factory file is next edited (see §7).

### The facade-unavailable test (`Post_GenerateProfile_WhenTheAiFacadeIsUnavailable_Returns503_NeverA202`) keeps its own host

The subject is a host with `IDocumentProfileAi` **unregistered** (the AI-gate-off deployment shape; `AnalysisServicesModule.cs` registers it only
inside the gate). The shared host registers it, so a switch that makes the registration resolve to `null` is a different DI shape: if
`OfficeProfileQueue`'s optional `IDocumentProfileAi? profiling = null` parameter became required, the real AI-off deployment would answer 500, but a
shared-host test would still pass. The first conversion did that (review finding F1); it is reverted. The test builds
`OfficeGenerateProfileFacadeUnavailableTestWebAppFactory` (restored unchanged from origin/master) as before, with a `// Keeps its own host:` comment.
`OfficeGenerateProfileTestWebAppFactory` registers `ProfileAi.Object` as it did on origin/master; there is no `MakeFacadeUnavailable`.
Seed S4 (below) fires this test identically before and after.

### Communications: header-driven identity

The three unauthenticated tests built a second, deny-all host (`CreateAnonymous()`, `DenyAllAuthHandler`). `AllowAllAuthHandler` now returns
`AuthenticateResult.NoResult()` for a request carrying `X-Test-Unauthenticated` (the signal `TestAuthHandler` gives the other Office fixtures), which
reaches the same 401 through `RequireAuthorization()` and the handler's default challenge. `CreateAnonymous()`, the private constructor and
`DenyAllAuthHandler` had no other user (grep over `tests/` and `src/`) and were removed.

## 2. Deviations from the POML and the brief

1. `OfficeCommunicationsTestWebAppFactory.CreateAnonymous()` and `DenyAllAuthHandler` deleted (dead after the conversion; no other references). `OfficeGenerateProfileFacadeUnavailableTestWebAppFactory` is **kept** (review F1: the original deviation 2, deleting it and moving its test onto the shared host, is reverted).
2. `OfficeCommunicationsTestWebAppFactory` is no longer `sealed` (its shared mode is a derived fixture).
3. `Registered<T>` copied, see above.
4. **No ratchet entry removed.** None of the four files calls `WithWebHostBuilder` (they used per-test `new Factory()`), so `WithWebHostBuilderRatchetTests.cs` has no entry for them and was not edited. `host-budget.json` untouched; rows proposed in `host-budget/025.md`.
5. **No reliability-registry entry** names any of these classes (grep), so none was removed and none added.
6. No PR, no TASK-INDEX/POML status change, no shared-note lines: left to the main session per the brief. Pester not needed.
7. The shared-note "starting" line was not added (the brief reserves the shared note's PR/merge lines for the main session).

## 3. Evidence

### Numbers (TRX + ledger, same machine, shared with two other conversion agents; one `dotnet test --no-build` over the four classes each time)

Before = base `75b7978ab2` tests, after = branch `claude/ths-p2-025` at `6b6ebbf4f9` (docs commit after it changes no code).

| Class | Tests before / after | Names identical | Hosts before / after | Test-seconds before / after |
|---|---|---|---|---|
| OfficeEndpointAuthorizationContractTests | 8 / 8 | yes | 6 / 1 | 27.3 / 5.9 |
| CommunicationsEndpointsContractTests | 9 / 9 | yes | 4 / 1 (3 / 0 charged to the class by `Compare-TestHostBudget.ps1`; the class fixture's host is unattributed) | 18.2 / 6.0 |
| OfficeGenerateProfileContractTests | 9 / 9 | yes | 2 / 2 (one keeps its own host, §4) | 11.1 / 15.7 (re-measured alone after F1, two hosts, shared machine) |
| OfficeTestHostHermeticityTests | 3 / 3 | yes | 2 / 2 (one keeps its own host, §4) | 6.8 / 6.0 |
| **Total** | 29 / 29 | yes (`diff` of the sorted FQN lists is empty) | 14 / 6 | 63.4 / 33.6 (with the 15.7 above) |

Wall (the four classes in one run): 41.1 s -> 19.8 s. All 29 pass before and after; none needs the LFS corpus.
Raw files: scratchpad `ev/before.trx`, `ev/after.trx`, `ev/before.ledger.tsv`, `ev/after.ledger.tsv` (not in the repo).

### Leak check (`scripts/quality/Invoke-TestLeakCheck.ps1 -Class <FQN> -NoBuild`, one run per class)

| Class | Compared | Passed in all three | Failed in all three | DIFFERENT | Verdict |
|---|---|---|---|---|---|
| OfficeEndpointAuthorizationContractTests | 8 (6 methods) | 8 | 0 | 0 | IDENTICAL |
| CommunicationsEndpointsContractTests | 9 | 9 | 0 | 0 | IDENTICAL |
| OfficeGenerateProfileContractTests | 9 | 9 | 0 | 0 | IDENTICAL |

`OfficeTestHostHermeticityTests` is not converted (comment only), so it was not leak-checked. No LFS-corpus exclusions.

**Limit (stated, as the pilot's K4):** the leak check proves no test depends on another, but not that every reset is needed. In Communications every
test discriminates its Dataverse programming by its own message/communication id, so removing the `UserClientMock`/`EntityServiceMock` reset would
probably not fail a test; those resets are correct by reading (they restore exactly what the old per-test constructor gave each host). The override
slot is the case worth proving, because the retired-job test would also pass on the mock (it answers `null`, so the filter answers 404): seed S5
fires only if that test really reaches the real `IOfficeService`, in both test orders the leak check runs.

### Must-fire seeds (FR-09; procedure §4)

Each seed was applied to `src/**` in a throwaway detached worktree (`ths-p2-025-seeds`): once on the base commit with the base tests, once on the
conversion commit, over the four classes. Seed patches are not committed or pushed; `git status --short src` was empty after every run.

| Seed | Patch (never committed) | Targets | Failing before | Failing after | Lists equal |
|---|---|---|---|---|---|
| S1 | `JobOwnershipFilter.cs` ~l.186: `ownershipProven = ownerWasRecorded && Equals(..)` -> `!ownerWasRecorded \|\| Equals(..)` (the task 067 fail-open reintroduced) | OfficeEndpointAuthorizationContractTests | 3 | 3 | yes |
| S2 | `SuggestionCandidateAccess.EvaluateForCallerAsync`: the `continue` after `removedIds.Add(target.Id)` removed, so a candidate the caller cannot read stays in the engine decision (task 161) | CommunicationsEndpointsContractTests | 1 | 1 | yes |
| S3 | `CommunicationsEndpoints.GetLinkedTodosAsync`: `Statuscode = ReadInt(entity, "statuscode")` -> `"statecode"` (wrong column in the projection) | CommunicationsEndpointsContractTests | 1 | 1 | yes |
| S4 | `OfficeProfileQueue.QueueAsync`: `if (_profiling is null)` -> `if (_profiling is null && documentId == Guid.Empty)` (the facade-unavailable guard reverted) | OfficeGenerateProfileContractTests | 1 | 1 | yes |
| S5 | `OfficeJobStatusService.GetAsync`: `if (row is null)` -> `if (row is null && jobId == Guid.Empty)` (plus `#pragma warning disable CS8604` at the top of the file so it compiles): a missing job row is no longer answered "not found" | OfficeEndpointAuthorizationContractTests | 1 | 1 | yes |

**S1** failing tests (before = after): `OfficeEndpointAuthorizationContractTests.Get_OfficeJobStatus_WhenJobRecordsNoOwner_IsRefused` rows `(unownedValue: null)`, `(unownedValue: "")`, `(unownedValue: "   ")`.

**S2** failing tests (before = after): `CommunicationsEndpointsContractTests.GetSuggestions_ACandidateTheCallerCannotRead_IsAbsentEverywhere_ReadableOnesKeepNamesAndFiling`.

**S3** failing tests (before = after): `CommunicationsEndpointsContractTests.GetLinkedTodos_WithAuthAndThreeMatches_Returns200WithTodos`.

**S4** failing tests (before = after): `OfficeGenerateProfileContractTests.Post_GenerateProfile_WhenTheAiFacadeIsUnavailable_Returns503_NeverA202`.

**S5** failing tests (before = after): `OfficeEndpointAuthorizationContractTests.Get_OfficeJobStatus_ForRetiredTestJobId_IsNotServedFabricatedStatus` (a missing job row now fails with a 500 instead of the 404 the test asserts).

Seeds tried and dropped (not counted): removing `.RequireAuthorization()` from the communications group failed nothing before or after (a fallback
authorization policy still answers 401), and the first S5 variants did not compile (CS8604 / CS1717); the working S5 is the one above. Each seed fires
only its target class, before and after. `OfficeTestHostHermeticityTests` has no `src/**` seed: it asserts what the *test fixtures* bind.

## 4. Keeps its own host

| Test | Reason |
|---|---|
| `OfficeGenerateProfileContractTests.Post_GenerateProfile_WhenTheAiFacadeIsUnavailable_Returns503_NeverA202` | `// Keeps its own host:` the subject is a host with `IDocumentProfileAi` unregistered (the AI-gate-off deployment shape); a shared host that registers the facade cannot produce it (review F1). |
| `OfficeTestHostHermeticityTests.OfficeVersionSaveTestWebAppFactory_InheritsTheFakeGraphClientFactory` | `// Keeps its own host:` the assertion is about what the host of `OfficeVersionSaveTestWebAppFactory` itself binds (a different factory from the class fixture's), so that host is the subject of the test, not a means to it (FR-05). The class's other two tests share the class fixture's one host, as before. |

Neither is a deferral: no host is kept because another factory lacks a shared mode.

## 5. Ratchet entries removed

None (see §2.4): `WithWebHostBuilderRatchetTests.cs` has no entry for these four files.

## 6. Runs

- Before/after classes, leak check, seeds: §3.
- `dotnet test tests/unit/Sprk.Bff.Api.Tests/ --no-build --filter "FullyQualifiedName~Sprk.Bff.Api.Tests.Api.Office."` (the whole namespace, which holds every consumer of the three changed factories): 673 passed, 7 skipped (the existing `[Fact(Skip = ...)]` tests of `OfficeEndpointsContractTests`), 0 failed, 13 min 8 s..
- `dotnet test tests/Spaarke.ArchTests/` (full): 3409 passed, 0 failed (includes `SharedHostProcessLocalGuardTests`, `SharedHostDerivationGuardTests`, `WithWebHostBuilderRatchetTests`).
- `dotnet format whitespace . --folder --verify-no-changes --include <the four files>`: exit 0.
- Type-check: `dotnet build tests/unit/Sprk.Bff.Api.Tests/` 0 warnings, 0 errors (build with the final test code).

## 7. For task 023's deferral (the two `new OfficeJobOwnershipTestWebAppFactory()` sites in `OfficeEndpointsContractTests.cs`)

`OfficeJobOwnershipSharedHost` is a class fixture whose host serves the registered `IOfficeService` until a test calls `UseOfficeServiceMock()`
(which returns the `Mock<IOfficeService>` to set up); the next test starts without it. Two ways for the follow-up, neither needs a change in this task:

1. Only if the class's other tests can run on a plain `OfficeTestWebAppFactory`-based shared host: take `OfficeJobOwnershipSharedHost` as the class
   fixture and replace `using var factory = new OfficeJobOwnershipTestWebAppFactory()` with `var officeService = Fixture.UseOfficeServiceMock()` (the
   change this task made in `OfficeEndpointAuthorizationContractTests`). In #4135 the class's tests take the version-save world
   (`OfficeVersionSaveSharedHost`), so this does not fit as it stands.
2. For a class on `OfficeVersionSaveSharedHost`: add the same override to a fixture derived from `OfficeVersionSaveTestWebAppFactory` (or, better,
   lift the `Slot<IOfficeService>` + `Registered<T>` + `UseOfficeServiceMock()` into `OfficeTestWebAppFactory` — task 023's file — so every Office
   shared host has it and `OfficeJobOwnershipTestWebAppFactory` shrinks to the mock). Either is a follow-up of #4133.

A third option (moving the two tests into a class on `OfficeJobOwnershipSharedHost`) renames them and needs the owner's OK; not recommended.

## Review (opus adversarial, 2026-12-11)

- **F1 fixed.** `Post_GenerateProfile_WhenTheAiFacadeIsUnavailable_Returns503_NeverA202` ran on a host with `IDocumentProfileAi` unregistered; the
  conversion moved it to the shared host, which registers the facade and resolved it to `null` (`MakeFacadeUnavailable`). That is a different DI shape (a
  required `profiling` parameter would 500 on the AI-off deployment and still pass). Restored: `OfficeGenerateProfileFacadeUnavailableTestWebAppFactory`
  from origin/master, the test's original arrange (`using var factory = new ...`), `services.AddScoped(_ => ProfileAi.Object)`; `MakeFacadeUnavailable`,
  `_facadeUnavailable` and its `Reset()` line removed. `OfficeGenerateProfileContractTests` is back to 2 hosts (one shared, one kept). Assertions,
  attributes and names unchanged.
- **K2 (known limit):** `Registered<T>` is copied into `OfficeJobOwnershipTestWebAppFactory` (§2.3). Follow-up: lift it into `OfficeTestWebAppFactory`
  with #4133.
- **K1 (known limit):** in shared mode the base `EnableSharedHost` does not reset `EmailFiling`. No test in these classes seeds or reads it. Flagged for
  task 023's follow-up (#4133).
