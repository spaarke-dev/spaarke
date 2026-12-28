# CI Self-Hosting (r1) - AI Implementation Specification

> **Status**: Ready for Implementation, except where an Unresolved Question blocks a task
> **Created**: 2026-12-23
> **Source**: design.md
> **How this was written**: by `/design-to-spec` in a session started by another session, with no operator to confirm Plan Mode or answer the Step 2.5 interview. The starting task authorized the write. Blocking questions are under Unresolved Questions; the rest are Assumptions.

## Executive Summary

Move this repository's Linux CI from GitHub-hosted runners to self-hosted runners on Azure VMs in the owner's subscription, make the repository private on GitHub Pro, and cut the time a ready pull request waits for its `Router` verdict from about 26 minutes to 15 or less. Work that CI does twice is removed first, the two protections that end when a personal-account repository goes private (the production approval gate and secret scanning) are replaced before the switch, and every migrated job can return to `ubuntu-latest` by changing one repository variable.

## Scope

### In Scope
- Run-less cuts C1 to C6 of design §1.2, each with its guard-test change.
- A committed measurement script for runner-minutes by workflow and job, and a weekly report section.
- Private-readiness: gitleaks in three layers, replacement of the three SARIF uploads, deploy secrets moved to environments, `secrets: inherit` removed from CI workflows, an inventory of anything reading the repository anonymously.
- The production deploy window (design §4.2 option A) for `production` and `external-spa-prod`.
- The `CI_SELF_HOSTED` runner expression in every CI workflow, and a source-scan guard for runner policy.
- Bicep, bootstrap script, job hooks and cleanup script for the runner VMs; a benchmark; a sizing recommendation.
- Runner health workflow, Azure Monitor alerts, a cost budget, a tool-drift check.
- The cutover runbook, three migration waves, and porting Windows-only CI jobs to Linux where nothing ties them to Windows.
- The coordinator runbook section and the updates to CI documentation and skills.

### Out of Scope
- Creating Azure resources, changing repository visibility or settings, buying GitHub Pro, registering a runner, or reserving a VM without the owner's approval for that action. Tasks prepare each step and stop for approval.
- Moving deploy or publish workflows off GitHub-hosted runners.
- Rewriting workflows for another CI system (Azure Pipelines, third-party runners).
- A Windows self-hosted runner.
- Ephemeral or just-in-time runners, Actions Runner Controller, Kubernetes.
- Moving the repository to an organization (design §4.2 option C), unless the owner chooses it; that would be re-specified.
- Reducing what the tests cover, changing which checks are required, or making a blocking job advisory.
- Cut C7 (affected shards), unless task 002 measures that it applies to at least 10% of runs; then it is a new task with its own guard.
- The coordinator's agent definition and base runbook, which `claude-code-autonomy-r1` owns.

### Affected Areas
- `.github/workflows/*.yml` - `runs-on`, cache steps, triggers, schedules, shard filters, secrets passing (31 files; about 20 change)
- `.github/actionlint.yaml` - new; declares the self-hosted labels
- `infrastructure/bicep/modules/ci-runner-vm.bicep`, `infrastructure/bicep/stacks/ci-runners.bicep` - new
- `scripts/ci-runners/` - new: deploy, redeploy, bootstrap, hooks, cleanup, benchmark
- `scripts/ci/runner-minutes.py` - new; `scripts/ci/tests/` for its tests
- `scripts/deploy/Open-ProdDeployWindow.ps1` - new
- `tests/Spaarke.ArchTests/` - new `WorkflowRunnerPolicyGuardTests`; changes to `TestShardFilterSyncGuardTests`
- `.husky/pre-commit`, `.husky/pre-push`, `.gitleaks.toml` - secret scanning
- `.claude/settings.json` (`permissions.ask`), `.claude/skills/ci-cd/SKILL.md`, root `CLAUDE.md` §16 and §17 - main-session edits only
- `docs/procedures/ci-cd-workflow.md`, `docs/procedures/release-coordination.md`, `docs/guides/GITHUB-ACTIONS-AZURE-OIDC-SETUP.md`, new `docs/guides/CI-SELF-HOSTED-RUNNERS.md`

## Requirements

### Functional Requirements

