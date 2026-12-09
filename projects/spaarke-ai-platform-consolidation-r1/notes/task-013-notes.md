# Task 013 notes: cancel a run as its starter, from any instance (FR-04, #3658)

## What changed

- `IPlaybookRunAi` gains `CancelAsCallerAsync(HttpContext http, Guid runId, CancellationToken)` returning `PlaybookRunCancelResult?` (`Cancelled`, `Run`), and the reason code `PlaybookRunReasonCodes.Cancelled = "playbook.run-cancelled"`. A `null` result means not-found: an unknown id, or another caller's run (ADR-008).
- `DetachedPlaybookRunner.CancelAsCallerAsync` decides ownership with `ReadAsCallerAsync`'s existing rule:
  1. this instance's run table, matched on `StartedByOid`;
  2. else the engine's status read, which reads the durable row only for its starter (`GetOwnedRunAsync`);
  3. else `GetOwnedCodedRunAsync`.

  The result depends on what that read finds:
  - A run that is not Running answers `Cancelled=false` with its phase. Nothing is written.
  - A Running run gets a shared stop: `ITenantCache` key `tenant:{tid}:playbook-run-cancel:{runId}:v1`, value `"1"`, TTL `PlaybookRunLimits.StaleRunningAfter`.
  - If there is no cache or no tenant to record the stop in, it throws `playbook_run_cancel_unavailable`. The route turns that into a 500, so the caller never sees a false success.
- `PlaybookRunRecordStore` hosts two static helpers:
  - `RequestCancelAsync` writes the stop.
  - `IsCancelRequestedAsync` reads it. The read is bounded at 2 s and never throws: a fault is logged as `playbook_run_cancel_check_failed` with the run id and error type only, and the run carries on.
- `PlaybookOrchestrationService.ExecuteNodeBasedModeAsync` reads the stop:
  - **Before each batch.** The batch in flight finishes, and no further node starts.
  - **At the final check.** A stop that arrived during the last batch ends the run `RunCancelled`, not `RunCompleted`. That batch's result is dropped: no Completed means no Deliver Output, and `NodeRunAnalysisSave` skips cancelled runs.
  - The read happens only for `StartedBy == Person` runs that have an `HttpContext`.
  - The run token is never cancelled, so an AI call in flight finishes.
  - `PersistRunAsync` writes the row as Cancelled.
- `DetachedPlaybookRunner` changes:
  - Row 1a: an engine `RunCancelled` that the runner's own token did not cause is relabelled with reason `playbook.run-cancelled`. `FailureCategory` stays null, because a caller's cancel is not a failure.
  - Row 1b (Binding): the stop is read after the coded workflow returns and before the router save. On a stop, the run ends `Cancelled` with `playbook.run-cancelled`, nothing is saved, and the record is written as Cancelled with that error code.
- `POST /api/ai/playbooks/runs/{runId}/cancel` now calls the facade:
  - `null` returns 404 ProblemDetails, as before.
  - `Cancelled=false` returns 200 with the run's phase.
  - `Cancelled=true` returns 200 "Cancellation requested".
- The route ledger text for the cancel route (`RouteAuthorizationGuardTests.Ledger.cs`) now describes the facade owner check. The basis is unchanged: `CallerScopedOnly`.

## Deviations and decisions

1. **The stop is read in the engine's step loop, not in `DetachedPlaybookRunner`'s.** The POML's ADR-052 line says "in DetachedPlaybookRunner's existing step loop". The runner only consumes the engine's event stream. It could stop a run only by cancelling the run token or by abandoning the stream:
   - The token reaches `executor.ExecuteAsync`, so cancelling it would abort the AI call in flight. FR-04 says that call finishes and its result is dropped.
   - Abandoning the stream would race the engine's next batch.

   Reading the stop in the engine's existing batch loop meets FR-04 exactly. No loop, timer, poller or background work was added (ADR-052 holds).
2. **Shared state is `ITenantCache` (Redis), not the `sprk_playbookrun` row.** ADR-009 allows either. Using the row would mean polling Dataverse between steps, and the starter's write on instance B could race instance A's final Completed write. The row still ends Cancelled, through the engine's own persist. There is no new column, choice value, store, package or table. One cache key per cancelled run expires with the stale-run window.
3. **The route no longer calls `IPlaybookOrchestrationService.CancelAsync`.** That method's run map is per request scope (the service is Scoped), so a cancel request never held a run started by another request. `CancelAsync` itself is kept unchanged; its unit tests still use it.
4. **REST streaming runs are cancellable too.** These are runs started by the in-request `ExecutePlaybook` route. The engine reads the stop for every person run that has a caller context. Ownership for these runs comes from the durable row (`GetOwnedRunAsync`).
5. **Known limits:**
   - Legacy-mode (no-node) playbooks do not read the stop.
   - A run that finishes between the owner read (which answered Running) and its own next check ends normally. Its stop key expires unread.
   - App-only (System) runs are never cancellable this way. That is by design: the cancel checks the starter first.
   - **A run whose principal has no `tid`** (follow-up, mcp-r2 review). The run reads its stop under its own principal's tenant.
     - When this instance holds the run, `DetachedRun.TenantId` records that tenant in memory; the start itself is unchanged. If the run has no tenant, or a different one from the caller's, `CancelAsCallerAsync` now throws `playbook_run_cancel_unavailable` (the route returns 500, "could not cancel") instead of answering `Cancelled=true`.
     - When another instance holds the run, the cancel reads the durable status, which has no tenant, so the run's tenant cannot be known at cancel time. That cancel still answers `Cancelled=true`, but the run completes. This is pinned by a test as a known limit.
     - I could not show that every token carries `tid`. The default workforce scheme is `AddMicrosoftIdentityWebApi` (`AuthorizationModule.cs:60`), and its CIAM guard explicitly handles a tid-less token (`AuthorizationModule.cs:238`, `:257-262`). Binding starts do refuse a caller with no tenant (`DetachedPlaybookRunner.cs:553-554`), so Binding runs are not exposed.
     - Closing the remote case would need the run's tenant in shared state: a start-time write or a row column. Both are outside 013's scope.
