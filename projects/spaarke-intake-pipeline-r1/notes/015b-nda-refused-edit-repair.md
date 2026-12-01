# Task 015b notes: refused-edit repair (FR-09f "B backup") and the refused list on the approval item

> 2026-12-01. Rigor FULL. Built in four parts on top of task 015a (owner rule 2026-11-26 "Both: A, with B as backup"; decisions.md row "Task 015b design"). This note covers the whole task; the part notes (`015b-1-engine.md`, `015b-2-facade.md`, `015b-3a-step-model.md`, `015b-3b-fixtures.md`, `015b-4-approval-item.md`) hold each part's detail and evidence. No document text appears here.

## What runs where

| Part | Where | What |
|---|---|---|
| 015b-1 engine | `src/accelerators/core/engines/ooxml_redline.py`, `check_outputs.py`, `src/server/services/Sprk.Intake.EngineJob` | Opt-in `--comment-refused` (skip mode only): a by-hand comment on the paragraph of each refused edit, in the INTERNAL redline only; comment-only `notes` plan key (exact `para` match); report gains `notes_total` / `notes_refused`. The intake engine job always passes the flag. Default accelerator behaviour unchanged. |
| 015b-2 facade | `IAgreementAi.ReplanRefusedEditsAsync` (+ `AgreementAi`, `NullAgreementAi`), catalogued Action `agreement-edit-replan` | ONE model call rewrites every refused edit; each rewrite passes the same exact-match pre-check against the kept plan; result = merged plan + replacements + still-refused. |
| 015b-3a step model | `IntakeRunContracts`, `IntakeEngineContract`, completion/timeout handlers, `IntakeRunStore` | A step named `operation.suffix` runs that operation under the operation's highest attempt + 1 (`redline.repair` → `redline/2`). |
| 015b-3b fixtures | `tests/fixtures/intake/nda-harness/*/` sub-folders | Engine outputs for the first pass with a note, the repair pass placed, and still refused (synthetic corpus). |
| 015b-3c harness (this part) | `Services/Intake/Harnesses/Nda/NdaIntakeHarness.cs`, `IntakeRefusedEditsView.cs`, `IntakeHarnessContracts.cs` | The two new steps, the notes, the final state. Below. |
| 015b-4 approval item | `DecisionCapability`, `IntakeWorkItemClaimHandler`, `IntakeApprovalService`, `IntakeRefusedEditsView`, DecisionWizard `FoundStep` | The intake approval plan carries `refusedEdits` (count, shown, index/code/topic) read through `IntakeRefusedEditsView`. |

## The NDA harness after 015b (step model change)

Steps: `target, segment, edit-plan, redline, repair-plan, redline.repair, outputs`, then Persist (unchanged order otherwise). `repair-plan` and `redline.repair` are Build-stage steps.

