# Current Task State — spaarkeai-mcp-bff-api-r2

> **Last Updated**: 2026-12-03 ~15:30Z (checkpoint at 85% context)
> **Phase**: Phases 0–3 on master and live on dev. **049 closed 2026-12-03** (run C sheet `notes/routing-eval-C.md` handed to the owner). Side work: the tracking-footer restyle, PR #3595 (auto-merge on; not live yet).

## Quick Recovery
| Field | Value |
|---|---|
| **Active work** | **Footer restyle** (owner feedback 2026-12-03: the email "This message is filed with Spaarke … Ref: <token>" footer is confusing and large). Branch `work/spaarkeai-mcp-bff-api-r2-footer`, worktree **C:\wtfoot** (off master 9203398f9c), **uncommitted**: `src/server/api/Sprk.Bff.Api/Services/Communication/CommunicationService.cs` (new `internal const string HtmlFooterStyle` = small grey 8pt text, faint top border, no `<hr />`; HTML branch of `ApplyTrackingFooterAsync` renders `\n<p style="{HtmlFooterStyle}">…</p>`; remarks updated), `tests/unit/Sprk.Bff.Api.Tests/Services/Communication/CommunicationServiceFooterTests.cs` (first test asserts the styled `<p>`; new `SendAsync_HtmlFooter_IsSmallAndMuted_ButNeverHidden`), `TrackingTokenRungTests.cs` (new `Evaluate_TokenInTheMutedHtmlFooter_IsExtractedAndVerified`, fully-qualified `Sprk.Bff.Api.Services.Communication.CommunicationService`). Wording unchanged (config `Communication:TrackingFooter:MessageTemplate`). The rung's TokenPattern is markup-independent. No open PR touches CommunicationService.cs. Footer was built by email-communication-intelligence-r2 (tasks 011/012). |
| **PR #3595** | Footer restyle committed f5779952b6 and pushed; PR #3595 open, CI pending. Tests 32/32; publish +571 B (master 9203398f9c 43,879,654 B vs 43,880,225 B, 186 files each); no vulnerable packages. **NEXT:** owner's merge go → merge → send merge SHA to uac-r2 → owner's deploy go there → send a test email and check the footer. C:\wtfm (master publish) can be removed with Remove-WorktreeSafe.ps1. |
| **Done (was NEXT)** | (1) background test run `bv1b7534l` started BEFORE the rung-test edit: re-run `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter "FullyQualifiedName~CommunicationServiceFooterTests|FullyQualifiedName~TrackingTokenRung|FullyQualifiedName~TrackingFooter"` in C:\wtfoot; (2) publish-size vs a fresh master worktree (short path), Compress-Archive both, equal file counts; CVE check; (3) commit, push, PR (Placement: existing method, no new surface; size delta); tell email-communication-intelligence-r2 owner via PR note; (4) owner: merge go, then deploy go in uac-r2. |
| **049** | Done: deploy, gate, visibility, widget sends (17:00Z 12-02 and owner's 14:46Z 12-03: comm 29cf6148, attachment 6bcf6148→21be120d, .eml 4acf6148), Chat + Cowork routing PASS with package 1.1.0 (attachment 29.6 KB), briefing/search/decisions PASS. Outlook add-in re-save closed by owner (not a defect). Run C sheet written (`notes/routing-eval-C.md`, 164 prompts: 19 tools × 8 + 12 controls; the id-needing tools are follow-ups in the same chat). **049 ✅.** |
| **Dev BFF** | Live `c2bcac4773` (gate PASS 03:32Z 12-03), carries #3560. Rollback 37c0881fae. |
| **Copilot package** | 1.1.0 uploaded by owner (Registry shows 1.1.0, skills spaarke-decisions + spaarke-email). |
| **Branches** | `work/spaarkeai-mcp-bff-api-r2-email-routing` (C:\wtmail): PR #3560 merged 5b3c0e476b; worktree can be removed with `scripts/worktree/Remove-WorktreeSafe.ps1`. C:\wtvite removed. `work/spaarkeai-mcp-bff-api-r2-3206` (a828a2e8df, #3206): rebase, own PR — later. |

## Remaining project work (told to owner 2026-12-03)
- 041: routing eval. The owner runs `notes/routing-eval-C.md` (run C covers all tools; owner may treat A/B as subsumed — ask). I tabulate the results into `routing-eval-summary.md` and fix misses in descriptions only. I prepare prompt tables (≥8 positive per tool, half naming Spaarke, ≥8 controls; target ≥80% pick, ≤10% control), owner runs in new chats; I fix descriptions.
- 042: latency/size run from App Insights (p50/p95 per tool, ≤30 s, <64 KiB) — me.
- 043: dev E2E as the test user in Chat + Cowork — I write the checklist, owner runs.
- 019/029/039: signed-in checks never recorded (043 covers most); 039 also needs the FR-13 restart check (separate owner go for the dev restart).
- 012: owner go for `scripts/dataverse/Set-MatterSummaryTopicRegistryKey.ps1` (one-field PATCH; notes/012-matter-summary-topic.md §4).
- 090 wrap-up last.

## Open owner questions
1. Merge go for the footer PR, then the dev deploy go in uac-r2.
2. Stray-process prevention proposal (watchdog + Bash pre-check).

## Peer coordination
- **uac-r2** (session name `uac-r2`): dev deploys with the owner's go per SHA; reviews caller-path diffs.
- **code-reuse-r1:** merged PR #3553; done.
- **COPILOT-PLATFORM-COORDINATION:** tell it register row C3 is v1.1.0 (updated in #3560) when it returns.

## Standing directives
- Never `git stash`. Never `python`/`python3` in Bash. Every Agent launch names a model. Brief reviewers not to check out in this worktree.
- Don't edit other projects' worktrees; coordinate by message.
- Dev BFF deploys go through uac-r2 with the owner's go per SHA. Tenant and admin actions are the owner's (R6). Register row before upload (R4).
- Commits: `export PATH="/c/code_files/spaarke/node_modules/.bin:$PATH"` in the same command; end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. `--no-verify` only on merge commits.
- The user works over Remote Control: put questions in the closing text too.
- Never write the owner's email address into the repo. App Insights KQL: avoid `first`/`any` as names (use `t0`, `take_any`).
