# Phase 1 close: notes for consolidation-r1 task 063

Draft 2026-12-12, sent with intake's single "Phase 1 closed" message. Binding conditions are already in consolidation's `notes/task-063-design.md` §9; this adds what 063c onwards must pin before moving code. Inventory: a read-only map of master (code and `tests/integration`, `tests/Spaarke.ArchTests`; `tests/unit` not swept). "Pinned" means a test asserts it, not a fresh test run.

## 1. Runner behaviours intake relies on that no test pins

063c adds a test for each of these BEFORE moving the code, and the test must pass unchanged after the move. Highest risk first:

1. **`RunIdFor` and `NameGuid` golden values** (`IntakeRunStore.cs:171`, `:181-190`). Nothing compares against a literal Guid. A changed name string or hash layout orphans every existing run and request. The Console door also calls `NameGuid`. (Already in §9 item 1; restated because nothing pins it today.)
2. **Marker key literals** `record`, `triage`, `approve` (`IntakeRunJobHandler.cs:690, 810, 850`) and `approve-continued` (`IntakeApprovalService.cs:115`). They are stored in live rows and gate resume. Only `return` and `intake-triage-staged` are pinned.
3. **A row that is not an intake run → Poisoned, no write** (`IntakeRunJobHandler.cs:143-148`; job type or request mismatch). This check protects the Office rows that share the table. An invalid payload → Poisoned (`:123-127`) is also unpinned at the handler.
4. **The hold write faults on the final delivery → Poisoned** (`IntakeRunJobHandler.cs:239-243`). If the core swallows this or returns Hold, a run is silently lost.
5. **`TryCreateRunAsync` / `CreateRunAsync` on a row of another request or job type** (`IntakeRunStore.cs:201-288`, `IntakeRunStarter.cs:180`). The core must never adopt or overwrite another run's row.
6. **Run state over the 20,000-character column throws** (`IntakeRunStore.cs:1512`). Tests check that state stays under the limit, not that it throws. The core must never truncate.
7. **Heartbeat: a fault other than claim loss is swallowed** (`IntakeRunJobHandler.cs:1064`). It must not cancel the step.
8. **Run row deleted → no-op Success** (`IntakeRunJobHandler.cs:137-141`). This must not become a retry loop.
9. **`ClaimOwner` format** `{jobId:N}.{nonce:N}` (`IntakeRunStore.cs:123`). Takeover compares the job-id prefix (`:1497`). The format is exercised only indirectly.

Already pinned, so keep these tests as they are (§9 item 6): duplicate delivery, resume without re-running AI, terminal state last, claim lost → Busy and `IntakeClaimLostException`, hold on the final delivery vs retry otherwise, #3688 claim retry, marker after send, the return marker before the door, the continuation, return and starter keys, the stop-fail order, engine dedupe, timeout vs late completion, an older run never taking the request, and the redrive marker.

## 2. `IntakeRunStore`: what moves and what stays

- **Generic, may move to the core:** `ClaimHeartbeat`, `ClaimOwner`, `NameGuid`, `ReadRunAsync`, `RecordRedriveAsync`, `TryClaimAsync`, `WriteRunAsync`, `RefreshClaimAsync`, `ReleaseClaimAsync`, `RecordExternalStepResultAsync`, `StopAwaitedStepAsync`, `FinishFencedFailAsync` (its triage hand-off stays an intake callback), `MarkContinuationEnqueuedAsync`, `IsTerminalStatus`, `IsClaimedByAnother`, `IntakeClaimLostException`.
- **Mixed:** `RunIdFor` (generic shape, but the name string `"intake-run"` stays intake's). In `CreateRunAsync` / `TryCreateRunAsync` the run row is generic, while the request reference and owner team stay intake's.
- **Intake-specific, stays:** the request and content reads (`ReadRequestAsync`, `IsRequestContentAsync`, `IsRequesterContentAsync`, `ListRequesterContentAsync`, `OpenRequestAsync`), `MakeCurrentRunAsync`, `RaiseNeedsTriageAsync`, `WriteRequestStageAsync`, `WriteInferredRequestTypeAsync`, `StatusEmailFailureKey`, the approval and triage writes (`ReadApprovalRequestAsync`, `ClaimRequestAsync`, `CompleteTriageAsync`, `RecordApprovalAsync`, `RecordRejectionAsync`), `ReadDocumentLocationAsync`, the admin read models (`ListRunsAsync`, `ReadRunAdminAsync`, `ListRequestRunsAsync`), and `IntakeRunOwnerRefusedException`.
- Intake's position: `IntakeRunStore` stays the intake-facing type and delegates its generic members to the core (§5 pure delegation). Nothing in the intake-specific list moves in 063.

## 3. Open intake defects that touch the runner or approval path

| Issue | Area | Bearing on 063 |
|---|---|---|
| #3340 | Second approval cycle on one request | Intake chooses its slot (§9 item 5). Not before 063d/g land. |
| #3341 | Approval claim column hardening | None on the core. |
| #3310 | Run row exposure vs its request | The generic run row keeps today's owner handling. |
| #3498 | Analysis routes refuse an analysis under a service request | None on the core. |
| #3450 | Intake-stage read coverage | None on the core. |
| #4155 / #4156 | Approval evidence narrowing / fill retry | Touch `SignalReadService` and `SignalWriter`, which 063d/g rebase over. |
| #4075 | Classify/Route threshold | None on the core. |
| #3858 | Edit-plan model language | None on the core. |
| #4192–#4195 | Front Door UX from the sitting | None on the core. |

## 4. Rebase points

063d and 063g rebase on #4120 (b5c06972fc) and #4162 (6d4215e498): `IntakeRunJobHandler.ApprovalEvidence` / `AwaitApprovalAsync`, `SignalReevaluationJob.IsContextPolicy`, `SignalWriter.FillEmptyEvidenceAsync`, and `SignalReadService` (Decide vs `waiting`, `ApplyWitnessRuleAsync`).
