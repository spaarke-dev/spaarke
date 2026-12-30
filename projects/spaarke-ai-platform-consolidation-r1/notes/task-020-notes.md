# Task 020: Ratchet, no new node-engine caller

Guard: `tests/Spaarke.ArchTests/NodeEngineCallerRatchetTests.cs` (blocking tier). Scan: `IlCallScan.MethodReferences` over every type of the `Sprk.Bff.Api` assembly; a call counts when the target is named `ExecuteAsync` or `ExecuteAppOnlyAsync` and is declared on `IPlaybookOrchestrationService` or a type implementing it. Callers are keyed by outermost type.

## Census (step 1, 2026-12-08)

Grep for `.ExecuteAsync(` / `.ExecuteAppOnlyAsync(` plus the IL scan (the guard's own scan found exactly these eight outermost types, matching the baseline):

| Caller type | Site today | Design §4 |
|---|---|---|
| `Api.Ai.PlaybookRunEndpoints` | `:199` | `:197` (drift) |
| `Api.Ai.AnalysisEndpoints` | `:604` | `:604` |
| `Services.Ai.AnalysisOrchestrationService` | `:274` | `:274` |
| `Services.Ai.PublicContracts.WorkspacePrefillAi` | `:40` | `:40` |
| `Services.Ai.Insights.InsightsOrchestrator` | `:474`, `:698` | `:474`, `:698` |
| `Services.Ai.PlaybookSchedulerJob` | `:523` | `:523` |
| `Services.Ai.PlaybookRuns.DetachedPlaybookRunner` | `:1068` | `:980` (drift; the task brief said `:989`) |
| `Services.Ai.AppOnlyAnalysisService` | `:921` | `:921` |

Differences from design §4: line drift only. No caller outside the list, so the escalation trigger did not fire. Not callers: `DetachedPlaybookRunner:645` and `SessionDispatchOrchestrator:419` call `ICodedWorkflow.ExecuteAsync`; `InsightsPlaybookExecutionCache` only mentions the engine in comments (it takes a factory delegate); the many other `ExecuteAsync` hits are Results, Redis, Polly, Dataverse and node executors.

## Baseline (8 entries, each with a reason naming what removes it)

065 removes `WorkspacePrefillAi`; 066 removes `AppOnlyAnalysisService`; 064 removes `PlaybookSchedulerJob`; r2 (node-engine retirement, #3663) removes `PlaybookRunEndpoints`, `AnalysisEndpoints`, `AnalysisOrchestrationService`, `InsightsOrchestrator`, `DetachedPlaybookRunner`.

Choices beyond the stated contract (one-line justifications):
- The "baseline equals design §4" check is `Count <= 8`, not `== 8`, so 064/065/066 can delete their entry without editing a second place; the stale-entry rule already fails on a wrong entry.
- Engine types: `PlaybookOrchestrationService`, `NullPlaybookOrchestrationService` and the `Services.Ai.Nodes.` namespace (task brief).

## Seeding proof (step 4)

Removed the `PlaybookSchedulerJob` entry and ran the guard: it failed with `NEW CALLER: Sprk.Bff.Api.Services.Ai.PlaybookSchedulerJob calls ... Call sites: ...<ProcessPlaybookForAllUsersAsync>b__0>d.MoveNext -> IPlaybookOrchestrationService.ExecuteAppOnlyAsync` (and the entry-count check). Entry restored; guard green.

## Controls

Must-fire: `ExecuteAsync` caller, `ExecuteAppOnlyAsync` caller, async-iterator and lambda shapes, a call on the concrete `PlaybookOrchestrationService`, and the real scan reaching every baseline caller. Negative: stale entry, short reason. Must-not-fire: `GetRunStatusAsync`, `CancelAsync`, `ValidateAsync`, `GetRunHistoryAsync`, `GetRunDetailAsync`, an unrelated `ExecuteAsync`, the engine's own types and a lookalike name.

## Known limit

K1: a call chosen at run time by reflection or a late binder is not a method reference and is not seen.

## Coordination notice (step 5) — NOT SENT

Project CLAUDE.md §4 requires mcp-r2 and intake-r1 to be told the guard exists before merge. This task ran as a sub-session with no way to message peers (peer messages are not owner approval, and a notice is an outbound message). No notice or replies are recorded. The main session must send the notice and log replies for 070 before this branch merges. Content to send: guard name and path, the eight-entry baseline, that a new `ExecuteAsync` / `ExecuteAppOnlyAsync` caller on `IPlaybookOrchestrationService` fails Tier 2 ArchTests, and that nothing on an open peer branch is known to add one.

## Deviations

- Notes file is `task-020-notes.md` (the POML output says `020-node-engine-callers.md`); per the dispatching session.
- POML status, TASK-INDEX step 7 and the POML step "update TASK-INDEX" left to the main session.

rework: none task 020
