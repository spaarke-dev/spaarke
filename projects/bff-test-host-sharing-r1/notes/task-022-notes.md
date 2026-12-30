# Task 022 notes — Api.Office To Do factories and contract tests

Branch `claude/ths-p2-022`, base `b5b356aade` (master after Phase 1). Classes: `OfficeTodoRegardingContractTests`,
`OfficeTodoCreateThroughServiceContractTests`, `OfficeTodoSourceAuthorizationContractTests` (45 tests). Factories owned here:
`TodoRegardingTestWebAppFactory`, `TodoSourceAccessTestWebAppFactory`.

## 1. Fixture design

Both factories keep their public per-test constructor (the two `RecordOwnership` classes, task 034's, still build
`new TodoRegardingTestWebAppFactory()` per test). Each gets a `protected` shared-host constructor taking a `SharedHostFixture`, and a sealed
class fixture (`TodoRegardingSharedHost`, `TodoSourceAccessSharedHost`) that xUnit builds through its public constructor. Both classes
implement `ISharedHostFixture`, call the base `EnableSharedHost(...)` (ownership double, distributed cache, memory cache) and register
their own reset with `SharedHost.Register`.

`OfficeTodoRecordCreationHost` (not this task's file, unchanged) is per-test state: a scripted caller Dataverse, a field-mapping mock and the
create capture. A shared host registers it once through `TodoRecordCreationForwarder` (new, in `OfficeTodoRegardingContractTests.cs`): two
`Slot<T>` proxies (`IFieldMappingDataverseService`, `IDataverseUserClient`) that forward to a fresh `OfficeTodoRecordCreationHost` the factory's
reset makes (`UseNew()`); `factory.RecordCreation` returns the current one. Both factories use it. The proxies are never unset (the service asks
for both on every create), like the base factory's ownership forwarder.

| Class | Fixture | Reset before each test |
|---|---|---|
| Regarding, CreateThroughService | `TodoRegardingSharedHost` | new `RecordCreation`; `GenericCreates`, `CarrierRows`, `SourceRows`, `CarrierFaults`, `WalkRows` cleared (the registered doubles read them at call time); `CallerResolver` and `Identity` mocks `Reset()` and the constructor defaults re-applied (`ApplyDoubleDefaults`); `Logs` cleared (`LogCapture.Clear`, added); base: ownership, distributed cache, memory cache; `Probe` and `RecordTypeSearchClient` unset |
| SourceAuthorization | `TodoSourceAccessSharedHost` | grants (`_readable`), `_existingRows`, `Probed`, `PrivilegeQuestions`, `GenericCreates` cleared in place (the probe holds the same collections); `HoldsCreateTodo` back to true, `PrivilegeFault` to none; new `RecordCreation`; base resets |

Per-test `new TodoSourceAccessTestWebAppFactory { HoldsCreateTodo = false }` / `{ PrivilegeFault = ... }` became property sets on the fixture
(both were plain settable properties the probe reads when called).

### Optional override slots (owner-approved 2026-12-10; conversion-procedure §2)

Both are on `TodoRegardingSharedHost` only, unset = what the host registers by default, read from the registered descriptor
(`Registered<T>(services)`, a private copy of `OfficeVersionSaveOptionalSwapsHost.Registered`, which is private in a file this task does not own):

1. `RecordTypeSearchClient` (`Slot<DataverseWebApiClient>`), used by the three `RegardingRecordTypeId` tests of CreateThroughService
   (`Fixture.UseRegardingRecordType(MatterTypeId)`). The old per-test host replaced the `DataverseWebApiClient` singleton only when
   `RegardingRecordTypeId` was set, and left it at the default otherwise. The override is applied at `OfficeSearchService` (scoped; the only
   consumer on the To Do route: the base probe is a stub and hosted services are removed), which is built with the double
   (`ActivatorUtilities.CreateInstance`) when the slot is set and as registered otherwise. Each test that sets it asserts the swap took effect:
   `..._WhenTheRecordTypeResolves_CarriesTheTypedPair` asserts the pair's record type; the two refusal tests assert a 403 that only the typed
   record type can cause (without the swap the create would be 201).
2. `Probe` (`Slot<CallerRecordAccessProbe>`), used only by `CreateThroughService.FilterDenialBodyAsync`. See deviation 1.

## 2. Deviations from the POML / brief

1. **Second factory's host merged into the first.** `FilterDenialBodyAsync` built a `TodoSourceAccessTestWebAppFactory` host in 5 test methods (7 cases) only to
   read the route filter's constant 403 body, which put a second factory's host in the class (23 hosts before). It is now read from the same
   `TodoRegardingSharedHost` through the optional `Probe` override: the helper sets a deny-every-record probe
   (`DenyEveryRecordProbe`, same `GetCallerRightsAsync` seam `GrantTableProbe` uses), posts the same request, asserts the same 403 / `OFFICE_009` /
   `source_record_inaccessible`, and lifts the override in `finally`. The real filter chain answers on both. The override is asserted to have taken
   effect by those assertions (the Regarding host's own probe allows everything). Reviewer: decide whether this is acceptable; the alternative is a
   second host per class (2 hosts, not FR-05; both factories are this task's, so it is not a deferral either).
2. `PostAsync` no longer returns the factory, and the `using (factory)` blocks of three tests are gone (the tuple member existed only so each test could
   dispose its host; disposing a shared fixture would be wrong). The bodies are de-indented; no assertion text changed.
3. New helper types in `OfficeTodoRegardingContractTests.cs` (`TodoRegardingSharedHost`, `TodoRecordCreationForwarder`) and in
   `OfficeTodoSourceAuthorizationContractTests.cs` (`TodoSourceAccessSharedHost`): same files as the factories, no new file.
4. `OfficeTodoRecordCreationHost.cs` was not edited (not in the POML's file list); its per-test state is reached through the forwarder instead.
5. Attribution trailer is `Claude Opus 5.5`, as the brief gave it.
6. No ratchet entry exists for these three files (they never called `WithWebHostBuilder`), so `WithWebHostBuilderRatchetTests.cs` is unchanged;
   no `tests/.reliability-registry.json` entry exists for them either.

## 3. Numbers

One run each of the three classes together, same machine (shared desktop), `dotnet test --no-build`, TRX + `SPRK_TEST_HOST_LEDGER`
(`Compare-TestHostBudget.ps1` rule). Before = `b5b356aade`; after = this branch. Test-seconds = sum of TRX `duration`.

| Class | Tests before / after | Names identical | Hosts before / after | Test-seconds before / after |
|---|---|---|---|---|
| OfficeTodoRegardingContractTests | 15 / 15 | yes | 15 / 1 | 120.8 / 28.3 |
| OfficeTodoCreateThroughServiceContractTests | 17 / 17 | yes | 23 / 1 | 192.7 / 36.1 |
| OfficeTodoSourceAuthorizationContractTests | 13 / 13 | yes | 12 / 1 | 94.9 / 13.0 |
| **Total** | 45 / 45 | `diff` of sorted (class, name, outcome) lists empty | 50 / 3 | 408.4 / 77.4 |

Wall for the three classes in one `dotnet test`: TRX 228.6 s -> 70.7 s; `time` 233 s -> 76 s. All 45 pass before and after; none needs the LFS corpus.

## 4. Leak check (`scripts/quality/Invoke-TestLeakCheck.ps1 -Class <FQN> -NoBuild`, one run per class, on the conversion commit)

| Class | Compared | Passed in all three | Failed in all three | DIFFERENT | Verdict |
|---|---|---|---|---|---|
| OfficeTodoRegardingContractTests | 15 | 15 | 0 | 0 | IDENTICAL |
| OfficeTodoCreateThroughServiceContractTests | 17 | 17 | 0 | 0 | IDENTICAL |
| OfficeTodoSourceAuthorizationContractTests | 13 | 13 | 0 | 0 | IDENTICAL |

No LFS exclusions. Known limit (as in task 010 K4): no test in these classes sets an idempotency header, so the leak check does not prove the
distributed-cache reset; that reset is the base factory's, proven by task 010's PointerCheck class.

## 5. Must-fire seeds (patches not committed)

Each seed was applied in a throwaway worktree (`ths-p2-022-seed`, detached at the base commit, removed with `Remove-WorktreeSafe.ps1`): once with the
unconverted tests, once after copying the three converted test files in; `src/**` restored (`git checkout -- src`) after every run, `git status
--short src` empty each time. Same filter (the three classes) for all eight runs.

**S1** - `TodoSourceAccessFilter.CollectSourceRecords` (~l.314): `communicationId != Guid.Empty` becomes `communicationId == Guid.Empty`, so a
communication id is never gated (a removed source-access check).
Failing before = after (2 of 45), both in `OfficeTodoSourceAuthorizationContractTests`:
- `Post_Todo_ProbesAllFourCallerSuppliedIds_NotASubset`
- `Post_Todo_WhenCallerCannotReadTheCommunicationCarrier_IsRefused_AndCreatesNoRow`

**S2** - `OfficeService.CreateTodoAsync` (~l.4099): `payload["sprk_regardingrecordurl"] =` becomes `_ =` (a skipped write).
Failing before = after (1 of 45), in `OfficeTodoRegardingContractTests`:
- `Post_OfficeCreateTodo_WithARecordRegarding_WritesTheRecordUrlBesideTheIdAndName`

**S3** - `TodoSourceAccessFilter.InvokeAsync` (~l.240): the catch of the Create-privilege check sets `holdsCreate = true` instead of `false` (a reverted
fail-closed guard, uac-r2 task 166).
Failing before = after (1 of 45), in `OfficeTodoSourceAuthorizationContractTests`:
- `Post_Todo_WhenThePrivilegeCheckThrows_FailsClosed_AndCreatesNoRow`

**S4** - `OfficeService.CreateTodoAsync` (~l.4136): `payload[forPerson.Column] = LookupValue(forPerson.RelatedTable, contactId);` becomes `_ = ...`,
so an explicit assignee is never written (a skipped write).
Failing before = after (3 of 45):
- `OfficeTodoCreateThroughServiceContractTests.Post_Todo_AnExplicitAssignee_BeatsTheMappedValue_AndTheCallersOwnContact`
- `OfficeTodoCreateThroughServiceContractTests.Post_Todo_ACarrierOrAssigneeTheCallerMayNotAppendTo_IsTheFiltersUniformRefusal_AndNothingIsCreated(table: "contact")`
- `OfficeTodoSourceAuthorizationContractTests.Post_Todo_WhenEverySourceIsReadable_StillCreatesTheTodo_WithResolverFieldsStamped`

Each of the three classes is hit by at least one seed (Regarding by S2, CreateThroughService by S4, SourceAuthorization by S1, S3, S4).

## 6. Keeps-own-host tests

None. No test of these classes asserts host start-up. (`CreateTodoPrivilege_IsTheLiveDataversePrivilegeName` and
`TheUniformRefusalDetail_AlsoAdvisesChoosingADifferentAssignee_AndNamesNoRecord` build no host.)

## 7. Ratchet entries removed

None: these files had no `WithWebHostBuilder` call, so the baseline holds no entry for them.

## 8. Runs and final checks

- Build `dotnet build tests/unit/Sprk.Bff.Api.Tests/` before (7 m 46 s, fresh worktree) and after (2 m 19 s): 0 warnings, 0 errors (the type-check of the changed files).
- Folder run, `--filter "FullyQualifiedName~Sprk.Bff.Api.Tests.Api.Office.|FullyQualifiedName~Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership."`
  (the Api.Office namespace plus the folder of `OfficeRecordOwnershipTests` and `TodoOwnershipParityTests`, the other consumers of
  `TodoRegardingTestWebAppFactory`): 3577 passed, 0 failed, 7 skipped (the 7 `[Skip]` tests of `OfficeEndpointsContractTests`, skipped before this task), 13 m 17 s.
- `dotnet test tests/Spaarke.ArchTests/`: 3409 passed, 0 failed (includes the shared-host derivation and process-local guards, the ratchet and the
  host-budget tests).
- `dotnet format whitespace . --folder --verify-no-changes --include <the 3 changed .cs files>`: exit 0. Files are CRLF as checked out.
- `git diff --stat origin/master -- src`: empty. No seed patch is committed. The throwaway worktree was removed with `Remove-WorktreeSafe.ps1`.
- The pre-commit hook (lint-staged) runs `git stash` for its own backup; the stash entries on the shared stack belong to it.
- `host-budget.json` is not edited; the proposal is `host-budget/022.md`.

## Review (opus adversarial, 2026-12-11)

Verdict clean: no weakened test, no leak, no rule break.
- **K4 (accepted):** deviation 1, where the route filter's reference 403 body is read from the shared host through the optional `Probe`
  override (`DenyEveryRecordProbe`) instead of a second `TodoSourceAccessTestWebAppFactory` host. The filter refuses on
  `GetCallerRightsAsync` before any privilege or service call, and both probes answer that call alike. The helper's 403 / OFFICE_009 /
  `source_record_inaccessible` assertions prove the swap. The alternative was a second fixture (2 hosts).
- **K2 (known limit, fails closed):** `DenyEveryRecordProbe` overrides only `GetCallerRightsAsync`. If the filter ever asked the Create
  privilege first, the real base method would throw and the helper's assertion would fail loudly, never pass vacuously.
