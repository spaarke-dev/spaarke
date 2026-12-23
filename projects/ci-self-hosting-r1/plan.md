# Project Plan: CI Self-Hosting (r1)

> **Last Updated**: 2026-12-23
> **Status**: Ready for Tasks — execution waits on owner decisions (spec "Unresolved Questions")
> **Spec**: `spec.md` · **Design**: `design.md`

---

## 1. Executive Summary

**Purpose**: Run Linux CI on self-hosted Azure runners, make the repository private, and bring a ready pull request's `Router` verdict to 15 minutes or less, without weakening any gate.

**Scope**:
- Run-less cuts and a committed measurement
- Private-readiness (secret scanning, production deploy window, secrets hygiene, runner policy guard)
- Runner infrastructure as Bicep, benchmark, sizing
- Cutover and three migration waves; Windows jobs ported where possible
- Coordinator runbook section and documentation

**Estimated effort**: 28 tasks, about 12 to 16 working days of session time, plus owner time on cutover day (about two hours) and gate periods of three days per wave that are elapsed time, not effort.

---

## 2. Architecture Context

### Design Constraints

**From ADRs** (must comply):
- **ADR-038**: guard tests in `tests/Spaarke.ArchTests/`; coverage is not reduced by cuts C2 and C3.
- **ADR-052**: the burst scaler is placed outside the BFF on the ADR's signals (timer-triggered Azure Function).
- **ADR-028**: federated credentials, no client secrets; Key Vault changes follow `.claude/constraints/provisioning.md` "KV credential lifecycle".
- **ADR-027**: the production window changes who may deploy, not what or where.

**From Spec**:
- No runner on a public repository; no identity or secret on a CI VM; deploy jobs stay hosted (NFR-04).
- Required checks unchanged; test count per commit does not fall (NFR-01).
- One variable rolls back (FR-07, NFR-05).

### Key Technical Decisions

| Decision | Rationale | Impact |
|----------|-----------|--------|
| Persistent runners, per-slot users, job hooks, weekly rebuild | Warm caches; no autoscaler credential | Hooks and rebuild script are part of the product |
| Heavy and light labels on one VM | A PR starts about ten near-idle jobs | Two expressions for `runs-on` |
| Benchmark by running the commands, no runner | Safe while the repository is public | Sizing known before cutover |
| Production window by Azure RBAC | Cannot be bypassed by editing a workflow | Two app registrations; one owner-run script |
| gitleaks in three layers | No purchasable scanner on a personal account | New blocking Tier 1 job |

### Discovered Resources

**Applicable Skills**:
- `.claude/skills/ci-cd/` - workflow structure and pipeline stages; updated in task 050
- `.claude/skills/azure-deploy/` - Bicep deployment and Key Vault secrets (tasks 030, 026)
- `.claude/skills/script-aware/` - reuse of `scripts/` before writing new ones
- `.claude/skills/adr-check/`, `.claude/skills/code-review/` - gates on every code task
- `.claude/skills/merge-to-master/`, `.claude/skills/push-to-github/` - PR flow
- `.claude/skills/ai-procedure-maintenance/` - Checklist G (enforcement ladder) for the new guards
- `.claude/skills/docs-procedures/`, `.claude/skills/docs-guide/` - tasks 050, 051

**Knowledge Articles**:
- `projects/claude-code-autonomy-r1/notes/ci-self-hosting-research-2026-12.md` - pricing, options, security rules (on master with PR 4537)
- `notes/ci-minutes-measurement-2026-12-23.md` - load by workflow, job and hour
- `docs/procedures/ci-cd-workflow.md`, `docs/procedures/workflow-incident-response.md` - current CI procedures
- `docs/guides/GITHUB-ACTIONS-AZURE-OIDC-SETUP.md` - trusted OIDC subjects and the deploy app
- `docs/procedures/production-release.md` - production deploy steps the window is added to
- `.claude/constraints/provisioning.md`, `.claude/constraints/azure-deployment.md`, `.claude/constraints/testing.md`, `.claude/constraints/agent-cost.md`
- `.claude/adr/ADR-052-workload-placement.md`, `.claude/adr/ADR-028-spaarke-auth-architecture.md`, `docs/adr/ADR-038-testing-strategy.md`
- `.claude/FAILURE-MODES.md` - G-20 (worktree removal), G-26 (format), G-29 (PR file listing cap)

