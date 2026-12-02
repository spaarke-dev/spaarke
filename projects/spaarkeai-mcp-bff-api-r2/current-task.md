# Current Task State — spaarkeai-mcp-bff-api-r2

> **Last Updated**: 2026-12-02 ~12:40Z (PR #3537 MERGED to master 3ede489696; merge SHA sent to uac-r2)
> **Phase**: Phase 0–2 on master and live on dev. Phase 3: 040 ✅ on master (PR #3537, merge 3ede489696), not yet deployed; next 041/042/043, then 049 (deploy, owner go).

## Quick Recovery
| Field | Value |
|---|---|
| **Active task** | none. **040 ✅** (uac-r2 PASS, no required changes). Next: 041 (per TASK-INDEX), then 042/043, 049 deploy (owner go per SHA via uac-r2), 090. |
| **040 code (all pushed, branch tip e615a197cc = + master 1d22ef7b7d, docs only)** | notes/baseline/shared method/widget as before; #3231 74ccffdf7a c49b1025bd (uac-r2 PASS); tools 2668331c36 (matter-doc read extracted) e51d66ae75 (idtyp=app refused in the shared method, uac-r2 (a)) f899d3ff11 (send app-only + compose) 72a25c17e4 (widget resource, CI/deploy/conformance wiring) 916470fded (shared method FIRST, then per-attachment `DocumentEntity.MatterId` check, D7/#3206) c601157bfa 7678b7c4d7 (lock token + compare-and-delete `RemoveIfValueAsync`) 78336f284c (send `SendTimeLimit` 5 min, `SendLockDuration` 15 min) aded193a47 e712898d26 (IdempotencyFilter releases lock + keeps response on `CancellationToken.None`) 58bbb9ab35 (data-mutation `SendEmailToolTests`, 24). |
| **040 since (pushed to 0c20e1dfa0; 13510e5a02 local docs)** | e712898d26 IdempotencyFilter keeps response on None + `McpIdempotency.CacheVersion` internal. 0c20e1dfa0 shared send auth refuses `CallerIdentity.FromPrincipal(http.User).IsApplication` (uac-r2 REQUIRED; re-check PASS). 13510e5a02 defers #3533 (sprk_related links) #3534 (replay re-auth). Publish size: master 1d22ef7b7d 43,837,863 B / branch e615a197cc 43,865,922 B, +28,059 B, 186 files both, no vulnerable pkgs, widgets unbuilt both sides. |
| **040 since (pushed to 78bbfca525)** | 928fa4e91c review findings (REST app-token baseline, comment, fixed clock, notes, capability rows, key_reused text). Server retry fixes cherry-picked from agent ad8628385a9e5ec33: 1f696e00d5 (pending entry before send, faulted lock removes own token) 2c7884044c (ClassifyFailure by sendOutcome; new mcp.email_not_sent 503) 66b06bda8b (rename) b37cc8a959 (IdempotencyFilter re-read after lock). fb995a3aaa + 78bbfca525 widget texts. Deferred #3535 (REST filter lost-reply lock). Tests: Debug filter 162/162, agent full filter 3397 pass (1 unrelated load timeout), ArchTests 2954/2954, jest EmailComposer 474/474. |
| **Open items** | **PR #3537 MERGED** 2026-12-02 (owner "Yes, merge on green"; CI 51 pass, 0 fail; merge commit 3ede489696; closed #3231 #3534 #3535; one Codex comment answered, unresolved). Merge SHA sent to uac-r2 to build the 049 candidate; the owner gives the go on that SHA in uac-r2 session. 049 prep done: test matter a95d1835-61ee-f111-84ea-00224829aef9 (MCP-R2-049-TEST) created on dev; owner-approved recipient recorded (notes/deploy-dev-049.md). Waiting on owner: #3533 option A/B/C (recommend C). #3206 fix on branch `work/spaarkeai-mcp-bff-api-r2-3206` (a828a2e8df, 351 tests, ArchTests 2955): rebase on master, then its own PR. #3532 for its own PR (outside r2). C:wt40z for the owner to delete. |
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
