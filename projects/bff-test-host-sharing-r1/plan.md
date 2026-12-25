# Project Plan: BFF Test Host Sharing R1

> **Last Updated**: 2026-12-09
> **Status**: Ready for Tasks
> **Spec**: `spec.md` (in the project folder) · **Design**: `design.md` (owner-approved 2026-12-09)

---

## 1. Executive Summary

**Purpose**: cut the time `Sprk.Bff.Api.Tests` spends starting in-memory BFF hosts by moving host-starting tests to
one host per test class (or per collection of identically configured classes), without weakening or deleting any
test and without any resource shared between sessions or runs.

**Scope**:
- Phase 0 building blocks, leak-check tooling, guards, host budget, authoring template (FR-01..03, FR-08, FR-10..13, FR-16)
- Namespace-by-namespace Tier B conversions with measured evidence (FR-04, FR-05, FR-08, FR-09), Phases 1–4
- CI shard caps and rebalance (FR-15); Tier C collections and Tier A leftovers (FR-06, FR-07), Phase 5
- W-ARCH leftover: Tier 1 arch-tests cap 30 → 15 min (FR-14)

**Timeline**: no dates set by this plan (owner controls the timeline) | **Estimated Effort**: ~95–130 hours across 38
tasks (2–4 h each), plus owner review time for the pilot PR and CI wait time between phases.

---

## 2. Architecture Context

### Design Constraints

**From ADRs** (must comply):
- **ADR-038** (testing strategy): converted tests stay integration tests through the real `WebApplicationFactory<Program>` pipeline; doubles only at module boundaries; KEEP paths deletion-protected; bans B1–B17 (notably B3 DI-registration tests, B5 mocking own collaborators, B8 reflection into non-public members); `TimeProvider` over `Stopwatch`/`DateTime.UtcNow`/`Task.Delay`.
- **ADR-038 Amendment A1**: every new ArchTest guard has negative and positive controls, a reason per allowlist/baseline entry, and its maintenance procedure in the file.
- **ADR-038 Amendment A3**: orphan rule — no test file leaves a KEEP path without a same-PR replacement.
- **Testing constraints §2a / §2b** (`.claude/constraints/testing.md`): reliability-registry entry deleted in the PR that makes its test deterministic; every test-touching task states its test scope in acceptance criteria and never a numeric test count.
- **ADR-052**: not applicable (no background work).

**From Spec**:
- No production (`src/**`) change (out of scope; a needed seam stops the task and escalates).
- NFR-01: every host is an in-memory `TestServer` created and disposed inside one `dotnet test` process.
- NFR-02: test count, names and assertions per class unchanged; any exception needs the owner's OK in the PR.
- NFR-03: every phase PR carries ledger host counts and TRX test-seconds/wall, before and after.
- NFR-04: Tier B keeps class-level parallelism; Tier C only within FR-06 limits.
- NFR-05: small PRs; `conflict-check` before each; Office PRs announced in the coordinator's shared notes.

### Key Technical Decisions

| Decision | Rationale | Impact |
|----------|-----------|--------|
| One shared `SharedHost` building-block set in `tests/unit/Sprk.Bff.Api.Tests/TestInfrastructure/SharedHost/` | ~60 factories would otherwise each hand-roll reset and isolation | Every conversion consumes the same contract; guard 003 checks derivation |
| `Slot<T>` throws a named error when unset | A permit-all default can pass a test by accident | Converted tests must set every slot they use |
| Ratchet baseline entries edited in each conversion PR (stale entries fail, repo ratchet convention); entries blank-line separated | Parallel conversion PRs remove disjoint entries and merge cleanly | See TASK-INDEX "Shared-file policy" |
| `host-budget.json` edited only by serial close-out tasks (005, 019, 029, 039, 043, 059) | Nightly-only check; avoids parallel edits of one JSON file | Conversion tasks write proposals to `notes/host-budget/{task}.md` |
| Large namespaces split into sub-groups by factory family, one PR each | Keeps tasks at 2–4 h and PRs reviewable (NFR-05) | Each sub-group PR carries its own leak check and ≥ 3 seeds |
| Phases run in order; next phase starts after the previous close-out | Each phase's measurements set caps and inform the next | Lower cross-phase parallelism, safer learning loop |

### Discovered Resources

**Hot-path declaration** (spec.md / design.md §9): BFF = N, SpaarkeAi = N, CI workflows = Y, skill directives = N,
root CLAUDE.md = N. Other active projects declaring CI workflows = Y: `unified-access-control-r2`,
`code-quality-and-assurance-r3`, `customer-provisioning-orchestration-r1`, `spaarke-intake-pipeline-r1` and others —
every task touching `.github/workflows/*` runs `conflict-check` first.

