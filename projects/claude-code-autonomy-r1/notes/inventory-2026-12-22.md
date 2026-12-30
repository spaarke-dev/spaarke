# Inventory for the autonomous-execution instructions (Section 2), 2026-12-22

> Taken read-only from master at `b5b356aade`, the live GitHub repository `spaarke-dev/spaarke`, and this machine. Paths are repo-relative. `S/` = `.claude/skills/`, `C/` = `.claude/constraints/`, `P/` = `docs/procedures/`.
> Method: keyword and file searches by four read-only agents plus direct checks. "Not found" means not found by these searches. Nothing was run, deployed or changed.

## 1. Stop language

223 pause, ask or approval instructions were found in the named skills, root `CLAUDE.md`, constraints, rules, agents, templates and `docs/procedures/`. Other skills add roughly 150 more, most of them in `provision-environment`, `deploy-new-release`, `design-to-spec` and the prototype skills.

| Cat | Meaning | Count | Treatment under the instructions' §3 |
|---|---|---|---|
| A | Which approach / design choice | 3 | D1 or D2: remove the ask |
| B | Whether to continue / next task | 15 | Remove |
| C | Merge, push, PR, dev deploy | 26 | Commit, push and PR asks can go in Stage 1. Merge asks can go once the unit suite is a blocking check (§4), using the existing `gh pr merge --auto` path. Dev-deploy asks stay until the deploy lane exists |
| D | Production deploy, provisioning, release | 13 | Keep (S3, customer environments) |
| E | Destructive or irreversible | 15 | Keep (S1) |
| F | Security, auth, ADR conflict | 13 | Rewrite per reconciliation X-8 |
| G | Interactive at design/spec stage | 24 | Keep: these stages stay interactive (§4.1) |
| H | Only the human can supply | 4 | Keep (S6) |
| I | Other | 110 | Mostly "stop on failure" halts that ask nothing: becomes "fix it" (D1) or `BLOCKED.md` and next item. A minority are real asks (which project, untracked files, archive project) and need a per-line call |

The lines that most directly stop an executing session:

| File:line | Says | Cat |
|---|---|---|
| `S/task-execute/SKILL.md:670` | "Ready to begin next task? [Y/N]" | B |
| `S/task-execute/SKILL.md:682` | "Merge now? [y/n]" | C |
| `S/task-execute/SKILL.md:566` | Ask to mark the project complete | B |
| `S/task-execute/SKILL.md:228` | Ask before switching task | B |
| `S/task-execute/SKILL.md:480` | Ask the user on product or policy choices | A |
| `S/task-execute/SKILL.md:497-501` | ADR conflict: escalate for approval | F |
| `S/task-execute/SKILL.md:558-560` | Non-converging fixes; ask before fixing outside the task's files | I |
| `S/task-execute/SKILL.md:426-449` | Compaction: checkpoint, stop, request `/compact` | I |
| `S/project-continue/SKILL.md:183,297-304,466` | CI failing / blocker resolved / ready to start | B |
| `S/project-pipeline/references/interactive-mode.md:14-31,71` | Wait between steps and tasks | B, G |
| `S/project-pipeline/SKILL.md:152` | Two or more reuse candidates: ask or stop | A |
| `S/merge-to-master/SKILL.md:167,259,291` | Ask on conflicts; direct merge needs an explicit request | C |
| `S/push-to-github/SKILL.md:322,383,426` | Confirm commit and message; ask whether to create the PR | C |
| `S/worktree-sync/SKILL.md:147,375` | Untracked files; merge or rebase | C |
| `S/bff-deploy/SKILL.md:200-201` | Tell the user to deploy; don't unless asked | C |
| `S/master-deploy/SKILL.md:12` | Other sessions: open a PR, tell the owner, don't deploy | C |
| `CLAUDE.md:78,86,90` | §6 escalation; §6.5 the human chooses the ADR path | F |
| `C/bff-extensions.md:231` | Confirm in the team channel before a worktree dev deploy | C |

Already autonomous: `S/master-deploy/SKILL.md:14,270` (runs with no questions) and `S/provision-environment/SKILL.md:3105` (owner directive: end to end with no human interaction is the end state).

Full table: agent output summarised here; regenerate with the patterns in the instructions' §2.1 excluding `.claude/worktrees/` and `.claude/skills/_archived/`.

## 2. Pipeline touchpoints