1. **FR-01 Measurement**: A script reports runner-minutes by workflow, job, trigger and runner type for a date range, and per-step time for the test jobs. - Acceptance: run on the week of 2026-12-16, its workflow totals are within 5% of a full (unsampled) recount; `report-workflow-health.yml` posts the section weekly.
2. **FR-02 No namespace tested twice in one run (C2, C3)**: On a pull request or master push, each test namespace runs in exactly one job; the nightly still runs every namespace. - Acceptance: a guard test fails if a namespace is in two PR jobs or in none, and if the nightly matrix omits one.
3. **FR-03 Build once (C1)**: Test jobs of one run use the build output of one build job. - Acceptance: no test job of the run executes `dotnet build`; the test count per run is unchanged from the baseline recorded by FR-01; a test job that cannot get the build output fails, it does not pass without testing.
4. **FR-04 Start delay (C4)**: The pull-request start delay is read from one place, is 90 seconds, and its jobs run on the light label. - Acceptance: a push made during the delay cancels the run before any heavy job starts.
5. **FR-05 Nightlies outside the peak (C5)**: Scheduled workflows start at or after 09:30 UTC. - Acceptance: no `schedule:` cron in a CI workflow fires between 03:00 and 09:00 UTC or between 12:00 and 22:00 UTC, except `issues-dashboard` and the runner health check.
6. **FR-06 Verdict reuse on master (C6, conditional)**: When a master commit's tree equals the tree of a green Router run, the master run records that verdict and links the run. - Acceptance: with different trees everything runs as today; a guard case proves a one-byte difference prevents reuse. Built only if FR-01 measures a hit rate above 30% and the owner accepts (D7).
7. **FR-07 One variable**: Every CI job selects its runner by the expression in design §5.1. - Acceptance: with `CI_SELF_HOSTED` unset or `false`, every job runs on `ubuntu-latest`; with `true`, on `spaarke-ci` or `spaarke-ci-light`; changing the variable needs no commit.
8. **FR-08 Runner policy guard**: A source-scan test over `.github/workflows/*.yml` fails when (a) a CI job's `runs-on` is neither the expression nor an allow-listed literal; (b) a job with `id-token: write`, an `environment:` key or an `azure/login` step uses the expression; (c) a workflow that uses the expression contains `secrets: inherit`; (d) an action used by a job on the expression is not pinned to a commit SHA and is not in the ratchet baseline. - Acceptance: one must-fire and one must-not-fire case for each of (a) to (d); the baseline can only shrink.
9. **FR-09 Secret scanning**: gitleaks runs on staged changes before commit, on the pushed range before push, on the PR commit range as a blocking Tier 1 job, and on the full history nightly with a `quality-alert`. - Acceptance: a commit containing a seeded test credential pattern is refused locally, fails `Router` when the hook is skipped, and is reported by the nightly; an allow-listed path is not reported.
10. **FR-10 No SARIF dependency**: The three Trivy jobs keep failing on a HIGH finding and keep their report as a run artifact, without `upload-sarif`. - Acceptance: a seeded HIGH finding fails the job on a private repository.
11. **FR-11 No deploy secret in CI**: Deploy secrets are environment secrets; CI workflows receive none. - Acceptance: `gh api repos/{repo}/actions/secrets` lists no deploy secret at repository level; guard (c) of FR-08 passes; every deploy workflow still signs in.
12. **FR-12 Production deploy window**: A workflow with `environment: production` or `external-spa-prod` cannot change production unless the owner has opened a window. - Acceptance: without a window the Azure sign-in or the first write is refused; with a window it succeeds; the window closes when the script ends and after at most 60 minutes; the script waits 5 minutes before granting; a session cannot run the script without the owner's confirmation; proven first against a non-production resource group.
13. **FR-13 Runner infrastructure as code**: The runner resource group is fully described by Bicep and a bootstrap script; rebuilding a VM needs no manual step except, the first time, a registration token. - Acceptance: `what-if` on a deployed stack shows no change; a redeployed VM runs the canary green.
14. **FR-14 Clean jobs**: Each runner slot has its own user and work directory; a job starts with no process of that user running, an empty workspace and at least 15% free disk. - Acceptance: a test job that leaves a background process and a 1 GB file is followed by a job that sees neither; with the disk filled past 85% the next job fails in the hook with a clear message.
15. **FR-15 Benchmark and sizing**: A benchmark times the real CI commands on one VM, alone and at 4, 6 and 8 in parallel, without registering a runner. - Acceptance: a report with the speed-up against the hosted medians of FR-01, the number of heavy slots, the simulated queue time for the measured week's 90th-percentile hour, and a recommendation among options A, B and C.
16. **FR-16 Burst (conditional)**: If the owner picks option B, a second VM starts when jobs queue and deallocates when idle, driven from outside the CI machines. - Acceptance: with 10 jobs queued for 2 minutes the VM is running within 4 minutes; idle for 20 minutes it is deallocated; the scaler's identity can only start and deallocate that VM.
17. **FR-17 Health and alerts**: A scheduled check on a hosted runner reports runner state, queue time and repository visibility every 15 minutes; Azure alerts cover heartbeat and budget; an hourly job on the runner (`runner-disk.yml`), read by the health check, covers disk (amended 2026-12-23: an Azure disk alert needs a VM identity, which NFR-04 forbids). - Acceptance: stopping a runner service opens a `quality-alert` issue within 30 minutes and restarting it closes the issue; a repository reported `public` with a runner registered opens one.
18. **FR-18 Migration in waves**: Workflows gain the expression in the three waves of design §5.2, each after its gate. - Acceptance: a wave report per wave with runner-caused failures (must be zero to proceed), median and p90 Router time, and queue time.
19. **FR-19 Windows jobs**: Each of the six Windows CI job definitions is ported to Linux or recorded as Windows-bound with the reason. - Acceptance: a ported job runs the same test count on Linux as on Windows.
20. **FR-20 Coordinator hand-over**: `docs/procedures/release-coordination.md` gains the section in design §6; `docs/guides/CI-SELF-HOSTED-RUNNERS.md` documents the machines; the `ci-cd` skill and `ci-cd-workflow.md` match. - Acceptance: every runbook action names its script; the coordinator session confirms it can run the read-only ones.

