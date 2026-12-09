# BFF test host sharing — R1 — Design

> **Status**: DRAFT for owner approval (2026-12-09). No test has been changed. The only code in this branch is
> the opt-in host-start ledger used to measure the baseline (§2.3), which does nothing unless an environment
> variable is set.
> **Scope**: `tests/unit/Sprk.Bff.Api.Tests` (and the KEEP folders compiled into it); the CI shard settings in
> `.github/workflows/ci-tier2-advisory.yml` and `nightly-health.yml`; the arch-test step of
> `scripts/quality/task-quality-gate.sh`.
> **Owner decision behind it (2026-12-09)**: change the process so tests share a server and start far fewer hosts,
> and sharing must not create a single shared resource that sessions queue or conflict on.

---

## 0. Thesis

The BFF test suite spends most of its time starting in-memory BFF hosts, not testing. In last night's master CI
run, **1,146 of 61,130 test results (1.9 %) took ≥ 5 s each and used 12,004 of 14,314 test-seconds (84 %)**. Almost
all of those are tests that start a full `WebApplicationFactory<Program>` host of their own, send one or two
requests, and throw it away. A host costs ~2.5–3 s on an idle desktop, ~9 s on a CI runner and ~37 s on the shared
desktop during a full parallel run; the request the test is about costs ~0.1–0.5 s. A full local run starts
**1,215 full BFF hosts**; one host per test class would start about **393**.

The fix is not a single shared server. It is **one host per test class (or per group of classes with identical
host configuration), owned by the `dotnet test` process that runs them**, with the per-test differences that today
force a new host moved into per-test state the fixture resets. Each `dotnet test` process still starts and owns its
own hosts, so there is nothing for two sessions, two worktrees or two CI jobs to queue on.

---

## 1. Problem and evidence

| Symptom | Evidence |
|---|---|
| CI bill | Repo private since 2026-12-08; ~23,000 runner-minutes/day before PR #3993. The unit-test shards run on `windows-latest` (billed at twice the Linux rate). The BFF suite runs as 6 shard jobs per PR run (`ci-tier2-advisory.yml`) and 25 shard jobs per night (`nightly-health.yml`: 3 × 6 flake-hunt + 7 coverage). |
| Shards at their caps | The `rest` shard (40-min cap) was **cancelled at its cap in 5 of the last 6 master runs** (runs 48229008053, 48219781717, 48196740712, 48170677512, 48122016796; it passed once, in 35 min, run 48209080672). Tier 1 arch tests were cancelled at 20 min in run 48228861513. |
| Desktop load | ~20 concurrent sessions on one machine. The local Stop hook (`task-quality-gate.sh`) takes ~176–186 s after one BFF `.cs` edit and its arch-test step times out at 150 s. A local run of the 303 OfficeVersionSave tests alone took **9 min 37 s** (265 hosts). |
| Leaked hosts | Factories made with `WithWebHostBuilder` live until their parent fixture is disposed; `TestHostRelease.cs` exists because hundreds of disposed hosts per process grew the heap from 300 MB to 1.3 GB. Fewer hosts removes the cause rather than the symptom. |

## 2. Baseline (measured 2026-12-09)

### 2.1 CI — master run 48228861513 (commit 7173d90ac9), `rest` from run 48209080672

TRX timings, `Sprk.Bff.Api.Tests` only, pass 1. "Test-seconds" is the sum of per-test durations (tests run in
parallel, so wall time is lower). Full per-class table: `notes/baseline-2026-12-09.md`.

| Shard | Results | Test-seconds | Wall (test step) | Job wall incl. ~4.5 min setup | Cap |
|---|---:|---:|---:|---:|---:|
| api-office | 662 | 2,936 | 25.0 min | 36.6 min | 40 |
| api-insights-integration | 6,400 | 1,954 | 17.0 min | 29.7 min | 40 |
| office-version-save | 303 | 2,511 | 22.1 min | 33.4 min | 40 |
| api-ai-finance-external | 7,210 | 1,017 | 9.5 min | 17.4 min | 40 |
| api-seam | 5,327 | 2,953 | 28.5 min | 38.8 min | 40 |
| rest | 41,228 | 2,942 | 25.4 min | 35.4 min (5 of 6 recent runs: cancelled at 40) | 40 |
| **Total** | **61,130** | **14,314** | | | |