**Reusable Code**:
- `tests/Spaarke.ArchTests/TestShardFilterSyncGuardTests.cs` - workflow-scanning guard to extend and to copy
- `tests/Spaarke.ArchTests/RouteAuthorizationGuardTests.cs` (workflow file enumeration)
- `scripts/Deploy-RedisCache.ps1` - resource-group Bicep deploy with what-if
- `infrastructure/bicep/alerts.bicep` - alert rules
- `.github/actions/quality-alert/action.yml` - open, update and close an alert issue
- `.github/workflows/report-workflow-health.yml` - weekly CI report to extend
- `scripts/ci/master-ci-verdict.ps1` - paginated jobs API read
- `.github/workflows/ci-standalone-checks.yml` (`verdict-script-tests`) - how script tests run in CI

**Reuse scan**: `notes/reuse-scan.md` (11 capabilities; no duplicate of an existing component).

**Hot-path overlap (projects/INDEX.md)**: `ci-workflows` = Y is declared by many active rows (among them `unified-access-control-r2`, `customer-provisioning-orchestration-r1`, `code-quality-and-assurance-r3`, `spaarkeai-compose-r8`, `dotnet-10-upgrade-r1`). **Hard warning**: tasks 024 and 025 edit `runs-on` in about 20 workflow files. They are mechanical, land as one PR each, and the coordinator sequences them against open PRs that touch `.github/workflows/**` (`conflict-check`). `skill-directives` and `root-claude-md` edits are small and main-session only.

---

## 3. Implementation Approach

### Phase Structure

```
Phase 1: Decisions and baseline            (001-002)
└─ Owner decisions recorded; measurement script and the three missing numbers

Phase 2: Run less                          (010-015)
└─ Cuts C5, C4, C2, C3, C1, C6 on hosted runners

Phase 3: Private-readiness                 (020-026)
└─ Inventory and history scan, gitleaks, SARIF, secrets, runner expression + guard, production window

Phase 4: Runner infrastructure             (030-034)
└─ Bicep, bootstrap and hooks, benchmark and sizing, burst scaler, health and alerts

Phase 5: Cutover and migration             (040-044)
└─ Cutover day, waves 1-3, Windows jobs

Phase 6: Operate and hand over             (050-051)
└─ Coordinator runbook, docs, weekly report and drift check

Wrap-up                                    (090)
```

Phases 2, 3 and 4 do not depend on each other and can run side by side. Phase 5 needs all three.

### Critical Path

**Blocking dependencies:**
- 001 (owner decisions) blocks everything that spends, changes a setting or depends on D4, D5, D7.
- 024 → 025 → 040 → 041 → 042 → 043.
- 030 → 031 → 032 → (033) → 040.
- 026 and 021 and 023 must be done before 040 (the switch to private).

**High-risk items:**
- 040 cutover day - mitigated by a prescriptive runbook, a verification after each step and a defined way back.
- 026 production window - mitigated by proving it on a non-production resource group and by two adversarial reviews (security).
- 014 build once - touches every test job; mitigated by the unchanged-test-count acceptance check.

---

## 4. Phase Breakdown

### Phase 1: Decisions and baseline

**Objectives:** record the owner's answers to D1 to D7; make the measurement repeatable; get the three numbers the first measurement lacks.

**Deliverables:**
- [ ] `notes/decisions.md` with each decision, date and the owner's words (001)
- [ ] `scripts/ci/runner-minutes.py` with tests; baseline report; step timings, tree-reuse hit rate, share of runs C7 would cover (002)

**Inputs**: design §8; GitHub Actions API. **Outputs**: decisions; `notes/baseline-2026-12.md`.

### Phase 2: Run less

**Objectives:** remove duplicated and idle work without weakening a gate (FR-02 to FR-06).

**Deliverables:**
- [ ] Nightly schedules moved to the trough (010)
- [ ] Start delay in one place, 90 seconds (011)
- [ ] Seam namespaces run once per PR run; guard updated (012)
- [ ] Office namespaces run once per commit; guard updated (013)
- [ ] Build once per run with artifact hand-off (014)
- [ ] Verdict reuse on master, if the hit rate and D7 allow (015)

**Inputs**: 002's baseline. **Outputs**: changed workflows, updated `TestShardFilterSyncGuardTests`.

### Phase 3: Private-readiness

**Objectives:** nothing breaks and no protection is lost when the repository goes private.

**Deliverables:**
- [ ] Inventory of anonymous readers, export of secret-scanning alerts, full-history scan report (020)
- [ ] gitleaks: hooks, blocking Tier 1 job, nightly (021)
- [ ] Trivy without SARIF upload; artifact storage measured (022)
- [ ] Deploy secrets in environments; no `secrets: inherit` in CI (023)
- [ ] Runner expression in router and tiers; `WorkflowRunnerPolicyGuardTests`; actionlint labels (024)
- [ ] Runner expression in all other CI workflows; actions pinned by SHA with a ratchet (025)
- [ ] Production deploy window, proven on a non-production target (026)

