# Current Task State — spaarkeai-mcp-bff-api-r2

> **Last Updated**: 2026-11-30 (task 032 in progress: parts a, b, d merged; c next)
> **Phase**: Phase 0 code complete except the 012 live check. Phase 1 code complete. Phase 2: 030, 031, 033–038 done; **032 in progress**.

## Quick Recovery
| Field | Value |
|---|---|
| **Active task** | **032** `spaarke_get_matter_summary`, FULL, opus (`tasks/032-matter-summary-tool.poml`, redesigned 2026-11-30). Design: `notes/032-design.md`. Owner: D-032-adr052 (full product path; ADR-052 row 1b, "Yes option A") and D-NFR05-oid. |
| **Done in 032** | **a**, the read half (`IInsightsAi.ReadRecordTopicAsCallerAsync`, `Services/Ai/Insights/RecordTopicReader.cs`, `GetMatterSummaryTool`, ledger partial, pins) merged at 43f0bcb4c4. **d**, the card + data (`parseRecordSummary` in Spaarke.UI.Components utils, MatterHeader 1.0.23 / RecordHeader 1.1.14 render the envelope, `scripts/dataverse/Set-MatterSummaryCapability.ps1` NOT run, seed retarget) merged at 960f0a1efc. **b**, the capability (`Services/Ai/Workflows/MatterSummaryWorkflow.cs` + Null peer, `CodedWorkflowContext.HostRecord` set by `SessionDispatchOrchestrator`) merged at c3dbf38905. Narrate prompt saved: `infra/dataverse/actions/sum-matter-narrate-v1.prompt.json` (for the script's `-NarrateSystemPromptFile`). Affected tests after a+d: 3,523 pass. |
| **Next (exact)** | (1) Commit the prompt file and this checkpoint; push. (2) Build and test the a+b+d merge (Mcp, MatterSummary, RecordTopic, Workflow, Coded, Dispatch filters + ArchTests). (3) Launch **032c** (implementer, opus, worktree): `IPlaybookRunAi.StartBindingRunAsCallerAsync` through the existing DetachedPlaybookRunner helper (ADR-052 row 1b; no new detached-context baseline); per-caller (binding, record) in-flight dedupe + `AlreadyRunning`; `PlaybookRunRecordStore` Kind=Coded regarding the matter; record-subject branch in `ReadResultsAsCallerAsync`; `get_playbook_run` falls back to the record store for coded runs; the tool's start branch replaces the `// 032c:` placeholder (`matter-summary.start-pending`). **The tool must flip readOnly→false and meet NFR-06** (an `idempotencyKey` argument, a `ModelCallableWrites` entry, a `McpAuthTests` pin; 032a found startup validation refuses otherwise). The detached context must give the workflow an HttpContext (documents are withheld and finance is unavailable without one). (4) Then two opus adversarial passes (security tag), fix F-class findings, and send uac-r2 the row 1b caller-path diff to review. (5) Update golden eval GU-060/061 (`tests/integration/contract/Eval/golden-utterances.json`; they still say SUM-CHAT@v1 and "summarize this document and save to the matter"). (6) Before any data change goes live, tell the owner: the Binding retarget makes Console "summarize this document and save to the matter" produce a whole-matter summary. |
| **032 review items to check** | 032a: `RecordTopicReader` duplicates the persister's registry resolution (F2?). 032b: finance is read app-only after `FinanceAuthorizationFilter` allows the caller (same as the 033 tool, Path A); event rows are not narrowed for external callers (MCP is internal-only; K?). 032d: the script skips the Binding retarget until the narrate prompt exists; the narrate tier defaults to Standard (owner to confirm); re-export the `scripts/seed-data/ai-content` rows after the owner runs the script. |
| **Dev BFF / probe** | Dev is **7efc3135dc** (probe on spike 9b920f6481 + master 769d882739), live 13:39Z 2026-11-30; rollback 5d7286a9bb. The next candidate **fe9df633b4** is on the new branch `spike/spe-file-probe-on-dev-next` (probe on 53b985ca11 = spike + master 94bf49ddc8). Sent to uac-r2; it waits for the owner's go there and code-reuse's start signal. For each new candidate: cherry-pick the latest probe commit in `C:\tmp\wtprobe` (now checked out on `-next`), check the two pinned tool-list files and master's new guards, build, run the Mcp filter + ArchTests, push, and send the SHA + range-diff. The owner keeps the probe on dev candidates. |
| **Uncommitted** | `infra/dataverse/actions/sum-matter-narrate-v1.prompt.json`, this file. |
| **Branch state** | Master merged through 37f1c49c71 at f043150ec9 (ADR-010 ceiling 175, route-ledger file count 158). Then 032 docs + a/d/b merges, head c3dbf38905 (pushed through 960f0a1efc). |
| **Side session** | [Fix the 4 failing nightly quality checks](local_75154080-cc48-465a-b6e5-ac4beb48c0d1): PR #3383 (#3246 fix) waits for the owner's merge. The Office gate / api-insights hang is a per-host leak under investigation. Another session owns PR #3376 (#1906, C:\wtqa). |

## Status (TASK-INDEX is authoritative)
- ✅ **Phase 0:** 001, 002, 003, 004, 005, 006, 007, 008, 009, 010, 011. 012: the registry PATCH is applied; the live check is still owed.
- ✅ **Phase 1 code:** 020, 021, 022, 023, 024, 025, 026, 027. 029 (deploy) waits on 019 and the owner's go.
- ✅ **Phase 2 done:** 030, 031, 033, 034, 035, 037, 038.
- ✅ 036. 🔄 032 in progress (see Quick Recovery). 040 waits on 039.

## Open owner questions
Answered: notes/decisions.md D-owner-answers-2026-11-26, D-NFR05-oid, D-032-adr052. Still open:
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