**Open PRs touching nearby files** (2026-12-09): many add new guard files in `tests/Spaarke.ArchTests` (no shared
file with this project); #935 touches `SourceScan.cs` (stale); #909 / #894 touch `ci-tier2-advisory.yml` /
`nightly-health.yml` (old). Office test files are also edited by uac-r2 and provisioning-r1 → announce Office PRs.

**Applicable ADRs**:
- `docs/adr/ADR-038-testing-strategy.md` (no concise copy; Amendments A1, A2, A3)
- `.claude/constraints/testing.md` (§1 KEEP paths, §2a reliability registry, §2b test-scope clause)
- `docs/standards/TEST-ARCHITECTURE.md` (operational standard)

**Applicable Skills**:
- `.claude/skills/task-execute/` — runs every task (rigor, checkpoints, quality gates)
- `.claude/skills/code-review/`, `.claude/skills/adr-check/` — required for every task touching `tests/**`
- `.claude/skills/conflict-check/` — before every conversion PR and every workflow change
- `.claude/skills/ci-cd/` — reading run history, TRX artifacts, shard verdicts
- `.claude/skills/test-diet/` — project close (090)
- `.claude/skills/context-handoff/` — checkpoints

**Knowledge**:
- `tests/CLAUDE.md` — authoring rules, KEEP paths, ArchTest control rules
- `.claude/patterns/testing/integration-tests.md`, `unit-test-structure.md`, `mocking-patterns.md`
- `.claude/constraints/agent-cost.md` — model/effort per agent
- `.claude/FAILURE-MODES.md` — G-16 (emoji grep), G-20 (worktree removal), G-26 (runaway processes)

**Reusable Code** (reuse scan, `notes/reuse-scan.md`):
- `tests/integration/contract/Api/Communication/CommunicationRecordAuthorizationHost.cs` (`Reset()` :86) — one host per class with a fixture reset
- `tests/integration/Shared/Ai/SwitchableRetrievalAccessTrim.cs` — switchable double, generalised as `Slot<T>`
- `tests/integration/Sprk.Bff.Api.IntegrationTests/Admin/AdminJobsIntegrationFixture.cs:274` — header-driven test identity (`X-Test-Role`)
- `tests/Spaarke.ArchTests/CurrentVersionReaderRatchetTests.cs` — ratchet shape; `TestHostCredentialGuardTests.cs` — fixture-shape guard; `SourceScan.cs` `ReadText`/`ReadLines` — shared scan
- `tests/Spaarke.ArchTests/TestShardFilterSyncGuardTests.cs` — shard sync maintenance procedure
- `tests/unit/Sprk.Bff.Api.Tests/TestInfrastructure/TestHostStartLedger.cs`, `TestHostRelease.cs` — hosting-startup infrastructure
- `tests/unit/Sprk.Bff.Api.Tests/Infrastructure/Cache/InMemoryTenantCache.cs` — extend with a clear (the only extend target)

**Scripts**: no existing leak-check runner or host-budget comparison; both are new surface, justified in tasks 002 and 005.

---

## 3. Implementation Approach

### Phase Structure

```
Phase 0: Building blocks, guards, budget, template (001–008)
└─ SharedHost contract + Slot<T> + overlap guard with controls; leak-check orderer + runner
└─ Guards FR-10/11/12; host-budget.json + nightly comparison; FR-16 template; Phase 0 PR

Phase 1: Pilot OfficeVersionSave (010–014, 019)
└─ 010 pilot PR (factory shared mode + first classes) → OWNER REVIEW GATE
└─ 011–014 rest of the namespace (parallel PRs); 019 close-out (budget rows, caps)

Phase 2: Api.Office (020–025, 029)
Phase 3: Api.Insights, Api.Documents, Api.Memory, Integration.Workspace, remaining Integration.* and Api.* (030–036, 039)
Phase 4: DataMutation, AccessControl + Auth, Regression + Eval + EndToEnd + Seam; shard rebalance + caps (040–043)
Phase 5: Tier C collections, Tier A leftovers, final measurements (050, 051, 059)
Phase 6: W-ARCH close — Tier 1 arch cap 30 → 15 min (060), date-gated, independent
Wrap-up: 090
```

### Critical Path

**Blocking Dependencies:**
- Phase 1 BLOCKED BY the Phase 0 PR merged to master (008).
- Tasks 011–014 BLOCKED BY the owner's approval of the 010 pilot PR.
- Each later phase BLOCKED BY the previous phase's close-out (019 → 020s, 029 → 030s, 039 → 040s, 043 → 050).
- 043 (shard rebalance) needs measured master runs after Phases 1–4.
- 060 BLOCKED BY the calendar (not before 2026-12-16) and 7 days of green Tier 1 runs; independent of everything else.

