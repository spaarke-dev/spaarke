# Current Task State — spaarkeai-mcp-bff-api-r2

> **Last Updated**: 2026-12-08 (D2 in PR #3946; then deploy and run E)
> **Phase**: Build phases 0–3 are merged and live on dev; 31 of 38 tasks are done. Open: 019, 029, 039 (browser-pane parts only), 041 (run D), 043 (E2E), 090 (wrap-up).
> **Working list:** `STATUS-REPORT-2026-12-06.md` §6 (A1–A17).

## State: nothing in flight
- **Merged 2026-12-07 and live on dev** in candidate 65 (b841ac0897, 05:36:57Z, GATE PASS): #3817 (#3232), #3825 (#3615/#3178), #3830 (sampler, #2158/#3801), #3840 (log defaults, #3801).
- **Verified on dev:** every request kept (rate 100); dependencies 967 → 82 per minute (1% background); `Azure.Identity` and HttpClient Information lines 1,770/min → 0; traces 2,898 → 1,352 per minute. `notes/deploy-dev-049.md`.
- **Stopgap A removed:** dev `OTEL_TRACES_SAMPLER*` removed 14:15:51Z (owner go); restart clean, jobs ticking.

- **2026-12-08:** #3801 closed (about 0.9 GB/day, owner "Yes, close it"). The owner signed in to Copilot (A1). A3 is done on candidate 66 (5e9f2c610c, live ~03:01:40Z): three Chat widgets PASS; Console worklist, event list and briefing PASS. The Console playbook run needs a file upload by hand (`notes/deploy-dev-049.md`).

## Task 041: run E done; F6 found (owner "Yes, do D2", 2026-12-08)
- D2 (#3946, b0d5d5e94f) live in candidate 68 (`4db44d0870`, LIVE ~22:02Z, GATE PASS). Run E 22:21–23:08Z: get_matter_summary 7/8 ✅; get_briefing 1/4, compose_email 1/4 (unnamed prompts → M365 briefing / Outlook MCP App). Table: `notes/routing-eval-summary.md` "Run E".
- **F6 (root cause of task tools 0/8):** Copilot's tool list lacks `spaarke_list_tasks` and `spaarke_create_task`, the only tools with an integer `enum` (`priority`). Proposed fix: priority as integer + min/max + labels in the description, a contract test (no non-string enum on a model-visible tool), PR, dev deploy via uac-r2 (owner go), then run F (P/Q, R/S). **Owner "Yes, fix it here": PR #3976** (branch `fix/mcp-r2-task-priority-schema`, worktree `C:\wtf6`, remove with Remove-WorktreeSafe.ps1 after merge); 2,045 tests passed. Next: merge (owner's call) → dev deploy via uac-r2 (owner go per SHA) → run F.
- **2026-12-09 ~21:05Z:** candidate 70 (b929f9c416, with #3976) LIVE ~20:35Z. Copilot Chat re-fetched tools/list at 21:01Z, but list_tasks/create_task are STILL missing (notes/routing-eval-summary.md "F6 fix live, tools still missing"). Run F rows not run. Owner checked the admin center: 30 tools, both task tools listed like the others, nothing blocked (policy ruled out). **Owner: assume schema, don't wait.** → **PR #4017** (branch fix/mcp-r2-task-schema-labels, worktree C:\wtf7): priority + regardingRecordType as string-label enums mapped server-side (numbers still read); 2,050 tests pass. **#4017 MERGED as 27936c9f03** (owner "merge when green"; not in candidate 71, which went live 22:37Z); C:\wtf7 removed; asked uac-r2 for the next candidate. Next: LIVE/GATE → re-ask Copilot's tool list; if still missing, next lever = argument count (8/7 vs ≤5 kept). Old plan was: re-ask Copilot's tool list after ~21:00Z 2026-12-10 (12–24 h refresh); if still missing, isolate the schema cause (candidates: big priority range, regardingRecordType, 7–8 properties). Browser: Chat mode (not Cowork), Dataverse off via + → Change data sources.
- **#3976 MERGED 04:29:27Z as 7173d90ac9** (owner "Merge now"; the office-scope job was cancelled twice by CI time-outs, and the 2 Tier 2 failures are master's known #2060, fixed by PR #3962). C:\wtf6 removed. Asked uac-r2 to put 7173d90ac9 or later in the next candidate (owner go in uac-r2's session). Next: LIVE/GATE → run F.
- Earlier, ~03:15Z: owner said "merge when green". All required checks passed; the non-required "Server tests (office scope) (rest)" was cancelled at its 20-min limit (infra: other PRs cancelled too) and I re-ran it (run 48213889223). GitHub auto-merge refuses (nothing required outstanding). **Open owner question:** merge #3976 now, or wait for the re-run? On merge: ask uac-r2 for a candidate with the merge SHA (owner go in uac-r2's session), remove C:\wtf6, then run F: first ask Copilot "list the exact names of every Spaarke MCP tool you can call" (expect list_tasks + create_task), then P1–P8/Q, R1–R8/S (never press Allow once; consent prompt counts as a pick), score from App Insights (appId 6a76b012-…, `MCP tool … completed` lines, ~2–5 min ingestion lag).
- Run-row script: `notes/routing-eval-D.md` method; the wait script must stay under 45 s per javascript_tool call (18 × 2 s), with a second wait call; "done" = `Allow once` present or the reply finished with no "Connecting to".
- Escalate to owner (task 041 rule): get_briefing and compose_email stay below 80% after two fixes; options: known limit for unnamed prompts, or skills.
- Owner clean-up from run E: three Outlook drafts (T1, T3, T4), not sent.
- Branch `fix/mcp-r2-routing-d2`, commit 031dfa9e41. Titles and descriptions only, for list_tasks, create_task, get_matter_summary, get_briefing, compose_email, find_records and get_portfolio. Table in `notes/routing-eval-summary.md` "Description fixes (D2)". MCP, ledger and eval unit tests: 2,815 passed.
- **Next:** CI green → merge → dev deploy through uac-r2 (owner go per SHA, in uac-r2's session) → run E (P/Q, R/S, H, B, T rows, same row method) → score. If list_tasks or create_task are still below 80%, escalate (the second fix is spent). The next lever is a `spaarke-tasks` Copilot skill; uploading it is the owner's.
- Consolidation-r1 PR #3944 (tasks 010–013) includes the cancel-as-starter change that I agreed to. DEF-001 #3941 (refuse a detached start that has no tid) is deferred to the owner; my stated conditions are an isError with AuthUnavailable, no run row, a contract test, and the same rule on REST.

## Task 041 history: run D done and scored (A5)
- Run D: all 59 rows, 05:24–06:22Z, scored from App Insights. Results: `notes/routing-eval-D.md`; scores: `notes/routing-eval-summary.md` "Run D".
- Met: list_playbooks 7/8, get_matter_finance 2/2, get_portfolio 1/1. Not met: get_matter_summary 6/8, get_briefing 2/4, compose_email 1/4, list_tasks 0/8 and create_task 0/8 (both also 0/8 in run C, after D1).
- Copilot matches tools by description; it says Spaarke task creation "isn't available".
- **Next action (owner's choice):** D2 description fix (PR, dev deploy via uac-r2 with the owner's go, then run E on the P/Q, R/S, H, B and T rows). If list_tasks or create_task are still below 80% after D2, escalate (task 041 trigger).
- **Row method** (browser_batch): navigate; switch Dataverse off and loop until it reads false; Escape; focus `[role=textbox]`; type; Return. Extract waits while Stop or "Connecting to" is shown. For a ↳ row, wait until the "Copilot said:" count reaches 2.
- New finding F5: B2's get_briefing ended `briefing.timeout` (05:29Z).
- Owner clean-up from the run: one Microsoft To Do item "R2 eval task 2" (completed), two Outlook drafts (T3, T4), one background Copilot task (R6).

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
