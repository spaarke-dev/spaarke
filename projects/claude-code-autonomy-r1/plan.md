# Plan: Claude Code autonomy

Last updated 2026-12-23. Evidence: `notes/research/report-multi-session-orchestration.md` and `notes/inventory-2026-12-22.md`.

## Target

A session takes an approved spec to a merged pull request without asking, except for the closed list in root `CLAUDE.md` §6. The owner writes specs, sets policy, approves irreversible actions and samples what merged.

Measure: turns that end with a question, per project, split into "on the §6 list" and "not on it". Baseline (2026-12-22): 15% of turns in `unified-access-control-r2`, 27% in `spaarke-ai-platform-consolidation-r1`; most were about merge, PR or continuing.

## Steps

| # | Step | State | Who |
|---|---|---|---|
| 1 | Baseline | Done (inventory §1, §9). Two built-in audits still to run | Owner runs the audits |
| 2 | Prune stop instructions | Group 1 merged (#4498); group 2 in review; groups 3–4 open | Session; owner merges |
| 3 | Permissions and stopping | Open; steps in `owner-steps.md` §1 | Owner applies user settings |
| 4 | Merge gate | 4a merged (#4518); 4c merged (#4499); 4b (GitHub organization for merge queue) not planned, revisit only if combined merges break master | Done |
| 5 | Shared dev environment | Open | Session; owner decides policy |
| 6 | Projects coordinator pilot | Open; depends on 2–4 | Owner starts it |

### 1. Baseline

Done: stop-instruction counts by category and the per-project question counts.

Open, owner-run (slash commands a session cannot run for you):

- `/doctor prompt-audit` in the main checkout: flags instructions written for older models, contradictions and dead references.
- `/skill-doctor`: context cost and use count per skill. With about 70 skills, the least-used ones may already be losing their descriptions from the listing.

Save both outputs under `notes/`.

### 2. Prune

One group per pull request, so the effect of each can be measured.

| Group | Content | State |
|---|---|---|
| 1 | Root §6 decision-authority block; continue, commit, PR and merge questions in `task-execute`, `project-continue`, `push-to-github`, `worktree-sync`, `merge-to-master` | Merged (#4498) |
| 2 | Remaining continue and confirm questions (UI tests, conflicts, quality checks before commit, checkpoint commit, resume point); §6 states what Path A checks before auto-merge. The line inventory (`notes/prune-groups-2-3-lines.md`) showed most "stop on failure" lines are gates that already mean "fix it", so they stay | In review |
| 3 | `task-create` escalation triggers and `/goal` conditions: triggers written as "ask for approval before X" with a reason; a blocked task no longer ends the wave | Open |
| 4 | Emphasis and duplicates: capitals, "MANDATORY", prose that restates a hook or CI check; skills only the owner starts (`deploy-new-release`, `provision-environment`) get `disable-model-invocation: true` | Open, after the step 1 audits |

Kept as they are: production deploy, provisioning, destructive and secret operations (inventory categories D, E, H), the interactive design and spec stages (G), and §6.5 ADR paths.

Also in this step: review the shared auto memory at `~/.claude/projects/C--code-files-spaarke/memory/`. Every worktree of the repository reads it, so one session's caution becomes every session's rule.

### 3. Permissions and stopping

Each kind of stop has its own control.

| Stop | Control | Where |
|---|---|---|
| Permission prompt per tool | Auto mode | User settings (project settings cannot set it) |
| Guaranteed prompt | `permissions.ask`, kept to the §6 list | Project settings (already close) |
| Turn ends early | `/goal` with a turn cap, or the existing `Stop` hook | Per task run |
| "Shall I continue?" | Root §6 plus Anthropic's "Finishing work" text | Root `CLAUDE.md` |

Owner-only: a session must not change its own permission settings. Draft for `~/.claude/settings.json`, to check against `code.claude.com/docs/en/auto-mode-config` before applying. The file is 197 KB: back it up and insert the keys by hand.

```json
"permissions": { "defaultMode": "auto" },
"autoMode": {
  "environment": [
    "$defaults",
    "Solo developer on a personal machine. The repository is spaarke-dev/spaarke on GitHub; master is protected by a ruleset with required checks and pull requests.",
    "Non-production: Azure resource group rg-spaarke-dev (App Service spaarke-bff-dev) and the Dataverse environment spaarkedev1. Production: anything in rg-spaarke-platform-prod, api.spaarke.com, spaarke-prod, and any rg-spaarke-<customer>-<env> group."
  ],
  "allow": [
    "$defaults",
    "Turning on auto-merge for a pull request in spaarke-dev/spaarke is allowed: the master ruleset's required checks decide whether it merges.",
    "Deploying to spaarke-bff-dev or spaarkedev1 is allowed: they are the shared development environment."
  ]
}
```

Keep every session in the same permission class. A session in bypass mode holds messages from other sessions for an approval dialog the Desktop app cannot show, and drops them after five minutes.

### 4. Merge gate

Today a green `Router` check proves the solution compiles and the architecture tests pass. It does not prove the unit tests pass or that any client bundle builds (inventory §4).

- 4a. **Next priority.** The `Full Unit Tests (Debug)` job is advisory (`ci-router.yml:458-481`, FR-A03 of `ci-cd-unit-test-remediation-r1`) and shows green even when tests fail; the verdict is only in its "Report result" step. Until that changes, Path A reads that verdict before auto-merge. Change: expose the verdict as a workflow output and have `Router` fail on `fail` (not on `cancelled` or `skipped`). On master the suite passed in every one of the last 30 runs where it ran; it takes about 21 minutes, inside the current 25-minute PR time. This reverses FR-A03, so it needs the owner's yes. Then add a PR build for the SpaarkeAi bundle and PCF controls, since a push to master deploys SpaarkeAi.
- 4b. Owner decision. GitHub's merge queue is not available on a repository owned by a personal account. Options: move the repository to a GitHub organization (free for public repositories) and use the merge queue; or keep auto-merge and accept that two pull requests that each pass alone can break master together. Recommendation: the organization.
- 4c. In review (#4499): `deploy-bff-api.yml` no longer offers `dev`, which deployed to `spaarke-bff-prod`; `bff-extensions.md` no longer tells sessions to use it. The workflow last ran in June 2026.

### 5. Shared dev environment

There is one development environment and about twenty sessions. Research found no tested scheme for this; the position it supports is one serialised path.

- SpaarkeAi and the Office add-ins already deploy from master on push.
- BFF: restore deploy-on-merge to `spaarke-bff-dev` through one workflow with a concurrency group, so "dev runs master". This reverses the 2026-08-11 decision that CI never auto-deploys, so it needs the owner's yes.
- A session that needs its branch on dev before merge says so and waits for a slot; `docs/procedures/dev-bff-deploy-coordination.md` covers this today.
- Add `permissions.ask` rules for production targets that have none: `gh workflow run deploy-bff-api.yml`, `Deploy-OfficeAddins.ps1` (its default is production).

### 6. Projects coordinator pilot

Claude Code Projects (public beta) is the built-in coordinator: one conversation starts and tracks threads and shows which are working, waiting on the owner or ready for review.

- Use local threads through Remote Control. Cloud threads do not run the repository's hooks, permission rules or MCP servers.
- Put the standing brief in the project's instructions; local threads do not load project memory.
- Coordination state stays in `TASK-INDEX.md`, pull requests and CI. The coordinator reads it and does not replace it.
- Order: one thread on a small real task, then three, then more.

To check during the pilot, because the documentation does not say: whether a local thread can run in an existing `spaarke-wt-*` worktree; which copy of `.claude/settings.json` it reads; whether the account has Projects access (individual plans are on a waitlist).

Not built: a coordinator lease, a shared-action guard hook, a question guard, a decision-tier scheme. The research found locks and leases cut throughput and that a coordinator's own report is the least reliable state.

## Existing projects

- Instructions load from each worktree's own copy. A running project gets the prune when it merges master into its branch. The owner asked for this on 2026-12-23; `uac-r2` coordinates the project sessions and was told. It is waiting for the owner's confirmation in its own session.
- Project `CLAUDE.md` files and open POML tasks carry their own stop rules and escalation triggers. They are not swept: each project rewrites them at its next task boundary, or keeps them where the owner set them on purpose.
- Sessions in the main checkout or in randomly named worktree folders cannot be identified as a project by the hooks; move them to `spaarke-wt-<project>` folders when convenient.

## Review

Repeat the prune every three to six months and after each model release.
