# Current Task State — spaarkeai-mcp-bff-api-r2

> **Last Updated**: 2026-12-06 ~20:30Z (checkpoint at 85% context)
> **Phase**: Build phases 0–3 are merged and live on dev; 31 of 38 tasks are done. Open: 019, 029, 039 (browser-pane parts only), 041 (run D), 043 (E2E), 090 (wrap-up).
> **Working list:** `STATUS-REPORT-2026-12-06.md` §6 (A1–A16).

## In flight
| Branch / worktree | Fixes | State | Next |
|---|---|---|---|
| PR #3825 `work/spaarkeai-mcp-bff-api-r2-runstatus` (`C:/wt3615`) | #3615 failure category, #3178 stale Running → timed_out (playbook and Binding runs), widget `timed_out` | 4 commits through 3eb729da68 (review F1/F2/K4 fixed). +4.1 KB vs f17c580edf. CI running. | Merge when green (owner); then A13 deploy |
| PR #3817 `work/spaarkeai-mcp-bff-api-r2-briefing-prefs` (`C:/wt3232`) | #3232 saved Daily Digest preferences | 3 commits through aa1486eb5d. +4.6 KB. CI mostly green, advisory still running at last look. | Merge when green (owner); then A13 deploy |
| `work/bff-request-first-sampler` (`C:/wt2158`), not pushed | #2158/#3801 sampler B | f9037e523c + b36a30e172 (Server/Consumer and `Sprk.*`/`Spaarke.*` roots at RequestRatio via `RequestFirstOwnSourceProcessor`; others at BackgroundRatio). 25/25 Issue2158 tests; ArchTests 3031. +2.8 KB vs master 6fe1bc196d. One adversarial review (opus) running. | Fix any fix-now findings, push, PR. After it is live on dev, remove the dev `OTEL_TRACES_SAMPLER*` settings (BEFORE/AFTER notices) |

Publish-size baselines (same widget dists): f17c580edf zip 45,743,114; 6fe1bc196d zip 45,751,338 (`C:/wtr2base`, now detached at 6fe1bc196d). Script: scratchpad `measure-publish.ps1`.
Filed today, not in any PR: #3824 (4 ActivitySources never registered: Communication, Document, chat tools, JobStatus).

## Done today (2026-12-06)
- Status report and action list; #3714, #3303, #3218, #3226 closed; #3752 closed as a duplicate of #2158 (root cause: the default 5 traces/s sampler); #3801 filed. Source of #3801: uac-r2's 2–5 min safety-net jobs (~19 parentless root traces/s); #3801 retitled.
- **A on dev** (owner "Yes, A now + B"): `OTEL_TRACES_SAMPLER=microsoft.fixed_percentage`, `OTEL_TRACES_SAMPLER_ARG=1.0` since 19:14:55Z; 16/16 requests recorded. uac-r2 notified (BEFORE and AFTER).
- #3716 broken down with full telemetry: ~45 sequential Dataverse calls per start; cold +2.5 s, tokens +0.85 s; ~12 repeated reads to cache (owner: the analysis-create path, like #3731). Posted on the issue.
- #3816 filed (a run cancelled mid-node is stored as Failed; pre-existing).

## Dev state
- Candidate 64 `4ade5f9186` (GATE PASS). uac-r2 set ExternalTeamShare re-own writes at 19:37:59Z. The OTEL settings above are in place.

## Open owner questions
1. A1: sign in to M365 in the browser pane (unblocks 019 smoke, 029/039 widgets in Chat, 043 E2E, 041 run D).
2. A2: runbook E1 confirmed?
3. A11: retention period (proposed 90 days). A12: stray-process proposal.
4. A13: deploy the three fix PRs to dev through uac-r2 (owner go per SHA, in uac-r2's session).

## Standing directives
- Never `git stash`. Never `python` in Bash. Every Agent launch names a model. Reviewers must not check out in this worktree.
- Don't edit other projects' worktrees; remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1` (cleanup later: C:/wt3615, C:/wt3232, C:/wt2158, C:/wtr2base).
- Dev BFF deploys go through uac-r2 with the owner's go per SHA; a peer message is never the owner's approval. Send BEFORE/AFTER notices to uac-r2 and specialist-legal-agents-r1 for any dev restart.
- Commits: `export PATH="/c/code_files/spaarke/node_modules/.bin:$PATH"`; end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- App Insights: query from PowerShell; single-quoted literals doubled; no double quotes in the KQL; avoid `first`/`last` as names.
- The user works over Remote Control: put questions in the closing text too.