| Item | Today |
|---|---|
| Status stores | POML `<status>` (`not-started`, `in-progress`, `completed`, `completed-with-escalation`, `blocked-shipped`, `cancelled`, `deferred`); `tasks/TASK-INDEX.md` tokens (`[open]`, `[wip]`, `[done]`, `[escalated]`, `[blocked]`, `[cancelled]`, `[deferred]`) with a Dependencies column; `current-task.md` |
| Machine-readable status file | **None** |
| Existing parser | `scripts/check-task-status-drift.ps1:67-78,122-226,278-372` reads POML status and TASK-INDEX rows (two layouts), compares them, and has tests in CI (`ci-standalone-checks.yml:530`) |
| Index format | Varies between projects (column order differs) |
| Step 9.5 result | Free text in `current-task.md` "Quality Gates" and POML `<notes>`; wave sub-agents return JSON with `gatesRun` and `escalation` (`S/project-pipeline/SKILL.md:312-313`). No verdict file |
| Step 9.5 → human | Out-of-scope defect filed and reported (`:476-478`); product or policy choice (`:480`); ADR Path A/B (`:496-500`); non-convergence (`:558`); before fixing outside the task's files or building a guard (`:560`) |
| `/goal` | Compiled **per wave** by `task-create` Step 3.85, stored in TASK-INDEX; turn limit tasks × 6; never eligible for auth, deploy, irreversible, breaking or `.claude/` work, or for 1–2 tasks |
| `BLOCKED.md` | `projects/{name}/BLOCKED.md`; no schema; written when a POML `<escalation><trigger>` fires or a cap is hit inside a `/goal` loop; the loop then ends. No rule to continue with other tasks. Two exist, one named `BLOCKED-031.md` |
| AIP-003 | **Retired 2026-07-08** with the `.claude/protocols/` layer |
| Project identity | Branch `^work/(.+)$`, then folder `^spaarke-wt-(.+)$`, first with a `projects/<name>` folder (`.claude/hooks/reinject-project-state.ps1:22-35`; `scripts/quality/context-checkpoint.py:174-186`). No match in the main checkout or in `spaarke-worktrees/<random>` folders |
| Spec template | `S/design-to-spec/references/spec-template.md`; headings fixed verbatim (`S/design-to-spec/SKILL.md:187`). No Autonomy section |
| Plan ordering | `project-setup` builds phases from spec sections; `task-create` numbers by phase, deploy tasks at phase end. Nothing orders a thin visible slice first |
| POML file lists | `<context><relevant-files><file role="new|modify|canonical-reference">` and `<outputs>`. No `<scope>` element |

## 3. Hooks and settings

Project `.claude/settings.json` (`defaultMode: acceptEdits`):

| Event | Matcher | Script | Effect |
|---|---|---|---|
| PreToolUse | `Agent\|Task\|Workflow` | `scripts/quality/require-agent-model.py` | deny a launch with no model |
| PreToolUse | `Bash\|PowerShell` | `guard-worktree-links.py`, `guard-python3-stub.py`, `guard-gh-pr-files.py`, `guard-dotnet-format-workspace.py` | deny narrow command shapes |
| PreToolUse | `mcp__.*(navigate\|preview_start)` | `guard-tenant-admin-browse.py` | tenant admin pages |
| PostToolUse | `Edit\|Write` | `post-edit-lint.sh` (async) | advisory lint |
| PostToolUse, UserPromptSubmit, PreCompact, SessionStart `compact` | — | `context-checkpoint.py` | context prompts, git snapshot |
| Stop | — | `task-quality-gate.sh` (timeout 420 s) | blocks once on build, typecheck or ArchTest failure; honours `stop_hook_active` |
| SessionStart `compact` | — | `.claude/hooks/reinject-project-state.ps1` | re-injects `current-task.md` and the project `CLAUDE.md` directive sections |
| SessionStart `startup\|resume` | — | `quality-alert-banner.py`, `runaway-processes.py banner` | banners |

- `permissions.ask`: Key Vault secret delete/purge/recover/restore and client-secret writes; `git stash pop/apply/drop/clear`; `git push --force`; `Deploy-Release.ps1`; `Provision-Customer.ps1`.
- `permissions.allow` includes bare `Bash` and `PowerShell`, and Dataverse MCP `create_record`, `update_record`, `update_table`.
- No `.claude/settings.local.json` in the main checkout.
- User settings (`~/.claude/settings.json`, read only, keys only): top-level keys `agentPushNotifEnabled` and `permissions` (1,355 allow rules, 370 additional directories). **No hooks, no `autoMode`, no `crossSessionInbound`, no `dialogExpiry`.**
- All hooks are Python except one PowerShell and two bash scripts. None is Node.

