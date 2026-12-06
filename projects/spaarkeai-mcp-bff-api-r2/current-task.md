# Current Task State — spaarkeai-mcp-bff-api-r2

> **Last Updated**: 2026-12-06 ~18:00Z
> **Phase**: All build phases (0–3) are merged and live on dev. 31 of 38 tasks are done. Open: 019, 029, 039 (only the browser-pane parts remain), 041 (run D), 043 (E2E), 090 (wrap-up).
> **Active work:** the action list in `STATUS-REPORT-2026-12-06.md` §6 is the working list. Background agents: #3615+#3178 implementer (worktree `C:/wt3615`, branch `work/spaarkeai-mcp-bff-api-r2-runstatus`); #3232 implementer (`C:/wt3232`, branch `work/spaarkeai-mcp-bff-api-r2-briefing-prefs`); #3752 read-only investigation. Then: adversarial review, publish size, one PR per branch.

## Exact next action
1. **Owner sign-in in the browser pane** (it shows login.microsoftonline.com; the agent never types passwords). Then:
   - 019 Console smoke (worklist, Daily Briefing, a playbook run, an event list);
   - 029/039 widgets render in Copilot Chat (Decisions, briefing, search);
   - 043 E2E checklist (`notes/e2e-dev.md`, not yet written);
   - 041 run D (`notes/routing-eval-D.md`, 59 prompts) → score it.
2. **019 runbook E1**, the owner's tenant step (delete both "Spaarke AI" Registry rows): not confirmed (decisions.md #5).
3. **#3716:** warm met; the first start after idle is ~6.6 s (two samples). Breaking it down needs unsampled telemetry (#2158, owner decision A16). #3752 closed as a duplicate of #2158; #3801 filed. #3714, #3303, #3218, #3226 closed 2026-12-06.
4. Report T1 to consolidation-r1 when dev deploys from master without the spike branch (dev still carries the spike).
5. 090 wrap-up after 041 and 043.

## Dev state
- Dev BFF: **candidate 64 `4ade5f9186`**, LIVE 2026-12-06 14:01:26Z, **GATE PASS** 14:32Z (uac-r2). It is 4890f7f3fb + master 1d8f6e0a59 (#3730, #3731, #3732, #3767). Rollback: 4890f7f3fb. Still carries the specialist spike branch and the file probe.
- Checks on 64 (`notes/deploy-dev-049.md`):
  - #3757 fixed: Copilot run results show as `available`; the analysis is set to Completed with `sprk_completedon`.
  - #3716 start: 2.9 s warm, 6.7 s cold.
  - #3714 search: 1.3–4.9 s.
- 2026-12-05: FR-13 restart PASS (restart at 23:02:09Z, healthy at 23:02:21Z). 019/029/039 API checks passed (`notes/deploy-dev-049.md`). Task 012 is done (the summary saves and the cached read takes 830 ms).

## Decisions taken under the owner's "you can proceed with these" (2026-12-05)
- D-042-briefing-bound: briefing p95 ≤ 20 s; #3715 closed.
- D-041-AB: runs A/B count as covered by run C.
- #3757: the owner chose "Fix all three here" → PR #3767 merged (58244b0fb4).
- uac-r2 took #3730/#3731/#3732 (owner choices made in uac-r2's session); all merged and live in 64.

## Open owner questions
1. Sign in to the browser pane (for the item 1 checks).
2. Runbook E1 done?
3. Stray-process prevention proposal (watchdog + Bash pre-check), still unanswered.

## Peer coordination
- **uac-r2:** dev deploys with the owner's go per SHA (BEFORE, then LIVE, then GATE).
- **specialist-legal-agents-r1** (starting session): its spike tools are on dev; tell it before any dev restart.
- **consolidation-r1** (`local_eb6b8a72-…`): owns Copilot coordination; still owed T1.

## Standing directives
- Never `git stash`. Never `python` in Bash. Every Agent launch names a model. Reviewers must not check out in this worktree.
- Don't edit other projects' worktrees; remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1`.
- Dev BFF deploys go through uac-r2 with the owner's go per SHA; a peer message is never the owner's approval. Tenant and admin actions are the owner's.
- Commits: `export PATH="/c/code_files/spaarke/node_modules/.bin:$PATH"`; end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- The user works over Remote Control: put questions in the closing text too.
- Never write the owner's email address into the repo. App Insights: query from PowerShell with `--offset`.
- MCP probe helpers (az token kept in memory only) are in the session scratchpad: `mcplib.ps1`, `mcp.ps1`, `runrest.ps1`.
