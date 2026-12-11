# bff-performance-r1 — task index

> Spec: [../spec.md](../spec.md) · Plan: [../plan.md](../plan.md) · Timebox: 3 weeks of execution from the first task.
> Status tokens: `[open]` 🔲 · `[wip]` 🔄 · `[done]` ✅ · `[escalated]` ⚠️ · `[blocked]` 🟡 · `[cancelled]` 🚫 · `[deferred]` ⏸️

| ID | Title | Phase | Status | Dependencies | Parallel | Tier / effort |
|----|-------|-------|--------|--------------|----------|---------------|
| 001 | Measure the dev baseline after candidate 66 | 0 | ✅ [done] | none | Group A | sonnet / high |
| 002 | Generalise DecisionCommitCallProfile into a route call profile | 0 | ✅ [done] | none | Group A | sonnet / high |
| 003 | Per-route call-count budget tests with ratchet baseline | 0 | ✅ [done] | 002 | Group B | sonnet / high |
| 004 | Emit create and send step timings as metrics | 0 | ✅ [done] | 010 | Group D | sonnet / high |
| 005 | Spike: Document Intelligence Retry-After | 0 | ✅ [done] | none | Group A | sonnet / high |
| 010 | Widen RecordOwnerLookupCache to the send and its job run | 1 | ✅ [done] | 003, 021 | Group C | opus / high |
| 011 | Route chat tool metadata reads through CallerMetadataReadMemo | 1 | ✅ [done] | none | Group A | opus / high |
| 012 | Hold one Document Intelligence client; poll loop only if the spike says so | 1 | ✅ [done] | 005 | Group B | sonnet / high |
| 020 | Post-send job parity for interactive sends | 2 | ✅ [done] | none | Group A | opus / high |
| 021 | Defer the post-send tail for interactive sends | 2 | ✅ [done] | 020 | Group B | opus / high |
| 030 | Attach endpoint enqueues app-only indexing; failure bell | 3 | ✅ [done] | none | Group A | opus / high |
| 031 | Create wizards (and Document Upload wizard) stop calling index-file | 3 | ✅ [done] | 030 | Group B | sonnet / high |
| 032 | Order-preserving concurrent file chains in EntityCreationService | 3 | ✅ [done] | 031 | Group C | opus / high |
| 033 | Overlap steps in every Create wizard Finish sequence | 3 | ✅ [done] | 032 | Group D | opus / high |
| 034 | Back off the by-regarding poll and pause it under a modal | 3 | ✅ [done] | 021 | Group C | sonnet / high |
| 040 | Deploy to dev through the uac-r2 gate | 4 | ✅ [done] | 003, 004, 010, 011, 012, 021, 030, 031, 033, 034 | serial | sonnet / high |
| 022 | Bind the post-send archive pin to the sent drive item (see #4044) | 2 | ✅ [done] | 020, 021 | serial | sonnet / xhigh |
| 023 | Refuse an unapproved sender before downloading the send's attachments | 2 | 🔲 [open] | 022 | serial | sonnet / high |
| 035 | Poll the Conversation Panel through the backed-off hook | 4 | ✅ [done] | 034 | serial | sonnet / high |
| 041 | Re-measure on dev and apply the stop rules | 4 | ✅ [done] | 040 | serial | sonnet / high |
| 090 | Project wrap-up | 5 | 🔲 [open] | 041 | serial | sonnet / high |

**First task ready:** 001 (and the rest of Wave 1). 001 is gated on candidate 66 being live on dev; if it is not yet, start with 002, 005, 011, 020, 030.

## Critical path

020 → 021 → 010 → 004 → 040 → 041 → 090 (send path). The client path 030 → 031 → 032 → 033 runs alongside it and also feeds 040.

## High-risk items

- **020 / 021** — the send path every channel uses; parity with the inline tail; no token in the job (ADR-052).
- **032 / 033** — concurrent document create/attach under one parent (uac-r2 review); result order for the Analysis wizard.
- **010** — owner/team resolution cache scope (uac-r2 review).
- **030** — failure visibility of queued indexing; redelivery-safe bell.

## Parallel Execution Plan

- **Wave 1** (parallel, 6 agents): 001, 002, 005, 011, 020, 030 — goal-eligible: NO (mixes measurement on dev, a spike and send-path/job judgement; no single machine-checkable end state)
- **Wave 2** (parallel, 4 agents): 003, 012, 021, 031 — prereq: 002, 005, 020, 030 — goal-eligible: NO (021 is high-risk send-path work needing judgement)
- **Wave 3** (parallel, 3 agents): 010, 032, 034 — prereq: 003, 021, 031 — goal-eligible: NO (010 and 032 need uac-r2 review)
- **Wave 4** (parallel, 2 agents): 004, 033 — prereq: 010, 032 — goal-eligible: NO (2-task wave; 033 needs uac-r2 review)
- **Wave 5** (sequential): 040 — goal-eligible: NO (deploy)
- **Wave 6** (sequential): 041 — goal-eligible: NO (measurement on dev, owner-run Finish)
- **Wave 7** (sequential): 090 — goal-eligible: NO (single task)

## Parallel Execution Groups

Tasks in the same group can run simultaneously once prerequisites are met.

| Group | Tasks | Prerequisite | Files Touched | Safe to Parallelize |
|-------|-------|--------------|---------------|---------------------|
| A | 001, 002, 005, 011, 020, 030 | none | notes; tests/integration Signals; notes/spikes; Services/Ai/Handlers; CommunicationPostSendJobHandler; DataverseDocumentsEndpoints + RagIndexingJobHandler + NotificationKind + Spaarke.Notifications types + PostUploadIndexingEnqueuer | ✅ Yes |
| B | 003, 012, 021, 031 | 002, 005, 020, 030 | tests/integration/data-mutation/RouteBudgets; TextExtractorService; CommunicationService + SendCommunicationRequest; EntityCreationService + wizard callers | ✅ Yes |
| C | 010, 032, 034 | 003, 021, 031 | RecordOwnershipResolver + CommunicationService + PostSend handler + budget json; EntityCreationService; useRegardingPoll + messaging spec | ✅ Yes |
| D | 004, 033 | 010, 032 | RecordCreationService + CommunicationService + PostSend handler + Telemetry; wizard Finish sequences + AI.Widgets | ✅ Yes |

**Hot files (serialised by dependency, never in one wave):** `CommunicationService.cs` 021 → 010 → 004; `CommunicationPostSendJobHandler.cs` 020 → 010 → 004; `EntityCreationService.ts` 031 → 032 (→ 033 reads it); `tests/integration/data-mutation/RouteBudgets/route-call-budgets.json` (the ratchet baseline, created by 003): 030 (attach gains one queued job), 021 (send: fewer Dataverse calls, one more Service Bus job) and 010 each lower or adjust it as a reviewed edit, one at a time.

**How to execute a group:** confirm all prerequisites are complete → invoke the Agent tool with one task-execute subagent per task in ONE message (model = the task's `<model-tier>`) → wait for all to finish → verify the build (`dotnet build src/server/api/Sprk.Bff.Api/`; `npm run build` in `@spaarke/ui-components`) before the next group.
