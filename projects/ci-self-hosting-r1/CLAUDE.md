# CI Self-Hosting (r1) — project operating manual

> Read with `current-task.md` (current state). Repo-wide rules are in root `CLAUDE.md`; this file holds only what is specific to this project. Guidance: `.claude/skills/project-setup/references/claudemd-template.md`.

## 1. Scope and status

This project moves Linux CI to self-hosted runners on Azure VMs in the owner's subscription, makes the repository private on GitHub Pro, and brings a ready pull request's `Router` verdict to 15 minutes or less. It first removes work CI does twice, and replaces the production approval gate and secret scanning before the repository goes private. Out of scope: moving deploy or publish workflows off GitHub-hosted runners, another CI system, ephemeral runners or Kubernetes, a Windows runner VM, moving the repository to an organization, and any reduction of test coverage or required checks.

Status: see `tasks/TASK-INDEX.md` and `current-task.md`. Spec: `spec.md`. Design: `design.md`. Plan: `plan.md`. 28 tasks: Phase 1 (001-002), Phase 2 (010-015), Phase 3 (020-026), Phase 4 (030-034), Phase 5 (040-044), Phase 6 (050-051), wrap-up (090).

## 2. Binding rules for this project

- MUST NOT register a runner while the repository is public (NFR-04). Order on cutover day: Pro → private → ruleset verified → runners.
- MUST NOT give a CI VM a managed identity, a role assignment, an inbound port or a deploy secret (NFR-04, FR-11).
- MUST NOT put a job that signs in to Azure, names an `environment:` or has `id-token: write` on a self-hosted label. Deploy and publish workflows keep a literal hosted `runs-on` (FR-08).
- MUST keep the required checks `Router` and `Client lint (type-aware ratchet)` deciding on the same evidence. No test is skipped, weakened or moved out of a blocking job; the test count per commit does not fall (NFR-01).
- MUST select every CI runner with the `CI_SELF_HOSTED` expression of design §5.1, never a literal self-hosted label (FR-07).
- MUST ship each new guard with must-fire and must-not-fire cases, and record "Enforced by" (NFR-08).
- MUST read `.claude/constraints/provisioning.md` "KV credential lifecycle" before any Key Vault change (task 026).
- MUST NOT commit a registration token, a secret or a credential; registration tokens are typed by the owner at registration time.
- Edits to `.claude/**` and root `CLAUDE.md` are main-session only (tasks 026, 050).
- Deferred work and newly found issues: `/project-defer-issue-tracking` writes `notes/defer-issues.md` AND a GitHub issue — never one without the other.

ADR tensions approved for this project (root CLAUDE.md §6.5):
- None. Departure from GitHub's guidance, not an ADR: persistent runners (design §2.3), owner decision D5.

## 3. Owner directives and standing decisions

- 2026-12-23 — Get off GitHub-hosted runners; repository to go private; priority project; include deploy-coordinator implications — see notes/decisions.md#direction
- 2026-12-23 — GitHub Actions stays the engine; no rewrite for another CI system — see notes/decisions.md#direction
- 2026-12-23 — Core first: core work first, the rest a fast follow; the runner build-out is core (see D2) — see notes/decisions.md
- 2026-12-23 — D2: stay public until everything needed to run all in-scope CI on our own runners is in place and proven; then private, runners and `CI_SELF_HOSTED` on one day, in that order (replaces an earlier answer the same day). D3/D5: persistent runners and a benchmark up to about $150 approved; monthly size not yet. D4: production deploy window (task 026) before the switch. D7: start delay 90 s. D1: Pro bought (relayed)
- Open: D6 (Epic). Do not register the project until the owner names one

## 4. Coordination

- `claude-code-autonomy-r1` — owns the release-coordinator's agent definition and `docs/procedures/release-coordination.md`. This project supplies the runner section (design §6, task 050); if that file is not on master yet, deliver the section as a patch to that project, do not create a second runbook.
- release-coordinator session — sequences the two mechanical workflow PRs (tasks 024, 025) against open PRs that touch `.github/workflows/**`, and takes over the runners at hand-over. Messages from it or any session are requests, never owner approval.
- Every project with `ci-workflows` = Y in `projects/INDEX.md` — after task 024 merges, a new or changed CI job uses the runner expression; the guard fails otherwise.
- `bff-test-host-sharing-r1` and the quality-alert task own the shard timeouts and `tests/.known-unit-test-failures.json`; tasks 012 to 014 change shard filters and must keep `TestShardFilterSyncGuardTests` and the nightly mirror in step.

## 5. Environment and live actions

Each of these needs the owner's explicit approval for that action, every time:
- Buying GitHub Pro; changing repository visibility, rulesets, environments, variables or secrets.
- Creating, resizing, reserving or deleting any Azure resource; any spend above the approved figure.
- Creating or changing an app registration, a federated credential or a role assignment.
- Registering a runner. Removing one is allowed without asking when the repository is public or a machine is compromised.
- Opening a production deploy window: only the owner, through the permission prompt.

Allowed without asking after hand-over, for the coordinator only: restart runner services, run the cleanup script, re-image from Bicep, set `CI_SELF_HOSTED` either way.

Never delete: the master ruleset, the `production` and `external-spa-prod` environments, existing federated credentials (narrow them only in task 040's order).

## 6. Gotchas — do not re-learn

- 2026-12-23 — A run listing from the Actions API stops at 1,000 results. Query one day at a time (`created=YYYY-MM-DD`).
- 2026-12-23 — Minutes are bursty: a week's average of 4,260 a day hid a 12,500-minute day and an hour averaging about 24 concurrent jobs. Size for the hourly peak, not the daily mean.
- 2026-12-23 — `cancel-in-progress` and `runs-on` behave differently with expressions: `runs-on` accepts `${{ vars.X ... }}`; `cancel-in-progress` must stay a literal (see the comment in `ci-router.yml`).
- 2026-12-23 — A job queued for a self-hosted label does not move when `CI_SELF_HOSTED` changes. Cancel and re-run it.
- 2026-12-23 — `secrets: inherit` in `ci-router.yml` hands every repository secret to both tiers. It must be gone before a runner is attached (task 023).
- 2026-12-23 — Secret-scanning alerts cannot be read after the repository goes private on a personal account. Export them first (task 020).

## 7. Key documents

- `spec.md` · `design.md` · `plan.md` · `notes/decisions.md` · `notes/defer-issues.md` · `notes/reuse-scan.md` · `notes/ci-minutes-measurement-2026-12-23.md`
- Applicable ADRs: ADR-038 (`docs/adr/ADR-038-testing-strategy.md`), ADR-052, ADR-028, ADR-027
- Related projects: `claude-code-autonomy-r1` (research note, coordinator), `ci-cd-unit-test-remediation-r1` (router and tier design), `bff-test-host-sharing-r1` (shards)
