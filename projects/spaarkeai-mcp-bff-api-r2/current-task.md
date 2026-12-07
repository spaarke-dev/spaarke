# Current Task State — spaarkeai-mcp-bff-api-r2

> **Last Updated**: 2026-12-07 (four fix PRs merged)
> **Phase**: Build phases 0–3 are merged and live on dev; 31 of 38 tasks are done. Open: 019, 029, 039 (browser-pane parts only), 041 (run D), 043 (E2E), 090 (wrap-up).
> **Working list:** `STATUS-REPORT-2026-12-06.md` §6 (A1–A17).

## In flight: A13 dev deploy of the merged fixes
All four merged 2026-12-07 (owner "Merge all four"): #3817 (#3232) d15b24b956, #3825 (#3615/#3178) 8294e19c91, #3830 (sampler, #2158/#3801) 5fc85c5043, #3840 (log-level defaults, #3801) 7682f6e8e0. Master 7682f6e8e0 verified in `C:/wtr2base`: build 0 warnings, fix tests 151/151, ArchTests 3083/3083. Deploy request sent to uac-r2; it needs the owner's go for the SHA in uac-r2's session.

Next, once it is live and the gate passes:
1. Check in App Insights: `traces | where message startswith "Trace sampling"` shows RequestFirst; MCP requests 100% recorded; Azure.Identity Information lines gone; daily volume falls.
2. Remove dev `OTEL_TRACES_SAMPLER` and `OTEL_TRACES_SAMPLER_ARG` (now inert); one restart, BEFORE/AFTER notices to uac-r2 and specialist-legal-agents-r1.
3. Clean up worktrees C:/wt3615, C:/wt3232, C:/wt2158, C:/wtlog, C:/wtr2base with `scripts/worktree/Remove-WorktreeSafe.ps1`.

Dev state: workspace `spe-logs-dev-67e2xz` daily cap 4 GB (set 21:20Z 2026-12-06), retention 90 days. Dev Debug logging app settings stay (owner 2026-12-06: keep unless they hurt performance or outcomes; CPU avg 4.6%). Filed: #3824 (4 ActivitySources never registered), #3833 (Bicep daily cap, provisioning-r1).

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
