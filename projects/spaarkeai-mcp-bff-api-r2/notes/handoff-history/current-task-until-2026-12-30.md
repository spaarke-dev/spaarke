# Current Task State — spaarkeai-mcp-bff-api-r2

> **Last Updated**: 2026-12-29 (browser checks on dev build 110)
> **Phase**: Build phases 0–3 are merged and live on dev; 37 of 38 tasks are done. Open: 090 (wrap-up, needs the owner's go).
> **Working list:** `STATUS-REPORT-2026-12-06.md` §6 (A1–A17).

## Now (2026-12-29): browser checks done
- 019, 029, 039 complete on build 110; record in `notes/deploy-dev-049.md`.
- **#4894 (owner go 2026-12-29; owner: wait for the dev check before 090):** fix 1 (#4917) failed on build 112; fix 2 (#4959, a743357419) failed on build 113 on 2026-12-30 09:06-09:13Z and is a REGRESSION: Copilot refuses to answer for completed runs (4 of 4 chats; a failed run and a document search answered normally). Fix 3: PR #4971, merged as 8917bd47e0 (2026-12-30 11:46Z), live on dev build 114: one factual sentence in the result, tool description unchanged. Check 2026-12-30 15:27Z PARTIAL: no refusal, points to the card, but "get the results" still adds that the output was not in the API response. Owner ACCEPTED it 2026-12-30; #4894 closed. Next: ask the owner for the go for the 090 wrap-up.
- **For 090 (from mcp-r3, #4242, build 112, four 30 MB creates at once):** create call 2.9-3.7 s, pre-fill 36.5-39.3 s (about 20 s for one; a queued job, not a tool call), /healthz 0.4 s, no 5xx, private bytes 815 to 3,057 MB. mcp-r3 is adding a large-request limit on the MCP route (r2 has no objection).

## Earlier (2026-12-15): Spaarke 1.3.0 live, but the search skill isn't taking effect
- **Dev:** BFF build 89 (884d3aa147) live since 2026-12-15 16:51:09Z, GATE PASS; rollback 88 (7ec14b022b). Builds 86–89 changed nothing in Api/Mcp.
- **1.3.0 landed:** first upload (~03:45Z) didn't land; second did, Registry 1.3 by ~20:40Z (owner), Plugins page shows the 1.3.0 description. consolidation-r1 told for C3.
- **#4238 re-test FAILED (20:41Z):** "search Spaarke for documents related to Monte Rosa" → spaarke_search_documents ok 46 rows, widget shown (resources/read), but the model still wrote grouped sections and tables below it. "find the NDA documents for Brightwater" → SharePoint/OneDrive, no Spaarke call. Skill not applied.
- **Briefing check on build 88 (owner go 2026-12-15):** "Give me my Spaarke daily briefing" in Copilot Chat → widget rendered; App Insights 03:41:43Z `spaarke_get_briefing` ok, 101 rows, 6437 ms (first call of the build).
- **#4238 DONE:** PR #4239 merged f486aad978 (spaarke-search skill; Spaarke plugin 1.3.0). Register C3 (PR #4267) shows 1.3.0 READY TO UPLOAD; 1.4.0 (contracts-r2 task 042) contains it. **Package built 2026-12-15 from master's plugin sources:** `C:\tmp\spaarke-plugin-1.3.0\spaarke-plugin.zip`, 8 entries, app id 68427ffa-…, version 1.3.0, SHA-256 736BF540B8F84ADDF59F1FFEE413A62C3ACDFB21641D48FF287CDDE9A9251BF2, check-copilot-packages passes. **Owner (R6):** upload it in the admin center as a new version of the existing "Spaarke" app; then r2 re-tests the #4238 search prompt and reports the landed version to consolidation-r1 for C3.
- **Worktrees removed 2026-12-15** (Remove-WorktreeSafe.ps1, owner go): C:\wtf5, C:\wtf5m, C:\code_files\spaarke-wt-fix-4238 (all clean, in master).
- **#4235 (Console chat catalog: 3 playbook-only handlers + 5 deleted handlers marked Chat; errors every chat turn):** filed by r2, owner sent it to ai-consolidation-r1 to fix. Not r2's code.
- **#4288 (rules-engine 604, 3 read-only MCP rules tools) post-merge review DONE 2026-12-14 (owner go):** no defect. K1 (compute/list need Action + right GUIDs no MCP tool returns), K2 (routing overlap with list_tasks "deadlines"; asked rules-engine-r1 for a short routing spot check), K3 (Write on Action, route parity). Sent to rules-engine-r1.
- **Pending review:** contracts-r2 will send its Api/Mcp diff (Agreements tools, McpProfileNarrowing, [McpProfileGoverned] ArchTest) before its master PR; those tools are already on dev builds 83–85.
- **mcp-r3:** design final v0.5 (7d55711f48), spec.md done on the r3 branch (D-004); the r3 session owns it. Q2/Q12 below are ANSWERED (no REST update route, shared update service as ADR exception; Assigned To = the record's own field).
- **Open:** #4296/#4297 (rules tools reachability and routing) filed by rules-engine-r1.
- **#4238 reopened; owner chose "Fix in the tool" (2026-12-15).** PR #4355 (branch fix/mcp-r2-4238-search-result-note, worktree C:\code_files\spaarke-wt-fix-4238b, 109a60eba9): fixed "present once" line after the header of every search page with hits (`SearchToolSupport.PresentOnceNote`/`TextOf`). Tests 114 pass, ArchTests Mcp 41/41, must-fire seeded. CI green; **merged by owner go as master 28e1d5724b (2026-12-15)**. uac-r2 asked to include it in the next dev candidate (note: build 89 is a contracts-r2 candidate; master lacks the Agreements tools, so a master-only build would drop them).
- **Build 90 re-test (2026-12-16 04:23:58Z):** dev build 90 (573d0f6953 = 89 + master bbf2671ca0, LIVE 04:21:04Z; GATE PASS per uac-r2, no 5xx; rollback 89). "search Spaarke for documents related to Monte Rosa" called spaarke_search_documents (ok, 46 rows, 8927 ms), and the widget showed. **Partly fixed:** no tables and no per-document list, but the reply still had about 6 short paragraphs (a count, 4 category bullets, a duplicates remark, the most relevant matter), not one sentence. fix-4238b worktree removed.
- **Owner chose "Tighten the note" (2026-12-16).** PR #4372 (branch fix/mcp-r2-4238-one-sentence, worktree C:\code_files\spaarke-wt-fix-4238c, 4f551b1e71): PresentOnceNote now says the whole reply is one sentence and names what to leave out. 114 search/host tests pass, ArchTests Mcp 41/41, format clean. CI green; **merged by owner go as master 0a9699a09f (2026-12-16)**; uac-r2 asked for a candidate.
- **Build 91 re-test (2026-12-16 16:12:45Z):** dev build 91 (60a033bfa1 = 884d3aa147 + master 126bbf399b, LIVE 16:08:56Z, GATE PASS (no 5xx/exceptions/job failures), now the dev baseline; rollback 90). spaarke_search_documents ok, 46 rows, 7159 ms; the widget showed. Reply: "Spaarke returned 46 documents related to Monte Rosa." plus one sentence naming the best match and an open link. No list, categories or tables. **#4238 fixed in the Monte Rosa case.** fix-4238c worktree removed.
- **mcp-r3 PR #4566 review (2026-12-23, requested by mcp-r3):** verdict AGREE for 2ae95ce0c3 (c4f21ed40c adds docs only). Read: the MCP adapters, McpEndpoints, McpToolAuthorization, McpModule, ledger, workflows, draft store. Not read: RecordUpdateService, StagedDocumentPersistService, the pre-fill job, widget client code, the ends of Save/UpdateRecordTool; no tests run. Points sent: #4242 memory (48 MiB body, no concurrency cap, one P1v3 instance) must be settled before any environment beyond dev; commit_record_create is not in AppOnlyTools (safe, startup still refuses it model-visible); two additive conflicts with contracts-r2 (McpToolAuthorization.cs, RouteAuthorizationGuardTests.Mcp.cs), keep both sides; commit/save deadline is 4 min against the 30 s rule.
- **CLAUDE.md corrected 2026-12-24 (owner "Yes fix now"):** "Next action" (section 1) and the `/mcp/patents` line (section 4). Architecture text (PR 4560) read: fits r2; send_email exception reported to consolidation-r1.
- **PR #4566 re-check:** AGREE extended to head 34eea58922; does not cover the access-granting change in RecordUpdateService (uac-r2 to review).
- **PR #4793 merged 2026-12-28 (7c8fe6bcde; owner "Fix it"):** spaarke_get_playbook_run_results reads "none", not "unsaved", for a coded run whose Binding is not a WorkProduct. Prepares for consolidation-r1's chat run rows (#4635; r2 has no objection). Live on dev since build 107 (2026-12-28), but the changed answer cannot be triggered there yet (notes/deploy-dev-049.md, build 110). Retention (#3179) is more pressing with those rows.
- **mcp-r3 on dev (their report, 2026-12-27):** #4621 permission loop gone (one call per "Allow once"); latency under load and the 30 MB save not measured. run_playbook no longer asked permission in Chat (it did 2026-12-10); cause unknown. PR #4632 reviewed, AGREE at e8d233f26f, merged 2026-12-24.
- **ACME (answered to provisioning-r1 2026-12-27):** no known r2 defect blocks the update while MCP stays off; #4242 memory measurement before turning MCP on.
- **Exact next action:** none in flight; wait for the owner.
- **Plugin 1.4.0 live in the dev tenant (2026-12-22 ~16:19Z, per consolidation-r1, owner check):** replaces 1.3.0, same app id; same five skills plus the Spaarke Contracts agent (agent not yet confirmed in the tenant). Search re-tests now run against 1.4.0. The next plugin version must be above 1.4.0 and keep the contracts agent. Register row C3: PR #4438.
- **Search note scoping:** PR #4399 merged 2026-12-18 03:38Z (e373a077fb); live in dev build 93 (a985d19539 = 92 + master 5dd58d40bc, LIVE 2026-12-19 15:01:13Z, GATE PASS per uac-r2, now the dev baseline; rollback 92). Re-test 15:04:12Z: spaarke_search_documents ok, 19 rows (was 46 on build 91; search code unchanged 91..93), 4541 ms; widget shown. Reply: count + best match + open link, plus one extra sentence naming the kinds of results (a light category mention the note forbids with the widget). Near the build 91 result, not a regression of #4238. contracts-r2 told via specialist-legal-agents-r1. fix-search-note worktree removed.
- **Build 92 (2026-12-17):** 80ad7015c0 = 884d3aa147 + master 9b1ac1975b, LIVE 02:34:42Z, GATE PASS per uac-r2; now the dev baseline, rollback 91. Master 126bbf399b..9b1ac1975b touches nothing in Api/Mcp, CopilotPlugins or the MCP ledger, so no re-test.
- **#4238 closed** (auto-closed by #4355 at 01:51Z; build 91 verification comment added 2026-12-16 on the owner's yes). **Exact next action:** none for #4238. Routing for prompts without "Spaarke" (Brightwater NDA went to SharePoint) is still open and not part of this fix.

## State: nothing in flight
- **Merged 2026-12-07 and live on dev** in candidate 65 (b841ac0897, 05:36:57Z, GATE PASS): #3817 (#3232), #3825 (#3615/#3178), #3830 (sampler, #2158/#3801), #3840 (log defaults, #3801).
- **Verified on dev:** every request kept (rate 100); dependencies 967 → 82 per minute (1% background); `Azure.Identity` and HttpClient Information lines 1,770/min → 0; traces 2,898 → 1,352 per minute. `notes/deploy-dev-049.md`.
- **Stopgap A removed:** dev `OTEL_TRACES_SAMPLER*` removed 14:15:51Z (owner go); restart clean, jobs ticking.

- **2026-12-08:** #3801 closed (about 0.9 GB/day, owner "Yes, close it"). The owner signed in to Copilot (A1). A3 is done on candidate 66 (5e9f2c610c, live ~03:01:40Z): three Chat widgets PASS; Console worklist, event list and briefing PASS. The Console playbook run needs a file upload by hand (`notes/deploy-dev-049.md`).

## mcp-r3 design (2026-12-11): HANDED OFF
- Final v0.5 (7d55711f48), all owner questions answered (notes/decisions.md in the r3 worktree); the r3 session ran design-to-spec. consolidation-r1 knows r3 consumes MatterPreFillService/ProjectPreFillService (contract unchanged by #4146).

## Task 043 CLOSED 2026-12-10
- `notes/e2e-dev.md`: all 4 widgets PASS in Chat and Cowork, light and dark; write tools PASS in Chat with "Allow once" (owner go 2026-12-10: create/complete task, run_playbook + status + results, start_analysis); kill switch recorded as covered by ADR-032 tests (no setting changed). F-043-3: Copilot follow-up turns stall host-side (no request reaches BFF), observation only.

## F5 (#4063) — DONE 2026-12-13: #4070 merged (5e8b51e2ac), live in dev candidate 81, re-measured (7/7 ok, warm 2.4–3.1 s; `notes/defer-issues.md` F5), #4063 closed. Remaining: remove C:\wtf5 and C:\wtf5m (Remove-WorktreeSafe.ps1) on the owner's go.
- Fix branch `fix/mcp-r2-briefing-tldr-attempt-timeout` in worktree `C:\wtf5` (2352fd2dfa + 5b70331d5a): `DailyBriefingNarrator` 6 s per TL;DR attempt + 1 retry, TimeoutException after both. 173 briefing tests + 3,309 ArchTests pass; publish +29 bytes (42.24 MB); no CVEs; independent review: no runtime defect, test-strength finding fixed.
- **Next:** when #4070 checks are green and it merges, ask uac-r2 for a dev deploy (owner's per-SHA go), then re-measure briefing latency. Remove worktrees `C:\wtf5` and `C:\wtf5m` with `scripts/worktree/Remove-WorktreeSafe.ps1` after merge; delete `C:\pubf5m`, `C:\pubf5b`, `C:\tmp\pubf5*.zip`.
- consolidation-r1 PR #4074 (tasks 030 + 061) MERGED 2026-12-10 (6f20dc6d60); item A (`playbook.arguments.invalid` 400) checked. Not on dev until a later candidate.
- consolidation-r1 task 031 (FR-15 run-row read rule) is PR #4086, OK given 2026-12-10, ledger reasons updated there, uac-r2 reviewing. Document readers of no-starter runs get status only from `spaarke_get_playbook_run`; results stay starter and admins. They update the two Mcp.Playbooks ledger reasons in their PR; uac-r2 reviews. Known limit: the status tool description still says "the signed-in user" started the run (no routing re-run).
- consolidation-r1 task 062 (#4096, d3f395d3cb) merged 2026-12-10, rides dev candidate 78: server-set `sprk_onbehalfofuser` (on dev); six `sprk_playbookrun` columns writer-only in RecordTableRules; `onBehalfOf*` run arguments refused. No MCP tool shape changed; ledger reasons updated by them.
- consolidation-r1 #4124 (063f) merged 2026-12-11 (5e3bd8dfea): `onBehalfOfScope` read for non-Person runs (no producer until 063g); a disabled on-behalf-of user or a faulted lookup reads nothing; MCP ledger reason text updated by them with our go; no tool shape change.
- consolidation-r1 #4145 (066, app-only profile fallback removed) merged 9d06740afc; not in dev candidate 79 (which carries #4124); lands in dev candidate 80 with #4148 (050, Assistant discovery on the shared search) and #4146 (065, pre-fill runs only the bound Action; merged e4b139499c). Neither touches Api/Mcp; if Copilot document analysis or pre-fill behaves differently on dev, check these first.
- Dev candidate 78 = plain master a8eaba0ae6 LIVE 2026-12-11T17:51:15Z via uac-r2 (owner go), GATE PASS (0 5xx, jobs normal); removes `SpaarkeMCP_spike_return_file` (owner's choice; the #3257 probe is gone from dev). Contains 062 (#4096); NOT #4070 (still open).
- Dev candidate 77 (95f9c76302 = e9d1161deb + master baff617c56) LIVE 2026-12-10T23:38:37Z, GATE PASS (.NET 10.0.16); rollback e9d1161deb. Carries #4074 and #4086 (run arguments 400, run read rule); NOT #4070. Effect on our email send: attachment jobs queued after a send are refused once with a bell (uac-r2 task 022).
## Task 041: CLOSED 2026-12-10 (owner "Yes record and close 041"; D-041-close)
- Scores so far: get_matter_summary 7/8 ✅ (run E); list_tasks 7/8 ✅, create_task 8/8 ✅ (run F, after the F6 fix #4017). Run D: list_playbooks 7/8, get_matter_finance 2/2, get_portfolio 1/1.
- **Package 1.2.0** (PR #4026, 65d9873b9a: `spaarke-briefing`, `spaarke-tasks`, wider `spaarke-email` trigger). The owner's first upload (~01:10Z) did not land; the second (~02:55Z) did. Copilot served it by 04:02Z (still v1.1.0 at 03:21Z). Consolidation marked row C3 live (PR #4033). R7 answered by the owner 2026-12-10: installed for All users ("dev environment and nobody else is using it"); consolidation told to record it in C3.
- **Run G** 04:02–04:10Z, candidate 73 (98b63bd83c): P1 ✅ list_tasks; get_briefing **3/4** (B1, B2, B4 ✅; B3 → M365); compose_email **1/4** (T2 ✅; T1, T3, T4 → Outlook drafts). Table: `notes/routing-eval-summary.md` "Run G".
- **"From Spaarke" wording** (owner idea, 2026-12-10): T1/T3/T4 re-run with "send it from Spaarke" on candidate 74 → compose_email **3/3**. Recorded as a known limit for email prompts without Spaarke, with "from Spaarke" as the user guidance (`routing-eval-summary.md`). Optional follow-up not started: filing sent Outlook mail to the matter by the subject's matter number.
- **Run H done** 05:06–05:37Z, candidate 74: get_portfolio **8/8** ✅, start_analysis **7/8** ✅, search_documents 4/8 (unnamed → M365, known-limit pattern), run_playbook **5/8** (K1/K3/K5 asked which playbook; no named JPS playbook in the prompt). Table: `routing-eval-summary.md` "Run H". **Owner question:** accept search_documents (unnamed) and run_playbook (asks to choose a playbook) as known limits, then close 041.
- Skill-picker check: type `/spaarke-` in the message box, click "Agents & Skills", read `[role=option]`; clear the box afterwards. Row method: `notes/routing-eval-D.md`; javascript_tool waits stay under 45 s (18 × 2 s).
- **Next:** A4 (task 043 E2E), F5 (briefing timeout), 090 wrap-up. The 090 docs pass carries the user guidance: "from Spaarke" / "in Spaarke", and name the playbook (D-041-close).
- Consolidation-r1 PR #3944 (tasks 010–013) includes the cancel-as-starter change that I agreed to. DEF-001 #3941 is deferred to the owner (conditions: isError AuthUnavailable, no run row, contract test, same rule on REST).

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
- **contracts-r2 pre-merge review (2026-12-17):** c8b87157cd vs b8a4d868f9 (Agreements tools, McpProfileNarrowing, catalog, McpModule, ledger, governed guard, plugin 1.4.0 + Contracts agent). OK, no F-class. N1 runId schema text; N2 branch lacks #4372. Own finding: PresentOnceNote's no-list sentence reads as unconditional and could suppress the Contracts agent's 'which document?' question. A rewording PR waits on the owner's go.