| Step | Behaviour |
|---|---|
| `edit-plan` | As 015a, plus the blob (still content-addressed, hash recorded) carries `Notes` (one per pre-check refusal whose kept `para` is a key of `clauses.json`'s closed `para_key` list; text = the edit's own comment, else a fixed line; topic when pinned) and `PrecheckContent` (index, para, edit JSON). `PlanJson` stays notes-free; `notes` is added only to the bytes staged for the engine (`EnginePlanJson`; with no notes the plan is sent byte-identical to 015a). |
| `redline` | Sends plan + notes. |
| `repair-plan` | Reads the first-pass refused report (checked against plan edits AND notes). Refused list in ONE index space: engine refusals keep their plan index (content via `AgreementEditContent.FromPlanEdit`), the j-th pre-check refusal is N1 + j (content from the blob). None → token `none` (no AI call). Otherwise ONE `ReplanRefusedEditsAsync` (kept plan = first plan minus engine-refused edits). Result: no replacement → `no_rewrite`; non-retryable → `repair_skipped:{code}`; else a content-addressed `repair-plan-{sha}.json` blob: merged plan, notes for every still-refused edit whose para is in the closed list (pre-check and engine refusals alike), still-refused (index, code, topic), replaced indexes. Stored once; a stored step never runs again, so a resume or redelivery makes no second AI call. A transient AI fault (`completion_failed`) throws and retries like any step, EXCEPT on the final delivery (`IntakeHarnessRequest.IsFinalDelivery`, set by `IntakeRunJobHandler` from `JobContract.IsFinalDelivery`), where it records `repair_skipped:completion_failed`; an answer that does not meet its contract (`output_invalid`) records `repair_skipped:output_invalid` at once (one rewrite per run, never asked again). Fix round 2026-12-01 (finding 2). |
| `redline.repair` | Token → Completed (`nda-repair-not-needed`, reference = the token), nothing dispatched (the attempt reserved for it is never sent). Blob → hash-verified read, ONE dispatch of `redline` with merged plan + notes on the ORIGINAL draft (the BFF-recorded source, `OpenDraftAsync`; the dispatcher stages `source.docx` once per run), under the attempt the orchestrator reserved. Its completion is recorded by the 3a rules (untrusted input, attempt-bound). **Fix round:** a REPAIR step (`IntakeEngineOperations.IsRepairStep`: a step named `operation.suffix`) never holds or fails the run: every outcome of its dispatch except a passed check (failed check, `plan_does_not_fit`, `contract_error`, `input_invalid`, an unknown or missing check outcome, and the hard timeout) is stored as result kind `engine-repair-skipped` with the closed token `repair_skipped:{check_failed\|plan_does_not_fit\|contract_error\|input_invalid\|timeout}` by the completion handler (or the timeout handler, which now also continues the run) and the run continues. The first-pass `redline` step is unchanged. |
| `outputs` | Reads ONE final state (`ReadFinalStateAsync`): the repair pass's outputs and plan when it ran (`redline.repair` = `engine-redline-passed`), else the first pass's (the repair step's token must equal the repair-plan token, or the step is a stored `engine-repair-skipped` with a closed token). Check report, refused report (edits + notes of THAT plan), three .docx, then the 015a checks unchanged. **Fix round:** when the repair pass's outputs do not hold up as untrusted input (check report not a pass, refused report not the engine's for that plan, a file missing), they are never accepted and the run is not held: the first pass's outputs are checked in their place and the stored `outputs` reference is the first pass's prefix, which `ReadFinalStateAsync` reads as "first pass final" (`repair` = `repair_skipped:output_invalid`) for Persist too. |
| Persist | Reads the same final state; the stored `outputs` reference must be the final pass's prefix. Run list and clause table: final-plan edits keep their index (engine refusals of the final pass, source `engine`); edits outside the final plan (pre-check refusals, refused edits with no accepted rewrite) are numbered Nf + i in rewrite-index order (source `precheck`). Clause table gains `repair` (`repair_pass` or the token). |

`IntakeRefusedEditsView` sorts by index and shows a repeated index once (the index is now unambiguous).

015a hardening kept intact: outputs Restricted in the create; target and plan bound to BFF-written run state; both plan blobs content-addressed with the hash verified on every read (a token is a closed set, never a path); provenance checks unchanged; deterministic ids unchanged; no .docx is opened or edited by the BFF (ADR-049 Path C); no fuzzy search anywhere (notes and comments use the engine's exact `para` match).

## Fix round (adversarial review, 2026-12-01)

Four findings, each with a test that fails without the fix (evidence below).

| # | Finding | Fix |
|---|---|---|
| 1 | A refused edit that carried a summary row leaves a gap in the merged repair plan's `summary.n` (the kept plan keeps its numbers, rewrites number upward); the engine's summary table needs 1..N in plan order (`summary_table.py` `collect_rows`, exit 3, `plan_does_not_fit`), so the repair pass failed and held the run. | `AgreementEditPlanAssembler.AssembleReplan` renumbers `summary.n` 1..k in plan order at its end (`PlanBuilder.RenumberSummaries`; only edits that carry a summary). New synthetic fixture case `nda-02-summarised` (+ `/repair`) through `generate_fixtures.py`: the engine refuses summarised edit 2; the repair plan is the facade's renumbered plan. |
| 2 | A persistent AI fault in `repair-plan` held the run: `CompletionFailed` and `OutputInvalid` were rethrown, the step retried to the delivery limit, then held. | `OutputInvalid` records `repair_skipped:output_invalid` (one AI call). `CompletionFailed` retries as before except on the final delivery, where it records `repair_skipped:completion_failed`. `IntakeHarnessRequest.IsFinalDelivery` is new (set from `JobContract.IsFinalDelivery`, the same predicate the orchestrator's `Exhausted` hold uses); no other step reads it. |
| 3 | A failed output check, an engine timeout, `plan_does_not_fit` or another non-success outcome on `redline.repair` held the run. | Described in the step table: the repair step records a skip, the first pass is final, the run goes on to `outputs`. Files: `IntakeEngineContract.cs` (`IsRepairStep`, `RepairSkipped`, `IntakeEngineRepairSkips`), `IntakeEngineCompletionJobHandler` (skip branch; a redelivery after the record finishes the continuation), `IntakeEngineTimeoutJobHandler` (now takes `JobSubmissionService`; records the skip and continues), `IntakeRunStore.RecordExternalStepResultAsync` (`acceptUnrecordedExecution`, as the timeout's hold already had), `NdaIntakeHarness` (`ReadFinalStateAsync`, `VerifyOutputsAsync`). |
| 4 | The contract baseline `plan.200.intake-approval.refused-edits.json` listed indexes 19 then 4, count 30, shown 2: not what `IntakeRefusedEditsView` can produce (sorted by index, cap 25). | The scripted handler's value is built through `IntakeRefusedEditsView.From` over a realistic stored state (30 edits, 25 stored, engine refusals then edits numbered after the plan) and the baseline was re-recorded deliberately (`SPAARKE_GOLDEN_RECORD=1`): count 30, shown 25, ascending index, topic omitted where none. |

Not changed: the first-pass `redline` step (a failed check or plan that does not fit still holds); a dispatch-time fault of the repair step (storage or queue throws, retried as any step); `repair-plan` holds on its own integrity checks (`PlanIntegrity`, `HarnessContract`), which are BFF bugs, not refused edits.

### Evidence (fix round)

Mutations applied in place, suite run, file restored and its SHA-256 compared with the saved copy:

| Mutation | Result |
|---|---|
| `builder.RenumberSummaries()` not called | 2 fail: the facade test (`Replan_RemovingAnEngineRefusedEditWithASummaryRow_...`) and the seam test (`Nda02_AnEngineRefusedEditWithASummaryRow_ThatIsRewritten_...`: staged repair plan has 1,3,4..14) |
| the two new AI catches never match | 2 fail (`ARewriteFaultOnEveryDelivery_...`, the `output` row of `ARewriteAnswerARetryCannotChangeSkipsTheRepair`) |
| completion handler skip branch off (a failed repair held as before) | 9 fail (5 rows of `RepairCompletion_ThatIsNotAPassedCheck_...`, 4 rows of `ARepairPassThatDoesNotEndInAPassedCheck_...`) |
| timeout handler skip branch off | 4 fail (3 `RepairTimeout_*`, `ARepairPassThatTimesOut_...`) |
| outputs-step fallback off | 2 fail (`ARepairPassWhoseOutputsDoNotHoldUp_...`, both rows) |
| old baseline file against the view-built value | 1 fails (`Plan_200_IntakeApproval_WithEditsLeftByHand_ShowsTheExactCount...`) |

Engine proof for F1 (one-off run of the engine CLIs on the `nda-02-summarised/repair` plan): with the merged plan's numbers as the kept plan keeps them (1, 3..14) `summary_table.py` exits 3 with "summary rows must be numbered 1..13 in plan order; got [1, 3, 4, ...]"; renumbered (1..13) it exits 0 and `check_outputs` passes (generator output: first pass 18/19 applied, edit 2 `not_found`; repair pass 19/19).

Counts: `Sprk.Bff.Api.Tests --filter "FullyQualifiedName~Intake|FullyQualifiedName~AgreementAi|FullyQualifiedName~Signals"`: 6,784 passed, 0 failed, 10 skipped (was 6,765: +19). Engine suite 103 pass; EngineJob suite 46 pass (1 skipped); `Spaarke.ArchTests --filter "FullyQualifiedName~Intake|FullyQualifiedName~Signal"`: 35 pass (the full suite runs at merge). Build of the BFF and the test project: 0 warnings, 0 errors. `dotnet format whitespace --verify-no-changes` clean on the changed C# files.

Rework history: 015b-1 engine, 015b-2 facade, 015b-3a/3b/3c, 015b-4 merged; adversarial review of the task found a summary numbering gap (1), a persistent AI fault in repair-plan (2), the repair-failure hold (3) and a stale contract baseline (4); this round (branch `agent/015b-refused-repair`) fixed them.

## Deviations

From the POML:
1. "Exactly one AI rewrite per refused edit" is one facade call covering all refused edits (decision item 6). A transient fault (no answer) retries the call; an answer is recorded and never asked again.
2. A pre-check refusal is marked in the document from the FIRST pass (comment-only note), so first-pass outputs are complete when no repair pass runs (decision item 4).
3. `para_not_found` / `para_not_unique`, or a refused edit whose topic was not pinned (no content kept): manual row only, no comment (decision item 5).

From `notes/015b-3c-design.md` (adopted design; confirmed except):
1. Token set extended: besides the kill switch (`repair_skipped:disabled`), `binding_missing` and `plan_invalid`, the harness records `repair_skipped:request_invalid` (the facade's pre-model `ArgumentException`, a harness bug a retry cannot change) and `repair_skipped:result_invalid` (the facade's answer does not have its contract's shape: every refused index answered once, merged plan = kept + one per rewrite). Both keep the first-pass outputs so refused edits never hold the run.
2. Clause table: the existing `precheckRefused` member now lists every edit outside the final plan (numbered Nf + i), including an engine refusal with no accepted rewrite; `IntakeRefusedEdit.Sources.Precheck` is documented as "not in the final plan". A `repair` member was added. Schema id unchanged (`/1`, never deployed).
3. Steps are Build-stage (after `redline`).

## Placement Justification (BFF; `.claude/constraints/bff-extensions.md`)

- **Placement:** the work stays in the BFF's existing intake orchestrator (ADR-004 job, ADR-052 placement already decided by task 013/014); the engine pass stays in the existing engine container job. No new background worker, endpoint, DI registration, package, Dataverse column or file surface.
- **AI:** only through the `IAgreementAi` PublicContracts facade (ADR-013), a catalogued Action (ADR-039), app-only.
- **Section 11:** *Existing* - 015a harness, the facade's rewrite method (015b-2), the 3a step model, the engine's opt-in comment flag (015b-1). *Extension* - two steps and a final-state reader in the existing harness class; no new service. *Cost of doing nothing* - an imperfectly anchored edit gets no second attempt and no marker in the attorney's redline, and the item's list would mix two index spaces.
- **Publish size:** not measured in this part (no package, no new file in the BFF project; one existing class grew). The PR must state the delta against a fresh master build (015a measured 41.96 MB → 41.97 MB).
- **Complexity:** `NdaIntakeHarness.cs` is ~1,700 lines, cohesive (one harness, its steps and its stored-state records); not split.

## Tests (3c) and fails-before evidence

New/changed in `tests/integration/seam/Intake/NdaIntakeHarnessSeamTests.cs` (real orchestrator, dispatcher, staging, completion handler; the engine played by the 3b fixtures), `tests/unit/domain/Intake/IntakeRefusedEditsViewTests.cs`, `tests/integration/auth/Intake/IntakeWorkItemRefusedEditsTests.cs` (numbering updated to one index space).

| POML criterion | Test(s) |
|---|---|
| Engine refusal: one rewrite, one pass on the original draft, placed → in outputs, no manual row | `Nda02_AnEngineRefusalWhoseRewritePlaces_IsInTheFinalOutputs_WithNoManualRow_FromOneRepairPassOnTheOriginalDraft`, `Nda02_AnEngineRefusalGetsExactlyOneRewriteCall_AgainstTheKeptPlan_AndTheRepairPlanIsStoredContentAddressed` |
| Pre-check refusal takes the same path | `Nda01_APrecheckRefusalTakesTheSamePath_OneRewriteThenTheRepairPass_AndWhenItPlacesNothingIsLeftByHand`, `Nda01_APrecheckRefusalOnAListedParaTravelsAsANoteFromTheFirstPass_OneOnAnUnlistedParaDoesNot` |
| Still refused → comment in internal redline only + manual row | `Nda02_AnEditStillRefusedAfterTheRepair_IsAByHandCommentInTheInternalRedlineOnly_AndAManualRow_AndTheItemListsIt` |
| Negative: no second rewrite / pass; never fails; redelivered or resumed repair: no AI call, no second dispatch | `AResumeOrRedeliveryAfterTheRepairPlanWasStored_MakesNoSecondRewriteCall`, `NoSecondRepairPass_ARedeliveredOrResumedRepairStepMakesNoAiCallAndNoSecondDispatch`, `ARewriteAnswerARetryCannotChangeSkipsTheRepair_...` (4 rows), `ATransientRewriteFaultIsRetried_NotHeld`, `NoRefusedEdit_MeansNoRewriteCall`, `AFailedCheckOnTheRepairPassHoldsTheRun_FilesNothing` |
| nda-02 prior markup preserved after the repair pass | `Nda02_PriorMarkupIsStillPreservedInTheRedlineAndExternalAfterTheRepairPass` (shared assertion with the 015a test) |
| Approval item shows count + list (index, code, topic) | the still-refused test above (`IntakeRefusedEditsView.From` on the real run state), `From_ShowsTheListByIndex_AndARepeatedIndexOnce`, 015b-4's suites |
| No clause/plan/stderr text in logs, run state, item | the still-refused test (plan, note and rewrite text vs logs, state, clause table), 015a's `NoClausePlanOrFileNameText...` |
| Report checks notes | three new rows of `AReportThatDoesNotHoldUpHoldsTheRunBeforeAnythingIsFiled` |

Fails-before (each change reverted or mutated in place, suite run, file restored and SHA-256 checked):

| Mutation | Result |
|---|---|
| first pass sends the plan without notes | 1 fails (note-in-first-pass test) |
| `repair-plan` removed from the steps | 10 fail |
| `notes_total` / `notes_refused` not checked | 3 fail (the new report rows) |
| non-retryable rewrite answers rethrown | 4 fail (the skip theory) |
| final state takes the first pass's outputs and plan even when the repair ran | 3 fail |
| repair pass sent without its notes | 1 fails |
| outside edits keep their old index instead of Nf + i | 1 fails (015a's nda-02 refused-list test, index 20) |
| `IntakeRefusedEditsView` without sort / repeat drop | 1 fails |
| **Seeding proof (prior markup after repair):** one counterparty `w:ins` unwrapped in a copy written over `nda-02-refused/repair-placed/redline-external.docx` | `Nda02_PriorMarkupIsStillPreservedInTheRedlineAndExternalAfterTheRepairPass` fails ("keeps every prior ins|Harbor Counsel, but found 0"); fixture restored, SHA-256 verified, test passes |

Counts: `Sprk.Bff.Api.Tests --filter "FullyQualifiedName~Intake|FullyQualifiedName~AgreementAi|FullyQualifiedName~Signals"`: 6,765 passed, 0 failed, 10 skipped (the env-gated live-model tests). NDA seam + view filter: 87 passed. BFF and test project build: 0 warnings, 0 errors. `dotnet format whitespace --verify-no-changes` clean on every changed C# file. Full `Spaarke.ArchTests` (committed tree `628157342f`): 2,924 passed, 0 failed; no guard tripped.

## Known limits

- **Crash between the rewrite call and its record.** As with `edit-plan` (015a rule: an unrecorded plan blob is not trusted), a delivery that crashes after the AI answered but before the step result is written calls the facade again on the redelivery. The harness contract gives a step no marker before an external call; a recorded result is never recomputed.
- **Old step lists.** A run that recorded `outputs` under the 015a step list would run the repair steps after it and then fail the final-state check (`intake.harness_contract`). Nothing is deployed.
- **No paragraph to anchor:** a refused edit with `para_not_found` / `para_not_unique`, a `para` outside the closed list, or no kept content gets the manual row only. A note the engine cannot anchor (`notes_refused`) likewise.
- **Approval item capped at 25** entries (count exact), as in 015b-4.
- **Repair pass failure** (a failed check, an engine timeout, `plan_does_not_fit`, a broken contract, or outputs that do not hold up) no longer holds the run: the first pass's outputs stand and the step records `repair_skipped:{code}` (fix round). The first-pass `redline` step still holds on these.
- An engine-refused edit with no accepted rewrite keeps its comment and clause-table row but is not in the final internal redline's "Changes to make by hand" table, so the approval item's count can exceed that table's rows.
- The accelerator session (acclerator-r1) was told about the engine change by part 015b-1's note; this part changed no engine code.

## Out-of-scope observations (described, not filed)

- (Fixed in the fix round, finding 4.) `tests/integration/contract/Api/Signals/Baselines/plan.200.intake-approval.refused-edits.json` used a hand-scripted example (indexes 19 then 4) that the view cannot produce; it is now built through `IntakeRefusedEditsView.From`.
- In the still-refused scenario the first-pass and repair-pass refused lists coincide (19 and 20), so that test alone cannot tell which pass was filed; the placed scenarios can (the "first pass's outputs" mutation fails 3 other tests).

## Scoped re-check of the fix round (2026-12-01, sonnet, read-only)

No F-class findings. Verified: only the timeout handler passes `acceptUnrecordedExecution`, and only for the awaited repair step's own operation and attempt; a stale `redline` attempt-1 message changes nothing; repair outputs that fail validation are never kept, and the first pass's outputs, plan, notes, refused list and count are used together; a completion and a timeout cannot both continue the run (row-version fence, fixed continuation idempotency key); `IsFinalDelivery` matches the `Exhausted` rule; the first-pass `redline` still holds on its own failures; renumbering touches only edits with a summary. Full ArchTests on the branch: 2,924 passed.

Known limits added (K3):
- No negative test drives `acceptUnrecordedExecution: true` with a forged execution id, or a stale `redline` attempt-1 timeout/completion while the run awaits `redline.repair`; the logic is correct by reading.
- A repair timeout that fires while the run awaits but has not yet dispatched the repair retries until it dead-letters (the #3353 behaviour); the orchestrator re-send normally resolves it.
- A transient staging read failure on the repair outputs at `outputs` falls back to the first pass for good (safe; the repair is lost).
- `RecordExternalStepResultAsync` ignores a live claim where `StopAwaitedStepAsync` returns Busy; unchanged from the completion path.

## Publish size (2026-12-01)

`dotnet publish -c Release`, zipped at Optimal, in fresh worktrees:

| Build | Files | Zip |
|---|---|---|
| origin/master `db2d87e156` | 186 | 41.71 MB |
| project branch after 015b `17cfb77e58` | 194 | 42.00 MB |
| project branch after 015a `9795b6cc60` (same master base as that run) | 194 | 41.97 MB |

015b adds +0.03 MB over 015a (same 194 files): well under the +5 MB gate and the 55 MB review line. The branch-vs-master gap (+0.29 MB, 8 more files) is not comparable: the branch is ~340 commits behind master, so the number for the PR is taken after master is merged in.

## PR #3518 review fix: by-hand anchors after an applied edit (2026-12-01)

Codex flagged this on the PR (P2), and it is confirmed. Notes, and refused edits that come before an applied edit, resolve their paragraph key before the later edits change the paragraph. `check_outputs.by_hand_problems` then matched the key against the paragraph's final visible-plus-deleted text, where an edit inside the key's span splits it ("three (3)" becomes "threefive (35)"). So a correctly placed comment failed the blocking output check, and the run was held.

Fix (`check_outputs.py`): a by-hand comment's own paragraph is now also judged by its text before this run, through `text_before_run`, which leaves out this run's insertions (an `ins` with the plan's author and date). Deleted text stays, as in `full_text`. The current-text match is kept, so nothing that passed before fails now.

Tests (`tests/test_engines.py`):
- a note keyed across "three (3)" passes the check. It failed before the fix with "a refused edit or note has no by-hand comment on its paragraph".
- must-fire: the same comment moved to another paragraph still fails "comments".

Engine tests: 105 pass (103 + 2). Engine behaviour is unchanged; only the checker changed.

Known limit (K3): a draft whose prior markup has the plan's exact author and date has its insertions dropped from the before-run text too. The current-text match still applies, so the result is never worse than before the fix.
