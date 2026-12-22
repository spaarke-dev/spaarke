# Task Index: spaarke-ai-platform-consolidation-r1

> Created 2026-12-07 by `/project-pipeline` (task-create). Status lives here AND in each POML `<status>`: after any status write run `pwsh scripts/check-task-status-drift.ps1`.
> Status tokens: `[open]` not started · `[wip]` in progress · `[done]` complete · `[escalated]` · `[blocked]` shipped but blocked · `[cancelled]` · `[deferred]`. A POML `<status>blocked</status>` (waiting on a gate) stays `[open]` here.

## Tasks

| ID | Title | Phase | Status | Dependencies | Parallel |
|-----|-------|-------|--------|--------------|----------|
| 001 | Rebase PR #3213 and merge it with PR #3665 | 0b Docs pair | ✅ [done] | gate: owner approves #3665 | — (main session) |
| 010 | Console playbook picker runs via chat dispatch | 1 Defects | ✅ [done] | none | Group A |
| 011 | Send to Index indexes without re-profiling | 1 Defects | ✅ [done] | none | Group A |
| 012 | One writer for records-index documents | 1 Defects | ✅ [done] | none | Group A |
| 013 | Cancel a run as the caller from any instance | 1 Defects | ✅ [done] | none | Group A |
| 015 | Deployment, wiring and architecture docs match the code | 1 Defects | 🔲 [open] | 001 | — |
| 016 | Deploy Phase 1 to dev and verify | 1 Defects | 🔄 [wip] | 010, 011, 012, 013 | — (deploy, uac-r2) |
| 020 | Ratchet: no new node-engine caller | 2 Ratchets | ✅ [done] | none | Group A |
| 021 | Ratchet: MCP tools and Assistant handlers call facades only | 2 Ratchets | ✅ [done] | none | Group A |
| 022 | Guard: no third durable runtime in the BFF | 2 Ratchets | ✅ [done] | none | Group B |
| 025 | D7-2: intake's engine image takes engines only from src/accelerators | 2b D7 | ✅ [done] | none | Group B |
| 026 | D7-4: one review-rule list for skill text and server prompt | 2b D7 | 🔲 [open] | none (#3857 merged 2026-12-08) | — |
| 027 | D7-3: accelerator profile validates against the positions schema | 2b D7 | 🔲 [open] | gate: specialist positions schema merged | — |
| 030 | Every run kind writes a run row with its trigger source | 3 Run record | ✅ [done] | 013, 032; mcp-r2 agrees schema | — |
| 031 | Run-row read rule: admins, starter, document access | 3 Run record | ✅ [done] | 030 | — |
| 032 | No empty analysis row; delete dead AI code | 3 Run record | ✅ [done] | none | Group B |
| 033 | Delete AutoEnqueueAi and AutoIndexToRag | 3 Run record | ✅ [done] | none (stamp check first) | Group B |
| 034 | Deploy Phase 3 to dev; measure run-row load | 3 Run record | 🔲 [open] | 030, 031, 032, 033 | — (deploy, uac-r2) |
| 040 | Similar documents callable as the caller | 4 D6 | ✅ [done] | none | Group B |
| 041 | Party names on the files index | 4 D6 | ✅ [done] | none | Group B |
| 042 | Records index fills organizations and people | 4 D6 | ✅ [done] | 012 | Group C |
| 043 | Indexing failures retried; catch-up sweep job | 4 D6 | ✅ [done] | none | Group C |
| 044 | Deploy Phase 4; enable RecordSync and catch-up in dev | 4 D6 | 🔲 [open] | 040, 041, 042, 043 | — (deploy, uac-r2) |
| 050 | Converge document search on one component | 5 Pairs | ✅ [done] (#4148, 2026-12-11; FR-08 entry stays for SearchDocuments, see notes) | 021 | Group D (serial) |
| 051 | Converge record lookup on one component | 5 Pairs | 🚫 [cancelled] (2026-12-12, owner: different engines, not a duplicate; see decisions.md#task-051) | 021, 050 | Group D (serial) |
| 052 | Converge briefing on one component | 5 Pairs | 🚫 [cancelled] (2026-12-12, owner: portfolio metrics vs activity digest, not a duplicate; see decisions.md#task-052) | 021, 051 | Group D (serial) |
| 053 | Deploy Phase 5 to dev and verify parity | 5 Pairs | ✅ [done] (2026-12-13; 050 live in candidates 80/81; see notes/053-phase5-dev-verification.md) | 050, 051, 052 | — (deploy, uac-r2) |
| 054 | Console Assistant: search results open in a workspace tab (#4237) | 5 Pairs | ✅ [done] (2026-12-13; deploy pending owner go) | 050 | — (main session) |
| 055 | Chat tool catalog: seed rows agree with handler code (#4234, #4235) | 5 Pairs | ✅ [done] (2026-12-15; dev data change and deploy pending owner go) | none | — (main session) |
| 060 | ADR-052 amendment: two durable hosts and the routing rule | 6 Durable | ✅ [done] | none | — (main session) |
| 061 | Host-neutral durable-workflow contract and run arguments | 6 Durable | ✅ [done] | 013; tell mcp-r2 first | — |
| 062 | "On behalf of" column on the run row | 6 Durable | ✅ [done] | 031, 061; mcp-r2 agrees name | — |
| 063 | Extract intake's runner core behind the contract | 6 Durable | 🔲 [open] | 001, 060, 061, 062; gate: intake-r1 Phase 1 closed, #3857 merged, intake-r1 agrees | — |
| 064 | Scheduled playbook runs on the BFF runner | 6 Durable | 🔲 [open] | 063 | — |
| 065 | Move pre-fill off the node engine | 6 Durable | ✅ [done] (#4146, 2026-12-11; WorkspacePrefillAi entry stays for the AI summary) | 020 | Group E |
| 066 | Remove the profile engine fallback; reconcile seed sets | 6 Durable | ✅ [done] | 020, 032 | Group E |
| 067 | Measure the BFF runner's volume cap on dev | 6 Durable | 🔲 [open] | 063, 068 | — (deploy, main session for ADR edit) |
| 068 | Deploy Phase 6 to dev and verify | 6 Durable | 🔲 [open] | 063, 064, 065, 066 | — (deploy, uac-r2) |
| 070 | Coordination map and notice log refresh | Ongoing | 🔲 [open] | none | Group B |
| 090 | Project Wrap-up | Wrap-up | 🔲 [open] | all tasks | — |

Totals: 38 tasks (0b: 1 · Phase 1: 6 · Phase 2: 3 · Phase 2b: 3 · Phase 3: 5 · Phase 4: 5 · Phase 5: 4 · Phase 6: 9 · Ongoing: 1 · Wrap-up: 1). Task 014 was dropped: #3615 already shipped the failure category (FR-05 done).

## Parallel Execution Plan

At most 4 sub-agents run at once in this environment; larger waves run in batches of 4.

Phase 0b / main session (any time, owner-gated):
  001 — touches .claude/, main-session-only; gate: owner approves PR #3665 — goal-eligible: NO (1-task wave; merge needs owner go)
  060 — touches .claude/, main-session-only; before or with 063 — goal-eligible: NO (1-task wave; ADR wording)

Phase 1:
  Wave 1 (parallel, 4 agents): 010, 011, 012, 013 — goal-eligible: NO (013 needs design judgment on shared cancel state across instances; mixed frontend and BFF)
  Wave 2 (sequential): 015 — prereq: 001 — goal-eligible: NO (1-task wave)
  Wave 3 (sequential): 016 — prereq: Wave 1; owner go per SHA via uac-r2 — goal-eligible: NO (deploy)

Phase 2 / 2b (can run alongside Phase 1):
  Wave 4 (parallel, 3 agents): 020, 021, 025 — ArchTests guards; prereq: none — goal-eligible: YES (end state: ArchTests pass with must-fire and must-not-fire controls; build exits 0)
  Startable: 026 (PR #3857 merged 2026-12-08). Gated: 027 (after the specialist positions schema merges) — goal-eligible: NO (gated, content-owner agreement)

Phase 3 / 4 and guard 022:
  Wave 5 (parallel, 4 agents): 022, 032, 033, 041 — goal-eligible: NO (032 deletes code with an escalation boundary; 033 needs the stamp check)
  Wave 6 (parallel, 2 agents): 040, 070 — goal-eligible: NO (040 is an authorization change; 2-task wave)
  Wave 7 (sequential): 030 → 031 — prereq: 013 and 032 (030 also edits `AppOnlyAnalysisService.cs`); mcp-r2 agrees the schema — goal-eligible: NO (auth, schema)
  Wave 8 (parallel, 2 agents): 042, 043 — prereq: 012 for 042 — goal-eligible: NO (2-task wave)
  Wave 9 (sequential): 034, then 044 — owner go per SHA via uac-r2 — goal-eligible: NO (deploy)

Phase 5:
  Wave 10 (sequential): 050 → 051 → 052 → 053 — prereq: 021 — goal-eligible: NO (parity judgment; shared DI registration; deploy)

Phase 6:
  Wave 11 (parallel, 2 agents): 065, 066 — prereq: 020 (and 032 for 066) — goal-eligible: NO (2-task wave; parity tests)
  Wave 12 (sequential): 061 → 062 → 063 → 064 → 068 → 067 — prereqs as listed; intake-r1 and mcp-r2 agreements — goal-eligible: NO (contract design, cross-project agreement, deploy)

Wrap-up:
  090 — after every other task is closed — goal-eligible: NO (1-task wave)

## Parallel Execution Groups

Tasks in the same group can run simultaneously once prerequisites are met.

| Group | Tasks | Prerequisite | Files Touched | Safe to Parallelize |
|-------|-------|--------------|---------------|---------------------|
| A | 010, 011, 012, 013, 020, 021 | none | SpaarkeAi picker hook; document actions + index enqueue; RecordSync/DataverseIndexSync; playbook run cancel; ArchTests (separate files) | ✅ Yes |
| B | 022, 025, 032, 033, 040, 041, 070 | none | ArchTests (separate files); AppOnlyAnalysisService + finance DI; EmailProcessingOptions; visualization filter; files index; coordination map | ✅ Yes |
| C | 042, 043 | 012 for 042 | RecordSyncJob; RagIndexingJobHandler + new sweep job | ✅ Yes |
| D | 050, 051, 052 | 021 | Assistant handler DI registration shared | ❌ No — run in order |
| E | 065, 066 | 020 (066 also 032) | WorkspacePrefillAi; AppOnlyAnalysisService engine branch + seed sets | ✅ Yes |

**How to execute a group:** confirm all prerequisites are complete → invoke the Agent tool with one task-execute sub-agent per task in ONE message (at most 4) → wait for all to finish before the next batch.

## Coordination gates (from CLAUDE.md §4)

- mcp-r2 is told before 030, 061 and 062 merge, and agrees the `sprk_playbookrun` column changes.
- intake-r1 agrees 025, 026 and 063 before they merge; 026 and 063 start after PR #3857 merges.
- Specialist and intake-r1 are told when 030 (FR-14) merges.
- Deploy tasks (016, 034, 044, 053, 067, 068) go through uac-r2 with the owner's go per SHA.
- 066 changes seed sets that customer provisioning embeds: customer-provisioning-orchestration-r1 agrees first.
- 064 checks open PR #1507 first: it deletes `PlaybookSchedulerJob.cs` (see `notes/pipeline-findings.md`).
