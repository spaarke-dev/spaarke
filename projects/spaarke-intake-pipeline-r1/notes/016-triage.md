# Task 016 notes: manual triage on the Decide lane (FR-10)

> 2026-11-28. Rigor FULL. Built to the owner decisions of 2026-11-28 (they replace the POML's `CreateTaskAsync` design) and the ontology-r1 guidance relayed the same day.

## What runs where

| Step | Where | What it writes |
|---|---|---|
| Run is triaged (not an agreement, no harness, below the threshold, unreadable or invalid content) | `IntakeRunJobHandler.TriageAsync` | the `triage` marker (once: a retry finds it and rewrites nothing), the request stage Needs triage (100000002), ONE `IntakeNeedsTriage` evaluation trigger (key `signal-eval-intake-needs-triage-{request}-{run}`, Decide lane only), then the terminal Completed write LAST. Never Failed. No AI call after the classification, no harness step, no Action, no door return, no job. |
| Trigger not queued | same | `EnqueueAsync` answered false: `IntakeTriageTriggerNotQueuedException`, a retryable failure (`intake.triage_trigger_not_queued`). The final delivery holds the run (In Progress, Poisoned, attention text names the code); a re-drive resumes at the triage step. The run is never Completed without its trigger. |
| Work Item | the existing evaluate-plan-write path, nightly pass as backstop | ONE Decide-lane Signal per request (`POL-INTAKE-TRIAGE`, an Existence rule on `sprk_intakestage = 100000002`), the request its own core record, owned by the resolver's team. A re-sent trigger raises no second Signal (dedupe key). |
| Claim | the existing claim route (`IntakeApprovalService.ClaimAsync`) | now also accepts a request in Needs triage. Same checks; no run read and no harness switch (a triage has neither output nor harness). |
| Complete | plan action `complete-triage` on the decision commit route → `CompleteTriageExecutor` → `IntakeApprovalService.CompleteTriageAsync` | the same checks as `approve-intake` (including the caller's existing claim) plus the stage Needs triage, then ONE transaction: the stage to In review (100000001) and the `triage-completed` marker (the review and the caller) on the request's current run, both at the row versions read (412 → WrongState, nothing written). The executor sends no trigger (review fix 2). |
| Re-evaluation | `DecisionCommitFollowUps.AfterRecordedAsync` (after step 6), or `AfterFailedCommitAsync` when the stage write landed | ONE `IntakeNeedsTriage` trigger for the request (key `signal-eval-intake-needs-triage-{request}-{request}`). A trigger not queued is a commit warning (`intake_triage_reevaluation_not_queued`): the stage has moved, the nightly pass closes the item. |
| Closure | re-evaluation | the Signal (Acknowledged, linked to the review's record) is no longer a hit: closed ConditionCleared. A later Needs triage on the same request raises episode n+1. |

`complete-triage` is `ResolvesSignal = false` (precedents: D-119 inquiry, Do-lane reminder). The commit records the review as non-resolving (Signal Acknowledged + linked record, outcome `InquirySent`); no new resolution kind. One predicate, `DecisionActionCatalog.IsIntakeDecisionPlan` (approve, reject, complete-triage), replaces `IsIntakeApprovalPlan`: one call site in `DecisionPlanService` (no dismissal reasons offered) and the commit validation (dismissal and Also resolve refused, both directions).

The triage confidence threshold is `IntakePipelineOptions.TriageConfidenceThreshold` (default 0.85, bounded 0.5 to 1.0; out of range or NaN uses the default).

## Deviations

1. **No `CreateTaskAsync`, no direct Signal write** (owner decision 1): the Work Item is the evaluation's.
2. **Seed, not run.** `POL-INTAKE-TRIAGE` is added to `config/intake-approval.policies.json` (fixed ids, created disabled) and the `intake-approval-policies` lint kind accepts `complete-triage`. Written, not run (owner's go needed).
3. **No harness switch on triage claim/complete.** A triage has no harness, so ADR-032's per-harness switch has nothing to gate; nothing leaves Spaarke on this path.
4. **Closure link.** Guidance point 2 says the ConditionCleared record "replaces the review's link". On the Decide lane the re-evaluation's close is record-free (`RecordConditionClearedAsync` runs for the Do lane only), so the Signal keeps the review's link. No shared Signals code was changed; pinned in `SignalReevaluationJobTests.IntakeTriage`. Confirmed by ontology-r1 (2026-11-28) as intended, not a gap: D-145b (task 153) puts ConditionCleared closure records on the Do lane only; Decide-lane non-resolving items (the budget inquiry, the reminder) already close by re-evaluation without one, and the person's decision is on the review's own Decision Record.
5. **WorkType null** (as 017): the item shows under Other until task 019. The DecisionWizard empty-dismissal gap carried into 019 now also covers the triage plan.

## Known limits (K-class)

The two limits first written here were wrong and are replaced (see "Review fixes"): "trigger before the commit's Signal write" was a real ordering defect (fixed by fix 2), and "a commit retry after the stage write landed is replayed by its id" was false, because a Failed step is not stored as a replayable outcome (fixed by fix 1).

- **Double fault.** The stage write lands, times out, AND the re-read that would show it landed also fails: the step is Failed (PossiblyWritten names the request) and the commit is not resumable. A new review is refused 422 (the request is In review); the item stays open, with no record, until the nightly pass closes it ConditionCleared (the failure-path follow-up only fires on a Written ref, the budget-revision precedent). Pinned in `IntakeTriageServiceTests` (the retry of the same review id is let through and writes nothing).
- **A record failure after the follow-up ran.** If the Decision Record write fails, the failure-path follow-up already closed the item ConditionCleared; a resumed commit then reports `closed_during_review` for it (the budget-revision precedent). The triage itself stands.
- **Crash between the stage write and the `triage-staged` marker.** No marker, so the next pass writes the stage again. Usually the same value, but the nightly pass can raise the item inside that window; if someone completes the triage before the re-drive, the re-drive puts the request back in Needs triage and a second item is raised (re-check 2026-11-28; needs a crash between two sequential writes plus a completion before the re-drive).
- **Same-review retry after the request moved on.** The let-through for a retry of a landed completion needs the stage to still be In review; if the request has since moved on (e.g. to Awaiting approval) and the record write had failed, the retry answers WrongState. The triage itself stands.
- **Scoped re-check** of `7c42d229d9` (sonnet, 2026-11-28): no F-class findings.
- **Follow-up trigger key.** The follow-up sees the landed write, not the Signal, so its source is the request id (`...-{request}-{request}`), not the run id or the Signal id. Same kind, same family; the evaluation dedupes by its own key.
- The 017 known limits apply unchanged to the triage claim and completion.
- **Work Item owner vs claim check** (as 017). The item's owner comes from the ownership resolver (the request's business-unit default team); the claim and completion check the request's own owning team. When they differ, someone can see the item and still be refused (403 at preflight, nothing written): fails closed. ontology-r1 (2026-11-28): keep the claim check as the authority and do not special-case the Signal owner (the resolver is uac-r2's, D-129/D-191). If it proves common in practice, file it as a deferred issue and copy uac-r2.
- **Peer reviews.** ontology-r1 OK on the Signals parts and uac-r2 OK on the access parts, both 2026-11-28 at `7c42d229d9`.

## Open items found (not fixed here, out of scope)

- ~~The engine-fail path raises no trigger.~~ Fixed, see "Follow-up fixes".
- ~~017's `AwaitApprovalAsync` ignores a false from `EnqueueAsync`.~~ Fixed, see "Follow-up fixes".
- The claimer is not cleared when triage completes, so a later Needs triage on the same request is held by the earlier claimer (same family as #3340 item 2).

## Follow-up fixes (task 016 follow-up)

Both open items above are fixed. Every path into Needs triage or Awaiting approval now treats a false from `SignalEvaluationTrigger.EnqueueAsync` as a retryable failure.

1. **Engine-fail path raises the triage trigger.** `IntakeRunStore.RaiseNeedsTriageAsync` is the one place that writes the Needs triage stage and sends the `IntakeNeedsTriage` trigger (same kind, same key `signal-eval-intake-needs-triage-{request}-{run}`). The orchestrator's `TriageAsync` and the store's fenced fail (`FailHeldRunAsync`, reached from `StopAwaitedStepAsync` and `FinishFencedFailAsync`) both call it, so the logic is not copied. Order for a fail: fence (run held), stage, trigger, terminal Failed LAST. A trigger not queued returns the new `IntakeExternalWriteResult.TriggerNotQueued`; the completion handler answers a retry, the run stays held (not Failed) under the fence, and the redelivery of the completion finishes the fail through the existing `FinishFencedFailAsync` branch. After the final delivery (dead-lettered) the run stays held for an administrator; a replay of the completion finishes it. The reason code is the existing engine code (`intake.engine_input_invalid`, already on the run); no new triage reason. `IntakeRunStore` now takes the (singleton) `SignalEvaluationTrigger`.
2. **`AwaitApprovalAsync` honours the false.** Order: stage, trigger (false throws `IntakeApprovalTriggerNotQueuedException`, code `intake.approval_trigger_not_queued`), then ONE write that adds the `approve` marker (once, same key) and releases the claim. A failed enqueue is retried; the final delivery holds the run (In Progress, Poisoned, attention text names the code) with no marker; a re-drive resumes at the approval slot and completes it. The marker now follows the trigger, so a run whose Work Item was never raised is never marked as waiting.

Tests (fail before, pass after): `IntakeApprovalStepTests` (not queued is retryable; final delivery holds and a re-drive completes it), and in `IntakeEngineDispatchSeamTests` the three `Stop_AFail...` trigger cases (trigger raised before the terminal write; not queued leaves the run held and the redelivery finishes it; a finished fail whose trigger is not queued stays held). The queued and redelivery cases in `IntakeApprovalStepTests` guard unchanged behaviour. Known limit: a held engine-fail run's attention text is the engine's ("the engine could not read the draft"); the trigger code is in the log.

## Review fixes (task 016 review)

1. **A completion that timed out after it landed is recorded.** The stage write and a `triage-completed` marker (`intake-triage-review:{review}:{caller contact}`) go on the request's current run in ONE transaction, the approve write's shape. After a write fault the executor reads the request and run again; In review, claimed by the caller, current run, marker equal to this review's key means the write landed and the step is Done, so the commit records it. A retry of the SAME review id whose write landed passes preflight (as approve's `ApprovedOn` rule) and writes nothing. A new review, or another person naming the same review id, is still refused cleanly at preflight (InvalidState / NotAuthorized). The review id reaches the executor as `DecisionActionRequest.ReviewId` (new optional field, default empty). Tests: `IntakeTriageServiceTests` (write lands then times out → Done; re-read fails too → PossiblyWritten, same-review retry Done with no write; new review or other person refused; In review for another reason is not this review's completion) and the route test `Task016_TheRealExecutor_AStageWriteThatLandsAndThenTimesOut_IsRecorded_Linked_AndTriggeredOnce` (recorded, linked, one trigger; the same review again writes and sends nothing).
2. **The trigger follows the commit's Signal write.** The executor only writes. `DecisionCommitFollowUps` queues the `IntakeNeedsTriage` re-evaluation for each landed `complete-triage` request write, after step 6 (`AfterRecordedAsync`) and on the failure path when the stage write landed (`AfterFailedCommitAsync`), as it does for revise-budget. No new commit semantics. The not-queued warning moved there (`DecisionCommitFollowUps.IntakeTriageNotQueuedWarning`, same text). Tests: `DecisionCommitFollowUpsTests` (four cases, one must-not-fire) and, with the real executor, `Task016_TheRealExecutor_TheReEvaluationIsQueuedAfterTheSignalIsLinked_...` (the trigger saw the item already linked; closed ConditionCleared; no `closed_during_review`) and `..._ARecordThatFailsAfterTheStageWriteLanded_StillQueuesTheReEvaluation_FromTheFailurePath`.
3. **A re-drive never undoes a completed triage.** `RaiseNeedsTriageAsync` (the triage step and the engine-fail path) records `triage-staged` on the run after the stage write and skips the stage write when it is present; the trigger is still re-sent with the same key. Tests: `IntakeTriageStepTests.ARedriveAfterTheTriageWasCompleted_...` (held run, triage completed, re-drive: stage stays In review, no request write, the same key), `RaiseNeedsTriage_ASecondPassOfTheSameRun_..._TheEngineFailPathToo`, a must-not-fire (a run that never staged it writes the stage and the marker); the engine-fail write-order seam test now expects the marker write before the terminal one.
4. **Neutral WrongState text on the claim route**: "The request is not waiting for approval or triage." (`IntakeApprovalEndpoints.WrongStateDetail`). Contract tests assert it for an approval and for a triage request.
5. **`TriageConfidenceThreshold` comment corrected.** A number outside 0.5..1.0 or NaN uses the default; a value that is not a number makes the options binding throw when `CurrentValue` is read. There is no validation path, so the comment only; the key and a `_comment` are added to `appsettings.template.json`.

The ArchTest `ExternalDocumentNarrowingGuardTests` listed `IntakeRunStore::CompleteTriageAsync` as a generic-update writer; it now writes through the conditional transaction (as approve and reject do), so the stale entry is removed.

**Fail-before proofs** (each by mutating the fixed source, running the named tests, then restoring the file with `Copy-Item` and `LastWriteTime = Get-Date` before the rebuild):

| Mutation | Tests that failed (then passed after restore) |
|---|---|
| Fix 1: in-attempt re-read off, same-review let-through off | 3: `CompleteTriageExecutor_AWriteThatLandsAndThenTimesOut_...`, `..._ALandedWriteWhoseReReadAlsoFails_..._ARetryOfTheSameReview_...`, `Task016_TheRealExecutor_AStageWriteThatLandsAndThenTimesOut_...` |
| Fix 2: the follow-up's triage enqueue skipped | 7: the three `DecisionCommitFollowUpsTests` triage cases and the four `Task016_...` route tests that expect a trigger or its warning |
| Fix 3 (seeding proof of the `triage-staged` marker): the marker check off | 2: `ARedriveAfterTheTriageWasCompleted_...`, `RaiseNeedsTriage_ASecondPassOfTheSameRun_...` |
| Fix 4: the old WrongState text | 2: both claim-route contract tests |
| Seeding proof (brief item 6): `TriageAsync` ignores a false from `RaiseNeedsTriageAsync` (the `EnqueueAsync` answer) | 1: `ATriggerThatWasNotQueued_IsARetryableFailure_AndTheRunIsNotCompleted` |

## For review

- ontology-r1: the new trigger kind, the catalog entry and executor (`ResolvesSignal = false`), the generalised predicate, deviation 4. Review fixes touching shared Signals code: `DecisionActionRequest.ReviewId` (optional, default empty), `DecisionCommitService.Request` passing the review id, the triage follow-up in `DecisionCommitFollowUps`, `IntakeApprovalExecutorBase` (Done when the service is done; the executor-level warning constant removed).
- uac-r2: the claim route now accepting Needs triage, and the complete-triage checks (the same as approve, no harness switch).
