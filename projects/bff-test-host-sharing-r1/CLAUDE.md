# BFF Test Host Sharing R1 — project operating manual

> Read with `current-task.md` (current state). Repo-wide rules are in root `CLAUDE.md`; this file holds only what is specific to this project. Guidance: `.claude/skills/project-setup/references/claudemd-template.md`.

## 1. Scope and status

Moves host-starting tests in `tests/unit/Sprk.Bff.Api.Tests` (and the KEEP folders compiled into it) from one
`WebApplicationFactory<Program>` host per test to one host per test class (Tier B) or per collection of identically
configured classes (Tier C, only where measured), owned by the `dotnet test` process, with per-test state reset by
the fixture. Adds the building blocks, guards, host budget and CI shard/cap changes that go with it, plus the one
W-ARCH leftover (FR-14, Tier 1 arch cap). **Out of scope:** any `src/**` change, slim per-test `WebApplication` hosts
(P6), a process-wide host shared by parallel classes, other test projects (`Sprk.Bff.Api.IntegrationTests`,
`Spe.Integration.Tests`, ControlPlane tests), `.claude/settings.json` and the Stop gate. W-ARCH R1–R5 are done
(#4005, #4011, #4015, #4014) — no tasks for them.

Status: see `tasks/TASK-INDEX.md` and `current-task.md`. Spec: `spec.md`. Design: `design.md`. Plan: `plan.md`.
Per-conversion evidence and PR steps: `notes/conversion-procedure.md`.

Task map: Phase 0 building blocks/guards 001–008 · Phase 1 pilot OfficeVersionSave 010–014 + close-out 019 ·
Phase 2 Api.Office 020–025 + 029 · Phase 3 Insights/Documents/Memory/Workspace/Integration/Api rest 030–036 + 039 ·
Phase 4 DataMutation/AccessControl+Auth/Regression+Eval 040–042 + shard rebalance 043 · Phase 5 Tier C/Tier A/final
050, 051, 059 · FR-14 cap 060 · wrap-up 090. Next action: wave 0-1 (001, 002, 004).

## 2. Binding rules for this project

- MUST keep converted tests integration tests through the real `WebApplicationFactory<Program>` pipeline; doubles only at module boundaries (`IDataverseService`, Graph, SPE, Service Bus seams) as today (ADR-038; NFR-02).
- MUST NOT delete or weaken any test, or change any assertion, without the owner's explicit OK in the PR. If a conversion would need it, the test keeps its own host instead (NFR-02, design §5).
- MUST NOT change production code (`src/**`). A conversion that needs a production seam STOPS and escalates (spec Out of Scope).
- MUST NOT create any resource shared across sessions or runs: no fixed port/`UseUrls`, named `Mutex`/`Semaphore`/`EventWaitHandle`, `MemoryMappedFile`, or fixed path under `Path.GetTempPath()` (NFR-01, FR-10).
- MUST derive every test class that uses a `SharedHostFixture` from `SharedHostTest<TFixture>` (FR-11); every slot a test calls must be set by that test (FR-03).
- MUST keep "keeps its own host" tests (start-up assertions: option validation, `ValidateOnBuild`, missing setting refusing boot, hosting-startup behaviour, `TestHostRelease`'s own tests) on a host per test with a one-line comment naming the reason (FR-05).
- MUST NOT write new DI-registration tests (B3) when moving a test to Tier A; tests that prove registration/lifetimes/options binding stay on a host (FR-07). `Infrastructure.DI.*RegistrationTests` stay; never deleted.
- MUST NOT use `Stopwatch`, `DateTime.UtcNow` or `Task.Delay` in tests (the ledger's measurement-only `Stopwatch.GetTimestamp()` is the recorded Path C exception).
- MUST give every new ArchTest guard negative and positive controls, a reason per baseline/allowlist entry, and its maintenance procedure in the file (ADR-038 A1).
- MUST state test scope in acceptance criteria as behaviours/edge cases, never a numeric count (testing constraints §2b); delete a reliability-registry entry in the PR that makes its test deterministic (§2a).
- Every conversion PR carries (NFR-03, FR-08, FR-09): ledger host counts and TRX test count/names/test-seconds/wall per class, before and after; leak check normal / reversed / each test alone, identical; ≥ 3 seeded production regressions with equal failing-test lists before and after (seeds never committed).
- Ratchet baseline (`WithWebHostBuilder`): each conversion PR removes only its own entries; never removes blank separator lines; never adds an entry. `host-budget.json`: edited only by serial close-out tasks (005, 019, 029, 039, 043, 059); conversion tasks write proposals to `notes/host-budget/{task-id}.md`.
- Any task touching `.github/workflows/*` runs `conflict-check` first and changes all three shard matrices and `EXPECTED_SHARDS` together when it changes a shard (FR-15, `TestShardFilterSyncGuardTests`).
- Deferred work and newly found issues: `/project-defer-issue-tracking` writes `notes/defer-issues.md` AND a GitHub issue — never one without the other.

ADR tensions approved for this project (root CLAUDE.md §6.5; spec.md "ADR Tensions"):
- ADR-038 / TEST-ARCHITECTURE §4 (`Stopwatch` ban) — Path C — the ledger measures with `Stopwatch.GetTimestamp()` and never asserts on time; stated in the file header.
- ADR-038 / TEST-ARCHITECTURE §2–§5 (integration-first, boundary doubles, KEEP protection) — Path C — conversion changes arrange code only; FR-09 proves equivalence.
- `tests/CLAUDE.md` authoring template (per-test `using var factory = new …()`) — Path C (template change, not an ADR change) — updated in Phase 0 (FR-16; tasks 006, 007).

## 3. Owner directives and standing decisions

- 2026-12-09 — Design approved ("Approve, start R1"): Tier B first everywhere; Tier C only where measured; no process-wide parallel host in R1 (design §11.1).
- 2026-12-09 — No single shared resource that sessions queue or conflict on (owner requirement; NFR-01, FR-10).
- 2026-12-09 — Pilot = OfficeVersionSave; the owner reviews the pilot PR (task 010) before Phase 1 continues (tasks 011–014 gated).
- 2026-12-09 — Host budget checked nightly, not per PR; `WithWebHostBuilder` ratchet in tests (design §11.3).
- 2026-12-09 — FR-14 cap lowering only after 7 consecutive days of measured green Tier 1 runs (max ≤ 7.5 min), not before 2026-12-16.
- Rationale log: `notes/decisions.md`.

## 4. Coordination

- **unified-access-control-r2, customer-provisioning-orchestration-r1** — also edit Office test files (`tests/integration/contract/Api/Office/**`, `tests/integration/data-mutation/OfficeVersionSave/**`). Announce every Office PR (open and merge) in the coordinator's shared notes: `%APPDATA%\Claude\side-session-notes\local_7cd3e8bf-8e3d-4409-b2a8-ecf96c43230b\bff-test-host-sharing-r1.md`.
- **CI workflow owners** (uac-r2, code-quality-and-assurance-r3, customer-provisioning-orchestration-r1, spaarke-intake-pipeline-r1, others with ci-workflows = Y) — `conflict-check` before every change to `ci-tier2-advisory.yml`, `nightly-health.yml`, `ci-tier1-blocking.yml`.
- **Quality-alert triage** — a scheduled owner session fixes `quality-alert` issues; do not take those fixes over; check for its fix PR/claim first.
- **Office base factory** (`OfficeEndpointsContractTests.cs`: `OfficeTestWebAppFactory`, `TestAuthHandler`, `OfficeVersionSaveWorld`, `OfficeVersionSaveTestWebAppFactory`) — edited only by 010 (Phase 1) and 023 (Phase 2). Any other task that needs a change there STOPS and escalates.
- **Quick-create factory** (`OfficeQuickCreateContractTests.cs`) — edited only by 020; consumers elsewhere consume its shared mode.

## 5. Environment and live actions

- No deployment and no live environment: tests and CI only. No Dataverse, Azure or tenant action in this project.
- PRs: open them per `notes/conversion-procedure.md`; do not merge unless the owner says so in chat.
- Parallel conversion tasks each run in their own worktree/branch/PR, created explicitly from current master (Agent `isolation: worktree` bases on master, not this branch). Remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1`. TASK-INDEX/POML status updates are made in this project worktree.
- At most 3 conversion agents at once (each builds the test project on a desktop shared by ~20 sessions; agent-cost rule 5).
- Seeded regressions (FR-09) are applied on a throwaway branch/worktree and never committed or pushed.

## 6. Gotchas — do not re-learn

- 2026-12-09 — Fresh worktree lacks `node_modules` → pre-commit prettier fails. Fix: `export PATH=/c/code_files/spaarke/node_modules/.bin:$PATH` before commit.
- 2026-12-09 — Working tree is CRLF (eol=crlf) → normalise line endings before `dotnet format --verify-no-changes`, or it reports every file.
- 2026-12-09 — ~1,089 tests need the Git LFS `.docx` corpus and fail identically locally before and after; compare only the converted classes and let CI decide.
- 2026-12-09 — Never bare `git stash` (stack shared by every worktree); use a WIP commit.
- 2026-12-09 — In Bash heredocs, a `\\n` inside Python source becomes a real newline; use `chr(92)` or the Edit tool.
- 2026-12-09 — `OfficeVersionSaveTestWebAppFactory` lives in `tests/integration/contract/Api/Office/OfficeEndpointsContractTests.cs` (with the base factory, `TestAuthHandler` and the world) and has consumers in Api.Office, RecordOwnership, DocumentModifiedByPerson, regression and TestInfrastructure: keep the per-test constructor working until every consumer is converted.
- 2026-12-09 — A factory made with `WithWebHostBuilder` is a new host that lives until its parent fixture is disposed; marks written through the parent are invisible to it (see `MarkFinalizationProcessedAsync` remarks).
- 2026-12-09 — `gh pr checks` shows Tier 2 shards PASS even when tests failed both passes; read the job annotations/verdict before calling a shard green.
- 2026-12-09 — PR bodies: write "see #N", never "fixes #N" for PR references (a closing keyword closed a sibling PR).
- 2026-12-11 — Local Pester: the user-installed Pester 6.2.0 fails every test file (Export-ModuleMember inside Pester); run the script tests with `Import-Module Pester -RequiredVersion 5.7.1` first.
- 2026-12-09 — Arch-test TRX durations of the pwsh-parity guards are queueing, not work (design §13 R2) — do not chase them.

## 7. Key documents

- `spec.md` · `design.md` · `plan.md` · `notes/conversion-procedure.md` · `notes/baseline-2026-12-09.md` · `notes/reuse-scan.md` · `notes/decisions.md` · `notes/defer-issues.md` (created on first use)
- Applicable ADRs: ADR-038 (`docs/adr/ADR-038-testing-strategy.md`, Amendments A1–A3); `.claude/constraints/testing.md` §1, §2a, §2b; `docs/standards/TEST-ARCHITECTURE.md`. ADR-052 not applicable.
- Skills: task-execute, code-review, adr-check, conflict-check, ci-cd, test-diet (090), context-handoff.
- Related projects: unified-access-control-r2, customer-provisioning-orchestration-r1 (Office test files); code-quality-and-assurance-r3 (CI).
