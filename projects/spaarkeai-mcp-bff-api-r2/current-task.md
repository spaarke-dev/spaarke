# Current Task State — spaarkeai-mcp-bff-api-r2

> **Last Updated**: 2026-12-08 ~03:30Z (#3801 closed; A1, A3, A17 done)
> **Phase**: Build phases 0–3 are merged and live on dev; 31 of 38 tasks are done. Open: 019, 029, 039 (browser-pane parts only), 041 (run D), 043 (E2E), 090 (wrap-up).
> **Working list:** `STATUS-REPORT-2026-12-06.md` §6 (A1–A17).

## State: nothing in flight
- **Merged 2026-12-07 and live on dev** in candidate 65 (b841ac0897, 05:36:57Z, GATE PASS): #3817 (#3232), #3825 (#3615/#3178), #3830 (sampler, #2158/#3801), #3840 (log defaults, #3801).
- **Verified on dev:** every request kept (rate 100); dependencies 967 → 82 per minute (1% background); `Azure.Identity` and HttpClient Information lines 1,770/min → 0; traces 2,898 → 1,352 per minute. `notes/deploy-dev-049.md`.
- **Stopgap A removed:** dev `OTEL_TRACES_SAMPLER*` removed 14:15:51Z (owner go); restart clean, jobs ticking.

- **2026-12-08:** #3801 closed (about 0.9 GB/day, owner "Yes, close it"). The owner signed in to Copilot (A1). A3 is done on candidate 66 (5e9f2c610c, live ~03:01:40Z): three Chat widgets PASS; Console worklist, event list and briefing PASS. The Console playbook run needs a file upload by hand (`notes/deploy-dev-049.md`).

## IN FLIGHT: task 041 run D (A5; owner "Yes, start A5", 2026-12-08)
- STANDARD rigor. mcp-r2 runs the 59 prompts in the browser pane on the owner's account, in Copilot Chat, with Dataverse switched off in each chat. Results so far: `notes/routing-eval-D.md` "Run D results" (B1–B4, C3, H1–H4 done, 05:24–05:40Z).
- **Method per row** (JS in a browser_batch):
  1. Navigate to copilot.cloud.microsoft.
  2. Open "+ → Change data sources" and click Microsoft Dataverse until it reads off (it takes 2 clicks).
  3. Press Escape, focus `[role=textbox]`, type the prompt, press Return, wait 30 s.
  4. Read the last "Copilot said:" text, the iframe titles, and any "Content from …" or "wants to use …" lines.
- Consent prompts count as picks; do not press Allow.
- **Next action:** run H5–H8, then I2, I8, J1–J8, P1–Q8 (↳ rows in the same chat), R1–S8 (writes on MCP-R2-049-TEST only) and T1–T4 (never Send).
- **Then:** query App Insights for MCP tool calls from 05:24Z (traces "MCP tool …"), fill the Tool column, score per tool and compare with run C in `notes/routing-eval-summary.md`. Fix any remaining miss in descriptions only.

Next (after A5):
1. A4 (043 E2E in Chat and Cowork, both themes).
2. Optional: the owner runs one Console playbook by hand (Summarize a document with a file).
- **2026-12-08, consolidation-r1 tasks 030/031/061/062 (c5f93135ec on its branch):** agreed in principle, conditions sent.
  - Names: `sprk_triggersource` (choice: Person/Schedule/Intake/AppOnly/System; a missing value reads as Person) and `sprk_onbehalfofuser` (lookup to systemuser).
  - Conditions:
    - The 60-min stale rule must not mark long System runs as timed out.
    - The System-row switch stays off until #3179 retention exists.
    - The 031 decision goes in the store reads so MCP gets it too. Denied callers still get the unknown-run answer; the starter's answer stays byte-identical. The added check must fit the 30 s tool budget.
    - 061: run_playbook's schema stays backward compatible; argument errors return `isError` with a reasonCode; the idempotency fingerprint is computed on the normalised arguments; the description stays ≤ 1,024 characters (A5 re-run); v0 rows still read.
  - Review the MCP-facing parts when their PRs open.
3. Review requested by specialist-legal-agents-contracts-r2 (via specialist-legal-agents-r1, local_a9bd8869-…), commit 4921ab74c4 on `work/specialist-legal-agents-contracts-r2`: `[McpProfileGoverned]` + `McpProfileNarrowing` in `McpModule.ConfigureSessionOptions`. My reading: OK. It fails closed, only removes tools, and changes nothing when no tool is governed. Non-blocking notes: cache the profile per caller (the lookup runs on every stateless request), and log the per-request refusal at Debug. Also confirm six `sprk_playbookrun` column names (their task 002) and that r2 owns the MCP server. Reply was sent with this checkpoint.
4. Remaining owner items: A2 (runbook E1), A11 (run-record retention, #3179), A12.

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