Where the time goes, by per-test duration:

| Per-test duration | Results | Test-seconds | Share of time |
|---|---:|---:|---:|
| < 0.05 s | 52,836 | 458 | 3 % |
| 0.05–0.5 s | 6,617 | 797 | 6 % |
| 0.5–2 s | 295 | 243 | 2 % |
| 2–5 s | 236 | 812 | 6 % |
| **≥ 5 s** | **1,146** | **12,004** | **84 %** |

By namespace (top): `Api` 6,549 s (46 %), `Integration` 3,798 s (27 %; of which `Integration.DataMutation.OfficeVersionSave`
2,511 s), `Seam` 1,025 s, `AccessControl` 741 s, `DataMutation` 711 s, `Auth` 400 s. `Services` — 17,631 results,
the largest namespace by count — is 261 s in all: the plain unit tests are already cheap.

**Classes that start a host per test.** The ledger (§2.3) finds 113 classes that start two or more BFF hosts; on CI they
use 8,738 test-seconds (61 % of the suite) and are estimated at ~1,825 at one host per class. Top ten by CI time:

| Class | Tests | Test-s | Avg | Shard |
|---|---:|---:|---:|---|
| Api.Office.OfficeQuickCreateContractTests | 39 | 348 | 8.9 | api-office |
| Integration.DataMutation.OfficeVersionSave.OfficeEmailDocumentCommunicationLinkTests | 42 | 340 | 8.1 | office-version-save |
| Api.Office.OfficeTodoCreateThroughServiceContractTests | 17 | 301 | 17.7 | api-office |
| Api.Office.OfficeQuickCreateAdapterContractTests | 24 | 300 | 12.5 | api-office |
| Api.Insights.InsightsSearchEndpointContractTests | 23 | 228 | 9.9 | api-insights-integration |
| Integration.DataMutation.OfficeVersionSave.OfficeContentDuplicateJobStatusTests | 24 | 221 | 9.2 | office-version-save |
| Api.Insights.InsightEndpointsContractTests | 21 | 209 | 10.0 | api-insights-integration |
| Api.Office.OfficeQuickCreateFieldsContractTests | 16 | 201 | 12.6 | api-office |
| Api.Office.OfficeTodoRegardingContractTests | 15 | 200 | 13.3 | api-office |
| Api.Office.OfficeQuickCreateProjectContractTests | 17 | 189 | 11.1 | api-office |

A second, smaller cost: the first test of a class that shares a fixture pays a cold, contended first host start —
12 tests took 40–117 s each (788 s in all) in the first minute of their shard.

### 2.2 Arch tests (Tier 1, run 48205144273)

3,126 tests, 1,920 test-seconds, 11.8 min of test wall. **This is not host time.** The top classes re-scan the
BFF assembly's IL on every test (`IlCallScan.MethodReferences` resolves every metadata token of every method, with no
cache): `ExternalDocumentNarrowingGuardTests` 398 s / 30 tests, `InvoiceFamilyFieldLockGuardTests` 389 s / 10,
`ClientDocumentPointerWriteGuardTests` 202 s / 60, `ExternalInvoiceVisibilityGuardTests` 140 s / 12. The booted-BFF
arch tests already share one host per environment through `BootedBffCollection`. See §6.3.

### 2.3 Local — host-start ledger, full `Sprk.Bff.Api.Tests` run

`TestInfrastructure/TestHostStartLedger.cs` (new, opt-in): with `SPRK_TEST_HOST_LEDGER=<file>` set, every host
this assembly starts writes its kind (`bff` = the API's `Program`; `slim` = a `WebApplication` a test builds with
only the endpoints it needs), the test that started it, its build time, start-up time, first-request time and
request count. Unset, it registers nothing.

