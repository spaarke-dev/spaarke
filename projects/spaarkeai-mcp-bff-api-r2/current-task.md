# Current Task State — spaarkeai-mcp-bff-api-r2

> **Last Updated**: 2026-12-05 ~22:25Z
> **Phase**: Phases 0–3 on master and live on dev (4890f7f3fb, GATE PASS). 012 DONE. 019/029/039 live checks done over MCP and REST, and FR-13 restart PASS (23:02Z); the browser-pane parts wait for the owner to sign in. 041 run D, 043 E2E: browser, owner sign-in.
> **Task 042 DONE 2026-12-05.**
> - Report: `notes/nfr-latency-size.md`.
> - NFR-02 compose fix: **PR #3717** (branch `work/spaarkeai-mcp-bff-api-r2-042`, worktree **C:\wt042**; commits d360300c65, c513a5c2c7, 1bdc7eae8b). Zip +78 B; 918 MCP tests and 2,996 ArchTests pass. Adversarial review and ADR check: no F1–F3; fixes in 1bdc7eae8b. uac-r2 caller-path review requested.
> - NFR-01 breaches filed: #3714 search (re-measure after #3679), #3715 briefing (owner decision on the bound), #3716 run_playbook start. send is covered by D-040-3.
> **#3206 (PR #3712) and #3717 MERGED 2026-12-05 and LIVE on dev in `4890f7f3fb`** (the spike base + master 4dd3153167, LIVE 22:01:39Z; uac-r2's GATE window runs to about 22:33Z).
> **Exact next action:**
> - **#3757 (D-039-1): PR #3767 open** (branch `work/spaarkeai-mcp-bff-api-r2-3757`, worktree C:wt3757), owner "Fix all three here". CI pending; ask the owner to merge. After merge, a dev deploy (uac-r2, owner go per SHA), then re-run a Copilot playbook run and expect results Available. #3761 filed (same bug class, not r2 code).
> - Owner said "you can proceed with these" (2026-12-05 ~22:40Z) to: run D, 043 E2E, the signed-in checks + restart, the 012 go, the #3715 bound, and the #3730/#3731/#3732 choices. Done: 012, #3715 (D-042-briefing-bound), restart, A/B covered by C (D-041-AB); #3730/#3732 go relayed to uac-r2. Waiting: the browser pane is signed out (login.microsoftonline.com). Once the owner signs in: Console smoke (019), the widgets in Chat (029/039), 043, then run D.
> - uac-r2 GATE PASS for `4890f7f3fb` (30 min: 0 5xx, 0 exceptions; rollback 82100e5dfb). My checks passed: the compose schema has to/cc maxLength 320, and list_documents returns newest first with hasMore (`notes/deploy-dev-049.md`).
> - #3714: re-timed on `4890f7f3fb` at 1.1–7.3 s, with indemnity at limit 50 (43 hits) taking 7.3 s. Posted on the issue, which stays open. #3730 should cut the per-hit cost.
> - **#3752 (D-042-4)**, filed 2026-12-05: 6 of 7 dev search calls left no App Insights telemetry (F4 reproduced).
> - #3716 breakdown posted (2026-12-05): ~0.3 s of 6.5 s is r2 runner work. The rest is access checks (unified-access-control, ~1.9 s), playbook load twice and analysis create (AI platform, ~3.7 s), and the accept wait (0.65 s). Owner 2026-12-05: "have uac-r2 look in to it with a Fable level code review", including related access checks (performance or potential issues). Relayed to uac-r2 with the evidence (queued). Review DONE: #3730 (uac-r2, ~−1.5 s), #3731 (AI platform, ~−1 s), #3732 (external flag TTL, owner decision); no fail-open. uac-r2 asks the owner which to fix.
> - Run D results from the owner → score 041.
> - Report T1 to consolidation-r1 when dev deploys from master without the spike branch.