### Phase 4: Runner infrastructure

**Objectives:** runners as code, sized by evidence.

**Deliverables:**
- [ ] Bicep module and stack, deploy script, no-identity guard (030)
- [ ] Bootstrap, slot users, job hooks, cleanup and redeploy scripts, with tests (031)
- [ ] Benchmark report and sizing recommendation (032)
- [ ] Burst scaler, only for option B (033)
- [ ] Runner health workflow, canary workflow, Azure alerts, budget (034)

### Phase 5: Cutover and migration

**Objectives:** private repository, CI on self-hosted runners, wave by wave.

**Deliverables:**
- [ ] Cutover day executed and verified (040)
- [ ] Wave 1: router and tiers; three-day report (041)
- [ ] Wave 2: standalone, Office tests, client lint, small PR workflows; local build hand-off; rollback drill (042)
- [ ] Wave 3: scheduled workflows; reservation recommendation (043)
- [ ] Windows CI jobs ported or recorded as Windows-bound (044)

### Phase 6: Operate and hand over

**Deliverables:**
- [ ] Coordinator runbook section, runner guide, `ci-cd` skill, `ci-cd-workflow.md`, OIDC guide, root `CLAUDE.md` rows (050)
- [ ] Weekly runner-minutes report and tool-drift check (051)

---

## 5. Dependencies

### External Dependencies

| Dependency | Status | Risk | Mitigation |
|------------|--------|------|------------|
| GitHub Pro | Not bought | Low | Owner step on cutover day |
| Azure Dadsv5 quota (16 to 32 vCPU), East US | Unknown | Medium | Task 030 checks quota; fallback family in spec Assumptions |
| Entra: two app registrations with federated credentials | Not created | Medium | Owner step in task 026 |
| Self-hosted minutes stay free | True today | Medium | Risk R6: about $260 a month if charged |

### Internal Dependencies

| Dependency | Location | Status |
|------------|----------|--------|
| Coordinator runbook | `docs/procedures/release-coordination.md` (`claude-code-autonomy-r1`) | Draft, not on master |
| Research note | `projects/claude-code-autonomy-r1/notes/` | In PR 4537 |
| Workflow guard tests | `tests/Spaarke.ArchTests/` | On master |

---

## 6. Testing Strategy

**Guard tests** (ArchTests, blocking in Tier 1): runner policy (FR-08), shard coverage (FR-02), no identity on the runner Bicep. Each with must-fire and must-not-fire cases. A seeding proof is requested for the runner policy guard and the secret scan, because a silent pass there is a security outcome.

**Script tests** (Pester and Python unittest, run in `ci-standalone-checks.yml`): measurement script, job hooks, cleanup, production window (with Azure calls mocked).

**Live proofs** (owner-approved): production window on a non-production resource group; benchmark; canary; rollback drill; two weekly rebuilds.

Tests cover the stated contracts and the edge cases named in each task. No coverage target; ADR-038 applies.

---

## 7. Acceptance Criteria

Technical acceptance per phase is the acceptance of the FRs it delivers (spec). Project acceptance is the ten Success Criteria of the spec, repeated as Graduation Criteria in `README.md`.

---

## 8. Risk Register

| ID | Risk | Probability | Impact | Mitigation |
|----|------|------------|---------|------------|
| R1 | Tests fail on a shared machine | Med | High | Parallel benchmark; per-slot isolation; fallback; wave gates |
| R2 | Single VM failure stops CI | Med | Med | Fallback variable; burst VM |
| R3 | Ruleset not enforced on Pro | Low | High | First verification on cutover day; switch back |
| R4 | Peak outruns the pool | Med | Med | Sizing rule; C5; weekly queue report |
| R5 | Sessions edit `runs-on` to get around a runner | Med | Med | Guard test; coordinator rule |
| R6 | Self-hosted minutes become billed | Low | Low | About $260 a month; run-less cuts |
| R7 | Production window defect | Low | High | Non-production proof; two security reviews; daily open-window check |
| R8 | Conflicts with other projects editing workflows | High | Low | One mechanical PR per task; coordinator sequencing |

---

## 9. Next Steps

1. Owner answers D1 to D7 (design §8). D6 (Epic) unblocks GitHub registration (`/project-pipeline` Step 4.2).
2. Tasks 002, 010, 012, 013, 020, 021, 022 need no owner decision beyond D6 and can start at once.
3. Run `/task-execute 001`.

---

**Status**: Ready for Tasks
**Next Action**: Owner decisions

---

*For Claude Code: This plan provides implementation context. Load relevant sections when executing tasks.*