### Non-Functional Requirements
- **NFR-01 No gate weakened**: The required checks stay `Router` and `Client lint (type-aware ratchet)`. No test is skipped, weakened or moved out of a blocking job; the test count per commit does not fall (root `CLAUDE.md` §6).
- **NFR-02 Turnaround**: Median `Router` duration on a ready pull request that runs unit tests is 15 minutes or less after wave 1, and never worse than the hosted baseline of FR-01.
- **NFR-03 Queue**: Median queue time 2 minutes or less and p90 10 minutes or less over any day.
- **NFR-04 Security**: No runner is registered while the repository is public. CI VMs have no managed identity, no role assignment and no inbound port. Runner services run as non-root users without sudo. No secret, registration token or credential is committed (root `CLAUDE.md` §9).
- **NFR-05 Rollback**: Level 1 rollback (design §5.3) takes effect for new runs within one minute and needs no commit.
- **NFR-06 Cost**: Azure cost of the runner resource group stays within the figure the owner approves (D3); a budget alerts at 80% and 100%.
- **NFR-07 Reproducibility**: Nothing on a runner VM is configured by hand; the weekly rebuild is the proof.
- **NFR-08 Enforcement**: Each new rule is enforced by the strongest mechanism that works and records "Enforced by" (root `CLAUDE.md` §16); each new guard ships with must-fire and must-not-fire cases.

## Technical Constraints

### Applicable ADRs
- **ADR-038** (testing strategy): guard tests live in `tests/Spaarke.ArchTests/`; a test added here must earn its place, and tests changed by C2 and C3 keep their coverage.
- **ADR-052** (workload placement): the burst scaler (FR-16) is scheduled work outside the BFF; the host is decided on the ADR's signals. Timer-triggered Azure Function is the candidate (no user traffic, one tiny job, separate identity).
- **ADR-028** (auth architecture; A4 secret-free, managed identity for outbound): the production deploy identities use federated credentials, no client secret; the Static Web Apps token moves to Key Vault under root `CLAUDE.md` §9's Key Vault rule, whose current text in `.claude/constraints/provisioning.md` must be read before any Key Vault change.
- **ADR-027** (production deployment): the production window does not change what is deployed or to which subscription.

### MUST Rules (from ADRs and repository rules)
- ✅ MUST keep every required check deciding on the same evidence (NFR-01).
- ✅ MUST read `.claude/constraints/provisioning.md` "KV credential lifecycle" before creating or moving any Key Vault secret.
- ✅ MUST ask the owner before: creating or deleting an Azure resource, changing a repository setting, buying anything, registering a runner, moving a repository secret, narrowing or adding a federated credential.
- ✅ MUST ship each new guard with must-fire and must-not-fire controls, and a ratchet baseline where existing violations exist.
- ❌ MUST NOT register a runner on a public repository.
- ❌ MUST NOT give a CI VM a managed identity, a role assignment or a deploy secret.
- ❌ MUST NOT run a job that signs in to Azure or names an environment on a self-hosted runner.
- ❌ MUST NOT add a `pull_request` OIDC subject (`docs/guides/GITHUB-ACTIONS-AZURE-OIDC-SETUP.md`).
- ❌ MUST NOT edit `.claude/` from a sub-agent (root `CLAUDE.md` §3).