**High-Risk Items:**
- 010 pilot — first application of the pattern to the largest factory. Mitigation: opus tier, full evidence, owner review.
- 041 auth-path tests — identity simulation moves from per-host to per-request. Mitigation: opus tier, two adversarial passes (root §8.5 `auth`).
- 043 shard merge — wrong merge re-creates capped shards. Mitigation: decide from measured master runs; escalate if numbers do not support it.

---

## 4. Phase Breakdown

### Phase 0: Building blocks and guards (001–008)

**Objectives:**
1. Provide one shared, tested contract for per-class hosts with per-test reset (FR-01..03).
2. Provide the evidence tooling (leak check, FR-08) and the guards that keep the result (FR-10..13).
3. Replace the per-test-host authoring template (FR-16).

**Deliverables:**
- [ ] `TestInfrastructure/SharedHost/` — `SharedHostFixture` contract, `SharedHostTest<TFixture>`, overlap guard, `Slot<T>`, control tests; `InMemoryTenantCache` clear (001)
- [ ] Reverse-order `ITestCaseOrderer` + `scripts/quality/Invoke-TestLeakCheck.ps1` (002)
- [ ] `SharedHostProcessLocalGuardTests` + derivation guard (003)
- [ ] `WithWebHostBuilder` ratchet with baseline (004)
- [ ] `tests/unit/Sprk.Bff.Api.Tests/host-budget.json` + nightly comparison step (005)
- [ ] Template in `tests/CLAUDE.md` + `docs/standards/TEST-ARCHITECTURE.md` (006); `.claude/constraints/testing.md` + capability index (007, main session)
- [ ] Phase 0 PR with the ledger landed on master (008)

**Inputs**: spec.md, design.md §4, reuse scan, ledger. **Outputs**: building blocks, guards, budget, docs, PR.

### Phase 1: Pilot — `Integration.DataMutation.OfficeVersionSave` (010–014, 019)

**Objectives:** prove the pattern on the most expensive namespace (~2,511 CI test-seconds; 147 factory sites in
`tests/integration/data-mutation/OfficeVersionSave`, 212 in all); owner reviews the pilot PR before Phase 1 continues.

**Deliverables:**
- [ ] 010 — `OfficeVersionSaveTestWebAppFactory` shared-host mode (per-test constructor kept for unconverted consumers) + `OfficeTestWebAppFactory` base support (resettable caches, header/fixture identity) + 4 pilot classes; pilot PR; OWNER GATE
- [ ] 011 — email-attachments-add family; 012 — email re-save and email save family; 013 — suggested filing and collision family; 014 — remaining save classes
- [ ] 019 — host-budget rows, `office-version-save` shard caps, phase measurements

### Phase 2: `Api.Office` (020–025, 029)

**Deliverables:** quick-create factory family (020, 021), todo family (022), version-save factory consumers in
`OfficeEndpointsContractTests.cs` (023), no-target / entity-search / matter-type (024), endpoint-authorization /
communications / generate-profile / hermeticity (025), close-out with `api-office` caps (029).

### Phase 3: `Api.Insights`, `Api.Documents`, `Api.Memory`, `Integration.Workspace`, remaining `Integration.*` / `Api.*` (030–036, 039)

**Deliverables:** Insights (030), Documents email identity (031), Documents other (032), Memory + Workspace (033),
`Integration.DataMutation.*` (034), `Integration.Auth.*` + `Integration.Regression.*` (035), remaining `Api.*`
(Mcp, Ai, CatalogHealthMemo, ContentUnderstandingHost, Communication baseline) (036), close-out (039).

### Phase 4: `DataMutation`, `AccessControl`/`Auth`, `Regression`/`Eval`/`EndToEnd`/`Seam`; shard rebalance (040–043)

**Deliverables:** `DataMutation.ExternalAccess` (040), `AccessControl` + `Auth.*` (041), `Regression.*` + `Eval` +
`EndToEnd` + root-namespace + `Seam` ratchet entries (042), shard rebalance + caps + nightly reverse-order leg +
Phase 4 budget rows (043, FR-15).

### Phase 5: Tier C, Tier A, final measurements (050, 051, 059)

**Deliverables:** Tier C collections only where FR-06's two numbers hold (050; "none qualifies" is a valid result),
Tier A for zero-request hosts that do not prove the DI graph (051; DI-registration tests stay, never deleted), final
ledger and TRX measurements against the success criteria (059).

### Phase 6: W-ARCH close (060)

**Deliverables:** `ci-tier1-blocking.yml` `arch-tests` `timeout-minutes` 30 → 15 with the 7-day run durations cited (FR-14).

