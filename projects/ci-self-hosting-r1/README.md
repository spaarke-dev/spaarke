# CI Self-Hosting (r1)

> **Last Updated**: 2026-12-23
>
> **Status**: Draft — initialized; waiting on owner decisions D1 to D7 before execution

## Overview

Moves this repository's Linux CI from GitHub-hosted runners to self-hosted runners on Azure VMs in the owner's subscription, makes the repository private, and cuts the time a ready pull request waits for its `Router` verdict. Nothing has been created, bought or switched yet.

## Quick Links

| Document | Description |
|----------|-------------|
| Design — `design.md` | Measurement, run-less cuts, runner architecture, security, going private, migration, coordinator section, owner decisions |
| Spec — `spec.md` | Requirements FR-01 to FR-20 and their acceptance |
| Project Plan — `plan.md` | Phases and discovered resources |
| Tasks — `tasks/TASK-INDEX.md` | Task breakdown and status |
| Measurement — `notes/ci-minutes-measurement-2026-12-23.md` | Runner-minutes by workflow and job |

## Current Status

| Metric | Value |
|--------|-------|
| **Phase** | Design |
| **Progress** | 0% |
| **Target Date** | — |
| **Completed Date** | — |
| **Owner** | Repository owner; operated by the release-coordinator session after hand-over |

## Problem Statement

CI runs on GitHub-hosted runners. While the repository was private in early December the Actions bill was estimated at $3,500 a month, so it was made public. The owner wants it private again. On a private personal-account repository hosted minutes are billed, hosted runners are half the size, and the production approval gate and secret scanning stop working. A ready pull request waits about 26 minutes for its verdict.

## Solution Summary

Remove work CI does twice. Replace the production approval gate with an Azure-side deploy window and secret scanning with gitleaks before the switch. Run Linux CI on persistent, weekly-rebuilt runners on one reserved Azure VM with a burst VM, sized by a benchmark. Keep deploy workflows on GitHub-hosted runners. One repository variable returns every migrated job to `ubuntu-latest`.

## Graduation Criteria

The project is considered **complete** when:

- [ ] The repository is private and the master ruleset blocks a pull request whose `Router` is red
- [ ] At least 85% of weekly runner-minutes run on self-hosted runners
- [ ] Median `Router` duration on ready pull requests with unit tests is 15 minutes or less
- [ ] Zero runner-caused `Router` failures in each wave's gate period
- [ ] A production deploy without an open window is refused
- [ ] A seeded secret is caught before commit, on the pull request and by the nightly scan
- [ ] `CI_SELF_HOSTED=false` returns CI to hosted runners in a drill
- [ ] Two consecutive weekly rebuilds produce a VM that passes the canary
- [ ] First full month's cost is at or below the figure the owner approved
- [ ] The coordinator's runbook holds the runner section

## Scope

### In Scope

- Run-less cuts C1 to C6 and a committed runner-minutes measurement
- Private-readiness: gitleaks, SARIF replacement, deploy secrets to environments, production deploy window
- Runner expression in all CI workflows and a runner-policy guard test
- Runner Bicep, bootstrap, hooks, benchmark, health checks, alerts, budget
- Cutover runbook, three migration waves, porting Windows CI jobs to Linux
- Coordinator runbook section and CI documentation

### Out of Scope

- Any Azure resource, repository setting, purchase or runner registration without the owner's approval for that action
- Moving deploy or publish workflows off GitHub-hosted runners
- Another CI system, Kubernetes, ephemeral runners, a Windows runner VM
- Moving the repository to an organization, unless the owner chooses it
- Any reduction of test coverage or required checks

## Key Decisions

| Decision | Rationale | ADR |
|----------|-----------|-----|
| GitHub Actions stays the engine | Rewriting 31 workflows is not worth it (research 2026-12-23) | — |
| Persistent runners with per-slot users, job hooks and a weekly rebuild | Warm caches are the speed-up; single-owner private repository (design §2.3). Owner decision D5 | — |
| Deploy and publish workflows stay hosted | CI machines hold no identity and no secret; deploy minutes are negligible | ADR-028 |
| Production approval becomes an Azure-side window | Enforced outside GitHub and outside the workflow file. Owner decision D4 | ADR-027 |
| Size by benchmark | The busiest hour averages about 24 concurrent jobs; no speed-up factor is known | — |

## Risks & Mitigations

| Risk | Impact | Likelihood | Mitigation |
|------|--------|------------|------------|
| Tests fail on a shared machine that pass on hosted | High | Med | Parallel benchmark before cutover; per-slot isolation; one-variable fallback |
| Ruleset not enforced on Pro after the switch | High | Low | Verified first on cutover day; switch back if not |
| Peak outruns the pool | Med | Med | Sizing rule; nightlies moved out of the peak; burst VM |
| One VM is a single point of failure | Med | Med | Fallback variable; burst VM |

## Dependencies

| Dependency | Type | Status | Notes |
|------------|------|--------|-------|
| Owner decisions D1 to D7 | External | Open | design §8 |
| GitHub Pro | External | Not bought | D1 |
| Azure quota, resource group, app registrations | External | Not created | D3, D4 |
| Coordinator runbook (`claude-code-autonomy-r1`) | Internal | Draft, not on master | Needed for FR-20 |

## Team

| Role | Name | Responsibilities |
|------|------|------------------|
| Owner | Repository owner | Decisions D1 to D7; every purchase, setting and resource creation |
| Operator | release-coordinator session | Runs the runners after hand-over |
| Developer | Claude Code sessions | Implementation |

## Changelog

| Date | Version | Change | Author |
|------|---------|--------|--------|
| 2026-12-23 | 0.1 | Project initialized: design, spec, plan, tasks | Claude Code |
