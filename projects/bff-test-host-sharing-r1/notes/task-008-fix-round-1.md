# Task 008 — review fix round 1 (Phase 0 change set)

Branch `claude/ths-p0-fix` (from the project branch). Each finding: what changed, and evidence that it fails before and passes after.

| # | Finding | Commit |
|---|---|---|
| 1 | Ledger attribution of hosts built in a test-class constructor / InitializeAsync | `acfd1440f2` |
| 2 | Leak check: nothing passed in all three runs → exit 2 | `994fb9748f` |
| 3 | Overlap message names the open test's class and the constructor cause | `840d5b0605` |
| 4 | Ratchet resolves an unqualified fixture argument in its own file | `af91f5d75a` |
| 5 | Leak check: Write-Error then exit → print and exit 2 | `994fb9748f` |
| 6 | Derivation guard keys fixtures by namespace and nesting | `e2936e42ba` |
| 7 | Orderer attribute: assert the assembly-name argument | `b230248d7c` |
| 8 | NoAllowlistEntryIsStale filters by the allowlist before parsing | `56b15cbd89` |
| 9 | conversion-procedure.md: background work can outlive Dispose | this notes commit |

## 1 — constructor-built hosts

**Change.** `TestHostStartLedger.cs`: the marker no longer clears the test name in `After()`, because xUnit disposes the class after that. The stop line now names a test as `stop \t id \t utc \t requests \t class \t method`. That test is the one in whose flow the host was told to stop (`ApplicationStopping`, registered with `UnsafeRegister`), or, if the host was never stopped, the test running at disposal.

The disposal alone was not enough. A `WebApplicationFactory<Program>` host disposes its services on Program's `app.Run()` thread, and that thread carries the constructor's flow, where no test is named. A probe with stack traces showed that thread racing the factory's `Dispose`. In the first full ledger run, 3 of the 4 constructor-built hosts of `CommunicationSetThreadPinnedContractTests` therefore stopped with "-".

`Compare-TestHostBudget.ps1` now charges a bff host whose start line says "-" to the class on its stop line. Hosts built by a class or collection fixture, and hosts never disposed, stay unattributed; the output gives a count for each.

**Evidence.**
- Filtered ledger run: 4783 passed, 8 skipped. The filter covers the 215 classes found by a source scan for constructor-built hosts.
  - Old Compare: PASS, "27 BFF host(s) ... belong to no class".
  - New Compare before the budget row: "4 ... charged to the class whose test disposed them; 23 ... belong to no class"; OVER BUDGET `CommunicationSetThreadPinnedContractTests: 5 hosts, budget 1`.
  - After the row: PASS.
- The 23 unattributed hosts are fixture hosts. Their first requests: `/api/config`, `/ping`, `/status`, `/api/me`, Office, AI, and Communication Rename/Threads, which use `IClassFixture`.
- The pinned class alone, 3 runs: every constructor-built host is charged to the class on each run. The class-fixture host of `CorsAndAuthTests`, run alongside it, stays "-".
- xUnit `TestHostStartLedgerTests`: 7 facts. 4 of them fail when the old `After()` (clears the name) and the old disposal-time stop are restored by mutation.
- Pester `Compare-TestHostBudget.Tests.ps1`: new script 24/24. Old script 19/24; the 5 that fail are the new rows: constructor charging, interleaving by host id, fixture host stays unattributed, never-stopped / 4-column stop, and the stop-line format pin.

**host-budget.json rows added** (the only class this run newly attributes):

| Class | maxHosts | Owning conversion task |
|---|---|---|
| `Sprk.Bff.Api.Tests.Api.Communication.CommunicationSetThreadPinnedContractTests` | 5 | 036 (Api.Communication) |

Limit: the ledger run used a filter (constructor/InitializeAsync candidates), not the whole assembly. The nightly full-run comparison (task 005) will show any further newly charged class as OVER BUDGET.

## 2 — leak check that proves nothing

**Change.** `Invoke-TestLeakCheck.ps1` used to print IDENTICAL and exit 0 when no test passed in all three runs and none differed. It now prints `VERDICT: PROVES NOTHING - no test passed in all three runs (...)` and exits 2. Every verdict line now also gives "N failed in all three runs".

**Evidence.**
- Scratch class with two `Assert.Fail` facts (deleted, never committed):
  - old script: exit 0, `VERDICT: IDENTICAL`;
  - new script: exit 2, `VERDICT: PROVES NOTHING - no test passed in all three runs (2 failed in all three runs, 0 other)`.
- New Pester `tests/scripts/Invoke-TestLeakCheck.Tests.ps1`, which replaces `dotnet` with a fake that writes canned TRX files:
  - must-fire rows: all fail → 2, missing project → 2, differs alone → 1;
  - must-not-fire rows: all pass → 0, one identical failure beside a passing test → 0.
  - Old script 0/5, new 5/5.

## 3 — overlap message

**Change.** `SharedHostFixture.BeginTest(owner)` records the owning test class and a sequence number. `SharedHostOverlapException` names the open test's class and its sequence, and adds: "or the previous test's constructor threw after base(fixture) — see the first failure in this class". `SharedHostTest` passes its type's full name.

**Evidence.** The control `BeginTest_AfterAConstructorThrewAfterBase_NamesThatTestClassAndTheCause` passes now and fails when the old message and the owner-less `BeginTest()` are restored by mutation.

## 4 — ratchet: unqualified fixture argument

