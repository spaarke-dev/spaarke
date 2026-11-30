# Current Task State — spaarkeai-mcp-bff-api-r2

> **Last Updated**: 2026-11-30 (task 032 complete; Phase 2 code complete)
> **Phase**: Phase 0 code complete except the 012 live check. Phase 1 code complete. **Phase 2 code complete** (030–038). Every remaining task is a deploy, a live run or depends on one: the critical path waits on the owner (019 / runbook E1, then per-SHA deploy gos).

## Quick Recovery
| Field | Value |
|---|---|
| **Active task** | None. **032 done** (`notes/032-decisions.md` completion record; owner decisions D-032-adr052, D-032-internal, D-032-internal-gaps, D-NFR05-oid in `notes/decisions.md`). |
| **Next (exact)** | (1) Runbook E1 DONE (owner 2026-11-30: "i removed Spaarke AI , auth/app reg"; Azure Bot resource not confirmed). 019 now needs only the owner's per-SHA go through uac-r2. CopilotAgent folder: deletion stands (specialist-legal-agents-r1 agreed 2026-11-30; it reads the checklist from history at 1d397422ab, its commit 77ea2903d6). Then 029 → 039 (deploys, routing-eval runs), 040 (email, opus, after 039), 041, 049, 042/043, 090. (2) 032 data: steps a+b DONE on dev 2026-11-30 (owner go; rows SUM-MATTER@v1 d5d9887e…, SUM-MATTER-NARRATE@v1 4f9cdb7a…). **After r2 BFF is live on dev:** re-run `scripts/dataverse/Set-MatterSummaryCapability.ps1 -NarrateSystemPromptFile infra/dataverse/actions/sum-matter-narrate-v1.prompt.json` (prompt + Binding retarget; **changes the Console "summarize this document and save to the matter" into a whole-matter summary**), then `Export-AiContent.ps1` and commit; deploy MatterHeader 1.0.23 / RecordHeader 1.1.14. (3) 012 live check is still owed. |
| **090 close list** | Test diet: remove `tests/unit/domain/Mcp/DecideLaneCategoriesParityTests.cs` `Corpus_HasCases` (B10, an empty theory already fails); keep McpAuthTests `ValidateTool_AuthorizedReadOnlyTitledTool_IsAccepted` (allow-path control) and McpCallerPathTests Test5 (FR-10 pin). Fix "1 privileged items" singular in `Api/Mcp/.../DecisionsTextSummary.cs:51` + one-line FR-04 spec note (ours, mcp-r1 confirmed). Close #3181; merge PR says "Closes #3181" and "Closes #2575"; decide #3320. PR limits section cites D-032-internal and D-032-internal-gaps (uac-r2 asked). |
| **Dev BFF / probe** | Dev is **78c2de884c** (master c21023c9f7 + spike + probe), live 21:46Z 2026-11-30, gate PASS. Next candidate f4b5cfdc04 keeps the probe (patch-id 570cc08044cb). The owner keeps the probe on dev candidates: for each new candidate uac-r2 sends, cherry-pick the probe in `C:\tmp\wtprobe`, check the two pinned tool-list files and master's new guards, build, run the Mcp filter + ArchTests, push, send SHA + range-diff. |
| **Branch state** | Head = the 032 completion commit (after c3414e7af7), pushed. Master last merged at f043150ec9 (37f1c49c71). |
| **PRs elsewhere** | #3448 (r1 ISS-013, Decide lane cards-only in Copilot + invoice walk): r2 widget side APPROVED 2026-11-30 (PR comment; same-account approval impossible), focus fix d73040f6d4; owner merges. #3410 (ISS-007 #2835: conformance host Enforce + route guard requires `.RequireMcpOriginCheck()`) open; mcp-r1 reviewed (no blockers) and asked the owner to merge; carry into r2 at the next master merge. A leftover `lint-staged automatic backup` stash (cfc415984e) from that PR's agent sits in the shared stack: same three files as the PR, safe to drop, needs the owner's yes. |
| **Side session** | [Fix the 4 failing nightly quality checks](local_75154080-cc48-465a-b6e5-ac4beb48c0d1): PRs #3383, #3402, #3409, #3412 open; still verifying the Worklist/SprkModal focus-restore flake. |