Full run of `Sprk.Bff.Api.Tests`, 2026-12-09, desktop, `xUnit.MaxParallelThreads=16`, branch base 7173d90ac9:
**58 min wall**; 61,130 results (59,992 passed, 47 skipped, 1,091 failed — 1,089 because this worktree has not pulled the
Git LFS `.docx` corpus, and the 2 `DataverseEntitySchemaTests` failures that also fail on master CI; none caused by the
ledger).

| Measure | Value |
|---|---:|
| Hosts started | **6,897** |
| — full BFF hosts (`WebApplicationFactory<Program>`) | **1,215** |
| — slim hosts | 5,682 |
| Test classes that start a BFF host | 359 |
| — classes that start ≥ 2 BFF hosts | **113 classes, 935 hosts** |
| — classes that start exactly 1 | 245 |
| BFF hosts started outside a test (fixture constructor / static) | 35 |
| BFF hosts that served **zero** requests (Tier A candidates, §4.2) | 84 |
| BFF hosts never disposed | 0 |
| **BFF hosts per run at one host per class** | **≈ 393** (−68 %) |

By namespace (BFF hosts): `Api` 576, `Integration` 354, `DataMutation` 56, `AccessControl` 48, `Auth` 44, `Seam` 27,
`Regression` 21. Per-class table, CI timings and ledger counts side by side: `notes/baseline-2026-12-09.md`.

Matching the ledger's classes to CI timings: the 113 multi-host classes use **8,738 of the 14,314 CI test-seconds**
(61 %); at one host per class they are estimated at **~1,825** (CI host cost ≈ 9.4 s, warm request ≈ 0.3 s).

Cost of one full BFF host (ledger timestamps):

| Phase | Desktop, one class alone (warm process) | Desktop, full run, 16 threads (median of 1,215) | CI runner (from TRX) |
|---|---:|---:|---:|
| Hosting startups → request pipeline built (DI container) | ~0.1 s | 0.3 s | |
| Pipeline → `ApplicationStarted` (start-up option validation, hosted services) | ~1.1–1.5 s | 18.6 s | |
| First request (lazy singletons, endpoint matcher, auth) | ~1.1–1.6 s | 18.6 s | |
| **Per host** | **~2.5–3 s** | **~37 s** | **~9.4 s** |

Under the parallel load of a full run on the shared desktop, every host start competes with every other: the cost per
host grows from ~3 s to ~37 s. That is why removing hosts helps the desktop more than its count suggests. A slim host
costs ~0.3 s start-up and ~0.2 s first request; slim hosts are not worth moving (§4.2).

## 3. How the suite starts hosts today

