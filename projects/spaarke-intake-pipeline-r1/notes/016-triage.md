# Task 016 notes: manual triage on the Decide lane (FR-10)

> 2026-11-28. Rigor FULL. Built to the owner decisions of 2026-11-28 (they replace the POML's `CreateTaskAsync` design) and the ontology-r1 guidance relayed the same day.

## What runs where

| Step | Where | What it writes |
|---|---|---|
| Run is triaged (not an agreement, no harness, below the threshold, unreadable or invalid content) | `IntakeRunJobHandler.TriageAsync` | the `triage` marker (once: a retry finds it and rewrites nothing), the request stage Needs triage (100000002), ONE `IntakeNeedsTriage` evaluation trigger (key `signal-eval-intake-needs-triage-{request}-{run}`, Decide lane only), then the terminal Completed write LAST. Never Failed. No AI call after the classification, no harness step, no Action, no door return, no job. |
| Trigger not queued | same | `EnqueueAsync` answered false: `IntakeTriageTriggerNotQueuedException`, a retryable failure (`intake.triage_trigger_not_queued`). The final delivery holds the run (In Progress, Poisoned, attention text names the code); a re-drive resumes at the triage step. The run is never Completed without its trigger. |
| Work Item | the existing evaluate-plan-write path, nightly pass as backstop | ONE Decide-lane Signal per request (`POL-INTAKE-TRIAGE`, an Existence rule on `sprk_intakestage = 100000002`), the request its own core record, owned by the resolver's team. A re-sent trigger raises no second Signal (dedupe key). |
| Claim | the existing claim route (`IntakeApprovalService.ClaimAsync`) | now also accepts a request in Needs triage. Same checks; no run read and no harness switch (a triage has neither output nor harness). |
| Complete | plan action `complete-triage` on the decision commit route → `CompleteTriageExecutor` → `IntakeApprovalService.CompleteTriageAsync` | the same checks as `approve-intake` (including the caller's existing claim) plus the stage Needs triage, then ONE write of the stage to In review (100000001) at the row version read (412 → WrongState, nothing written), then ONE `IntakeNeedsTriage` trigger keyed by the Signal id. A trigger not queued is Done with a warning (`intake_triage_reevaluation_not_queued`): the stage has moved, the nightly pass closes the item. |
| Closure | re-evaluation | the Signal (Acknowledged, linked to the review's record) is no longer a hit: closed ConditionCleared. A later Needs triage on the same request raises episode n+1. |

`complete-triage` is `ResolvesSignal = false` (precedents: D-119 inquiry, Do-lane reminder). The commit records the review as non-resolving (Signal Acknowledged + linked record, outcome `InquirySent`); no new resolution kind. One predicate, `DecisionActionCatalog.IsIntakeDecisionPlan` (approve, reject, complete-triage), replaces `IsIntakeApprovalPlan`: one call site in `DecisionPlanService` (no dismissal reasons offered) and the commit validation (dismissal and Also resolve refused, both directions).

The triage confidence threshold is `IntakePipelineOptions.TriageConfidenceThreshold` (default 0.85, bounded 0.5 to 1.0; out of range or NaN uses the default).

## Deviations

1. **No `CreateTaskAsync`, no direct Signal write** (owner decision 1): the Work Item is the evaluation's.
2. **Seed, not run.** `POL-INTAKE-TRIAGE` is added to `config/intake-approval.policies.json` (fixed ids, created disabled) and the `intake-approval-policies` lint kind accepts `complete-triage`. Written, not run (owner's go needed).
3. **No harness switch on triage claim/complete.** A triage has no harness, so ADR-032's per-harness switch has nothing to gate; nothing leaves Spaarke on this path.
4. **Closure link.** Guidance point 2 says the ConditionCleared record "replaces the review's link". On the Decide lane the re-evaluation's close is record-free (`RecordConditionClearedAsync` runs for the Do lane only), so the Signal keeps the review's link. No shared Signals code was changed; pinned in `SignalReevaluationJobTests.IntakeTriage`. ontology-r1 to confirm.
5. **WorkType null** (as 017): the item shows under Other until task 019. The DecisionWizard empty-dismissal gap carried into 019 now also covers the triage plan.

## Known limits (K-class)

- **Trigger before the commit's Signal write.** The executor's trigger can be evaluated before the commit route marks the Signal Acknowledged; the commit then reports the Signal closed during the review and it stays ConditionCleared without the record link. The outcome (closed, not Acted) is the same.
- **Commit retry after the stage write landed** answers WrongState (the stage is no longer Needs triage); the review is replayed by its id, so a re-sent identical review is not affected.
- The 017 known limits apply unchanged to the triage claim and completion.

## Open items found (not fixed here, out of scope)

- ~~The engine-fail path raises no trigger.~~ Fixed, see "Follow-up fixes".
- ~~017's `AwaitApprovalAsync` ignores a false from `EnqueueAsync`.~~ Fixed, see "Follow-up fixes".
- The claimer is not cleared when triage completes, so a later Needs triage on the same request is held by the earlier claimer (same family as #3340 item 2).

## Follow-up fixes (task 016 follow-up)

Both open items above are fixed. Every path into Needs triage or Awaiting approval now treats a false from `SignalEvaluationTrigger.EnqueueAsync` as a retryable failure.

1. **Engine-fail path raises the triage trigger.** `IntakeRunStore.RaiseNeedsTriageAsync` is the one place that writes the Needs triage stage and sends the `IntakeNeedsTriage` trigger (same kind, same key `signal-eval-intake-needs-triage-{request}-{run}`). The orchestrator's `TriageAsync` and the store's fenced fail (`FailHeldRunAsync`, reached from `StopAwaitedStepAsync` and `FinishFencedFailAsync`) both call it, so the logic is not copied. Order for a fail: fence (run held), stage, trigger, terminal Failed LAST. A trigger not queued returns the new `IntakeExternalWriteResult.TriggerNotQueued`; the completion handler answers a retry, the run stays held (not Failed) under the fence, and the redelivery of the completion finishes the fail through the existing `FinishFencedFailAsync` branch. After the final delivery (dead-lettered) the run stays held for an administrator; a replay of the completion finishes it. The reason code is the existing engine code (`intake.engine_input_invalid`, already on the run); no new triage reason. `IntakeRunStore` now takes the (singleton) `SignalEvaluationTrigger`.
2. **`AwaitApprovalAsync` honours the false.** Order: stage, trigger (false throws `IntakeApprovalTriggerNotQueuedException`, code `intake.approval_trigger_not_queued`), then ONE write that adds the `approve` marker (once, same key) and releases the claim. A failed enqueue is retried; the final delivery holds the run (In Progress, Poisoned, attention text names the code) with no marker; a re-drive resumes at the approval slot and completes it. The marker now follows the trigger, so a run whose Work Item was never raised is never marked as waiting.

Tests (fail before, pass after): `IntakeApprovalStepTests` (not queued is retryable; final delivery holds and a re-drive completes it), and in `IntakeEngineDispatchSeamTests` the three `Stop_AFail...` trigger cases (trigger raised before the terminal write; not queued leaves the run held and the redelivery finishes it; a finished fail whose trigger is not queued stays held). The queued and redelivery cases in `IntakeApprovalStepTests` guard unchanged behaviour. Known limit: a held engine-fail run's attention text is the engine's ("the engine could not read the draft"); the trigger code is in the log.

## For review

- ontology-r1: the new trigger kind, the catalog entry and executor (`ResolvesSignal = false`), the generalised predicate, deviation 4, and the first K-class limit.
- uac-r2: the claim route now accepting Needs triage, and the complete-triage checks (the same as approve, no harness switch).
