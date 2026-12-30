# BFF Test Host Sharing R1

> **Portfolio**: [Project #4018](https://github.com/spaarke-dev/spaarke/issues/4018) · [Board #2](https://github.com/users/spaarke-dev/projects/2) · Epic [#425](https://github.com/spaarke-dev/spaarke/issues/425) — _registered 2026-12-09 by /devops-project-register_

> **Last Updated**: 2026-12-09
>
> **Status**: In Progress

## Overview

The BFF test suite (`tests/unit/Sprk.Bff.Api.Tests`, ~61k results) spends most of its time starting in-memory BFF
hosts rather than testing. This project moves host-starting tests to one `WebApplicationFactory<Program>` host per
test class (or per group of classes with identical configuration), owned by the `dotnet test` process that runs
them, with per-test state reset by the fixture. No test is weakened or deleted, and no resource is shared between
sessions, worktrees or CI jobs.

## Quick Links

| Document | Description |
|----------|-------------|
| Project Plan — `plan.md` | Phases, WBS, risks |
| Specification — `spec.md` | FR-01..FR-16, NFR-01..05 (authoritative requirements) |
| Design — `design.md` | Owner-approved design (2026-12-09), evidence and rationale |
| Tasks — `tasks/TASK-INDEX.md` | Task breakdown, status, parallel waves |
| Conversion procedure — `notes/conversion-procedure.md` | Evidence and PR steps every conversion task follows |
| Baseline — `notes/baseline-2026-12-09.md` | Per-class host counts and CI timings |

## Current Status

| Metric | Value |
|--------|-------|
| **Phase** | Development (Phase 0 next; W-ARCH done except FR-14) |
| **Progress** | see `tasks/TASK-INDEX.md` |
| **Target Date** | — |
| **Completed Date** | — |
| **Owner** | Spaarke engineering (owner approves the Phase 1 pilot PR) |

## Problem Statement

A full local run of `Sprk.Bff.Api.Tests` starts 1,215 full BFF hosts; the 113 classes that start more than one host
use 8,738 of the suite's 14,314 CI test-seconds. A host costs ~9 s on a CI runner and ~37 s on the shared desktop
under a full parallel run, while the request each test is about costs 0.1–0.5 s. The `rest` shard was cancelled at
its 40-minute cap in 5 of 6 recent master runs, and local runs load a desktop shared by ~20 sessions.

## Solution Summary

Shared building blocks (`SharedHostFixture` contract, `SharedHostTest<T>` base with an overlap guard, `Slot<T>`
doubles) let each converted factory start one host per class and reset per-test state (worlds, mocks, caches,
identity) before each test. Guards keep it that way: a process-local-resource guard, a derivation guard, a
`WithWebHostBuilder` ratchet and a nightly host budget fed by the existing host-start ledger. Conversions run
namespace by namespace, each PR proving equivalence with before/after ledger and TRX numbers, a three-order leak
check and seeded must-fire regressions. CI shard caps and the shard layout follow the measured savings.

## Graduation Criteria

The project is considered **complete** when:

- [ ] Full-BFF host starts per full local run fall from 1,215 to ≤ 450 (ledger run with `SPRK_TEST_HOST_LEDGER`).
- [ ] CI test-seconds for `Sprk.Bff.Api.Tests` fall from 14,314 to ≤ 8,000 after Phase 4 (TRX of a master Tier 2 run).
- [ ] No unit-test shard is cancelled at its cap on master for 7 consecutive days after Phase 4; caps are ~2× measured job time.
- [ ] Test count and names per class are unchanged except owner-approved changes; every phase PR shows equal must-fire lists and a clean leak check (FR-08, FR-09).
- [ ] Guards FR-10–FR-13 are green with must-fire and must-not-fire controls.
- [ ] Tier 1 `arch-tests` cap is back to 15 minutes (FR-14).

## Scope

### In Scope

- Phase 0: `SharedHost` building blocks, reverse-order leak-check orderer and runner, process-local and derivation guards, `WithWebHostBuilder` ratchet, `host-budget.json` with a nightly comparison, authoring-template update.
- Phase 1: pilot `Integration.DataMutation.OfficeVersionSave` (owner reviews the pilot PR before Phase 1 continues).
- Phases 2–4: `Api.Office`; `Api.Insights`, `Api.Documents`, `Api.Memory`, `Api.Workspace`, remaining `Integration.*` and `Api.*`; `AccessControl`, `DataMutation`, `Auth`, `Regression`, `Seam`, `Eval`; shard rebalance and caps.
- Phase 5: Tier C collections where measured; Tier A leftovers.
- FR-14: Tier 1 arch-tests cap 30 → 15 minutes after 7 days of measured green runs.

### Out of Scope

- Any production (`src/**`) change; a conversion that needs a production seam stops and escalates.
- Slim per-test `WebApplication` hosts (pattern P6) and a process-wide host shared by parallel classes.
- Test projects other than `Sprk.Bff.Api.Tests` and the KEEP folders compiled into it.
- Deleting or weakening any test without the owner's explicit OK in the PR.
- `.claude/settings.json` and the Stop gate.

## Key Decisions

| Decision | Rationale | ADR |
|----------|-----------|-----|
| Tier B (one host per class) first everywhere; Tier C only where measured; no process-wide parallel host in R1 | State isolation risk of shared singletons across parallel tests | ADR-038 (`docs/adr/ADR-038-testing-strategy.md`) |
| Each `dotnet test` process owns its hosts; no fixed port, named OS object or fixed-name file | Owner requirement 2026-12-09: no shared resource sessions queue on | — |
| Host budget compared nightly, not per PR | Keeps PR CI cost unchanged | — |
| `WithWebHostBuilder` in test methods ratcheted with a baseline | Stops the per-test host pattern from returning | ADR-038 Amendment A1 (guard controls) |

## Risks & Mitigations

| Risk | Impact | Likelihood | Mitigation |
|------|--------|------------|------------|
| A reset misses a singleton and a later test passes because of an earlier one | High | Medium | Leak check in three orders per class; nightly reverse-order leg; slots throw when unset |
| Shared state hides a regression a test used to catch | High | Low | ≥ 3 seeded must-fire regressions per namespace group, before/after lists equal |
| Conflicts with other sessions editing Office test files | Medium | Medium | Small PRs, `conflict-check` first, announcements in the coordinator's shared notes |
| Lost parallelism slows a shard | Medium | Low | Tier B keeps class-level parallelism; Tier C limited by FR-06 |

## Dependencies

| Dependency | Type | Status | Notes |
|------------|------|--------|-------|
| `TestHostStartLedger` | Internal | Ready | On this branch (cdce5ab5dd); Phase 0 lands it on master |
| Baseline measurements | Internal | Ready | `notes/baseline-2026-12-09.md` |
| Owner review of the Phase 1 pilot PR | External | Pending | Gate for tasks 011–014 |
| 7 days of measured green Tier 1 runs | External | Pending | Gate for FR-14 (not before 2026-12-16) |

## Team

| Role | Name | Responsibilities |
|------|------|------------------|
| Owner | Spaarke owner | Approves pilot PR, any test change beyond arrange code, shard merge |
| Developer | Claude Code sessions | Task execution via `task-execute` |
| Reviewer | code-review + adversarial-reviewer | One full review per change set |

## Changelog

| Date | Version | Change | Author |
|------|---------|--------|--------|
| 2026-12-09 | 1.0 | Project artifacts and tasks generated from spec.md (project-pipeline Steps 2–3) | Claude Code |
