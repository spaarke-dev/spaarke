# Task 034 notes — Integration.DataMutation record ownership and person stamps

Branch `claude/ths-p3-034` (base `628bba5e97`, Phases 1 and 2, task 030 and the #2460 guard merged). Rigor FULL (tests/**). Worktree
`C:\code_files\spaarke-worktrees\ths-p3-034`; throwaway worktrees `ths-p3-034-base` (the base commit: before numbers and before seeds) and
`ths-p3-034-after` (the conversion commit: after seeds), both detached, removed with `Remove-WorktreeSafe.ps1`. No seed was committed.
`git diff 628bba5e97 HEAD -- src` is empty. No test, name, `[Theory]` row or attribute was added, removed or changed; only arrange code and fixtures.

## 1. Fixture design per class

| Class | Fixture (class fixture) | Hosts before | Hosts after |
|---|---|---|---|
| `OfficeRecordOwnershipTests` | `OfficeVersionSaveSharedHost` (8 save tests) and `TodoRegardingSharedHost` (7 To Do tests) | 15 | 2 |
| `TodoOwnershipParityTests` | `TodoRegardingSharedHost` | 5 | 1 |
| `RecordCreatorPersonStampTests` | `OfficeQuickCreateSharedHost` | 4 | 1 |
| `OfficeVersionSavePersonWiringTests` | `OfficeVersionSaveCallerResolverHost` (new, in the same file) | 2 | 1 |
| `RouteCallBudgetTests` | `CommunicationRecordAuthorizationHost` (unchanged, not a shared host) | 2 | 1 |

All four ownership/person classes derive from `SharedHostTest<TFixture>` (FR-11) and take the factory's shared mode that Phases 1 and 2 built;
the per-test constructors of those factories were not touched, and no factory file was edited.

- **OfficeRecordOwnershipTests.** Two fixtures, as `OfficeInvoiceTargetRefusalContractTests` (task 021): the class derives from
  `SharedHostTest<OfficeVersionSaveSharedHost>`, takes `TodoRegardingSharedHost` as a second class fixture, begins its test in the constructor (ending
  the first fixture's test again if that throws) and ends it in `OnTestEnd`. The version-save tests call `Fixture.UseNewWorld()` where they built
  `new OfficeVersionSaveWorld()`; the To Do tests use the second fixture, which resets its record-creation host, capture, carrier tables,
  `CallerResolver`/`Identity` mocks (defaults re-applied), logs, ownership double and caches before every test. `factory.Ownership` is the
  per-test double in both.
- **TodoOwnershipParityTests.** The five rows of the Office theory share `TodoRegardingSharedHost`. The other six tests build no host.
- **RecordCreatorPersonStampTests.** The four rows share `OfficeQuickCreateSharedHost`; `ArrangeResolvedCaller`/`CaptureCreate` take the fixture as
  they took the per-test factory (their mocks are reset and re-defaulted by the fixture).
- **OfficeVersionSavePersonWiringTests.** `SaveAVersionAsync` swapped `ICallerSystemUserResolver` with `WithWebHostBuilder` per call. A new fixture,
  `OfficeVersionSaveCallerResolverHost` (derived from `OfficeVersionSaveTestWebAppFactory`, beside the class, like `OfficeVersionSaveNarrowingHost`),
  registers the resolver once as a strict `Slot<ICallerSystemUserResolver>` proxy; each test states the caller. It is a strict slot, not an
  optional one: the old host swapped it in both tests, so no default is read and no swap-proof rule applies. Component justification (CLAUDE.md §11):
  existing = `OfficeVersionSaveNarrowingHost` / `OptionalSwapsHost` (neither has this seam; `OptionalSwapsHost` is sealed); extension = a slot
  there would be a change to a shared fixture file (escalation) and an optional slot would change the old semantics; cost of doing nothing =
  the class keeps a `WithWebHostBuilder` host per test.
- **RouteCallBudgetTests.** See §3.

## 2. Deviations from the POML

1. **OfficeRecordOwnershipTests ends with two hosts, not one.** The class drives two factories whose boundary doubles differ (the version-save
   world's Dataverse/SPE/queue versus the To Do host's caller Dataverse and field-mapping writer with capture). Merging them would change what
   the tests arrange. Both factories have a shared mode, so this is neither an FR-05 start-up case nor a deferral; same as task 021's invoice
   class. Host-budget proposal: 2.
2. **RouteCallBudgetTests keeps its derived send host** (and drops the fixture's own, 2 -> 1). The POML lists the file to modify and the ratchet
   entry names 034. `CommunicationRecordAuthorizationHost` is sealed, has no shared mode and is used by ~15 other files (not in this task's list),
   so the send test cannot count the route's boundaries without a derived host. The test measures the calls of ONE request on a host that has
   served nothing before it (its class doc says so), which is a statement about the host itself. It is the class's only BFF host, so the class meets FR-04 and needs no FR-05 claim (review K2); a plain
   comment on the test says why. The ratchet entry stays at 1 with the reason "the class's only BFF host (not FR-05, needs no exception)".
3. **`IDataverseService` of the send host is read from the registration in place** (`RegisteredDefault.Of<IDataverseService>(services)`, wrapped
   lazily) instead of from `_host.Services`. The old read built the fixture's host just to take one mock out of it. The wrapped double is the
   same kind of object (the fixture registers a fresh `Mock<IDataverseService>` with the same single setup per host build). The call counts are
   unchanged (all 11 tests pass, and seed S5 fails the send test in both trees).
4. No new files besides these notes and `host-budget/034.md`; the one new type (`OfficeVersionSaveCallerResolverHost`) is in the test file it serves.

## 3. RouteCallBudgetTests detail

| | Before | After |
|---|---|---|
| BFF hosts | 2 (fixture host built by `_host.Services`, plus the derived send host) | 1 (the derived send host) |
| Slim hosts | 1 (attach route) | 1 |
| Call budgets | within baseline | within baseline (unchanged `route-call-budgets.json`) |

The fixture `CommunicationRecordAuthorizationHost` is not edited. Other consumers of it are untouched.

## 4. Rate limiters (lesson from task 033)

None of these classes reaches a host-lifetime rate limiter. The Office routes limit through `OfficeRateLimitFilter`, and the base Office factory
sets `OfficeRateLimitOptions.Enabled = false` and `OfficeRateLimit:Enabled = false`; the only `RequireRateLimiting` on `OfficeEndpoints.cs` is the
anonymous health route, which these tests do not call. Authenticated requests per class on one host: OfficeRecordOwnershipTests 8 (save host) +
7 (To Do host), TodoOwnershipParityTests 5, RecordCreatorPersonStampTests 4, OfficeVersionSavePersonWiringTests 2, RouteCallBudgetTests 1 (send). A
single old per-test host saw 1 each; nothing is near a limit, and no test takes longer than its siblings.

## 5. Numbers

43 tests in the five classes before and after; names identical (per class, sorted name lists compared). Before run on the base commit (alone on
my side of the machine), after run on the conversion commit; the machine is shared, so seconds are indicative.

| Class | Tests before / after | Names identical | BFF hosts before / after | Test-seconds before / after |
|---|---|---|---|---|
| OfficeRecordOwnershipTests | 15 / 15 | yes | 15 / 2 | 59.2 / 13.0 |
| TodoOwnershipParityTests | 11 / 11 | yes | 5 / 1 | 26.2 / 10.8 |
| RecordCreatorPersonStampTests | 4 / 4 | yes | 4 / 1 | 16.3 / 4.5 |
| OfficeVersionSavePersonWiringTests | 2 / 2 | yes | 2 / 1 | 7.5 / 4.4 |
| RouteCallBudgetTests | 11 / 11 | yes | 2 / 1 | 5.9 / 4.3 |
| **Total** | **43 / 43** | | **28 / 6** | **115.0 / 37.1** |

Wall (the five classes together, `dotnet test --no-build`, TRX `Times`): before 66.0 s, after 19.6 s (an earlier after run, during other jobs of
mine, took 26.3 s). Ledger: `SPRK_TEST_HOST_LEDGER`, counted with the `Compare-TestHostBudget.ps1` rule (`bff` host starts charged to the class
named on the stop line); before 28 bff + 1 slim, after 6 bff + 1 slim.

## 6. Leak check

`Invoke-TestLeakCheck.ps1 -Class <the five FQNs> -NoBuild` on the conversion commit: 43 results in 29 methods; normal, reversed
(`SPRK_TEST_ORDER=reverse`) and each test alone: **VERDICT: IDENTICAL**, 43 passed in all three, 0 failed in all three, 0 different. No
Git LFS corpus test is in these classes.

## 7. Must-fire seeds (FR-09)

Five seeds, each a one-line patch to `src/**`, applied once in `ths-p3-034-base` (unconverted tests) and once in `ths-p3-034-after` (the
conversion commit), running the five classes. Not committed; described here.

| Seed | Patch (file) | Failing before | Failing after | Identical |
|---|---|---|---|---|
| S1 | `Services/Office/OfficeService.cs` `CompleteVersionSave`: `modifiedByPersonId: callerSystemUserId` -> `null` (version save stops carrying the person) | 1 | 1 | yes |
| S2 | `Services/Office/OfficeService.cs` `SaveOwnerRefusalMessage`: remove the `CommunicationFilingUnresolved` arm (the email-unreadable reason falls back to the business-unit/record message) | 2 | 2 | yes |
| S3 | `Services/RecordCreation/RecordCreationService.cs` `OwnedCreateFields`: remove `owner.StampCreatorOn(creator, table)` (no creator person on an owned create) | 5 | 5 | yes |
| S4 | `Services/Dataverse/RecordOwnershipResolver.cs` `InPrimaryOrder`: a `sprk_todo`'s document carrier is ordered before its record regarding | 3 | 3 | yes |
| S5 | `Services/Communication/ThreadResolver.cs` `CreateThreadAsync`: read the regarding anchor twice (one extra Dataverse call on the send route) | 1 | 1 | yes |

Failing lists (identical before and after, by name):

- S1: `OfficeVersionSavePersonWiringTests.AVersionSave_ByAResolvedPerson_CarriesThemToTheVersionMetadataWrite`.
- S2: `OfficeRecordOwnershipTests` theory `#2471 follow-up: OFFICE_022 for an email whose filing cannot be read says so...` rows `filedToARecord: False` and `True`.
- S3: `RecordCreatorPersonStampTests.OfficeQuickCreate_RecordsTheCallerAsTheCreatorPerson` (matter, project), `...OfficeQuickCreate_AMappingRuleCannotChooseTheCreatorPerson` (matter, project), `OfficeRecordOwnershipTests.CreateTodo_WithARecordAndADocument_IsOwnedByTheRecordsTeam_NotTheDocuments`.
- S4: `TodoOwnershipParityTests` theory `194b F1-a parity (Office)...` rows (Matter, document true, email true) and (Project, document true, email false), and `OfficeRecordOwnershipTests.CreateTodo_WithARecordAndADocument_IsOwnedByTheRecordsTeam_NotTheDocuments`.
- S5: `RouteCallBudgetTests.CommunicationSend_AnEmailFiledToAMatter_StaysWithinItsCallBudget`.

A first S5 (a second `QuerySystemUserByAzureAdOidAsync` in `CommunicationService` at line ~1259) did not fail on the base commit: that call is in a
different send path than the budgeted route. It was discarded and replaced by the seed above, which fails before and after. No seed was adjusted to make the lists match.

## 8. Keeps-own-host

- `RouteCallBudgetTests.CommunicationSend_AnEmailFiledToAMatter_StaysWithinItsCallBudget`: a budget is the calls of ONE request on a cold host.
  It is the class's only BFF host, so this is not an FR-05 keeps-own-host row (review K2); a plain comment on the test says why.

No deferral: every factory these classes use has a shared mode or (the communication host) needs none for the one test.

## 9. Ratchet and registry

- `WithWebHostBuilderRatchetTests`: removed the entry for `DocumentModifierPersonToleranceTests.cs` (comment lines and row, blank line kept);
  reworded the entry for `RouteCallBudgetTests.cs` (count stays 1, reason now "the class's only BFF host (not FR-05, needs no exception)"). No other entry changed.
- `tests/.reliability-registry.json`: no entry names these classes; none added.
- `host-budget.json` not edited; see `host-budget/034.md`.

## 10. Runs

- Build: `dotnet build tests/unit/Sprk.Bff.Api.Tests/` 0 warnings, 0 errors.
- The five classes: 43 passed / 0 failed, before and after.
- Folder run (`Integration.DataMutation.RecordOwnership.`, `.CreatorPerson.`, `.DocumentModifiedByPerson.`, `.RouteBudgets.`): 3001 passed, 0 failed.
  No factory file was edited, so there are no other consumers to run; the Office/To Do/quick-create factories' own classes were last run by their tasks.
- `dotnet test tests/Spaarke.ArchTests/`: 3396 passed, 0 failed (includes the ratchet, `SharedHostProcessLocalGuardTests` and the derivation guard).
- `dotnet format whitespace . --folder --verify-no-changes --include <the six changed .cs files>`: clean.
- Git LFS `.docx` corpus tests: none in these classes' runs.
- #2460 guard: no test in these classes failed because of it.

## 11. Other things noticed (not changed)

- `CommunicationRecordAuthorizationHost` has no shared mode and ~15 consumers; any class that derives hosts from it with `WithWebHostBuilder`
  keeps a host per test until a task owns that file. Not in this task's list.
