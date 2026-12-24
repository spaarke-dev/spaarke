# Current Task State: spaarke-ai-platform-consolidation-r1

> **Last Updated**: 2026-12-23
> **Worktree**: `C:\code_files\spaarke-wt-spaarke-ai-platform-consolidation-r1` · **Branch**: `work/spaarke-ai-platform-consolidation-r1` (tracks origin) · **Board**: Issue #3667 under Epic #421

## Quick Recovery

| Field | Value |
|---|---|
| **Task** | 063 (shared runner). 063a, b, f and the 063c pin tests (PR #4547, master 9c6bcbcb3b) are merged. 063c code is next and is blocked only on intake's "Phase 1 closed" (three dev checks). #4546 is fixed on master (f690c9aac5, PR #4550): `HoldUnsentRunAsync` takes the door's `isSameSubmission`; `IsThisRequestsRun` holds the identity test. Keep both, plus the renamed pin test (…_IsUnavailableAndWritesAndSendsNothing) and the new concurrent-submit test in FrontDoorIntakeTests, unchanged through the move. Pin-test worktree `C:\code_files\spaarke\.claude\worktrees\agent-a671c574dc41e0f8a` can be removed with Remove-WorktreeSafe.ps1. |
| **Status** | Owner's go of 2026-12-23 to finish 063. Architecture text approved by the owner 2026-12-23 (text only) and merged (PR #4560, master dce8147170): platform model §0 and §6.1, surfaces doc, ADR-039 host line, `projects/spaarke-durable-workflow-host-r1/design.md` (its own project, owner 2026-12-23), `notes/patent-prior-art-integration.md`. Filed #4544 (Bing API retired). |
| **Next action** | (1) Done 2026-12-23: first Durable Task workflow is bulk document review (owner); project registered (#4582); trial plan in `projects/spaarke-durable-workflow-host-r1/notes/spike-plan.md`. Step A approved ("Yes proceed") and done: all checks passed, verdict go for Step B once its conditions hold (`step-a-results.md` §6). Code on `trial/durable-host-step-a` (`b86778d3a5`, worktree `C:\code_files\spaarke-wt-durable-host-trial`), never merged. The contract change to make after the 063c move is in its §3; (2) Done 2026-12-23: pin tests merged, intake told; (3) 063c code waits for intake's "Phase 1 closed": fresh Front Door NDA as the external test contact with email updates on; requester view of RQST-0025; Console "Let Spaarke classify" with the non-NDA document; intake's records 008 and 018. 063g rebases over #4534. (4) Done 2026-12-23: specialist-legal-agents, mcp-r2, mcp-r3, ip-module-r1 and uac-r2 told of the merge. (5) Register row C3, register-only PR. Peer answers 2026-12-23: rules-engine-r1 gives up the Durable Task host, no need for it; specialist-legal-agents sees no known conflict with one agent, wants routing retested. |
| **Also open** | Next edit of the platform model §0 (tools row): note the exception reported by mcp-r2 on 2026-12-23, `spaarke_send_email` may take up to 5 minutes in one call with no run number (r2 decision D-040-3). Owner decisions: #4233 (chat messages over 2,000 characters); should a search tab take focus from Compose. contracts-r2 PR #4397 is merged (master 35ec5014ab, 2026-12-23), so 063l no longer waits on it; 063l still follows 063c in the runner order. specialist-legal-agents updates its own docs that state one agent per practice area (D-A12); the plugin rename to "Spaarke" waits for the next plugin version (owner decision and upload), after the routing retests. PR #4566 (mcp-r3): pre-fill part AGREED at 34eea58922. Leftover folder C:\tmp\wt-c3-v140 (partial worktree removal) and local branch docs/register-c3-v140-live. To file: tab widgetData restored without a fresh access check. Filed 2026-12-23: #4528 (PromptShield time-out), #4529 (read query 400). Other open tasks: 015, 026, 027, 034, 044, 063-068, 070, 090 (gated, see TASK-INDEX). |

## Session notes (2026-12-12)

- Tasks 051 and 052 closed without a change on the owner's decisions (`notes/decisions.md#task-051`, `#task-052`). Of the three #3664 pairs, only document search (050) was a duplicate.
- Results produced after 08:52 local before the crash fix do not count.

## Standing directives

See the project `CLAUDE.md` §2–§6 (binding rules, owner directives, coordination, environment, gotchas).
