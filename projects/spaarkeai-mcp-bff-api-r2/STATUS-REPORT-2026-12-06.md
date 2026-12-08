# spaarkeai-mcp-bff-api-r2: project status report, 2026-12-06

> The guide to finishing the project. The action list in §6 is the working list. Each item is ticked here, with its date and evidence, when it closes.
> State of record: `current-task.md` (live state), `tasks/TASK-INDEX.md` (task status), `notes/defer-issues.md` (deferred items and issues), `notes/deploy-dev-049.md` (dev check evidence).

## 1. What the project was meant to build

Before r2, Microsoft Copilot users could reach Spaarke only through r1's five decision tools, or through the legacy "Spaarke AI" declarative agent, which works only when invoked as `@Spaarke AI`. r2 was to:
1. **Remove the legacy agent completely:** the `/api/agent/*` gateway, `AgentModule`, the CopilotAgent solution, the bot infrastructure, and their CI, scripts, tests and docs.
2. **Give Copilot Chat and Cowork the agent's useful functions as MCP tools** (about 17) on the existing BFF MCP server `/mcp/legal-operations`, with one connector. The tools cover search, documents, playbooks and playbook runs, analysis, tasks, portfolio, the AI Daily Briefing, matter summary, matter finance and email. Each runs as the caller, over the same service its REST route uses.
3. **Add three widgets that reuse Console components:** Daily Briefing, search results and email compose. They share one widget MCP transport.
4. **Make long-running work durable:** runs are stored in `sprk_playbookrun` / `sprk_playbooknoderun`. A run that takes more than 30 s uses start-then-status.
5. **Prove it:**
   - caller-scope proofs;
   - a routing eval (does Copilot choose the right tool);
   - NFR-01 latency and NFR-02 size (< 64 KiB) checks;
   - a dev end-to-end test in Chat and Cowork;
   - the Dataverse MCP admin position.