## 4. CI coverage

Master is governed by ruleset 21824191 (classic branch protection is absent):

| Setting | Value |
|---|---|
| Required checks | `Router`, `Client lint (type-aware ratchet)` |
| Branches must be up to date | **No** (`strict: false`) |
| Required approvals | **0** |
| Bypass actors | None |
| Other | no force push, no deletion, pull request required |
| Merge queue | None; the repository is user-owned, so GitHub merge queue is not available |
| Repo | auto-merge allowed; branches not deleted on merge |

What `Router` proves (`.github/workflows/ci-router.yml`, `ci-tier1-blocking.yml`):

- **Blocking (Tier 1):** `dotnet build Spaarke.sln` (Debug); full `Spaarke.ArchTests`; path-conditional integration, auth and MCP-widget smoke jobs; eval gate; tenant isolation; naming conformance; Compose fidelity gate; changed-C# format.
- **Advisory (Tier 2, left out of Router's verdict):** the **full unit-test suite**, lint, format, markdown links.
- **Skipped entirely:** docs-only PRs and draft PRs skip Tier 1 and Tier 2 and still pass.
- **Not required, run on PRs:** Release build and BFF publish, dependency audit, Trivy, client typecheck, PCF ESLint, script tests (`ci-standalone-checks.yml`); Office add-in tests.
- **Nightly only:** client Jest suites (`client-tests.yml`), PCF production build, external SPA Vitest.

| Component | Built on a PR | Tested on a PR | In a required check | Gap |
|---|---|---|---|---|
| `Sprk.Bff.Api` | Yes (Debug) | ArchTests and gates required; unit tests advisory | Partial | Unit suite, Release publish and vulnerability audit not required |
| `Spaarke.Core`, `Spaarke.Dataverse`, other server libs | Yes | Unit tests advisory | Partial | Unit suite not required |
| PCF controls | **No** | ESLint (not required), source scans | Scans only | No PR build or typecheck; Jest nightly |
| Code Pages incl. SpaarkeAi | **No bundle build** | Lint for listed folders, scans | Lint and scans | SpaarkeAi Jest (153 files) nightly; no build before merge, yet a push to master deploys it |
| Shared UI | Typecheck (not required) | Four guards; most Jest nightly | Partial | Typecheck and Jest not required |
| Dataverse solutions, web resources | Pack on path (not required) | ArchTests | Partial | No import test |
| Intake engine image | On path | Build, parity, Trivy | **No** | Not required |
| Provisioning sidecar | On path | Pester | **No** | Not required |
| L2 control plane | Yes | Unit tests advisory | Partial | Unit suite not required |
| External SPA | **No** | Scans; Vitest (87 files) nightly | Scans only | Build only at deploy |
| Office add-ins | Typecheck only | Jest (not required) | **No** | A push to master deploys them |
| Teams app | No | None | **No** | Checked only at deploy |
| MCP widgets | Yes | Jest and conformance | **Yes** | — |
| Bicep | Lint and build (not required) | Template ArchTests | Partial | No what-if |

Reliability now: the last 20 Router runs on master all concluded success, which does not show the advisory unit tests passed. A PR Router run takes a median of 25 minutes, including a deliberate 5-minute delay. Open quality alerts: #1906 `client-tests` (since 2026-10-15) and #2866 `weekly/duplication-sweep`.

**Consequence for "passing CI is the approval":** today a green PR proves the solution compiles and the architecture guards hold. It does not prove the unit tests pass, that any client bundle builds, or that a PCF control compiles. The instructions' §5.3 requires these gaps closed before CI replaces review.

## 5. Deploy paths

### 5.1 Workflows

| Workflow | Trigger | Target | Concurrency (cancel) | Post-deploy check | Rollback |
|---|---|---|---|---|---|
| `deploy-bff-api.yml` | dispatch only (default `production`) | `spaarke-bff-prod`, staging slot then swap | per env (false) | `/healthz` blocking, `/ping` warning | automatic swap-back |
| `deploy-promote.yml` | dispatch | App Services named by secrets; dev, staging, production | per target (false) | `/ping`, `/healthz`; can be skipped by input | none found |
| `deploy-spaarke-ai.yml` | **push to master** (paths) and dispatch | `sprk_spaarkeai` on `spaarkedev1`; production by dispatch only | per env (false) | web resource exists | re-dispatch a good commit |
| `deploy-office-addins.yml` | **push to master** and to `work/SDAP-outlook-office-add-in` (paths); dispatch | Static Web App | **none** | **none** | none |
| `deploy-external-spa.yml` | dispatch (default `dev`) | SWA dev or prod | per env (false) | pre-deploy only | rollback tag |
| `deploy-teams-app.yml` | dispatch | artifact only | per env (false) | package check | none |
| `publish-*`, `build-*-image` | push to master (paths), PR, dispatch | blob container / ACR pointers | per ref (false) | build checks | previous pointer (some) |
| `deploy-infrastructure.yml` | PR, push, dispatch | deploys nothing (lint and build) | per ref (true) | — | — |

**Defect found:** `deploy-bff-api.yml`'s `environment` input changes only the concurrency group (`:44`). The jobs are hard-coded to `rg-spaarke-platform-prod` / `spaarke-bff-prod` (`:248-249`, `:361-362`), so a dispatch with `environment=dev` deploys to production resources. Its header (`:4`) still says it triggers on push to master. Not filed yet.

**Why BFF auto-deploy was removed** (`deploy-bff-api.yml:25-27`, project `dotnet-10-upgrade-r1`, 2026-08-11): BFF deploys are operator-driven from the worktree. No issue is linked and no further reason is recorded there.

### 5.2 Scripts

| Path | Default target | Verification | Rollback |
|---|---|---|---|
| `scripts/Deploy-BffApi.ps1` | `spaarke-bff-dev` (`-Environment dev`) | hash read-back through Kudu, `/healthz`, CORS | swap-back only with `-UseSlotDeploy` |
| `scripts/Deploy-WorkspaceBff.ps1` | `spaarke-bff-dev` (raw `az webapp deploy`) | `/healthz` | none |
| `scripts/provisioning/Deploy-ControlPlane.ps1` | control plane | `/healthz` | swap-back |
| `scripts/Deploy-OfficeAddins.ps1` | default **production** | warning only | none |
| `scripts/Deploy-Platform.ps1`, `Deploy-RedisCache.ps1`, `Provision-CosmosDb.ps1`, `ai-search/Deploy-AllIndexes.ps1` | by `-Environment` | post-deploy checks, `-WhatIf` | none |
| `scripts/Deploy-Release.ps1` | environment list | validation phase | BFF slot rollback |
| `scripts/Provision-Customer.ps1` | default **prod** | verify steps warn only | none |
| Solution import (`lib/Publish-SolutionComponents.ps1`, `Import-SolutionScoped.ps1`, `Import-SpaarkeMasterPackage.ps1`) | `-EnvironmentUrl` mandatory | — | none |
| Web resources (`Deploy-SpaarkeAi.ps1`, `Deploy-WizardCodePages.ps1`, `Deploy-WebResourceInline.ps1`, side panes, `master-deploy/*.mjs`, `Deploy-NavigatorPane.ps1`) | `$env:DATAVERSE_URL` or `spaarkedev1` | varies | none |
| Schema, security, seed, backfill, repair, role-grant scripts | mix of mandatory, env var and `spaarkedev1` | — | none |

About 310 script files write to Azure or Dataverse by a text scan (a heuristic). A command-text guard cannot enumerate them one by one; it can match the tools they call (`az webapp deploy`, `az deployment`, `pac solution import`, `pac pcf push`, `swa deploy`, `gh workflow run`, `gh pr merge`) and a short list of named deploy scripts.

Smoke tests that exist: `scripts/Test-Deployment.ps1` (health, auth challenge, Dataverse, AI and platform services), `Test-BffDevDeployReadback.ps1`, `Validate-DeployedEnvironment.ps1`. Web-resource and add-in deploys have none beyond "the resource exists".

### 5.3 Skills, MCP and existing guards

- Deploy skills with **no** confirmation step: `bff-deploy`, `azure-deploy`, `code-page-deploy`, `pcf-deploy`, `dataverse-deploy`, `dataverse-create-schema`, `office-addins-deploy`, `ribbon-edit`, `master-deploy`. With one: `deploy-new-release`, `provision-environment`.
- Merge commands in skills: `gh pr merge {n} --auto --merge` (`merge-to-master:327`), `gh pr merge {n} --merge` (`worktree-sync:277`), `gh pr merge --squash [--delete-branch]` (`push-to-github:131,565`), `git push origin master` (`merge-to-master:448`, Path B only). Bash and PowerShell forms are identical.
- Dataverse MCP `create_record`, `update_record`, `update_table` are allowed without a prompt and point at `spaarkedev1`.
- No `permissions.ask` rule and no hook covers `gh pr merge`, `gh workflow run`, a push to master, `az webapp deploy`, `pac` or `Deploy-BffApi.ps1`. The main checkout's untracked `.claude/settings.local.json` allows several of these outright.

### 5.4 Environments

| Class | Resources |
|---|---|
| Non-production | `spaarke-bff-dev` / `rg-spaarke-dev`; `spaarkedev1.crm.dynamics.com`; `swa-spaarke-external-spa-dev`; `spaarke-office-addins`; `sprkcontrolplanedevacr`; `sprkcpartifactsdev` |
| Production | `spaarke-bff-prod` (+ staging slot) / `rg-spaarke-platform-prod` / `api.spaarke.com`; `sprk-platform-prod-kv`; `swa-spaarke-external-spa-prod` and `swa-spaarke-office-addins-prod` (no content yet); `spaarke-prod.crm.dynamics.com` (future); the SharePoint Embedded billing account (never delete) |
| Customer | `rg-spaarke-{customer}-{env}`; the ACME stamp, which serves as the demo |
| Stopped or retired | `sprksharedprod-api` (stopped 2026-09-30); `spaarke-demo` and `spaarke-bff-demo` (deleted 2026-10-14); `spe-api-dev-67e2xz` (superseded, still named "Dev" in `C/azure-deployment.md:238`) |

There is one shared non-production environment (dev). Section 5.4's "non-production environments: `autoDeploy: true`" therefore means dev only.

## 6. The current coordinator

No session acting as a build-and-deploy coordinator was found among the 43 sessions listed on 2026-12-22, and no coordinator rules file was found in the repo. What exists:

- `S/master-deploy/SKILL.md:12-14`: one skill that deploys master, with the rule that other sessions open a PR and do not deploy.
- `P/dev-bff-deploy-coordination.md`: peer OKs and owner approval for live changes on dev.
- The system-monitor session (read-only in the repo by its own rules) and the daily `quality-alert-triage` scheduled task.
- Each project session merges its own PRs with `gh pr merge --auto --merge` (`S/merge-to-master`).

If a coordinator session exists under another title, its rules were not found and need pointing out.

## 7. Worktrees and sessions

- `git worktree list`: 279 entries. 36 are `spaarke-wt-*` project worktrees; 99 are agent worktrees under `.claude/worktrees/`; the rest are root-level `C:\wt*` and `spaarke-worktrees/*` folders.
- 41 open pull requests. No `ready-to-merge` label exists.
- About 22 project sessions are live in Claude Desktop under "Active Projects". At least three run where project identity cannot be derived from branch or folder: `rules-engine-r1` in the main checkout, and `data-onboarding-r1`, `specialist-legal-agents` and `messaging-r4` in `spaarke-worktrees/<random-name>`.
- Sessions spawn task sessions in their own worktrees (`rre-412`, `rre-414`, …), so "one project session per worktree" does not hold.

## 8. Platform

Windows 11 Pro. Sessions have both PowerShell 7.6 and Git Bash. Node v22.18.0 and Python 3.13.5 are on `PATH`. Existing hooks are invoked as `python "${CLAUDE_PROJECT_DIR}/…"`.

## 9. Stop baseline (counts only)

Heuristic counts from the local transcripts of two project folders, from the new account's history (since 2026-12-12). A "turn ending with a question" is an assistant turn whose last lines end in `?` or carry the 🔔 marker; types are assigned by keyword. Tool-permission prompts are not recorded in transcripts and are not counted. No transcript text was copied.

| Project | Turns ended | …with a question | merge / deploy / PR | continue? | possible real blocker | other (incl. implementation) |
|---|---|---|---|---|---|---|
| `unified-access-control-r2` | 941 | 140 (15%) | 88 | 3 | 1 | 48 |
| `spaarke-ai-platform-consolidation-r1` | 139 | 38 (27%) | 14 | 6 | 0 | 18 |

Neither session used the `AskUserQuestion` tool: every question was asked in prose at the end of a turn. A question guard on `AskUserQuestion` alone would therefore catch none of these; the continue guard on `Stop` is the one that matters. `messaging-communication-app-r4` runs in a randomly named worktree folder and was not located by project name.

Merge, deploy and PR questions are the largest type (63% and 37% of questions).