## Quick Recovery
| Field | Value |
|---|---|
| **Active work** | **041 routing eval.** Run C ran 2026-12-03 (mcp-r2 drove Copilot Chat as the owner's account). Results: `notes/routing-eval-summary.md` (commit 12f3242137 / cbd5e1b03e / 57126e8b0c). Three tools met 80% (show_decisions, find_records, list_documents); controls 0/12. Main confounds: the Dataverse connector is on for the owner's account (create_record, reads sprk_ tables); the sibling project's spike tools are on dev `f4fb293635` (not master); native M365 grounding catches prompts that don't name Spaarke. |
| **D1 (#3616)** | Description-only routing fixes (GetBriefing, ListTasks, CreateTask, ListPlaybooks, GetMatterFinance). Merged; live on dev since 8bd9d9aa4f. |
| **Search open buttons (DONE)** | Owner 2026-12-04 asked to search and open Spaarke documents from Copilot and chose the small option. #3636 added "Open in browser" + "Open in Word/Excel/PowerPoint" to each document hit (via `spaarke_get_document` → host `openLink`). The dev check showed Copilot blocks `ms-word:` links ("This link was blocked for safety"). Owner: remove the desktop button, keep Open in browser (Word Online → Open in Desktop App edits in place), no download (a copy doesn't save back). #3649 did that (widget-only; 171 + 49 tests; 908,161 B). Live on dev 2c7a4879e3; Copilot check PASS (only Open in browser, Doc.aspx dialog); uac-r2 GATE PASS 17:21–17:59Z. Notes: `notes/deploy-dev-049.md`. |
| **Findings filed** | D-041-1 #3614: dev playbook "Quick Document Review" AI node has no Action → every run fails (data). D-041-2 #3615: get_playbook_run gives no failure category. F3 finance not_found with no snapshot = REST parity (D1 describes it). F4 App Insights misses some tool-call lines → #3752 (D-042-4). |
| **Re-run (owner)** | After D1 is on dev: non-admin test user, Dataverse connector off. Spike tools stay on dev (owner's call), so count `spike_*` picks as a confound in the re-run. Rows: B1–B4, P+Q, R+S, J, T1–T4, C3, H, I2, I8, K+L (after #3614). |
| **PR #3595 footer** | Merged 16:48Z (8fdccb377a); live on dev in 8bd9d9aa4f; footer check PASS. |
| **Dev BFF** | **`4890f7f3fb` LIVE since 22:01:39Z 2026-12-05** (the spike base + master 4dd3153167: #3712, #3717; still carries the spike, so T1 stays open). Before it: **`82100e5dfb`, LIVE from 21:27Z 2026-12-04** (= 2c7a4879e3 + master 93627bc134: #3681, #3668, #3648, #3679; widgets unchanged; tools/list 30 incl. spike_*; GATE PASS 21:27–22:03Z, gated master 93627bc134). Before it: 2c7a4879e3 (GATE PASS 17:21–17:59Z). Base ace5b6e053 carries the specialist spike branch (owner: "Keep the spike"). IntakePipeline FrontDoor door setting on (intake-pipeline-r1, owner go). |
| **Cleanup** | DONE 2026-12-04: C:\wtso, C:\wtrd1, C:\wtmail, C:\wtfm, C:\wtfoot removed with `Remove-WorktreeSafe.ps1` (all branches merged; only `pub/` build output discarded). X6 put "Buy printer paper" in the owner's Microsoft To Do (owner may delete). |

## Remaining project work
- 041: D1 PR + deploy + owner re-run; ask whether runs A/B count as covered by C.
- 042: DONE (PR #3717 open).
- 043: dev E2E checklist (owner runs). 019/029/039 signed-in checks; 039 FR-13 restart (owner go).
- 012: owner go for `scripts/dataverse/Set-MatterSummaryTopicRegistryKey.ps1`.
- #3206: PR #3712 merged. 090 wrap-up last.

## Open owner questions
1. Routing re-run: when, and with a non-admin test user and the Dataverse connector off (spike tools stay on dev; counted as a confound).
2. Runs A/B: count as covered by run C?
3. Stray-process prevention proposal (watchdog + Bash pre-check).

## Peer coordination
- **uac-r2**: dev deploys with the owner's go per SHA.
- **specialist-legal-agents-r1** (starting session): its spike tools on dev `/mcp/legal-operations` compete in routing (21 `spike_get_profile` calls during run C).
- **spaarke-ai-platform-consolidation-r1** (session `local_eb6b8a72-956c-4807-9ba2-543f707c39e9`): since 2026-12-04 it owns Copilot coordination (copilot-platform-coordination was folded in; the register, R1–R8 and the runbook are at `projects/spaarke-ai-platform-consolidation-r1/coordination/`, PR #3670). Send R4 rows and upload/removal reports there. Merge master before the next plugin build. C3 v1.1.0 sent 2026-12-04. Still owed: report T1 (spike tools off dev) when dev deploys from master without the spike branch. 2c7a4879e3 still carries the spike, so T1 is open (told it so 2026-12-04).

## Standing directives
- Never `git stash`. Never `python`/`python3` in Bash. Every Agent launch names a model. Brief reviewers not to check out in this worktree.
- Don't edit other projects' worktrees; coordinate by message.
- Dev BFF deploys go through uac-r2 with the owner's go per SHA. Tenant and admin actions are the owner's (R6). Register row before upload (R4).
- Commits: `export PATH="/c/code_files/spaarke/node_modules/.bin:$PATH"` in the same command; end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. `--no-verify` only on merge commits.
- The user works over Remote Control: put questions in the closing text too.
- Never write the owner's email address into the repo. App Insights KQL: avoid `first`/`any` as names; pass `--offset P1D` (default 1h).
