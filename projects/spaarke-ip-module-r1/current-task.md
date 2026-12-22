# Current Task State

> **Last Updated**: 2026-12-22 midday (switch merged; 064c-1 and IpBaseDateCheck in full test runs; PeriodStanding building)
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Work branch** | `work/spaarke-ip-module-r1`, pushed. Holds 064a, 064g-1, 064h, engine 405a, and the engine renewal switch `Rules:IpRenewals:Enabled` (merge f6cb4619b8, off by default) plus notes. rules-engine lands its tasks here: **never rebase or force-push**; update with `git merge --ff-only origin/work/spaarke-ip-module-r1`. |
| **Master hold** | The switch part is met. Still needed: engine 405c on the branch, the other module-merge conditions, and the owner's go. The branch lacks master's YamlDotNet fix (#4425): merge master with the owner's go; until then local builds and tests need `-p:NuGetAudit=false`. The IP branch carries Console changes, and a merge to master can publish the Console to DEV automatically: say so when asking for that go. |
| **064c-1** | C:\wt\ip064c, branch ip-r1/task-064c, local head a40aca299c, NOT pushed (origin is at the shape, 0407001393). Code, tests and mutants are done. Uncommitted: notes/task-064c-1-notes.md (has RESULTS_PLACEHOLDER to fill). |
| **IpBaseDateCheck** | C:\wt\ipbasedate, branch ip-r1/basedate-check, local head 80957fbc71, NOT pushed. Code, tests and mutants are done. Uncommitted: notes/ipbasedatecheck-notes.md. |
| **Full test runs (background, bfkze4ytn)** | Two lanes, logs in the scratchpad: 064c1-unit + basedate-arch, then basedate-unit + 064c1-arch. The PC was overloaded by other sessions: 30+ host-start timeouts (TaskCanceledException) in 064c1-unit, none in IP. Rerun failures alone when the PC is quieter; don't call them harmless before that. |
| **PeriodStanding (agent running)** | C:\wt\ipstanding, branch ip-r1/period-standing, cut from a40aca299c. Contract and ruling: task-064-notes.md, "PeriodStanding". rules-engine sends a shape-only commit (`enum IpRenewalPeriodStanding { Open, StandingAbandoned, Settled }`) to cherry-pick; if ours is done first, send ours. uac-r2 reviews it with 405c. The agent runs filtered tests only; the full suites are ours to run. |
| **DEF-40 (c)** | New switch-on condition (uac-r2): move the routine stage change (`IpStageChange.cs:278`, writes as the user) to caller check + app write, with the guard change in the same PR, two Opus passes. Inventory: notes/def40-column-writers.md. Next: a short shape for uac-r2, then build. |
| **Switch-on conditions** | 064c-1..4 reviewed; DEF-40 (c) deployed, then lifecycle + closed reason secured; sprk_iprenewal columns secured; engine 405c, 405d, 405e, 405f, 405g, 405h. `sprk_event.sprk_intentkey` is NOT field-secured (405h's copy replaces it). All live steps need the owner's go in uac-r2's session. |
| **Exact next action** | (1) When the test runs end: rerun failures alone, fill the notes, commit, push both branches, send both to uac-r2 (one pass each), then ask the owner's go to merge each. (2) When the PeriodStanding agent reports: check, run the full suites, send to uac-r2 and rules-engine. (3) Write the DEF-40 (c) shape. (4) After 064c-1 merges: tell rules-engine (405f, 1.6.0); send the IpBaseDateCheck API to data-onboarding-r1. |
| **Open owner questions** | None. |
| **Next slices** | 064c-2 (add uac-r2's no-cap conditions to the shape first), 064c-3, 064c-4 (with 405f), 064c-5, 064b, 064d, 064e, 064f, 064g-2. DEF-41 #4418: the timeline widget is live in the DEV Console; where it opens is the owner's decision. |
| **DEV live state** | BFF build 95, no IP code, gate PASS. Nothing IP applied today. |

## Peers

- uac-r2: local_94feedd9-4df1-43b0-b64b-8f530ca3626a (review gate; BFF deploys).
- rules-engine-r1: local_4d54f7e0-1205-4439-b10a-98168ef2752f (405a and 405c on our branch; 410 bindings in task-064-notes.md).
- data-onboarding-r1: local_88c89de6-2882-460f-aa55-f624cc20a6fd (waits for the IpBaseDateCheck heads-up).

## Commit notes

- Before each commit: `export PATH="/c/nvm/v22.18.0:/c/code_files/spaarke/node_modules/.bin:$PATH"`. Never use `git stash`. The repo is public. Remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1`. Run the FULL unit suite (not only `~Ip`) before any merge; the filtered runs missed 3 failures on 2026-12-21.