### Existing Patterns to Follow
- Workflow-scanning guard tests: `tests/Spaarke.ArchTests/TestShardFilterSyncGuardTests.cs`, and the file enumeration in `RouteAuthorizationGuardTests.cs`.
- Resource-group Bicep deploy with what-if: `scripts/Deploy-RedisCache.ps1`.
- Alerts in Bicep: `infrastructure/bicep/alerts.bicep`.
- Scheduled check that opens and closes an issue: `.github/actions/quality-alert/action.yml` as called by `nightly-health.yml`.
- Script tests in CI: the Pester and unittest jobs in `ci-standalone-checks.yml` (`verdict-script-tests`).
- Human confirmation for a script: the `permissions.ask` block in `.claude/settings.json`.

## Placement & New Components (per CLAUDE.md §10 / §11)

### Hot-Path Declaration

```xml
<hot-path-declaration>
  <bff>N</bff>
  <spaarkeai>N</spaarkeai>
  <ci-workflows>Y</ci-workflows>
  <skill-directives>Y</skill-directives>
  <root-claude-md>Y</root-claude-md>
</hot-path-declaration>
```

The canonical copy is in design.md. BFF = N: nothing is added to `Sprk.Bff.Api`, `Spaarke.Core` or `Spaarke.Dataverse`; no Placement Justification applies. Background work (FR-16) is placed under ADR-052 outside the BFF.

### New Components (§11 three-question gate)

| New component | Existing overlap (`notes/reuse-scan.md`) | Can extend instead? | Cost-of-doing-nothing (concrete failure) |
|---|---|---|---|
| `ci-runner-vm.bicep` + `stacks/ci-runners.bicep` | Row 1: only `modules/vnet.bicep`; no VM resource exists | No: `vnet.bicep` is the application network, and CI machines must have no route to it | No runner can exist as code; FR-13 and the weekly rebuild fail |
| `scripts/ci-runners/` (deploy, redeploy, bootstrap, hooks, cleanup, benchmark) | Rows 2 and 3: `Deploy-RedisCache.ps1` (pattern); no bootstrap or toolchain file | Deploy script copies the pattern; the rest has nothing to extend | A hand-built VM drifts from `ubuntu-latest` and cannot be re-imaged, so a dirty runner has no cure (FR-13, FR-14) |
| `scripts/ci/runner-minutes.py` | Row 6: `report-workflow-health.yml` counts runs, not minutes | The workflow is extended; it calls this script because no code computes job minutes | Capacity and the hosted bill cannot be watched; the sizing decision has no data (FR-01, FR-17) |
| `WorkflowRunnerPolicyGuardTests` | Row 8: `TestShardFilterSyncGuardTests`, workflow enumeration in `RouteAuthorizationGuardTests` | No: those assert shard filters and project coverage; runner policy is a different invariant. The enumeration helper is reused. | A later PR can put a deploy job or `secrets: inherit` on a CI runner and nothing fails (FR-08) |
| `.gitleaks.toml` + hook lines + Tier 1 job + nightly job | Row 4: none | Hooks and workflows are extended; the scanner configuration is new | After the switch nothing detects a committed secret (FR-09) |
| `Open-ProdDeployWindow.ps1` + two app registrations | Row 5: `ask` rules and the `deploy-new-release` gate confirm intent locally | The `ask` list is extended; no existing component limits what a dispatched workflow can do in Azure | After the switch any dispatch of a production workflow deploys with no approval (FR-12) |
| Repository variable `CI_SELF_HOSTED` | Row 10: none | — | No rollback without editing 20 workflow files (FR-07, NFR-05) |
| `runner-health.yml` + canary workflow | Row 7: `quality-alert` action reused | The alert action is reused; no workflow checks runners | A dead runner is noticed only when PRs stop getting verdicts (FR-17) |
| Burst scaler function (conditional) | None | No | With option B chosen and no scaler, the burst VM is either always on (cost) or never on (queue) (FR-16) |
| `docs/guides/CI-SELF-HOSTED-RUNNERS.md` | `docs/procedures/ci-cd-workflow.md` covers workflows, not machines | The procedure is updated; machine operations are a guide the runbook links to | The coordinator's runbook actions have nothing to point at (FR-20) |

## ADR Tensions (per CLAUDE.md §6.5)

> No ADR tensions surfaced at design time. All listed ADRs (above) apply
> without exception. This section may be updated if tensions emerge during
> implementation.

One departure from external guidance, not from an ADR, is recorded for the owner (D5): persistent runners instead of the ephemeral runners GitHub prefers (design §2.3).

## Success Criteria