Out of scope by design:
- practice-area agents and the attorney profile (specialist-legal-agents-r1);
- invoice review or approval in Copilot (EB-D-194);
- intake;
- a second MCP route, server or connector;
- `summarizeFile`;
- Outlook as a host;
- Dataverse's built-in MCP for end users;
- tenant and admin actions (the owner's).

## 2. What was built (31 of 38 tasks done; all merged to master and live on dev)

| Area | Delivered |
|---|---|
| Legacy agent removal | 001 (BFF), 002 (outside the BFF), 003 (`.claude/` references). `POST /api/agent/message` answers 404 on dev |
| Prerequisites and seams | 004 Dataverse MCP admin position · 005 durable run records · 006 events capability · 007 playbook authorization · 008 finance authorization · 009 record-search proof · 010 Daily Briefing data seam · 011 EmailComposer MCP host · 012 matter-summary topic (summary saves; cached read 830 ms) · 027 search-result authorization |
| Tool plumbing | 020 shared tool results, start/status helper and per-area ledger · 021 shared widget transport (Decisions widget moved onto it) |
| Tools (21 Spaarke tools; 30 listed in total with r1's decision tools and the spike) | search_documents, find_records, list_documents, get_document, list_playbooks, run_playbook (+ instructions, 038), get_playbook_run, get_playbook_run_results (037), start_analysis, get_analysis, list_tasks, get_task, create_task, complete_task, get_portfolio, get_matter_finance, get_briefing, get_matter_summary, compose_email, send_email (app-only; only the user sends), plus the Decisions tools |
| Widgets | Daily Briefing (034), search results with "Open in browser" (035, #3636/#3649), email compose (040), run results (037) |
| Evidence | Routing run C (all tools, 2026-12-03): 3 tools at ≥ 80%; description fixes D1 (#3616). Latency and size run (042): the compose size breach was fixed (#3717). Dev checks: one call per tool OK; FR-13 restart PASS (2026-12-05) |
| Fixed during the dev checks (2026-12-05/06) | #3757: playbook run results were never saved; PR #3767, confirmed on dev. #3716: start 6.5 s → 2.9 s warm (uac-r2's #3730/#3731). #3714: search with 50 hits 7.3 s → 2.2 s. #3732: the external flag is cached only when true. #3206 (#3712): document list order |

**Dev now:** candidate 64 `4ade5f9186` (GATE PASS 2026-12-06 14:32Z). It still carries the specialist spike branch.

## 3. Open project tasks

| Task | Left to do | Blocked on |
|---|---|---|
| 019 | Console smoke (worklist, Daily Briefing, a playbook run, an event list). Runbook E1 (delete both "Spaarke AI" Registry rows) | Owner signs in to the browser pane; E1 is the owner's tenant step |
| 029 / 039 | The widgets render in Copilot Chat (Decisions, briefing, search). The API parts passed | Owner sign-in |
| 041 | Routing run D (59 prompts, `notes/routing-eval-D.md`), then scoring. Runs A/B count as covered by run C (D-041-AB) | Owner sign-in |
| 043 | Dev E2E checklist (`notes/e2e-dev.md`) in Chat and Cowork, light and dark | Owner sign-in |
| 090 | Wrap-up: /test-diet, doc-drift, repo-cleanup, archive | 041, 043 |

## 4. Deferred items that belong to r2 (open issues)

| Issue | Item | Disposition |
|---|---|---|
| #3716 | run_playbook: first start after idle ~6.6 s vs the 5 s bound | Broken down 2026-12-06 (full telemetry): ~45 sequential Dataverse calls per start; cold connections +2.5 s, tokens +0.85 s; ~12 repeated metadata/config/caller reads to cache. Owner: the analysis-create path (as #3731) |
| #3714 | search vs the 5 s bound | Closed 2026-12-06 (1.2–4.9 s, two samples) |
| #3752 | some MCP tool calls leave no App Insights telemetry | Closed 2026-12-06 as a duplicate of #2158: the default sampler (5 traces/s); not r2 code. Background load filed as #3801 |
| #3615 | a failed run gives no failure category | Merged 2026-12-07 (PR #3825, 8294e19c91); awaiting dev deploy |
| #3178 | runs left "Running" after a restart or a failed final write | Merged 2026-12-07 (PR #3825): read-time staleness, no worker (ADR-052); awaiting dev deploy |
| #3179 | retention for the run tables | Owner decision on the period. The mechanism is a Dataverse bulk-delete job (dev change, owner go) |
| #3232 | the briefing ignores saved Daily Digest preferences | Merged 2026-12-07 (PR #3817, d15b24b956); awaiting dev deploy |
| #3226 | briefing generation time vs the 27 s budget | Closed 2026-12-06 (p95 16.1 s; D-042-briefing-bound) |
| #3303 | finalize swallowed its failures | Closed 2026-12-06 (resolved by #3767) |
| #3281 | the AI Completion node ignores the run's user focus | Next release (AI platform prompt builders) |
| #3229 | briefing widget 1.13 MB vs the 1 MB aim (3 MB ceiling met) | Next release |
| #3227, #3228 | one widget-resource factory; one widget build list | Next release (maintainability) |
| #3234, #3235 | search widget: score optional; does the host pass tool-input | #3235 is checked in 043; #3234 next release |

## 5. Filed for other owners (found during r2, not r2's code)

- **Data:** #3614 (dev playbook "Quick Document Review" has no Action).
- **AI and analysis:** #3761 (choice columns written as int, same class as #3757), #3285, #3233, #3208, #3209, #3230.
- **Search:** #3220, #3221, #3219, #3218 (fixed in 027; closed 2026-12-06).
- **Other:** #3205 portfolio, #3215 document mapping, #3207 unused route, #3198 URL fallback.
- **Agent-removal leftovers:** #3186 (bicep Azure Bot), #3173 (provisioning T257), #3196 (CI path filter), #3185 (Dataverse MCP skill refresh), #3182 (event-status test).

## 6. Action list

| # | Action | Owner | Status |
|---|---|---|---|
| A1 | Sign in to Microsoft 365 in the browser pane (login.microsoftonline.com) | Owner | Done 2026-12-08: owner signed in to Copilot |
| A2 | Confirm runbook E1: both "Spaarke AI" Registry rows uninstalled and deleted | Owner | Open |
| A3 | 019 Console smoke; 029/039 widgets render in Copilot Chat | mcp-r2 (after A1) | Done 2026-12-08 on candidate 66: three Chat widgets and Console worklist, events, briefing PASS; the Console playbook run needs a file upload by hand (`notes/deploy-dev-049.md`) |
| A4 | 043: write the E2E checklist, run it in Chat and Cowork in both themes, fix or file failures | mcp-r2 + owner (after A1) | Open |
| A5 | 041 run D: run the 59 prompts, score them, fix descriptions if needed | mcp-r2 (after A1) | Open |
| A6 | #3716 and #3714: second warm sample on dev; close if under 5 s | mcp-r2 | Done 2026-12-06: #3714 closed (1.2–4.9 s); #3716 narrowed to the first start after idle (~6.6 s; warm 2.9 s) |
| A7 | Close resolved issues #3303, #3218, #3226 with evidence | mcp-r2 | Done 2026-12-06 (all three closed) |
| A8 | #3615 failure category + #3178 stale-run status: one PR | mcp-r2 | Merged 2026-12-07 (PR #3825) |
| A9 | #3752 telemetry gap: root cause, then fix or file | mcp-r2 | Done 2026-12-06: root cause posted on #2158 (the shared telemetry sampler); #3801 filed |
| A16 | Telemetry sampling (#2158/#3801). Owner chose "A now + B" (2026-12-06). **A done:** dev app settings `OTEL_TRACES_SAMPLER=microsoft.fixed_percentage`, `OTEL_TRACES_SAMPLER_ARG=1.0` set 19:14:55Z; 16/16 MCP requests recorded. **B: PR #3830 merged 2026-12-07 (5fc85c5043)** (request-first sampler, +2.8 KB; one review, safe to ship, findings fixed in 157fd888b8). Owner call in the PR: no ceiling on kept requests (consider an App Insights daily cap). Remove A once B is live. Found on the way: #3824 (4 ActivitySources never registered)  **Done 2026-12-07:** B live in candidate 65 (05:36:57Z) and verified (every request kept; background dependencies at 1%); A settings removed 14:15:51Z. | mcp-r2 + uac-r2 deploy | Done |
| A10 | #3232: the briefing applies saved Daily Digest preferences | mcp-r2 | Merged 2026-12-07 (PR #3817) |
| A11 | #3179: decide the retention period for run records (proposal: 90 days), then the owner's go for the dev bulk-delete job | Owner | Open |
| A17 | Telemetry volume and clean-up (owner 2026-12-06: keep 100% requests, add a daily cap, keep it cleaned up). **Clean-up:** dev workspace retention is 90 days (Azure deletes older data; App* tables at no extra cost). **Cap:** dev workspace `spe-logs-dev-67e2xz` `dailyQuotaGb=4` set 21:20Z (30-day peak 2.78 GB/day; resets 23:00Z); #3833 asks provisioning-r1 to add the cap to `modules/monitoring.bicep` for every environment. **Volume:** ~70% of traces are `Azure.Identity` Information lines (one per GetToken) plus HttpClient start/end lines; BFF fix defaults them to Warning, still overridable by app settings: **PR #3840 merged 2026-12-07 (7682f6e8e0)**. Dev also runs `Logging__LogLevel__Default=Debug` and `Microsoft.AspNetCore=Debug` app settings (owner decision: remove, restart) | mcp-r2 + owner | Done 2026-12-08: steady state about 0.9 GB/day (was 2.94 GB on 12-06), every request kept; #3801 closed |
| A12 | The stray-process prevention proposal (watchdog + Bash pre-check) | Owner | Open |
| A13 | Deploy A8–A10, A16 B and A17 fixes to dev (uac-r2, owner go per SHA), then re-check | Owner + uac-r2 | Done 2026-12-07: candidate 65 (b841ac0897) live 05:36:57Z, GATE PASS; telemetry verified; dev OTEL_TRACES_SAMPLER* removed 14:15:51Z |
| A14 | T1: tell consolidation-r1 when dev deploys from master without the spike branch | mcp-r2 | Waiting (dev carries the spike) |
| A15 | 090 wrap-up (/test-diet, doc-drift, repo-cleanup, archive) | mcp-r2 | After A4, A5 |
