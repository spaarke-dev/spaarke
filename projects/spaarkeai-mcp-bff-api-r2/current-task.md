# Current Task State — spaarkeai-mcp-bff-api-r2

> **Last Updated**: 2026-12-04 (after compaction)
> **Phase**: Phases 0–3 on master and live on dev; 049 closed. **041 in progress**: run C tabulated; D1 (#3616) and footer (#3595) live on dev, footer check PASS; waiting on the owner's routing re-run. **Side work:** #3636 live on dev `ace5b6e053` (candidate 60); dev check 901fe5c611: Open in browser PASS, Open in Word blocked by Copilot Cowork ("This link was blocked for safety"); Chat not tried.
> **Exact next action:** owner 2026-12-04: remove the desktop button, keep Open in browser (→ Word Online → Open in Desktop App), no download. **PR #3649** (branch `work/spaarkeai-mcp-bff-api-r2-search-no-desktop`, worktree C:\wtso, off master d367ce64cc): widget 171 + guard 49 pass, tsc clean, 908,161 B. **#3649 MERGED 7ef5d4f70d, LIVE on dev 2c7a4879e3 (~17:27Z), Copilot check PASS** (no Word button; Open in browser → Doc.aspx dialog). uac-r2 **GATE PASS 17:21–17:59Z** (no 5xx; gated master 7ef5d4f70d; build does not carry #3648). Side work DONE. Then ask for the routing re-run, remove C:\wtso and C:\wtrd1 with Remove-WorktreeSafe.ps1. specialist-legal-agents-r1 alignment: D-SLA-1 in notes/decisions.md.

## Quick Recovery
| Field | Value |
|---|---|
| **Active work** | **041 routing eval.** Run C ran 2026-12-03 (mcp-r2 drove Copilot Chat as the owner's account). Results: `notes/routing-eval-summary.md` (commit 12f3242137 / cbd5e1b03e / 57126e8b0c). Three tools met 80% (show_decisions, find_records, list_documents); controls 0/12. Main confounds: the Dataverse connector is on for the owner's account (create_record, reads sprk_ tables); the sibling project's spike tools are on dev `f4fb293635` (not master); native M365 grounding catches prompts that don't name Spaarke. |
| **D1 branch** | `work/spaarkeai-mcp-bff-api-r2-routing-d1`, worktree **C:\wtrd1** (off master e0ed366617). Description-only edits: GetBriefingTool (drop "due or overdue", not-for tasks), ListTasksTool (use-when), CreateTaskTool (use whenever, Spaarke rules), ListPlaybooksTool (which can I run / live list), GetMatterFinanceTool (no position until the first spend). Commit 8398e29e45, **PR #3616** is open. MCP tests: 913 passed. Publish size: +2,580 B vs master e0ed366617. No vulnerable packages. The owner said "Yes, merge it" (2026-12-03), and auto-merge is on, waiting for advisory checks. On 2026-12-03 uac-r2 was asked for one candidate from master carrying #3595 + #3616. The owner's per-SHA go happens in uac-r2's session. Today's dev build carries the spike branch: whether it stays is specialist-legal-agents-r1's and the owner's call. **NEXT:** the deploy. Then a test email (footer check) and the re-run in the spec setup. |
| **Search open buttons** | Owner 2026-12-04: "surface our Spaarke semantic search page in Copilot … search our Documents and open them" → chose the small option ("Yes, add them"); the full page in Copilot would be its own project. Branch `work/spaarkeai-mcp-bff-api-r2-search-open`, worktree **C:\wtso**, commits 04a790a6f3 + 2a4ef2b30c (Codex P1: server desktop links are abbreviated `ms-word:https://…`; ofe|u| now optional), **PR #3636 MERGED** (master 95d29b8643); uac-r2 access review PASS (both commits); **LIVE on dev `ace5b6e053`** (candidate 60 = 29a17262f6 + master 95d29b8643; uac-r2 **GATE PASS 14:08–14:44Z**, 0 exceptions, widget hashes match). Each document hit in the search widget: "Open in browser" + "Open in Word/Excel/PowerPoint" via `spaarke_get_document` links → host `openLink`. Widget +3,092 B; C# doc comment only. Tests: widget 232 + build guard 49; Spaarke.AI.Widgets 36 suites / 517. **Dev check (Cowork, 901fe5c611):** buttons render (.eml browser only; .docx both); Open in browser → Copilot "Open external link?" with the right Doc.aspx URL (pane blocked the popup for an agent click); Open in Word → Copilot toast "This link was blocked for safety", widget notice shown. **NEXT:** owner decides remove Word button vs test in Chat. Cleanup C:\wtso after. |
| **Findings filed** | D-041-1 #3614: dev playbook "Quick Document Review" AI node has no Action → every run fails (data). D-041-2 #3615: get_playbook_run gives no failure category. F3 finance not_found with no snapshot = REST parity (D1 describes it). F4 App Insights misses some tool-call lines. |
| **Re-run (owner)** | After D1 is on dev: non-admin test user, Dataverse connector off. Spike tools stay on dev (owner's call), so count `spike_*` picks as a confound in the re-run. Rows: B1–B4, P+Q, R+S, J, T1–T4, C3, H, I2, I8, K+L (after #3614). |
| **PR #3595 footer** | Merged 16:48Z (8fdccb377a); live on dev in 8bd9d9aa4f; footer check PASS. |
| **Dev BFF** | **`8bd9d9aa4f` LIVE since ~23:00Z 2026-12-03** (uac-r2: hash-verified, healthz 200, tools/list 30, email-compose widget == build; **GATE PASS 22:56–23:40Z**, only 5xx a webhook 500 during restart, recovered; gated master SHA 15c1044b66): `f4fb293635` + master 15c1044b66 (carries #3616 D1 + #3595 footer). Spike tools + file probe stay (owner: "Keep the spike"). Rollback `f4fb293635`. **Footer check PASS** 23:57Z (mcp-r2 sent on the owner's "You send it"; 8pt grey under a faint line; `notes/deploy-dev-049.md`). **NEXT:** the owner's routing re-run. |
| **Cleanup** | C:\wtfm, C:\wtmail, C:\wtfoot (after #3595 merges), C:\wtrd1 (after D1 merges): `scripts/worktree/Remove-WorktreeSafe.ps1`. X6 put "Buy printer paper" in the owner's Microsoft To Do (owner may delete). |

## Remaining project work
- 041: D1 PR + deploy + owner re-run; ask whether runs A/B count as covered by C.
- 042: latency/size from App Insights (note F4: traces undercount).
- 043: dev E2E checklist (owner runs). 019/029/039 signed-in checks; 039 FR-13 restart (owner go).
- 012: owner go for `scripts/dataverse/Set-MatterSummaryTopicRegistryKey.ps1`.
- #3206 branch (a828a2e8df): rebase, own PR. 090 wrap-up last.

## Open owner questions
1. Dev deploy go for the #3649 candidate (in uac-r2).
2. Runs A/B: count as covered by run C?
3. Re-run setup: non-admin test user, Dataverse connector off, spike tools off dev.
4. Stray-process prevention proposal (watchdog + Bash pre-check).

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
