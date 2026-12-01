# Current Task State — spaarkeai-mcp-bff-api-r2

> **Last Updated**: 2026-12-01 (merging r2 to master: PR #3259, owner go)
> **Phase**: Phase 0–2 code complete. The owner said "Merge now" (2026-12-01) so r2 goes into a dev BFF candidate. The merge is held until uac-r2 passes it. 019/029/039/040–043/049/090 continue on this branch after the merge.

## Quick Recovery
| Field | Value |
|---|---|
| **Active work** | Merge r2 to master through PR #3259 (draft). Master was merged into r2 at **b68b97edba**, resolving the conflicts: the #3422/#3440/#3488 search fixes are ported into `SemanticSearchAuthorizationFilter.SearchAndAuthorizeResultsAsync`; the endpoint keeps the cursor, ValidateOptions and 499; master's Origin-check doc rows are kept. Pushed after that: 3adb76c48e (MCP scope=all offset>0 refused, plus tests for withheld/throwing trim and REST cancel during the parent check, as uac-r2 asked), ba1872acf6 (#3497 defer), 30ff7af004 (D-032-finance-shared; ADR-052 header and row 1b). |
| **Uncommitted (in progress)** | Removal of the legacy `AgentToken:CopilotAudience` merge (owner: "Remove the merge"). An implementer agent stopped mid-way (auth expiry). Its edits are in the working tree: `AuthorizationModule.cs`, `appsettings.template.json`, `appsettings.tokens.md`, comments in `KeylessProofAuthorizationFilter.cs` and `McpToolAuthorization.cs`, and tests in `tests/integration/auth/ExternalAccess/AuthorizationModule{Ciam,CopilotAudience,WorkforceHome}Tests.cs` and `ExternalWorkforceLinkEndpointsTests.cs`. `tests/integration/auth/Mcp/McpAuthTests.cs` is not yet checked. **Next:** review that diff, finish it, build (Release; Debug was locked earlier), run the AuthorizationModule/ExternalWorkforceLink/McpAuth tests, then the full Sprk.Bff.Api.Tests, the ArchTests (build it separately; it is not in the sln) and Spe.Integration.Tests. Commit, push, and send uac-r2 the SHA. |
| **uac-r2 gate on #3259** | Search port: PASS with nits (the nits are done in 3adb76c48e). Rest of the server diff: PASS except F1, the matter summary is shared. **The owner said "Keep as decided" twice here** (D-032-finance-shared). uac-r2 is checking that external users can't reach `sprk_recordsummary` (MCP B2B guest; external dataverse fetch/record routes), then takes the conflict to the owner in its own session. Hold the merge until uac-r2 gives the go. |
| **After the go** | Fill the test counts into the PR body draft (scratchpad `pr3259-body.md`; publish size and CVE already filled: −256,968 bytes vs master 2e81b4f844, 186 vs 194 files = 8 Agents SDK/AdaptiveCards dlls; no vulnerable packages). Add D-032-finance-shared and #3497 to it. `gh pr edit 3259 --body-file`, `gh pr ready 3259`, check CI, merge, send uac-r2 the master SHA. Then remove the temp worktrees C:\wt2m and C:\wt2b with `scripts/worktree/Remove-WorktreeSafe.ps1`. |
| **Test results so far (b68b97edba)** | Spaarke.sln build: 0 errors. Spe.Integration.Tests: 413 pass, 23 skip. Sprk.Bff.Api.IntegrationTests: 331 pass, 2 fail. Both failures are Signals DecideLanePagingTests, failing on master too: #3497, filed, not r2's. Sprk.Bff.Api.Tests and ArchTests: NOT yet run on the merge (the first run hung and was stopped). |
| **Dev BFF** | f796f0f763 (master 2e81b4f844 + spike + probe fe9df633b4, no r2), gate PASS 14:01Z. The probe stays on every dev candidate (cherry-pick in `C:\tmp\wtprobe`). |
| **After r2 is live on dev** | Re-run `scripts/dataverse/Set-MatterSummaryCapability.ps1 -NarrateSystemPromptFile infra/dataverse/actions/sum-matter-narrate-v1.prompt.json` (owner go; it retargets the Binding), then `Export-AiContent.ps1` and commit; deploy MatterHeader 1.0.23 and RecordHeader 1.1.14; 012 live check. |
| **090 close list** | Test diet: remove `DecideLaneCategoriesParityTests.Corpus_HasCases`; keep McpAuthTests `ValidateTool_AuthorizedReadOnlyTitledTool_IsAccepted` and McpCallerPathTests Test5. Fix the "1 privileged items" singular in `DecisionsTextSummary.cs:51`, plus an FR-04 note. Decide #3320. #3496 (a withheld trim reads as "no match") is ours after #3259. |

## Open owner questions
1. The matter summary conflict, which uac-r2 is taking to the owner (above).
2. Stray-process prevention proposal (watchdog + Bash pre-check).

## Peer coordination
- **uac-r2:** reviews every caller-path diff and gates the #3259 merge; dev deploys go through it with the owner's go per SHA.
- **mcp-r1:** owns ISS-010 files and the Decision wizard heading files; message it before editing them. #2575 is closed by #3259.
- **specialist-legal-agents-r1:** shared `PlaybookRunRecordStore`; fold our CAPABILITY-INDEX row 35 when #3213 merges.
- **Side session** [Fix the 4 failing nightly quality checks](local_75154080-cc48-465a-b6e5-ac4beb48c0d1): finished a turn.

## Standing directives
- Never `git stash`. Never `python`/`python3` in Bash. Every Agent launch names a model. Brief reviewers not to check out in this worktree.
- Don't edit other projects' worktrees; coordinate by message.
- Dev BFF deploys go through uac-r2 with the owner's go per SHA. Tenant and admin actions are the owner's.
- Commits: `export PATH="/c/code_files/spaarke/node_modules/.bin:$PATH"` in the same command; end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. `--no-verify` only on merge commits.
- ArchTests is not in Spaarke.sln: build it explicitly before running it.
- New tools add rows to `IsExactlyThePinnedTools` (McpHostContractTests) and `TheStaticSchemaTools` (McpCallerPathTests).
