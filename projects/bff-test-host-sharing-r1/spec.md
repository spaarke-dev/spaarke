# BFF test host sharing R1 - AI Implementation Specification

> **Status**: Ready for Implementation
> **Created**: 2026-12-09
> **Source**: design.md (owner-approved 2026-12-09: "Approve, start R1")

## Executive Summary

The BFF test suite (`tests/unit/Sprk.Bff.Api.Tests`, ~61k results) spends most of its time starting in-memory BFF
hosts: a full local run starts 1,215 `WebApplicationFactory<Program>` hosts, and the 113 classes that start more than
one use 8,738 of 14,314 CI test-seconds. This project moves those tests to one host per test class (or per group of
classes with identical configuration), owned by the `dotnet test` process that runs them, with per-test state reset by
the fixture — without weakening or deleting any test and without creating any resource shared between sessions or runs.
The arch-test workstream (W-ARCH, design §13) is complete; its one open item is the Tier 1 cap lowering.

## Scope

### In Scope

- **W-ARCH — DONE** (recorded, no further work except FR-14): R1 `IlCallScan.SourceMethod` cache (#4005), R4 one full
  arch run per PR (#4011), R3 per-process source snapshot (#4015), R5 Stop gate builds before the timed run (#4014).
- **Phase 0** — building blocks in `tests/unit/Sprk.Bff.Api.Tests/TestInfrastructure/SharedHost/` (`SharedHostFixture`
  contract, `SharedHostTest<T>` base, overlap guard, `Slot<T>`), reverse-order leak-check orderer, the host-start
  ledger (already written) wired for budgets, the guards of design §4.6/§4.7, and the authoring-template update.
- **Phase 1 (pilot)** — `Integration.DataMutation.OfficeVersionSave` (`OfficeVersionSaveTestWebAppFactory`, 212 call
  sites). Owner reviews this PR before Phase 1 continues.
- **Phase 2** — `Api.Office` (`OfficeQuickCreateTestWebAppFactory`, `TodoRegardingTestWebAppFactory`, `NoTargetSaveFactory`, …).
- **Phase 3** — `Api.Insights`, `Api.Documents`, `Api.Memory`, `Api.Workspace`, remaining `Integration.*`.
- **Phase 4** — `AccessControl`, `DataMutation`, `Auth`, `Regression`, `Seam`, `Eval`; then shard rebalance and caps
  (`ci-tier2-advisory.yml`, `nightly-health.yml`).
- **Phase 5** — Tier C collections where Phase 1–4 measurements show host starts still dominate; Tier A leftovers.
- Tier A (no host) only for the ledger's zero-request hosts whose test does not exist to prove the production DI graph.

### Out of Scope

- Any production (`src/**`) change. A conversion that would need a production seam stops and is raised in its task.
- Slim per-test `WebApplication` hosts (pattern P6, ~0.5 s each).
- A process-wide host shared by classes running in parallel (`AsyncLocal` + `PreserveExecutionContext`) — rejected for R1 (design §4.4).
- Test projects other than `Sprk.Bff.Api.Tests` and the KEEP folders compiled into it (`Sprk.Bff.Api.IntegrationTests`,
  `Spe.Integration.Tests`, ControlPlane tests, …) and migrating existing per-file `Reset()` fixtures there.
- Deleting or weakening any test, or changing any assertion, without the owner's explicit OK in the PR.
- Changing `.claude/settings.json` (hook timeouts) or the Stop gate again.

### Affected Areas

- `tests/unit/Sprk.Bff.Api.Tests/TestInfrastructure/` — new `SharedHost/` building blocks; `TestHostStartLedger.cs` (exists).
- `tests/unit/Sprk.Bff.Api.Tests/**` and `tests/integration/{contract,data-mutation,auth,regression,seam,tenant}/**` — converted factories and test classes, per phase.
- `tests/unit/Sprk.Bff.Api.Tests/Infrastructure/Cache/InMemoryTenantCache.cs` — extended with a clear (reuse scan #4).
- `tests/Spaarke.ArchTests/` — new guards (process-local fixtures, `SharedHostTest<T>` derivation, `WithWebHostBuilder` ratchet).
- `tests/unit/Sprk.Bff.Api.Tests/host-budget.json` — new checked-in budget.
- `.github/workflows/ci-tier2-advisory.yml`, `.github/workflows/nightly-health.yml` — shard matrices, caps, ledger leg, reverse-order leg (keep `TestShardFilterSyncGuardTests` green).
- `.github/workflows/ci-tier1-blocking.yml` — arch-tests cap 30 → 15 min (FR-14).
- `tests/CLAUDE.md`, `docs/standards/TEST-ARCHITECTURE.md` — authoring template.

## Requirements

### Functional Requirements

1. **FR-01 Shared host contract**: a `SharedHostFixture` contract whose `BeginTest()` resets every registered resettable
   (slots, mocks, in-memory stores, caches) and marks the fixture in use, and whose `EndTest()` clears it; a
   `SharedHostTest<TFixture>` base calls them from its constructor and `Dispose`. - Acceptance: a test that leaves
   state in any registered resettable does not see it in the next test of the class (control test proves it); a
   fixture with no resettables registered still works.
2. **FR-02 Overlap guard**: `BeginTest()` throws a named error if another test on the same fixture has not ended. -
   Acceptance: a seeded test that begins twice without ending fails with that error (must-fire); normal sequential
   tests never hit it (must-not-fire).
3. **FR-03 `Slot<T>`**: a double registered once in DI that forwards to the current test's implementation and throws a
   named error naming `T` when the test set none. - Acceptance: unset slot call fails with the named error; set slot
   forwards; `BeginTest()` unsets it.
4. **FR-04 Tier B conversion**: each converted factory starts one host per test class (or per collection, FR-06), with
   per-test variation moved into slots, mock resets with re-applied class defaults, and a header/fixture-driven
   identity in the existing test auth handler (pattern in reuse scan #9). - Acceptance: the ledger shows ≤ 1 host per
   converted class except listed "keeps its own host" tests; test count and names per class unchanged (TRX).
5. **FR-05 Keeps its own host**: tests whose assertion is about start-up itself (option validation failing start,
   `ValidateOnBuild`, a missing setting refusing to boot, hosting-startup behaviour, `TestHostRelease`'s own tests)
   keep one host per test with a one-line comment naming the reason. - Acceptance: each is listed in `host-budget.json` with that reason.
6. **FR-06 Tier C collections**: classes with identical host configuration may share one host through an xUnit
   collection only when their combined warm CI test time is < 60 s and the shard keeps ≥ 4 × runner cores collections. -
   Acceptance: each collection's PR shows both numbers; applied only after the class's Tier B numbers are in.
7. **FR-07 Tier A**: a ledger zero-request host whose test does not exist to prove the production DI graph becomes a
   test over a `ServiceCollection` built from the production module registration (`services.AddXModule(config)`),
   never a hand-wired graph. - Acceptance: tests that prove registration/lifetimes/options binding stay on a host.
8. **FR-08 Leak check**: a reverse-order `ITestCaseOrderer` (test-only) and a procedure that runs each converted class
   normally, reversed, and each test alone. - Acceptance: identical results in all three for every converted class,
   shown in its PR.
9. **FR-09 Must-fire equivalence**: per converted namespace group, ≥ 3 seeded production regressions (applied on a
   throwaway branch, never committed) fail the same tests before and after conversion. - Acceptance: the PR lists,
   per seed, the failing tests before and after; the lists are equal.
10. **FR-10 Process-local guard** (`SharedHostProcessLocalGuardTests`, ArchTest): fixtures in `Sprk.Bff.Api.Tests` and
    the KEEP folders do not use a fixed Kestrel port/`UseUrls`, a named `Mutex`/`Semaphore`/`EventWaitHandle`, a
    `MemoryMappedFile`, or a fixed path under `Path.GetTempPath()`. - Acceptance: seeded fixture for each is flagged;
    `GraphWireMockFixture` (random port) and a `TestServer` fixture are not.
11. **FR-11 Derivation guard**: a test class that uses a `SharedHostFixture` derives from `SharedHostTest<T>`. -
    Acceptance: negative and positive controls.
12. **FR-12 `WithWebHostBuilder` ratchet**: a source-scan ArchTest with a baseline of today's sites (~70 in 63 files)
    fails on a new `WithWebHostBuilder` inside a test method or per-test helper; known sites are listed and worked down
    phase by phase. - Acceptance: must-fire (new site) and must-not-fire (baseline site, class-fixture construction) controls.
13. **FR-13 Host budget**: `host-budget.json` lists hosts per class (default ≤ 1; exceptions with reason); a nightly
    step compares the ledger (collected from the existing coverage run with `SPRK_TEST_HOST_LEDGER`) with the budget.
    Ratchet: a class may go down, never up. - Acceptance: a class over budget fails the nightly step; PR CI cost unchanged.
14. **FR-14 Tier 1 arch cap**: lower `arch-tests` `timeout-minutes` 30 → 15 after 7 consecutive days of measured
    green Tier 1 runs. - Acceptance: the PR cites the 7-day run durations (max ≤ 7.5 min).
15. **FR-15 CI follow-on**: after each phase, lower affected shards' `timeout-minutes` to ~2× measured job time; in
    Phase 4, decide from measurements whether to merge shards (target 6 → 4); nightly gets the reverse-order leg
    (replacing one of three identical flake-hunt repeats). - Acceptance: `TestShardFilterSyncGuardTests` green;
    all three matrices and `EXPECTED_SHARDS` changed in one PR.
16. **FR-16 Authoring template**: `tests/CLAUDE.md` and `docs/standards/TEST-ARCHITECTURE.md` show "one host per class;
    per-test state through the fixture's reset" instead of the per-test `using var factory = new ...()` example. -
    Acceptance: Phase 0 PR; Last Reviewed stamps updated.

### Non-Functional Requirements

- **NFR-01 No shared resource**: every host is an in-memory `TestServer` created and disposed inside one `dotnet test`
  process; no fixture listens on a fixed port, takes a named OS object, or writes a fixed-name file (FR-10 enforces).
- **NFR-02 No weakening**: test count, names and assertions per class unchanged; any exception needs the owner's OK in the PR.
- **NFR-03 Measured**: every phase PR carries ledger host counts and TRX test-seconds/wall for its namespace and shard, before and after.
- **NFR-04 Parallelism kept**: Tier B keeps today's class-level parallelism; Tier C only within FR-06's limits.
- **NFR-05 Small PRs**: one PR per namespace group; `conflict-check` before each; Office test files are shared with
  active projects (uac-r2, provisioning-r1), so each phase PR is announced in the shared notes folder.

## Technical Constraints

### Applicable ADRs

- **ADR-038** (Testing strategy): KEEP paths deletion-protected; integration-first through `WebApplicationFactory<Program>`;
  mock at module boundaries; bans B1–B17 (notably B3 DI-registration tests, B5 mocking own collaborators); `TimeProvider` over `Stopwatch`.
- **ADR-038 Amendment A1**: `tests/Spaarke.ArchTests/**` is a KEEP path; every guard has negative and positive controls,
  reasons for allowlist entries, and its maintenance procedure in the file.
- **ADR-052** — not applicable (no background work).

### MUST Rules (from ADRs)

- ✅ MUST keep converted tests integration tests through the real `WebApplicationFactory<Program>` pipeline.
- ✅ MUST mock only at module boundaries (`IDataverseService`, Graph, SPE, Service Bus seams), as today.
- ✅ MUST keep every file under a KEEP path, or replace it in the same PR.
- ✅ MUST give every new ArchTest guard negative and positive controls and an in-file maintenance procedure.
- ✅ MUST state, in each task's acceptance criteria, which behaviours and edge cases are in test scope — never a numeric test count (testing constraints §2b).
- ✅ MUST delete a reliability-registry entry in the same PR that makes its test deterministic (testing constraints §2a).
- ❌ MUST NOT use `Stopwatch`, `DateTime.UtcNow` or `Task.Delay` in tests (the ledger's measurement-only `Stopwatch.GetTimestamp()` is the recorded Path C exception, see ADR Tensions).
- ❌ MUST NOT write new DI-registration tests (B3) when moving a test to Tier A.
- ❌ MUST NOT reflect into non-public members (B8; `InternalsVisibleTo` allowed).

### Existing Patterns to Follow

- One host per class with a fixture reset: `tests/integration/contract/Api/Communication/CommunicationRecordAuthorizationHost.cs` (`Reset()` :86).
- Switchable double: `tests/integration/Shared/Ai/SwitchableRetrievalAccessTrim.cs` (generalised as `Slot<T>`, but throwing when unset).
- Header-driven test identity: `tests/integration/Sprk.Bff.Api.IntegrationTests/Admin/AdminJobsIntegrationFixture.cs:274` (`X-Test-Role`).
- Hosting-startup test infrastructure: `TestInfrastructure/TestHostStartLedger.cs`, `TestHostRelease.cs`.
- Ratchet guard: `tests/Spaarke.ArchTests/CurrentVersionReaderRatchetTests.cs`; fixture-shape guard: `TestHostCredentialGuardTests.cs`; shared scan: `SourceScan.cs` (`ReadText`/`ReadLines`).
- Shard sync: `TestShardFilterSyncGuardTests` maintenance procedure.

## Placement & New Components (per CLAUDE.md §10 / §11)

### Hot-Path Declaration

Canonical copy in design.md (present).

```xml
<hot-path-declaration>
  <bff>N</bff>
  <spaarkeai>N</spaarkeai>
  <ci-workflows>Y</ci-workflows>
  <skill-directives>N</skill-directives>
  <root-claude-md>N</root-claude-md>
</hot-path-declaration>
```

BFF = N: tests only. A conversion needing a production seam states it in its task and follows `.claude/constraints/bff-extensions.md`.

### New Components (§11 three-question gate)

| New component | Existing overlap (`notes/reuse-scan.md`) | Can extend instead? | Cost-of-doing-nothing (concrete failure) |
|---|---|---|---|
| `SharedHostFixture` contract + `SharedHostTest<T>` base + overlap guard | ~20 per-file `Reset()` fixtures (scan #1), no shared contract | No: none is a reusable base; each is private to its file | Each of ~60 factory conversions hand-rolls reset and isolation; a missed reset leaks state between tests silently. |
| `Slot<T>` | `SwitchableRetrievalAccessTrim.cs:13` (scan #2) | Partly: modelled on it, generalised; it is single-interface and defaults to permit-all | Per-test worlds/mocks cannot be swapped without a new host, and an unset double returning a default can make a test pass by accident. |
| Reverse-order `ITestCaseOrderer` | none found (scan #5) | — | No evidence that a shared host does not leak state between tests (FR-08). |
| `SharedHostProcessLocalGuardTests` | `TestHostCredentialGuardTests.cs:81` (sibling shape guard) | No: different invariant; same file style | Nothing stops a later fixture from introducing a fixed port or named mutex that sessions would queue on (owner concern). |
| `SharedHostTest<T>` derivation guard | none | — | A class using a shared fixture without the base skips the reset and overlap guard. |
| `WithWebHostBuilder` ratchet | `CurrentVersionReaderRatchetTests` pattern; `Adr038TestBanGuardTests` (scan #7) | Pattern reused; not folded into the ADR-038 guard (not an ADR-038 ban) | The per-test-host pattern returns with the next new test class. |
| `host-budget.json` + nightly comparison | none (scan #8) | — | No measured hold on host counts; regressions are seen only as slower shards weeks later. |
| `InMemoryTenantCache` clear | `InMemoryTenantCache.cs:19` (scan #4) | **Yes — extend** | Tenant-cache marks written by one test would be visible to the next on a shared host. |
| `TestHostStartLedger` | exists (scan #6) | Reused as is | — |

## ADR Tensions (per CLAUDE.md §6.5)

| ADR | Rule challenged | Conflict | Path | Rationale |
|---|---|---|---|---|
| ADR-038 / TEST-ARCHITECTURE §4 | "Banned in tests: `Stopwatch` …" | `TestHostStartLedger` uses `Stopwatch.GetTimestamp()` to measure host phases | C | It measures and never asserts on time; the standard allows debug-only measurement. Stated in the file header; no test depends on it. |
| ADR-038 / TEST-ARCHITECTURE §2–§5 | Integration-first; doubles at module boundaries; KEEP deletion protection | None expected: tests stay integration tests through the real pipeline | C | Conversion changes arrange code only; FR-09 proves equivalence. |
| `tests/CLAUDE.md` authoring template | Template shows a per-test `using var factory = new TestWebApplicationFactory();` | The template is the pattern this project removes | C (template change, not an ADR change) | Updated in Phase 0 (FR-16). |

## Success Criteria

1. [ ] Full-BFF host starts per full local run: 1,215 → ≤ 450 (≈ one per class plus listed exceptions) - Verify by: ledger run (`SPRK_TEST_HOST_LEDGER`).
2. [ ] CI test-seconds for `Sprk.Bff.Api.Tests`: 14,314 → ≤ 8,000 after Phase 4 - Verify by: TRX of a master Tier 2 run.
3. [ ] No unit-test shard cancelled at its cap on master for 7 consecutive days after Phase 4; caps ~2× measured - Verify by: workflow run history.
4. [ ] Test count unchanged except owner-approved changes; every phase PR shows equal must-fire lists and a clean leak check - Verify by: PR evidence (FR-08, FR-09).
5. [ ] Guards FR-10–FR-13 green with must-fire and must-not-fire controls - Verify by: ArchTests / nightly step.
6. [ ] Tier 1 arch-tests cap back to 15 min - Verify by: FR-14 PR. *(W-ARCH targets already met: Tier 1 arch job 6 m 48 s on #4005; one run per PR; Stop gate completes in 360 s.)*

## Dependencies

### Prerequisites

- `TestHostStartLedger` (commit cdce5ab5dd, on this branch) — Phase 0 lands it on master with the building blocks.
- Baseline: `notes/baseline-2026-12-09.md` (per-class host counts and CI timings).

### External Dependencies

- Owner review of the Phase 1 pilot PR before Phase 1 continues (design §7).
- Coordination with sessions editing Office test files (uac-r2, provisioning-r1) via the shared notes folder.
- CI runners: unit shards on `ubuntu-latest` since #3993 (design §4.4's "4-core windows-latest" now reads "the runner's cores").

## Owner Clarifications

| Topic | Question | Answer | Impact |
|-------|----------|--------|--------|
| Approach | Tier B (host per class) everywhere first; Tier C only where measured; no process-wide parallel host in R1? | Approved (design §11.1, 2026-12-09) | FR-04, FR-06; parallel shared host out of scope |
| Pilot | Phase 1 pilot = OfficeVersionSave, owner review before Phase 1 continues? | Approved (§11.2) | Phase 1 gate |
| Guards | Ledger budget nightly (not per PR); ratchet on `WithWebHostBuilder`? | Approved (§11.3) | FR-12, FR-13 |
| Arch tests | R1–R5 and the cap plan | Approved (§11.4); R1–R5 merged (#4005, #4011, #4015, #4014) | FR-14 only remains |
| Sharing | No single shared resource that sessions queue or conflict on | Owner requirement (2026-12-09) | NFR-01, FR-10 |

## Assumptions

- **Must-fire scope (FR-09)**: Assuming the seeded-regression comparison runs only the converted classes (not the whole
  shard) before and after, three seeds per namespace group - affects each phase's verification cost.
- **Local LFS corpus**: Assuming local verification excludes the ~1,089 tests that need the Git LFS `.docx` corpus
  identically before and after (they fail the same way in both), and CI is the deciding run - affects local evidence in PRs.
- **`Infrastructure.DI.*RegistrationTests`** (10 zero-request hosts, B3-shaped): Assuming they stay as they are
  (moved to a class host if their class gets one, never deleted) - affects Tier A scope; deletion would need the owner's OK.
- **Runner cores (FR-06)**: Assuming "≥ 4 × runner cores" uses the current `ubuntu-latest` core count - affects collection grouping.
- **Reverse-order leg (FR-15)**: Assuming it replaces one of the three identical flake-hunt repeats rather than adding runner minutes - affects nightly cost.

## Unresolved Questions

- [ ] Shard merge target (6 → 4) - Blocks: Phase 4 shard rebalance only; decided from Phase 1–3 measurements, not now.
- [ ] Whether Tier C collections are needed at all - Blocks: Phase 5 only; decided from after-Tier-B measurements.

---

*AI-optimized specification. Original design: design.md*
