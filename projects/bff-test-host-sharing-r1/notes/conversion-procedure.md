# Conversion procedure — every Tier B conversion task (Phases 1–4)

> Referenced by the conversion POMLs (010–014, 020–025, 030–036, 040–042). The POML's acceptance criteria are the
> contract; this file is the how. Design: `design.md` §4.3 (Tier B), §4.5 (state isolation), §5 (proof). Spec: FR-04,
> FR-05, FR-08, FR-09, NFR-01..05.

## 0. Before you start

1. Run `conflict-check` for the task's files. If an open PR from another session edits one of them, note it in the
   task notes; if it edits the same test class, STOP and escalate (do not race another session).
2. Work in your own worktree and branch, created from current `master` (Phase 0 merged). Parallel conversion tasks never
   share a working copy. Branch name: `claude/host-sharing-{task-id}-{slug}`.
3. If the task touches Office test files (`tests/integration/contract/Api/Office/**`,
   `tests/integration/data-mutation/OfficeVersionSave/**`, or any class consuming the Office factories), add a line to
   the coordinator's shared note (`%APPDATA%\Claude\side-session-notes\local_7cd3e8bf-8e3d-4409-b2a8-ecf96c43230b\bff-test-host-sharing-r1.md`):
   task id, branch, files, "starting". Add another line when the PR opens and when it merges.

## 1. Before-evidence (on the unconverted code)

Run only the task's classes. Build once: `dotnet build tests/unit/Sprk.Bff.Api.Tests/`.

| Evidence | How |
|---|---|
| Test count and names per class | `dotnet test tests/unit/Sprk.Bff.Api.Tests/ --no-build --filter "FullyQualifiedName~<Ns>.<ClassA>\|FullyQualifiedName~<Ns>.<ClassB>" --logger "trx;LogFileName=before.trx"`; extract `UnitTestResult/@testName` per class |
| Test-seconds and wall | Same TRX: sum of `duration`; wall from `Times/@start`–`@finish` |
| Host count per class | Same run with `SPRK_TEST_HOST_LEDGER=<scratch file>`; count with `pwsh scripts/quality/Compare-TestHostBudget.ps1 -LedgerPath <scratch file>` (it charges a host a test-class constructor or `InitializeAsync` built, whose `start` line shows `-`, to the class its `stop` line names); hosts a class or collection fixture started show `-` on both lines |
| Must-fire seeds (before) | See §4 |

Keep raw files in the scratchpad, not in the repo. Put the numbers in the PR body.

## 2. Convert (Tier B recipe — copy the pilot, task 010)

