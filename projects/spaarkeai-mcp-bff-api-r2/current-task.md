# Current Task State — spaarkeai-mcp-bff-api-r2

> **Last Updated**: 2026-12-02 ~07:00Z (task 040 in progress; checkpoint at 86% context)
> **Phase**: Phase 0–2 on master and live on dev. Task 040 (Phase 3) in progress on this branch.

## Quick Recovery
| Field | Value |
|---|---|
| **Active task** | **040** email compose + send. FULL, opus, prescriptive. Decisions + contract: `notes/040-decisions.md` (D-040-1 atomic key via #3231, D-040-2 key semantics, tool contract; bodyFormat = 'HTML'\|'PlainText'). |
| **040 done (committed, not pushed)** | 82c75f0a70 notes · ae0425dc06 REST send baseline (9 cases, pass before+after) · 6c8251f9a7 shared method `CommunicationRecordAuthorizationFilter.AuthorizeSendAsCallerAsync(HttpContext?, SendCommunicationRequest?, ct)` → `CommunicationSendAccess {Outcome: UserContextRequired/Refused/Allowed, IsAllowed, Status, ReasonCode, Detail}` (Communication tests 3846 pass, ArchTests 2954) · e1b67773e5 step 1 findings · 87ce947b98 widget `src/client/widgets/spaarke-email-compose` (jest 76, dist 1,410,071 B: over 1 MB target, under 3 MB) + CI build step. |
| **040 running** | #3231 agent (opus) in its own worktree `C:\code_files\spaarke\.claude\worktrees\agent-a9df7c962439a97a1` branch `worktree-agent-a9df7c962439a97a1`: ITenantCache atomic set-if-absent, McpIdempotency + IdempotencyFilter use it, RunOnceAsync fail-closed option (reason `mcp.idempotency_unavailable`, 503). On report: cherry-pick its commits here. |
| **040 next** | (1) cherry-pick #3231. (2) Agent 3 (opus): SendEmailTool + ComposeEmailTool (compose encodes a plain-text body to HTML; send accepts HTML/PlainText), ledger partial `RouteAuthorizationGuardTests.Mcp.Email.cs` + McpToolPartials line, pinned lists (IsExactlyThePinnedTools, TheStaticSchemaTools), `SendEmailToolAuthTests`. (3) Agent 4: `SendEmailToolTests` (data-mutation), `EmailComposeWidgetResource` + McpModule (no comments in the collection; extend the regex) + csproj EmbeddedResource (Condition=Exists, LogicalName Sprk.Bff.Api.Widgets.email-compose.html) + the workflow's "Verify … embedded" / "widget resources serve the built pages" steps + Mcp:Enabled=false test; full build/test/ArchTests/conformance/format. (4) Publish size: master 05398a235e = 43,837,863 B zip / 186 files (C:\wt40m-pub, C:\wt40z\master.zip); measure the branch the same way. (5) code-review, adr-check, 2 adversarial passes, uac-r2 review of 6c8251f9a7. (6) TASK-INDEX ✅, drift check, push. Remove C:\wt40m with Remove-WorktreeSafe.ps1 after. |
| **Also done today** | Merged master 05398a235e (0901d48f5c). #3496 fixed 727c73301d (pushed; uac-r2 PASS); client follow-up #3528. Dev BFF 32928f2e2d gate PASS 06:34Z (53303e30d4). |
| **Waiting on the owner** | 012 live check; 019/029/039 signed-in checks (019 also runbook E1). |
| **Test results (merge, Release)** | Auth tests 218/218. ArchTests 2,945/2,945. Spe.Integration.Tests 414 pass, 23 skip. Sprk.Bff.Api.IntegrationTests 331 pass, 2 fail (#3497, master too). Sprk.Bff.Api.Tests: only #3510 (21 PlanAndLookupToolTests) and #3511 (ContactAadObjectIdColumnGuardTests) fail, same on clean master; two timing tests fail only under load. |
| **Dev BFF** | **Live: 849ad73a4c** (~23:03Z 2026-12-01; owner "Go 849ad73a4c") = master 07f33964d4 (#3259) + specialist spike + the file probe. Rollback f796f0f763. Record and open checks: `notes/deploy-dev-849ad73a4c.md`. The probe to carry onto future candidates is 849ad73a4c (`spike/spe-file-probe-on-999b06`). |
| **After r2 is live on dev** | Done 2026-12-01: matter summary script (Binding now on SUM-MATTER@v1) and AI content export (our rows only). Header PCFs deployed 2026-12-02 from master 3e619c5ed0: MatterHeader 1.0.24, RecordHeader 1.1.15 (envelope-aware + theme work; verified on dev). Left: the 012 live check (signed-in user). The App Service `AgentToken__*` settings can be deleted (owner action; nothing reads them). Dev BFF now 32928f2e2d (2fe93e583f + master 1d22ef7b7d + spike + probe), gate passed 06:34Z 2026-12-02. |
| **090 close list** | Test diet: remove `DecideLaneCategoriesParityTests.Corpus_HasCases`; keep McpAuthTests `ValidateTool_AuthorizedReadOnlyTitledTool_IsAccepted` and McpCallerPathTests Test5. Fix the "1 privileged items" singular in `DecisionsTextSummary.cs:51`, plus an FR-04 note. Decide #3320. #3496 (a withheld trim reads as "no match") is ours. |

## Open owner questions
1. Build the next dev BFF candidate with 07f33964d4 (uac-r2 is asking in its session).
2. Stray-process prevention proposal (watchdog + Bash pre-check).

## Peer coordination
- **uac-r2:** reviews every caller-path diff; dev deploys go through it with the owner's go per SHA.
- **mcp-r1:** owns ISS-010 files and the Decision wizard heading files; message it before editing them. FYI pending: the Verification 4 ui:// resources in `SPAARKE-COPILOT-CONNECTOR-RUNBOOK.md` (after #3508).
- **specialist-legal-agents-r1:** shared `PlaybookRunRecordStore`; fold our CAPABILITY-INDEX row 35 when #3213 merges.
- **Side session** [Fix the 4 failing nightly quality checks](local_75154080-cc48-465a-b6e5-ac4beb48c0d1): PR #3507 on auto-merge (squash).

## Standing directives
- Never `git stash`. Never `python`/`python3` in Bash. Every Agent launch names a model. Brief reviewers not to check out in this worktree.
- Don't edit other projects' worktrees; coordinate by message.
- Dev BFF deploys go through uac-r2 with the owner's go per SHA. Tenant and admin actions are the owner's.
- Commits: `export PATH="/c/code_files/spaarke/node_modules/.bin:$PATH"` in the same command; end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. `--no-verify` only on merge commits.
- ArchTests is not in Spaarke.sln: build it explicitly before running it.
- New tools add rows to `IsExactlyThePinnedTools` (McpHostContractTests) and `TheStaticSchemaTools` (McpCallerPathTests).