**Change.** `WithWebHostBuilderRatchetTests` resolves an unqualified `IClassFixture<T>` argument within its own file: first the nested types of the enclosing types, inside out, then the file's top-level types. A resolved type is matched exactly. An unresolved type keeps the suffix match. The remarks and known limits are updated.

**Evidence.**
- New fact `AnUnqualifiedFixtureArgument_IsResolvedInItsOwnFile`, using in-memory sources:
  - must-fire: B news up per test the `Fixture` that A uses via `IClassFixture<Fixture>`, so B is flagged;
  - must-not-fire: A's own fixture.
- With resolution disabled by mutation, 3 controls fail.
- The real-tree ratchet passes with the baseline unchanged.

## 5 — Write-Error then exit

**Change.** The project-not-found path printed with `Write-Error`, which under `ErrorActionPreference=Stop` throws before `exit 2`, so the script exited 1, which means DIFFERENT. It now prints `LEAK CHECK COULD NOT RUN: test project not found: ...` in red and exits 2. That was the only such site in both scripts; `Compare-TestHostBudget.ps1` already prints with `Write-Host` and exits 2.

**Evidence.** Old script with a missing project: exit 1, a `Write-Error` record. New script: exit 2. Pester covers this as the "missing project → 2" row.

## 6 — derivation guard: same-named fixtures

**Change.** `SharedHostDerivationGuardTests` keys fixture types by namespace plus nesting path. It resolves base types, fixture arguments and constructor parameters through the enclosing scopes, then the file's usings. It falls back to the simple name only when nothing resolves.

**Evidence.**
- Theory rows `SameNamedFixtures(sharedInB)`: must-fire and must-not-fire.
- Fact `PositiveControl_SameNamedFixturesInTwoFilesAreKeptApart`.
- Mutation forcing the simple-name fallback (`ResolveKey` returns null): 2 of 27 derivation tests fail, namely the must-not-fire row "two same-named fixtures: the consumer's own is not" and the fact above.

## 7 — orderer assembly name

**Change.** `ReverseOrderTestCaseOrdererTests` asserts both attribute arguments: the type's full name, and the assembly name equal to `typeof(ReverseOrderTestCaseOrderer).Assembly.GetName().Name`.

**Evidence.**
- Mutation to `"sprk.bff.api.tests"`: xUnit still loads it because assembly names are case-insensitive, so the run proceeds, and the test fails.
- Mutation to `"Sprk.Bff.Api.Tests.Wrong"`: xUnit aborts the whole run ("Could not find type ... for assembly-level test case orderer").

## 8 — stale-allowlist check cost

**Change.** `NoAllowlistEntryIsStale` parses only the allowlisted files, via `FilesWhere(Allowlist.ContainsKey)`. Its assertions are unchanged.

**Evidence.** Time went from 8 s to 49 ms, and the test still passes.

## 9 — background work and Dispose

`conversion-procedure.md` §3 item 3 now says: "Background work a test starts on the shared host (e.g. Office background jobs) can outlive the test's `Dispose`: the fixture's reset must drain it (wait for it to finish) before the next test, or the leak check must cover it." The §1 host-count cell now points to `Compare-TestHostBudget.ps1`, which charges constructor hosts through the stop line.

## Verification (final tree)

- `dotnet build tests/unit/Sprk.Bff.Api.Tests`: 0 warnings, 0 errors.
- Controls (`TestInfrastructure.SharedHost.` + `TestHostStartLedgerTests`): 29/29.
- ArchTests (`SharedHost|WithWebHostBuilderRatchet|TestHostCredential|Adr038TestBan`): 101/101.
- Pester 5.7.1 (`Compare-TestHostBudget.Tests.ps1` + `Invoke-TestLeakCheck.Tests.ps1`): 29/29.
- `dotnet format whitespace --verify-no-changes` on the changed .cs files: exit 0 (CRLF).

## Not done / follow-ups

- `tests/scripts/Invoke-TestLeakCheck.Tests.ps1` is not wired into CI, the same as the existing Pester file. It runs locally with Pester 5.7.1.
- An unexpected throw in either script still exits 1 (`ErrorActionPreference=Stop`), which reads as DIFFERENT / OVER BUDGET. A top-level `trap { ...; exit 2 }` would fix that; it is out of this round's scope.
- The lint-staged pre-commit hook backs up with `git stash` internally (the hook, not the agent). Note this for G-18.

## Scoped re-check (sonnet) and follow-up fix (main session)
- Re-check: all 9 findings closed; one more F1 (low): an unexpected throw in either script exited 1 (= DIFFERENT / OVER BUDGET).
- Fix: script-level `trap { ...; exit 2 }` in `Invoke-TestLeakCheck.ps1` and `Compare-TestHostBudget.ps1`. Must-fire Pester case
  "exits 2 … unreadable TRX": old script 5/6 (that case fails with exit 1), new 6/6; both Pester files 30/30.
  Compare's trap is the same two lines without its own Pester case (K3).
- K1 (accepted): host-budget.json rows for constructor-built hosts came from a filtered ledger run (215 classes); the first nightly
  may name another class OVER BUDGET → add its row then.
- Out of scope, reported: lint-staged pre-commit hook uses `git stash` internally (FAILURE-MODES G-18 tension); Pester 6.2.0 installed
  locally fails every Pester file in the repo (tests pinned to 5.7.1 locally; CI pins 5.x).
