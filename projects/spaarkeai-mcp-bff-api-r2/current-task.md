# Current Task State — spaarkeai-mcp-bff-api-r2

> **Last Updated**: 2026-12-01 (r2 merged to master: PR #3259, merge commit 07f33964d4)
> **Phase**: Phase 0–2 code complete and on master. 019/029/039/040–043/049/090 continue on this branch.

## Quick Recovery
| Field | Value |
|---|---|
| **Last done** | PR #3259 merged 2026-12-01 16:59Z as **07f33964d4** (CI 53 pass, 0 fail). uac-r2's patch check of 07f33964d4 passed. Branch commits since the gate: 239ad5a20b (default scheme no longer accepts the old Copilot agent audience `AgentToken:CopilotAudience`; owner "Remove the merge"), edd2b48356 (#3510, #3511 deferred), 87491586ba (briefing widget react-tabster pin; recordSummary lint comment). Temp worktrees C:\wt2m and C:\wt2b removed. |
| **Uncommitted** | Task 040 work in progress (two implementer agents, see Active task). |
| **Active task** | **040** (email compose + send), FULL, opus, prescriptive. Started 2026-12-02 after merging master 05398a235e (0901d48f5c). 039's deploy is live; only its signed-in checks remain, so 040's code proceeds (its deploy is 049, owner go). Split: server agent (opus) = baseline test → shared Send method → #3231 atomic reservation (ITenantCache set-if-absent; send fails CLOSED on a cache fault) → ComposeEmailTool/SendEmailTool/EmailComposeWidgetResource/ledger/tests; widget agent (sonnet) = `src/client/widgets/spaarke-email-compose/**` + CI step. Contract: 011 D4 + compose draft shape in `notes/040-decisions.md`. Neither agent commits the other's files. Then: publish-size delta, code-review, adr-check, two adversarial passes, uac-r2 review of the filter extraction. |
| **Also done today** | #3496 fixed (727c73301d, pushed; uac-r2 review requested); client follow-up #3528. |
| **Next action** | Wait for the two 040 agents; then review + gates. Authenticated checks for 019/029/039 still need the owner (019 also runbook E1). |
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