## Status (TASK-INDEX is authoritative)
- ✅ **Phase 0:** 001, 002, 003, 004, 005, 006, 007, 008, 009, 010, 011. 012: the registry PATCH is applied; the live check is still owed.
- ✅ **Phase 1 code:** 020, 021, 022, 023, 024, 025, 026, 027. 029 (deploy) waits on 019 and the owner's go.
- ✅ **Phase 2 done:** 030, 031, 033, 034, 035, 037, 038.
- ✅ 036, 032 (2026-11-30). 040 waits on 039.

## Open owner questions
Answered: notes/decisions.md D-owner-answers-2026-11-26, D-NFR05-oid, D-032-adr052, D-032-internal, D-032-internal-gaps. Still open:
1. **019 / runbook E1:** not done. The owner does E1 (both "Spaarke AI" Registry rows: uninstall, then delete), then gives a go for the SHA through uac-r2. #3186 is a code follow-up.
2. **Stray-process prevention:** a watchdog plus a Bash pre-check (proposal sent to the owner).

## Issues filed this wave
#3317 #3302 #3303 #3285 #3268 #3281 #3234 #3235 #3205 #3206 #3207 #3208 #3209 #3212 #3215 #3218 #3219 #3220 #3221 #3224 #3226 #3227 #3228 #3229 #3230 (plus earlier: #3173 #3178 #3179 #3181 #3182 #3185 #3186 #3196 #3198).

## Peer coordination
- **mcp-r1 (2026-11-26):** r1 builds ISS-007 #2835 (Origin/Host filter on /mcp/legal-operations, own file + one wiring line, from master) and DEF-001 #2832 (closedToday on spaarke_show_decisions); r2 reviews both and is messaged before each PR opens and merges.
- **mcp-r1:** #3199 merged and brought into this branch. #2575 (r1 ISS-001, the legacy Copilot agent code) was handed to us 2026-11-26: task 001 (8a92da8751) removes it, so the merge PR body must say "Closes #2575". r1 owns the ISS-010 files and the Decision wizard heading files; message r1 before editing them.
- **specialist-legal-agents-r1:**
  - Run record decided. One shared writer (`PlaybookRunRecordStore`) is agreed; their Phase 1 adds the profile-version and gate columns to it and may later need a "required" write mode.
  - Docs PR #3213 is checked and matches 005.
  - When #3213 merges, fold our CAPABILITY-INDEX row 35 into theirs and renumber ours from 36.

## Decided
- D-r1-gate.
- D-3268-user-focus (2026-11-26): the owner approved one prompt-builder edit (ADR-039 Path C); see notes/decisions.md.
- D-030-adr039 (2026-11-26): 030 passes the ADR-039 check as Path C; see notes/decisions.md.
- D-run-record-decided, which replaces D-run-record-hold.
- D-024-extract.
- Task 027 added.
- D-023-preview, D-023-names and the neutral empty-list text.
- Earlier owner decisions: see notes/decisions.md.

## Standing directives
- Never `git stash`. Never `python`/`python3` in Bash. Every Agent launch names a model.
- Don't edit other projects' worktrees; coordinate by message.
- Dev BFF deploys go through uac-r2 with the owner's go per SHA. Tenant and admin actions are the owner's.
- Commits: run `export PATH="/c/code_files/spaarke/node_modules/.bin:$PATH"` first; end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. `--no-verify` only on merge commits.
- `[blocked]` in TASK-INDEX means blocked-shipped; owner-gated work stays 🔄 `[wip]`.
- Wave agents don't edit `.claude/`, TASK-INDEX or current-task.md, and don't launch reviewers.
- New tools add their rows to the two tool-set pins:
  - `IsExactlyThePinnedTools` in McpHostContractTests;
  - `TheStaticSchemaTools` in McpCallerPathTests (strict host order).
