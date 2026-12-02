# Current Task State — spaarkeai-mcp-bff-api-r2

> **Last Updated**: 2026-12-02 ~17:45Z (checkpoint at 85% context)
> **Phase**: Phases 0–3 on master. **Phase 3 is live on dev as e95ba7d7a8** (gate PASS). 049 is open only for the test send and its last checks.

## Quick Recovery
| Field | Value |
|---|---|
| **Active task** | **049**: deploy Phase 3 to dev. Deploy and gate are DONE (see `notes/deploy-dev-049.md`). Still open: the widget test send, which the owner sends from Cowork; the briefing, search and decisions widgets still rendering; routing-eval run C prep. 041 has started early: skill and description fix (below). |
| **049 test send** | Matter `a95d1835-61ee-f111-84ea-00224829aef9` (MCP-R2-049-TEST, owned by the owner). The attachment is `Brightwater Mutual NDA WP3.docx` 21be120d-641a-4cc2-8ed5-c6f3444262f1. The recipient is approved and kept in the shared session notes, not the repo. **Snapshot before the send:** 1 communication (eac2a82f…, the owner's upload notice, 15:08Z), 2 documents. **Expected after the send:** 2 comms, 3 docs, nothing doubled. Attempt 1 went through Copilot **Chat**, which used Copilot's own Outlook send, so nothing reached Spaarke (App Insights showed no `/mcp` call after 16:02Z). In **Cowork** the Spaarke widget opened correctly. **NEXT: when the owner says "Sent via widget", query Dataverse** (sprk_communication by sprk_regardingmatter; sprk_document by sprk_matter), confirm exactly one new outgoing comm with 1 attachment plus 1 .eml, and record its `sprk_communicationid` in deploy-dev-049.md. |
| **Dev BFF** | **Live: e95ba7d7a8** = 32928f2e2d + master 3ede489696 (#3537) + spike + probe. Rollback 32928f2e2d. Gate PASS 15:25–16:01Z. 43.65 MB (+0.41 MB). `spaarke_send_email` visibility is ["app"]. |
| **Open PRs / branches** | (1) **PR #3553**: widget Vite config dedupe (#2866), head 163bb29183, worktree C:\wtvite. The owner's go to merge is with **code-reuse-r1**, which squash-merges when green and runs the sweep. Don't merge it here. (2) **PR #3560** (branch `work/spaarkeai-mcp-bff-api-r2-email-routing`, worktree C:\wtmail, head bb431a94a2, pushed). Publish size −307 B (fresh master 27fdbf5270 43,871,426 B vs 43,871,119 B, 186 files each); no vulnerable packages. Commits: 48a672388c (spaarke-email skill, package 1.1.0, sharper `spaarke_compose_email` description, 819 chars); 98804529b2 (#3556 sizeBytes in the suggested docs + widget); bd123ae936 (#3550 one `$McpWidgetNames` list); bb431a94a2 (ArchTest `McpWidgetEmbedListGuardTests` + register row C3 v1.1.0). Tests: MCP filter 5528 pass; widget jest 79; ArchTests 2957 (before the guard) and the guard 5/5. **NEXT:** auto-merge ON (owner "Yes, merge on green", merge commit). After merge: send the merge SHA to uac-r2 for a dev candidate, and give the owner the package 1.1.0 upload steps; then give the owner the upload steps for package 1.1.0 (admin center › Agents › Tools › Registry, new version of app id 68427ffa…; R7 owner + test user; test about 45 min after upload). The BFF part deploys via uac-r2 with the owner's go. (3) Branch `work/spaarkeai-mcp-bff-api-r2-3206` (a828a2e8df, #3206): rebase on master, then its own PR. |
| **Register** | The COPILOT-PLATFORM-COORDINATION session is not reachable, and its branch is older than master. Row C3 is updated in the email-routing branch (bb431a94a2); tell that session when it returns. |
| **Closed today** | #3533 (owner chose C: direct link only, D-040-5), #3231, #3534, #3535 (PR #3537 merged). Filed: #3550, #3556 (both fixed on the email-routing branch). |
| **Waiting on the owner** | 049 widget send ("Sent via widget"). 012 live check; 019/029/039 signed-in checks (019 also runbook E1). |
| **090 close list** | Test diet: remove `DecideLaneCategoriesParityTests.Corpus_HasCases`; keep McpAuthTests `ValidateTool_AuthorizedReadOnlyTitledTool_IsAccepted` and McpCallerPathTests Test5. Fix "1 privileged items" in `DecisionsTextSummary.cs:51`, plus an FR-04 note. Decide #3320. #3496 is ours. |

## Open owner questions
1. Has the 049 test email been sent via the Spaarke widget in Cowork?
2. Stray-process prevention proposal (watchdog + Bash pre-check).

## Findings to carry (041 / routing-eval run C)
- Chat vs Cowork: the same matter-email prompt goes to Outlook's built-in draft in Chat (the document only as a link, nothing filed), but to `spaarke_compose_email` in Cowork. Microsoft documents no precedence. The one GA lever in Chat is a plugin skill, Premium licences only. Research: `.claude/agent-memory/researcher/chat-vs-cowork-email-tool-routing-2026-12-02.md`. If the skill doesn't fix Chat, the next decision is a Spaarke-only declarative agent (it reverses the no-agent decision and does nothing for Cowork).

## Peer coordination
- **uac-r2:** reviews every caller-path diff; dev deploys go through it with the owner's go per SHA.
- **code-reuse-r1:** owns the merge and sweep for PR #3553.
- **mcp-r1:** owns ISS-010 files and the Decision wizard heading files. Package C3 was r1's (task 040); r2 now continues it.
- **specialist-legal-agents-r1:** shared `PlaybookRunRecordStore`.

## Standing directives
- Never `git stash`. Never `python`/`python3` in Bash. Every Agent launch names a model. Brief reviewers not to check out in this worktree.
- Don't edit other projects' worktrees; coordinate by message.
- Dev BFF deploys go through uac-r2 with the owner's go per SHA. Tenant and admin actions are the owner's (R6). Register row before upload (R4).
- Commits: `export PATH="/c/code_files/spaarke/node_modules/.bin:$PATH"` in the same command; end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. `--no-verify` only on merge commits.
- The user works over Remote Control: put questions in the closing text too.
- ArchTests is not in Spaarke.sln: build it explicitly before running it.
- New tools add rows to `IsExactlyThePinnedTools` (McpHostContractTests) and `TheStaticSchemaTools` (McpCallerPathTests).
- Never write the owner's email address into the repo.