### Wrap-up (090)

Code review, ADR check, `/test-diet`, repo cleanup, README/plan completion, lessons learned, archive.

---

## 5. Dependencies

### External Dependencies

| Dependency | Status | Risk | Mitigation |
|------------|--------|------|------------|
| Owner review of pilot PR | Pending | Medium (schedule) | Phase 1 rest waits; nothing else blocked except Phase 2+ |
| GitHub Actions runs (TRX, shard timings) | Available | Low | Local ledger counts do not depend on the machine |
| Other sessions editing Office test files (uac-r2, provisioning-r1) | Active | Medium | conflict-check, shared-notes announcements, small PRs |

### Internal Dependencies

| Dependency | Location | Status |
|------------|----------|--------|
| Host-start ledger | `tests/unit/Sprk.Bff.Api.Tests/TestInfrastructure/TestHostStartLedger.cs` | On this branch; lands with Phase 0 |
| Shard filters and sync guard | `.github/workflows/ci-tier2-advisory.yml`, `nightly-health.yml`, `tests/Spaarke.ArchTests/TestShardFilterSyncGuardTests.cs` | Current |
| Office base factory + `TestAuthHandler` | `tests/integration/contract/Api/Office/OfficeEndpointsContractTests.cs` | Current; edited only by 010 and 023 |

---

## 6. Testing Strategy

This project changes tests, so "testing" here means proving equivalence:

- **Control tests** for every building block (FR-01..03) and the orderer (FR-08); ArchTest guards with must-fire and must-not-fire controls (FR-10..12); comparison-script tests for the budget (FR-13).
- **Per conversion PR** (`notes/conversion-procedure.md`): TRX test count and names per class unchanged; ledger ≤ 1 host per class except listed keeps-own-host tests; leak check identical normal / reversed / each test alone; ≥ 3 seeded production regressions fail the same tests before and after; full namespace run locally and the shard green on CI.
- **Local caveat**: ~1,089 tests need the Git LFS `.docx` corpus and fail identically before and after locally; CI decides.
- **Nightly**: host budget comparison and reverse-order flake-hunt leg (005, 043).

---

## 7. Acceptance Criteria

### Technical Acceptance

**Phase 0:** building blocks and guards green with controls; ledger on master; template updated with Last Reviewed stamps.
**Phases 1–4 (each conversion PR):** the closed criteria set in each conversion POML (count/names unchanged, ledger, leak check, must-fire, ratchet entries removed, no new process-local resource).
**Phase close-outs:** budget rows applied; affected shard caps ~2× measured; `TestShardFilterSyncGuardTests` green.
**Phase 5 / 6:** FR-06 numbers per collection; FR-07 tests that prove the DI graph stay on a host; FR-14 7-day evidence.

### Business Acceptance

- [ ] Host starts per full run ≤ 450 (from 1,215).
- [ ] CI test-seconds ≤ 8,000 (from 14,314); no shard cancelled at its cap for 7 days on master.

---

## 8. Risk Register

| ID | Risk | Probability | Impact | Mitigation |
|----|------|------------|---------|------------|
| R1 | A reset misses a singleton (cache, breaker, idempotency store) and a test passes only because of an earlier one | Med | High | Leak check per class in three orders; nightly reverse-order leg; `Slot<T>` throws when unset |
| R2 | Shared state hides a regression | Low | High | ≥ 3 seeded must-fire regressions per PR; lists must be equal |
| R3 | A conversion needs a production seam | Low | Med | Out of scope: stop and escalate (bff-extensions applies) |
| R4 | A test can only be converted by changing an assertion | Low | High | Keep its own host instead; any test change needs the owner's OK in the PR |
| R5 | Merge conflicts with other projects on Office test files | Med | Med | conflict-check before each PR; shared-notes announcement; small PRs |
| R6 | Parallel conversion PRs conflict in the ratchet baseline | Med | Low | Blank-line-separated entries; each PR removes only its own entries; mechanical resolution rule |
| R7 | Shard merge (Phase 4) re-creates a capped shard | Low | Med | Decide from measured master runs; escalate if the numbers do not support it |
| R8 | Desktop overload from parallel conversion builds (~20 sessions on one machine) | Med | Med | At most 3 conversion agents at once; agent-cost rule 5 |

---

## 9. Next Steps

1. Run `/task-execute` on wave 0-1 (001, 002, 004 in parallel).
2. Land the Phase 0 PR (008), then the pilot (010) and wait for the owner's review.

---

**Status**: Ready for Tasks
**Next Action**: execute task 001 (with 002 and 004 in parallel)

---

*For Claude Code: This plan provides implementation context. Load relevant sections when executing tasks.*