| Today | After |
|---|---|
| `using var factory = new XFactory(world)` per test | Class takes the factory as `IClassFixture<XFactory>` and derives from `SharedHostTest<XFactory>`; the test gets a fresh world from the fixture (`_fixture.UseNewWorld()` or the factory's equivalent slot setter) |
| Fresh `Mock<T>` per factory | Mock created once by the fixture; the fixture's reset (run by `BeginTest()`) calls `mock.Reset()` and re-applies the class defaults the constructor applied before |
| `WithWebHostBuilder(... ConfigureTestServices ...)` to vary claims | The factory's existing test auth handler reads the per-test identity from the fixture or from a request header the client sets (pattern: `AdminJobsIntegrationFixture.cs:274`, `X-Test-Role`) |
| `WithWebHostBuilder` to swap one mock/double | A `Slot<T>` registered once; the test sets the implementation it needs |
| `WithWebHostBuilder` swap used by only some tests of a class, the rest keeping the host's default | An **optional override slot** (owner-approved 2026-12-10): unset = the host's registered default (`RegisteredDefault.Of<T>(services)` in `TestInfrastructure/SharedHost/`, never a hard-coded double). Allowed only where the old per-test host left that service at its default, and every test that sets one asserts the swap took effect. Use `RegisteredDefault.Of<T>` (#4138); never write another private copy or forwarder. A test that sets one but cannot itself show the swap needs a named owner exception in `decisions.md`. `Slot<T>` itself still throws when unset (FR-03) |
| Caches written by tests (`ITenantCache`, `IDistributedCache`, `IMemoryCache`, idempotency/processed marks) | Registered as resettables and cleared by `BeginTest()`; `InMemoryTenantCache` has a clear (task 001) |
| Start-up assertions (option validation, `ValidateOnBuild`, missing setting refuses boot, hosting-startup behaviour) | Keep a host per test with a one-line comment `// Keeps its own host: <reason>` (FR-05) |
| Tests that need a host configured differently at start-up (a feature switch off, a reader configured, a spend limit with a fixed clock) but assert a **running host's responses** | **Not FR-05.** A second class fixture, one shared host per configuration (task 021 / 032 / 036 precedent). The ledger row is then the number of configurations, with the reason "one shared host per start-up configuration" |
| A class that needs two different factories (two harnesses, e.g. the save host and the identity-route host) | **Not FR-05 and not a deferral.** One shared host per harness, each an `IClassFixture`; budget row = number of harnesses, recorded in `decisions.md` (an owner decision, or the task 021 precedent cited) |
| Per-caller host state: rate-limiter partitions (keyed by caller oid; e.g. `ai-stream` 10/min, queue 2) | Partitions live in the host and survive `BeginTest()`. Count the authenticated requests a class makes on one host per policy (`ai-stream` 10/min, `ai-context` 60/min, `dataverse-query` 50/min, `mcp` 60/min, `ai-batch` 20/min). If a class can exceed one, give each test its own caller oid (pattern: `WorkspaceTestFixture.EnableSharedHost` / `FakeCallerOid`, task 033). A shared-host test that suddenly waits ~60 s is a filled partition, not a hang |
| State a shared fixture owns but whose `Reset()` misses (an idempotency key every test reuses, a tenant cache) | Make the host own a clearable instance and clear it in `Reset()` (task 036: `CommunicationRecordAuthorizationHost` registers an `InMemoryTenantCache` and clears it). The reversed-order leak check is what finds these |

**FR-05 is narrow (lesson of tasks 034–036).** It covers only tests whose assertion is about start-up itself: the host fails to
build, an option is rejected, `ValidateOnBuild` throws, a hosting-startup runs, or `TestHostRelease`'s own behaviour. A test that
starts a host with a different configuration and then sends it requests asserts runtime behaviour, so it is a second class fixture
(row above), never an FR-05 keep. Three conversions in Phase 3 mislabelled such hosts as FR-05; each review sent them back.

Rules: change arrange code only; never an assertion, test name, `[Theory]` row or `[Fact]` attribute. Keep test ids
(`Guid.NewGuid()`) per test. Do not add `[Collection]` (Tier C is Phase 5). If a factory serves consumers outside the
task, keep its per-test constructor working for them.

## 3. After-evidence

1. Same TRX run: test count and names per class identical to before (compare the name lists, not just counts).
2. Ledger: ≤ 1 `bff` host per converted class, except tests listed as keeping their own host.
3. Leak check: `pwsh scripts/quality/Invoke-TestLeakCheck.ps1 -Class <FQN list>` — normal, reversed, each test alone;
   all three outcomes identical (the script prints the diff). Excluded: tests that fail identically in all three runs
   because of the local Git LFS `.docx` corpus — list them.
   Background work a test starts on the shared host (e.g. Office background jobs) can outlive the test's `Dispose`: the
   fixture's reset must drain it (wait for it to finish) before the next test, or the leak check must cover it.
4. Must-fire seeds (after): §4.
5. Full local run of the namespace folder(s) the task touched; the CI shard containing it green on the PR (read the
   shard verdict/annotations — `gh pr checks` alone can show PASS for failed shards).

## 4. Must-fire seeded regressions (FR-09)

- ≥ 3 seeds per task, chosen from the converted classes' own regression history: a reverted guard, a wrong status code,
  a skipped write. Each seed is a small patch to `src/**`.
- Apply each seed in a throwaway worktree (or throwaway branch) — once on the base commit (unconverted tests), once on
  the conversion branch — and run only the task's classes. Record the failing test names.
- The PR lists, per seed: the patch summary (file:line, one line), the failing tests before, the failing tests after.
  The lists must be equal. Seeds are never committed or pushed. Remove throwaway worktrees with
  `scripts/worktree/Remove-WorktreeSafe.ps1`.

## 5. Shared files

- **Ratchet baseline** (`WithWebHostBuilder`, task 004): remove only the entries for files this task converted (each
  entry is its reason comment plus its row). Never remove the blank separator lines, never edit another task's entry,
  never add an entry. If the merge with another conversion PR conflicts in the baseline, resolve by keeping every
  removal from both sides; any other conflict there → escalate.
  When a converted file keeps some per-test sites (keeps-own-host tests, FR-05), lower that entry's count to the sites
  left instead of removing the entry, and update its reason line to name the kept tests (task 004 notes).
- **`host-budget.json`**: do not edit. Write `projects/bff-test-host-sharing-r1/notes/host-budget/{task-id}.md` with one
  row per converted class: class FQN, hosts after (ledger), and each keeps-own-host test with its one-line reason. The
  phase close-out task applies these rows.
- **Office base factory / quick-create factory files**: only the owning task edits them (project `CLAUDE.md` §4).

## 6. PR

- One PR per task. Title: `test(host-sharing): <namespace group> one host per class (bff-test-host-sharing-r1 {task-id})`.
- Body sections: Scope (classes, files) · Numbers (table: class, tests before/after, hosts before/after, test-seconds
  before/after, wall before/after; shard totals) · Leak check (three outcomes, identical) · Must-fire (per seed: patch,
  failing tests before, after) · Keeps-own-host list with reasons · Ratchet entries removed · LFS exclusions · Owner
  approvals needed (none expected; any test change beyond arrange code is listed here and blocks merge until the owner
  approves in the PR) · conflict-check result.
- Refer to other PRs as "see #N" (never a closing keyword).
- End the body with the repo's PR attribution line.
- Do not merge unless the owner says so.

## 7. Escalate (STOP, root CLAUDE.md §6) when

- a conversion needs a production (`src/**`) seam;
- a test would have to be deleted, weakened, renamed or have an assertion changed;
- the leak check differs between orders and the cause is not a missing reset in the fixture;
- a seed's failing-test lists differ before and after;
- the task needs to edit a file another task owns (Office base factory, quick-create factory, `host-budget.json`).