| # | Pattern | Example | Why it starts a host per test |
|---|---|---|---|
| P1 | `using var factory = new XFactory(world)` in each test | `OfficeVersionSaveTestWebAppFactory` (212 call sites), `OfficeQuickCreateTestWebAppFactory` (97), `TodoRegardingTestWebAppFactory` (31) | Per-test state (an in-memory "world" or fresh mocks) is passed to the factory constructor and bound into DI at build. |
| P2 | Class fixture + `WithWebHostBuilder` in a client helper | `InsightEndpointsContractTests.CreateClientWithTid` → 21 tests, 21 hosts | A per-test variation (which claims the fake auth handler issues, one mock) is registered as a DI override, and every `WithWebHostBuilder` call is a new host. These hosts are disposed only with the fixture. 70 sites in 63 files. |
| P3 | Private `Host(...)` / `Arrange(...)` helper returning a new factory | `DocumentEmailIdentity*ContractTests.Host(...)`, `OfficeEntitySearchAuthorizationContractTests.BuildHost` | Same as P1/P2 behind a helper. |
| P4 | Theory rows that each build a host | route-sweep theories over a per-row configuration | Configuration varies per row. |
| P5 | Host started only to resolve a service | `factory.Services.GetRequiredService<T>()` then pure logic | The host is a DI container; no request is sent. (The ledger's request count finds these: a `bff` host that served 0 requests.) |
| P6 | Slim per-test `WebApplication` with one endpoint group | `Api.Finance.ProcedureEndpointsTests` (207 tests, ~0.1 s each) | Already cheap; out of scope. |
| — | Class fixture used as intended | `CommunicationRecordAuthorizationContractTests` (192 tests, 86 s), `RagEndpointsAuthorizationContractTests` | Already one host per class. |

## 4. Design

### 4.1 Principles

1. **Each `dotnet test` process owns its hosts.** A host is an in-memory `TestServer` (no socket, no port, no file,
   no named OS object) created lazily by a fixture inside the test process and disposed when the process's
   collection or class ends. Two sessions, two worktrees, two CI jobs, or two `dotnet test` invocations never see
   each other's hosts. There is no server to start first, no queue, no lock. (§4.6 makes this a checked rule.)
2. **A shared host holds no per-test state.** Everything a test varies — doubles' behaviour, in-memory "worlds",
   which identity calls — lives in objects the fixture creates once, registers once, and **resets before each test**.
   The host's own DI graph is not rebuilt.
3. **No test is weakened or deleted.** Every converted test keeps its arrange, act and assertions. Where a test's
   meaning depends on a fresh host (start-up behaviour, option validation, configuration-dependent registration), it
   keeps its own host and says why in one line (§4.4, "keeps its own host").
4. **Measure every step.** Each phase PR carries the ledger and TRX numbers before and after, for its namespace and
   for its shard.

### 4.2 Tier A — tests that need no host

A test that starts a host but sends no request (P5) only needs the services it resolves. Where the service can be
constructed directly from its real collaborators and doubles at the module boundary, the test becomes a plain test
that builds a `ServiceCollection` from the production module registration (`services.AddXModule(config)`) — not a
hand-wired graph, which would test the harness (ADR-038 B3/B5). Where the test exists to prove the *production*
DI graph (registration, lifetimes, options binding), it stays on a host — it moves to the class's shared host if
there is one.

Expected size: small. The ledger's zero-request `bff` hosts give the exact list (84 hosts: `OfficeSaveConfirmsSuggestedFilingTests` 24, `OfficeSubmissionEmailSaveContractTests` 10, the `Infrastructure.DI.*RegistrationTests` 10, and ~40 singles; §2.3);
each is classified in its phase.

Slim hosts (P6) stay as they are: ~0.5 s each is not worth a change.

### 4.3 Tier B — one host per test class

The default for P1–P3. The class takes the factory as an `IClassFixture<T>` (xUnit already gives each class its
own collection, so classes keep running in parallel exactly as today; tests within a class already run one after
another).

What changes in each converted factory:

| Today | After |
|---|---|
| `new OfficeVersionSaveTestWebAppFactory(world)` — the world is bound into DI at build | The factory registers **slot doubles** once: thin implementations of the boundary interface (`IDataverseService`, `SpeFileStore` seams, `IGraphClientFactory`, …) that forward to `fixture.World`. Each test sets a fresh world: `var world = _fixture.UseNewWorld();` |
| Fresh `Mock<T>` per factory | The mock is created once; the fixture's per-test reset calls `mock.Reset()` and re-applies the class's default setups (the same defaults the factory constructor applies today). |
| `WithWebHostBuilder(b => b.ConfigureTestServices(...))` to vary the caller's claims | The test auth handler reads the per-test identity from the fixture (or from a request header the client sets), so one host serves every identity the class uses. |
| `WithWebHostBuilder` to swap one mock | Same slot double; the test sets the mock it needs. |

Building blocks (one shared copy in `tests/unit/Sprk.Bff.Api.Tests/TestInfrastructure/SharedHost/`, reused by
every converted factory — §9):

- **`SharedHostFixture` contract**: `BeginTest()` resets every registered resettable (slots, mocks, in-memory
  stores — §4.5) and marks the fixture in use; `EndTest()` clears it. A test class gets both by deriving from
  `SharedHostTest<TFixture>` (constructor = `BeginTest`, `Dispose` = `EndTest`).
- **Overlap guard**: `BeginTest()` throws if another test on the same fixture has not ended. Tests in one class or
  collection never overlap in xUnit, so this fires only if someone shares a fixture across parallel collections —
  the misuse that would make state leak silently.
- **`Slot<T>`**: a registered double that forwards to the current test's implementation, and throws a named error
  when a test calls it without setting one (instead of returning a default that might pass a test by accident).

### 4.4 Tier C — tests needing distinct host configuration, grouped into collections

Some variation is real host configuration: a configuration key read at start-up (`Analysis:UseStubResolver`,
`Redis:Enabled`, a feature flag), a different environment, an authentication scheme registered differently, a
module turned on or off. Those cannot be per-test state.

- Tests with the **same** configuration share a host: same class → Tier B; several classes with the same
  factory type and no per-class overrides → an xUnit **collection** (`[Collection("office-version-save host")]` +
  `ICollectionFixture<T>`) so they share one host.
- Tests with a **different** configuration get one host per distinct configuration, created by a factory keyed
  by that configuration, each in its own collection.
- **Keeps its own host**: tests whose assertion is about start-up itself (option validation failing the start,
  `ValidateOnBuild`, a missing setting refusing to boot, hosting-startup behaviour, `TestHostRelease`'s own tests)
  keep one host per test, with a one-line comment naming the reason. The ledger budget (§4.7) lists them.

**Balancing collections against parallelism.** xUnit runs collections in parallel and the tests of one collection
one after another. Grouping classes into one collection trades host starts for lost parallelism. Rule for each
phase:

- Group only classes that share a configuration **and** whose combined warm test time (measured: ledger + TRX after
  Tier B) stays under **60 s on CI**.
- Never let a shard's number of collections fall below **4 × the runner's cores** (16 on the 4-core
  `windows-latest` runner), so collections still fill every core.
- Tier B comes first everywhere; Tier C is applied only where the after-Tier-B measurement shows host starts still
  dominate a shard. It is an optimisation, not a requirement.

A process-wide host shared by classes running *in parallel* (doubles chosen per request through an `AsyncLocal` and
`TestServer.PreserveExecutionContext`) would cut further, but every singleton in the BFF (caches, circuit breakers,
idempotency stores) would then be shared by concurrent tests. **Rejected for R1** — the state-isolation risk is not
worth the last few hundred seconds. Recorded as an option if the measurements after Tier B/C say it is needed.

### 4.5 State isolation

| State | Where it lives | Isolation rule |
|---|---|---|
| Doubles at module boundaries (`Mock<IDataverseService>`, Graph, SPE, Service Bus) | Fixture | Reset by `BeginTest()`; defaults re-applied. |
| In-memory "worlds" (`OfficeVersionSaveWorld`, `OfficeQuickCreateWorld`) | Fixture slot | A new world per test; slot doubles throw when no world is set. |
| `IDistributedCache` / `ITenantCache` (in-memory fallback, `Redis:Enabled=false`) | Host singleton | Test hosts register a resettable in-memory cache; `BeginTest()` clears it. Needed because tests write idempotency marks and "processed" marks (e.g. `MarkFinalizationProcessedAsync`) that a later test in the class must not see. |
| `IMemoryCache`, access caches, tenant caches | Host singleton | Cleared by `BeginTest()` (`MemoryCache.Compact(1.0)` or the cache's own invalidation API). Each converted factory lists the caches it clears; the leak check below catches one that is missed. |
| Resilience pipelines (Polly circuit breakers) | Host singleton | A test that opens a breaker keeps its own host or resets the breaker; the leak check catches it. |
| Hosted services / background workers | Host | Factories already remove `IHostedService` where they double the queue; no change. |
| Per-test data keys | Test | Tests already generate `Guid.NewGuid()` ids; converted tests keep doing so. |
| Process-static state in production code (e.g. IdentityModel's `LogHelper.Logger`) | Process | Already shared by all hosts in the process today; unchanged, and less exposed with fewer hosts. |

**Leak check (must-fire control for isolation).** For every converted class, the phase PR runs the class:
(1) normally, (2) with the test order reversed (an `ITestCaseOrderer` used only for this check), and (3) each test
alone. All three must give the same results. A test that passes only after another test ran (or fails only after
another) has a leak, and the conversion is wrong. This runs once per converted class in its PR, and in the nightly
flake hunt for the whole suite (the reverse-order orderer as a fourth flake-hunt leg — §6.2).

### 4.6 The owner's concern: no shared resource across sessions or runs

Stated as a rule the design keeps and a guard enforces:

- A test host is created **inside the test process** by an xUnit fixture and disposed at the end of its class or
  collection. Its lifetime is bounded by one `dotnet test` run. Twenty sessions running `dotnet test` start twenty
  separate sets of hosts, exactly as today, just far fewer of them each.
- Hosts are `TestServer` instances: requests go through memory, not a port. No fixture listens on a fixed port,
  takes a named mutex or semaphore, writes a fixed-name file, or connects to an out-of-process server started by
  another run.
- Existing exceptions are already process-local and are listed, not changed: WireMock servers (`GraphWireMockFixture`)
  bind a random free port per fixture; the arch tests' `HandshakeOnlyRedis` listens on a random loopback port.
- **Guard (ArchTest, `SharedHostProcessLocalGuardTests`)**: test fixtures in `Sprk.Bff.Api.Tests` and the KEEP folders
  may not call `UseKestrel`/`UseUrls` with a fixed port, construct a named `Mutex`/`Semaphore`/`EventWaitHandle`,
  open a `MemoryMappedFile`, or use a fixed path under `Path.GetTempPath()`. Negative control: a seeded fixture doing
  each is flagged. Positive control: `GraphWireMockFixture` (random port) and a `TestServer` fixture are not.

### 4.7 Keeping it that way (enforcement ladder, CLAUDE.md §16)

| Rule | Mechanism |
|---|---|
| A converted class keeps one host | **Ledger budget** (ArchTest-style guard over a checked-in `tests/unit/Sprk.Bff.Api.Tests/host-budget.json`): the nightly run writes the ledger; a step compares hosts per class with the budget. New classes default to "≤ 1 host per class"; classes that keep a host per test are listed with their reason. Ratchet: a class may go down, never up. Runs nightly (where the ledger is collected), not on every PR, to keep PR CI unchanged in cost. |
| A test class using a `SharedHostFixture` derives from `SharedHostTest<T>` | ArchTest with negative/positive controls. |
| No new `WithWebHostBuilder` inside a test method or a per-test helper | Lint-level source scan (ArchTest) with a ratchet baseline of today's 70 sites, worked down phase by phase. |
| No cross-process shared resource in fixtures | §4.6 guard. |
| Authoring rule | `tests/CLAUDE.md` and `docs/standards/TEST-ARCHITECTURE.md` get the template: "one host per class; per-test state through the fixture's reset" replacing today's `using var factory = new TestWebApplicationFactory();` example — which is itself the per-test-host pattern. |

## 5. Proving the tests still prove what they proved

For every phase PR:

1. **Same tests, same assertions.** The diff changes arrange code only. The test count per class before and after is
   in the PR (TRX).
2. **Must-fire controls.** For each converted namespace, at least three seeded regressions in production code (a
   reverted guard, a wrong status code, a skipped write — chosen from the namespace's own regression tests' bug
   history) are applied locally; the PR lists, per seeded regression, the tests that failed before the conversion and
   the tests that fail after. The two lists must be equal. Seeds are applied on a throwaway branch and never committed.
3. **Leak check** (§4.5) for every converted class.
4. **Full shard green** on CI for the shard that contains the namespace, plus the full local run of the namespace.
5. **Numbers**: hosts started (ledger), test-seconds and wall time (TRX) for the namespace and the shard, before
   and after.

No test is deleted or weakened without the owner's explicit OK in the PR. If a conversion would require weakening an
assertion, the test keeps its own host instead.

## 6. Follow-on effects

### 6.1 PR CI shards (`ci-tier2-advisory.yml`)

Estimated after Tier B (CI test-seconds of the multi-host classes per shard, now → after):
api-office 2,848 → ~630; office-version-save 2,499 → ~540; api-seam 1,287 → ~240; api-insights-integration
1,138 → ~220; rest 945 → ~190; api-ai-finance-external 21 → ~2. Consequences, applied as each phase's numbers come in:

- **Caps**: lower each shard's `timeout-minutes` to ~2× its measured job time after the phase (runaway guard, not a
  budget), instead of the uniform 40.
- **Merge shards**: once `office-version-save` runs in a few minutes, fold it back into `api-insights-integration`
  (it was split out only because of its host cost). Every shard pays ~4.5 min of checkout/restore/build, so each shard
  removed saves ~4.5 runner-minutes per PR run and ~4.5 × 4 per night (3 flake-hunt + 1 coverage). Target: 6 → 4
  shards, decided from measurements in Phase 4, not now.
- **`rest`**: its 41,228 results are mostly sub-50 ms unit tests; the cap problem there is the host-starting classes in
  `AccessControl`, `DataMutation`, `Auth` and `Regression`, which Phase 3 converts.
- `TestShardFilterSyncGuardTests` stays green by changing all three matrices (PR, flake-hunt, coverage) and
  `EXPECTED_SHARDS` in the same PR, as its maintenance procedure says.

### 6.2 Nightly (`nightly-health.yml`)

Same shard changes (sync guard). Add: the ledger run that feeds the host budget (§4.7) — one leg, collected from the
existing coverage run by setting `SPRK_TEST_HOST_LEDGER`, so no extra test run; and the reverse-order leak check as
a flake-hunt leg replacing one of the three identical repeats.

### 6.3 Stop hook (`scripts/quality/task-quality-gate.sh`) and arch tests

The hook's 150 s arch-test timeout is hit because of the IL re-scans (§2.2), not hosts. A separate, small change in
this project: memoize `IlCallScan`'s per-method token resolution (one `ConcurrentDictionary<MethodBase, …>` per process)
so every guard reuses the first scan. Expected: the top four guard classes (1,129 s of 1,920 CI test-seconds) drop to
roughly one scan each. Then measure the hook end to end and set its arch-test cap from the measurement. The arch
tests' must-fire controls are their existing negative-control tests, which must stay green and still fire.

### 6.4 Desktop

Fewer hosts means fewer CPU-seconds per `dotnet test` and smaller test processes (fewer hosts held until fixture
disposal). Nothing about the design adds a shared service or a background process on the machine.

## 7. Phases

Order by measured savings. Each phase: one PR per namespace group, numbers in each PR (§5), full shard green, owner
review of the first PR of Phase 1 before the rest of Phase 1 proceeds.

| Phase | Scope | Est. CI test-seconds saved |
|---|---|---:|
| 0 | Building blocks (§4.3 `SharedHost`), the ledger (already written), leak-check orderer, guards (§4.6, §4.7) with controls, IL-scan memo (§6.3), authoring-rule doc update. No test converted. | 0 (arch tests: est. ~1,000) |
| 1 | `Integration.DataMutation.OfficeVersionSave` (`OfficeVersionSaveTestWebAppFactory`, 212 sites) — the pilot | ~1,960 |
| 2 | `Api.Office` (`OfficeQuickCreateTestWebAppFactory`, `TodoRegardingTestWebAppFactory`, `NoTargetSaveFactory`, …) | ~2,220 |
| 3 | `Api.Insights`, `Api.Documents`, `Api.Memory`, `Api.Workspace`, `Integration.*` remainder | ~1,970 |
| 4 | `AccessControl`, `DataMutation`, `Auth`, `Regression`, `Seam`, `Eval`; then shard rebalance and caps (§6.1) | ~750 + setup minutes |
| 5 | Tier C collections where Phase 1–4 measurements show host starts still dominate; Tier A leftovers | measured then |

## 8. ADR tensions (CLAUDE.md §6.5)

- **ADR-038 / TEST-ARCHITECTURE §2–§5** — no conflict. The tests stay integration tests through the real
  `WebApplicationFactory<Program>` pipeline, doubles stay at module boundaries, nothing moves out of a KEEP path, no
  test is deleted. Path C (comply).
- **TEST-ARCHITECTURE §4 bans `Stopwatch` in tests** — the ledger uses `Stopwatch.GetTimestamp()` to *measure* host
  phases and never asserts on time, which the standard allows ("debug-only logging is fine"). Path C; stated in the
  file header.
- **`tests/CLAUDE.md` authoring template** shows a per-test `using var factory = new TestWebApplicationFactory();` —
  the pattern this project removes. Updated in Phase 0 (a template change, not an ADR change).

## 9. Component justification (CLAUDE.md §11)

| New surface | Existing | Extension? | Cost of doing nothing |
|---|---|---|---|
| `TestHostStartLedger` (test assembly) | `TestHostRelease` / `TestOutboundNetworkGuard` hosting startups | Uses the same hosting-startup mechanism; a separate file because it is opt-in measurement, not a fix | No per-class host count exists; phases could not show their effect or be held by a budget. |
| `SharedHost` building blocks (fixture contract, `Slot<T>`, overlap guard) | Each factory's own constructor/`ConfigureTestServices`; `BootedBffCollection` in ArchTests | One shared copy instead of ~60 factories each inventing reset logic | Each conversion would hand-roll reset and isolation, and a missed reset leaks state silently. |
| Ledger budget + guards | `TestShardFilterSyncGuardTests` (similar CI-config guard) | Same ArchTest style | The per-test-host pattern comes back with the next new test class. |
| Leak-check orderer | none | — | No evidence that a shared host does not leak state between tests. |

No production (`src/`) code changes are planned. If a conversion needs a production seam, that task states it and
follows `.claude/constraints/bff-extensions.md`.

<hot-path-declaration>
BFF: N (tests only; any production seam needed is declared in its task)
SpaarkeAi: N
CI Workflows: Y (`ci-tier2-advisory.yml`, `nightly-health.yml` shard matrices and caps)
Skill Directives: N (`tests/CLAUDE.md` and `docs/standards/TEST-ARCHITECTURE.md` authoring template only)
</hot-path-declaration>

## 10. Risks and known limits

| Risk | Mitigation |
|---|---|
| A reset misses a singleton and a later test passes because of an earlier one | Leak check per class (§4.5) and nightly reverse-order leg; slot doubles throw when unset. |
| A test that should fail now passes because shared state hides the regression | Must-fire controls per phase (§5.2). |
| Lost parallelism makes a shard slower | Tier B keeps today's parallelism; Tier C only within the §4.4 limits, with measurements. |
| Conflicts with other sessions editing the same test files | Phase PRs are per namespace and small; `conflict-check` before each; the Office test files are shared with active projects (uac-r2, provisioning-r1), so each phase PR announces itself in the shared notes. |
| Local numbers are not CI numbers | CI TRX is the deciding measure; local ledger gives host counts, which do not depend on the machine. |

## 11. Owner decisions requested

1. **Approve the approach**: Tier B (host per class) everywhere first; Tier C (collections) only where measured;
   no process-wide parallel shared host in R1.
2. **Phase 1 pilot = OfficeVersionSave**, owner review of its PR before Phase 1 continues into other namespaces.
3. **Guards**: ledger budget nightly (not per PR); ratchet on `WithWebHostBuilder` in tests.
4. **Include the arch-test IL memo (§6.3)** in this project (it is the actual cause of the Stop-hook timeout).

## 12. Success criteria

- Full-BFF host starts per full run: from 1,215 to ≤ 450 (≈ one per class plus listed exceptions), measured by the ledger.
- CI test-seconds for `Sprk.Bff.Api.Tests`: 14,314 → ≤ 8,000 after Phase 4 (estimate ~7,400).
- No shard cancelled at its cap on master for 7 consecutive days; caps lowered to ~2× measured.
- Stop hook arch-test step completes within its cap after one BFF `.cs` edit.
- Test count unchanged except for owner-approved changes; every phase PR shows equal must-fire lists.
