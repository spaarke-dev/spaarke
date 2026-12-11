# Task 023b notes — follow-up of task 023 (OfficeEndpointsContractTests on one shared host, one RegisteredDefault helper, EmailFiling reset)

Branch `claude/ths-p2-023b`, based on `origin/master` at `b2414faad9` (tasks 020, 022, 023, 024, 025 merged; rebased once onto the word-add-in-r1 task 161
merge that landed during the work). Rigor FULL (`tests/**`). Nothing under `src/**` changed (`git diff --stat origin/master -- src` is empty). No test was
deleted, renamed, skipped or re-parameterised, no assertion, `[Theory]` row or attribute changed, no test method added. `host-budget.json`, `TASK-INDEX`, POML
status and `current-task.md` are untouched; the budget proposal is `host-budget/023b.md`. Task 021's files were not touched.

Closes #4133 (the two job-ownership hosts of `OfficeEndpointsContractTests`), #4138 (four copies of the optional-slot default helper) and review K1 of tasks 020
and 025 (the base shared mode did not reset `EmailFiling`).

## 1. Commits

| Commit | Subject |
|---|---|
| `4f29f57fc7` | test(host-sharing): one RegisteredDefault helper for the optional-slot defaults (A, #4138) |
| `65133f56cb` | test(host-sharing): shared mode of the Office base factory resets EmailFiling (C, K1) |
| `bbcfe812eb` | test(host-sharing): OfficeEndpointsContractTests on one shared host (B, #4133) |

## 2. Part A — `RegisteredDefault` (#4138)

New `tests/unit/Sprk.Bff.Api.Tests/TestInfrastructure/SharedHost/RegisteredDefault.cs`: `internal static class RegisteredDefault { Of<T>(IServiceCollection) }`,
next to `Slot<T>`. It is the last-registered descriptor read in place: factory, instance, or type through `ActivatorUtilities.CreateInstance`.

The four copies were compared before they were removed: the bodies are **line-for-line equal** (same `services.Last(d => d.ServiceType == typeof(T))`, same three
branches, same `?? typeof(T)` fall-back), so no behaviour difference exists to report. Switched and deleted:

| Copy | Change |
|---|---|
| `OfficeVersionSaveOptionalSwapsHost.Registered<T>` (`data-mutation/OfficeVersionSave/`) | private method deleted, six call sites `RegisteredDefault.Of<..>(services)`, one `<see cref>` fixed. Public surface unchanged (derived hosts in other projects compile as before) |
| `OfficeTodoRegardingContractTests.Registered<T>` | private method deleted, two call sites |
| `RegisteredDefault` in `OfficeSaveNoTargetContainerContractTests.cs` | the class (and its "left to the Phase 2 close-out" remark) deleted. The new class has the same name and member, so `OfficeMatterTypeLookupContractTests` (and its `<see cref>`) resolve it through the `SharedHost` using it already had |
| `OfficeEndpointAuthorizationContractTests.Registered<T>` (in `OfficeJobOwnershipTestWebAppFactory`) | private method deleted, one call site. The factory's remark no longer says a consumer builds the per-test mode |

CAPABILITY-INDEX row 68 (`.claude/patterns/CAPABILITY-INDEX.md` line 80), for the main session to apply (sub-agents cannot write `.claude/`): add
`tests/unit/Sprk.Bff.Api.Tests/TestInfrastructure/SharedHost/RegisteredDefault.cs` to the entry-point files and `RegisteredDefault.Of<T>(services)` to the
symbols, with the words "the default behind an optional override slot (owner-approved 2026-12-10): read from the registered descriptor, never hard-coded; `Slot<T>`
still throws when unset". Row text in the index is otherwise unchanged. Also `conversion-procedure.md` §2 (optional override slot row) can say "use
`RegisteredDefault.Of<T>(services)`" instead of "reuse `OfficeVersionSaveOptionalSwapsHost` (or copy its mechanism)".

## 3. Part B — `OfficeEndpointsContractTests` on one host (#4133)

**Choice: the class's fixture becomes `OfficeJobOwnershipSharedHost` (task 025's), not a lift into `OfficeTestWebAppFactory`.** The class derives from
`SharedHostTest<OfficeJobOwnershipSharedHost>`. The two tests replace `using var factory = new OfficeJobOwnershipTestWebAppFactory()` with
`var officeService = _factory.UseOfficeServiceMock()` (the same change task 025 made in `OfficeEndpointAuthorizationContractTests`), and the setups, which were
on `factory.OfficeServiceMock`, are on the returned mock. The two "Own host until task 025 ..." comments are removed.

Why this fits: every other test of the class (save, unauthenticated save/todo, unknown job, health, todo with a missing name) runs with `UseOfficeServiceMock()` unset,
i.e. on the host's registered `IOfficeService`, exactly as it did on the plain `OfficeTestWebAppFactory` host. The 15 results (8 passed, 7 `[Fact(Skip)]` as before)
show the same outcomes before and after (§5).

CLAUDE.md §11, against the lift into the base factory that task 025 §7 recommended:
1. **Existing:** `OfficeJobOwnershipSharedHost` already has the `Slot<IOfficeService>`, the registered default, `UseOfficeServiceMock()` and the mock reset.
2. **Extension:** nothing needs extending. Lifting the slot into `OfficeTestWebAppFactory` would add a DI registration (a forwarder over `IOfficeService`) to the base host of ~19 consumer
   classes, to serve one class that can take the existing fixture; it would also leave `OfficeJobOwnershipTestWebAppFactory` as a near-empty subclass.
3. **Cost of doing nothing / of the lift:** none for the class (the criterion "at most one host per class" is met with the existing fixture); the lift is the larger change for no behaviour.
   If a later class on `OfficeVersionSaveSharedHost` needs the `IOfficeService` override, that is the point to lift it (task 025 §7 option 2).

No new type, endpoint, registration or file surface except `RegisteredDefault.cs`, which replaces four copies (§11: it answers "Existing" with the four copies, and "Extension" is the point of the task).

### Per-test state of `OfficeEndpointsContractTests` (review K1 of task 023)

The class used `IClassFixture<OfficeTestWebAppFactory>` with no resets. Every per-test value of the class's tests, and who resets it now:

| Per-test value | Used by this class? | Reset |
|---|---|---|
| ownership double (`Ownership`) | read only by the create paths; the class's save test runs the real pipeline over the base doubles | base shared mode: fresh `RecordOwnershipResolverDouble` |
| `IDistributedCache` (idempotency replays, finalization marks) | `Post_OfficeSave_WithValidRequest_Returns202Accepted` goes through the idempotency filter | base shared mode: emptied |
| `IMemoryCache` | endpoint responses, access snapshots | base shared mode: cleared |
| `EmailFiling` facts | never seeded by the class (the save names no communication) | **new in this PR (part C)**: fresh facts |
| `IOfficeService` mock (`OfficeServiceMock`) | the two job tests | `OfficeJobOwnershipSharedHost`: `Reset()` before each test, override slot unset |
| `HttpClient _client` (created in the constructor) | all tests that use it | none needed: per-test instance, carries no state |
| caller identity | the two unauthenticated tests | `X-Test-Unauthenticated` set on the test's own client, as before |

## 4. Part C — EmailFiling reset in the base shared mode (K1)

`OfficeTestWebAppFactory.EmailFiling` was `public virtual OfficeEmailFilingFacts EmailFiling { get; protected set; } = new();`. Now the property has the same shape
(virtual, public getter, protected setter) but a named backing field, and `EnableSharedHost` registers `sharedHost.Register(() => _emailFiling = new OfficeEmailFilingFacts())`.
The reset writes the field, never the property:

* `OfficeVersionSaveTestWebAppFactory` overrides the getter (`=> World.EmailFiling`, in both modes). Its override never reads the field, and the reset never calls the override, so
  it does not touch the world (which is unset until the test calls `UseNewWorld()`, and reading it would throw `SlotNotSetException`). The world is replaced per test by its own slot.
* `OfficeVersionSaveEmailFilingHost` (word-add-in-r1's, derived through `OfficeVersionSaveCaptureHost`) and every other `OfficeVersionSaveSharedHost`-based fixture inherit the
  new reset; it changes nothing they observe (no test seeds the base host's facts; they seed `World.EmailFiling`).
* The override contract is unchanged: no accessor became abstract or sealed, and the setter is still protected.

**Must-fire control (not committed, throwaway worktree only, no test added to the branch).** A throwaway class with two tests on `OfficeJobOwnershipSharedHost` (base shared mode, the
base `EmailFiling`): each seeds the caller's rights on its own record as "unknown" (`SetCallerRights(record, null)`), then asserts that the other test's record still has the default
rights. With the reset: both pass, in the default order and in reverse order (`SPRK_TEST_ORDER=reverse`). With the one registration line deleted: whichever test runs second fails
(`Expected: Read | Write | AppendTo, Actual: null`) in both orders, i.e. a test that seeds `EmailFiling` leaks into the next one without the reset. The worktree was removed
(`Remove-WorktreeSafe.ps1`).

## 5. Evidence — `OfficeEndpointsContractTests`

`dotnet test tests/unit/Sprk.Bff.Api.Tests/ --no-build --filter "FullyQualifiedName~Sprk.Bff.Api.Tests.Api.Office.OfficeEndpointsContractTests"` with `SPRK_TEST_HOST_LEDGER`, before = `origin/master`
(`6eeee3aae2`) in a throwaway worktree, after = this branch.

| | Tests (TRX results) | Names identical | Hosts (ledger `bff` starts) | Test-seconds (sum of TRX durations) | Wall (TRX start-finish) |
|---|---|---|---|---|---|
| Before | 15 (8 passed, 7 skipped, 0 failed) | | 3: 1 class fixture + 2 per-test (`Get_OfficeJobStatus_WhenCallerOwnsTheJob_Returns200`, `Get_OfficeJobStream_ReturnsSSEContentType`) | 34.1 | 69.5 s |
| After | 15 (8 passed, 7 skipped, 0 failed) | yes (`diff` of the sorted name lists is empty) | 1: the class fixture's (start line `-`, charged to no class by `Compare-TestHostBudget.ps1`) | 21.7 | 71.9 s |

Wall is dominated by the host's one build and the test run's start-up on a shared machine; the test-seconds fall by the two host builds.

Leak check (`Invoke-TestLeakCheck.ps1 -NoBuild`, normal / reversed / each alone) over every class whose fixture changed: `OfficeEndpointsContractTests`, `OfficeEndpointAuthorizationContractTests`, `OfficeTodoRegardingContractTests`, `OfficeSaveNoTargetContainerContractTests`, `OfficeMatterTypeLookupContractTests` (62 test results in 56 methods): **VERDICT: IDENTICAL**. 55 passed in all three runs, 0 failed in all three, 7 skipped in all three (the `[Fact(Skip)]`s of `OfficeEndpointsContractTests`), 0 different. No LFS-corpus exclusion was needed.

Seeded production regressions (throwaway worktrees at `origin/master` and at this branch's HEAD, applied one at a time, built, run over the classes named; never committed; worktrees removed):

| Seed | Patch | Classes run | Failing before | Failing after | Identical |
|---|---|---|---|---|---|
| S1 job ownership fail-open | `JobOwnershipFilter.cs:181` `&& string.Equals(recordedOwner, userId, ...)` becomes `|| true` | `OfficeEndpointsContractTests`, `OfficeEndpointAuthorizationContractTests` | 4 (`WhenCallerIsNotOwner_Returns403`, `WhenJobRecordsNoOwner_IsRefused` x3 rows) | 4 (same names) | yes |
| S2 job status for the owner | `OfficeEndpoints.cs:1008` `return TypedResults.Ok(jobStatus);` becomes `return TypedResults.NotFound();` | same | 2 (`OfficeEndpointsContractTests.Get_OfficeJobStatus_WhenCallerOwnsTheJob_Returns200`, `OfficeEndpointAuthorizationContractTests.Get_OfficeJobStatus_WhenCallerIsOwner_Returns200`) | 2 (same names) | yes |
| S3 job stream | `OfficeEndpoints.cs:1151` `"text/event-stream"` becomes `"text/plain"` | same | 1 (`OfficeEndpointsContractTests.Get_OfficeJobStream_ReturnsSSEContentType`) | 1 (same name) | yes |
| S4 EmailFiling-dependent path (the create-time filing decision reads `EmailFiling`) | `EmailDocumentFilingMirror.CreateFiling.cs:386` `... IsSubmissionDocument(document))` gets `|| true` | `OfficeHostEmailFilingDecisionSmokeTests`, `OfficeEmailSaveFilingAtCreateTests` (the `OfficeVersionSaveEmailFilingHost` class) | 8 (2 smoke, 6 filing-at-create) | 8 (same names) | yes |

## 6. Runs

- `dotnet build tests/unit/Sprk.Bff.Api.Tests/` (final test code): 0 warnings, 0 errors (the type-check of the changed files).
- `dotnet test tests/unit/Sprk.Bff.Api.Tests/ --no-build --filter "FullyQualifiedName~Sprk.Bff.Api.Tests.Api.Office.|FullyQualifiedName~Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave"` (the whole `Api.Office` namespace and the `DataMutation.OfficeVersionSave` folder, which hold every consumer of the changed factories and of `OfficeVersionSaveOptionalSwapsHost`): **1073 passed, 7 skipped (the existing `[Fact(Skip)]`s of `OfficeEndpointsContractTests`), 0 failed**, 11 min 6 s on the shared desktop.
- `dotnet test tests/Spaarke.ArchTests/` (full): **3409 passed, 0 failed** (includes the `WithWebHostBuilder` ratchet, the `SharedHostTest` derivation guard and the process-local guard), 23 min 57 s.
- `dotnet format whitespace . --folder --verify-no-changes --include <the six changed .cs files>`: exit 0.
- Line endings: the repo stores `.cs` as LF and checks out CRLF (`.gitattributes`); the working copies of the changed files are CRLF (`git ls-files --eol`).

## 7. Notes for the main session

* `host-budget/023b.md` replaces the `OfficeEndpointsContractTests` row of `host-budget/023.md`: 2 to 1 (the default; delete the row). `defer-issues.md`: #4133 and #4138 are marked resolved by this branch.
* CAPABILITY-INDEX row 68 wording: §2 above.
* The per-test constructor of `OfficeJobOwnershipTestWebAppFactory` (always-set mock) now has no test-class consumer. It was left in place (public surface, not part of this brief); a later cleanup can drop it.
* `origin/master` moved during the work (task 161 merged, including `OfficeEndpointsContractTests.cs` hunks in `OfficeVersionSaveWorld` and a version-save-consumer change in `OfficeHostEmailFilingDecisionSmokeTests`, now on the shared host). The branch was rebased onto it before the evidence runs; no conflict.

## Review (opus adversarial, 2026-12-11)

Verdict clean: no weakened test, no leak, no rule break.
- **K3:** seed S4 covers the `World.EmailFiling` override path only; the base-field reset is proven by the throwaway must-fire control (§4)
  alone, since no committed test seeds the base host's `EmailFiling`.
- **K4 (fixed):** `OfficeVersionSaveOptionalSwapsHost` is sealed, so no host derives from it; wording corrected.
- **K4:** `OfficeJobOwnershipTestWebAppFactory`'s public per-test constructor has no test-class consumer left; drop at wrap-up 090.
- Main session applied CAPABILITY-INDEX row 68 (`RegisteredDefault.cs`, `RegisteredDefault.Of<T>`) and conversion-procedure §2 (use
  `RegisteredDefault.Of<T>`; an unprovable swap needs a named owner exception). #4138 stays open for the two task 021 items.