1. [ ] The repository is private and the master ruleset blocks a pull request whose `Router` is red - Verify by: a test PR with a failing check cannot be merged.
2. [ ] At least 85% of weekly runner-minutes run on self-hosted runners - Verify by: the FR-01 report for the first full week after wave 3.
3. [ ] Median `Router` duration on ready pull requests with unit tests is 15 minutes or less - Verify by: the FR-01 report.
4. [ ] Zero runner-caused `Router` failures in the gate period of each wave - Verify by: wave reports.
5. [ ] A production deploy without an open window is refused - Verify by: the FR-12 dry run and one real attempt after cutover.
6. [ ] A seeded secret is caught at all three layers - Verify by: FR-09 acceptance.
7. [ ] `CI_SELF_HOSTED=false` returns CI to hosted runners - Verify by: a rollback drill before wave 2.
8. [ ] The weekly rebuild produces a VM that passes the canary - Verify by: two consecutive rebuilds.
9. [ ] Monthly cost (Azure runner resource group + hosted minutes + Pro) is at or below the approved figure - Verify by: Cost Management and the GitHub billing page, first full month.
10. [ ] The coordinator's runbook holds the section of design §6 - Verify by: the merged procedure.

## Dependencies

### Prerequisites
- Owner decisions D1 to D7 (design §8).
- PR 4537 merged, so the research note is on master (not blocking: the design carries what it needs).
- The coordinator session and its runbook (`claude-code-autonomy-r1`) for FR-20; the section can be delivered as a patch to that project if the runbook is not yet on master.

### External Dependencies
- GitHub Pro on the `spaarke-dev` account.
- Azure: vCPU quota for the Dadsv5 family in the chosen region (32 vCPU for option B), a resource group, Entra permission to create two app registrations and federated credentials.
- GitHub's rule that self-hosted minutes are free; a charge of $0.002 a minute was announced and postponed.

## Owner Clarifications

| Topic | Question | Answer | Impact |
|-------|----------|--------|--------|
| Direction | Stay on hosted runners and keep cutting, or leave them? | "we need to get off of github actions ... whatever the cost it will be much less then github minutes" (2026-12-23) | Self-hosting is the goal; cost is bounded, not minimised |
| Priority | Phase of another project, or its own? | "yes start the project" (2026-12-23) | This project |
| Coordinator | Include deploy-coordinator implications? | "if there are 'deploy coordinator' implications let's ensure we include them" (2026-12-23) | Design §6, FR-20 |
| CI engine | Replace GitHub Actions? | Research the same day judged rewriting 31 workflows not worth it; relayed in the starting task | GitHub Actions stays |

No Step 5 reuse question arose (`notes/reuse-scan.md`: no capability with two extend targets).

## Assumptions

- **Region**: East US, the region the research priced - affects Bicep parameters and quota.
- **Subscription**: the development subscription that holds `spaarke-bff-dev` - affects where the resource group is created; production subscriptions are not used.
- **VM family**: `Standard_D16ads_v5`; if quota or availability fails, `D16ds_v5` or the v6 equivalent - affects cost by a few percent.
- **Start delay**: 90 seconds is acceptable (D7); if not, FR-04 keeps 300 and only moves the job to the light label.
- **Heavy slots**: start at 6 on 16 vCPU; the benchmark sets the real number.
- **Hosted remainder**: Windows jobs and deploys stay hosted and are paid (about $107 a month until FR-19 ports them).
- **Collaborators**: none besides the owner; if that changes, design §2.3 is revisited.
- **Pro keeps rulesets on a private repository**: taken from the research note; verified on cutover day as the first step (Success Criterion 1).

## Unresolved Questions

- [ ] D1 Buy GitHub Pro - Blocks: cutover (task 040).
- [ ] D2 Date the repository goes private - Blocks: cutover (task 040).
- [ ] D3 Azure spend for the benchmark and the monthly ceiling - Blocks: tasks 032, 033, 043.
- [ ] D4 Production approval replacement: option A or C - Blocks: task 026; option C re-specifies §4 of the design.
- [ ] D5 Persistent runners accepted - Blocks: tasks 030, 031.
- [ ] D6 Epic for GitHub registration - Blocks: `/project-pipeline` Step 4.2 and therefore all task execution.
- [ ] D7 Start delay of 90 seconds; verdict reuse on master - Blocks: tasks 011, 015.
- [ ] Which resource groups a production deploy writes to, per workflow - Blocks: the scope of the window's role assignment (task 026 lists them from the workflows and asks the owner to confirm).

---

*AI-optimized specification. Original design: design.md*