6. **Reason code value.** `GetPlaybookRunTool`'s existing free-form `reasonCode` field can now carry `playbook.run-cancelled`. The MCP output shape is unchanged. This is an FYI for mcp-r2 in the shared-change notice, not an MCP contract change.
7. **Extra files touched, all required by the new interface member or the changed route:**
   - the test doubles `MatterSummaryWorld.ScriptedRuns` (throws `NotSupportedException`) and `PlaybookRunToolsContractTests.LinkThrows` (delegates);
   - `AiPreStreamErrorProblemDetailsTests.CancelRun_UnknownRun_Is404Problem`, which now supplies a facade mock;
   - the route ledger text.
8. **Each between-steps read costs one Redis GET per batch for person runs.** It is bounded at 2 s, and a fault reads as "not cancelled".

## Escalation and coordination

- No escalation trigger fired. There is no new `sprk_playbookrun` column or choice value (the existing Cancelled status is used), and no MCP tool's arguments or outputs changed.
- **The `IPlaybookRunAi` change is shared with mcp-r2, so a shared-change notice is needed before the PR.** It should cover the new member `CancelAsCallerAsync`, the new record `PlaybookRunCancelResult`, the new reason-code value, and the fact that every implementer and test double must add the member. This task did not send the notice.

## Tests

- `DetachedPlaybookRunnerTests`:
  - Cross-instance cancel: instance A runs the job, a second `DetachedPlaybookRunner` cancels it. The step in flight finishes, the token stays uncancelled, step Three never starts, and the run ends Cancelled with `playbook.run-cancelled` and no FailureCategory.
  - A non-starter gets null on both instances; nothing is written and the run completes.
  - A Completed, Failed or Cancelled run answers `Cancelled=false` with nothing written.
  - An unknown id, an empty id, or a caller with no oid gives null.
  - The cap slot is freed after the cancel.
  - With no cache, the cancel throws `playbook_run_cancel_unavailable`.
  - Follow-up for mcp-r2:
    - A run started through the real `spaarke_run_playbook` tool is cancelled through `CancelAsCallerAsync` from a different HttpContext and principal instance for the same oid and tid. It stops before step Three and ends with `playbook.run-cancelled`.
    - A tid-less run held locally gives a fault: no stop is written and the run completes.
    - A tid-less run held remotely is pinned as the known limit.
- `DetachedBindingRunTests`: a cross-instance cancel of a Binding run. The non-starter gets null. The result is dropped with no patch, the record's last write is Cancelled with `playbook.run-cancelled`, and a second cancel answers `Cancelled=false`.
- `PlaybookRunPersistenceTests` (the real engine and the real record store): a stop arriving during node 1 or node 2 gives 1 or 2 executor calls. The token is never cancelled, the run ends `RunCancelled` with no `RunCompleted`, and both the status and the row are Cancelled. A stop recorded for another run id does not stop this one.
- `PlaybookRunCancelRouteTests` (new class in `PlaybookRunEndpointsTests.cs`; the real route, the real facade and test auth):
  - the starter gets 200 `cancelled:true` and the stop is recorded;
  - a non-starter gets 404 and nothing is recorded;
  - a Completed or Failed run gets 200 `cancelled:false` with its state.
- Beyond the stated contract, one line each:
  - The no-cache test proves a cancel never reports success when it cannot be recorded.
  - The "stop for another run" test proves the key is per run id.
  - The no-oid case covers the facade's existing null path.

## Verification

- BFF and test project build: 0 warnings, 0 errors.
- The filtered run (all touched test classes plus `Issue3615`, `PlaybookOrchestrationServiceTests`, the MCP playbook tool contract and auth tests, and the MatterSummary tests): 389 passed, 0 failed.
- Follow-up commit: the filtered set has 392 passed, 0 failed (3 new tests).
- `tests/Spaarke.ArchTests`: 3093 passed, 0 failed. The first run caught that a Permanent ledger reason must cite a handler file:line; the cancel entry now cites `DetachedPlaybookRunner.cs` and `PlaybookRunRecordStore.cs`.
- Live verification was not run. It needs a deploy, which is task 016.
- Publish size: no new package or project reference, so the delta is about 0, well within the 60 MB cap.
