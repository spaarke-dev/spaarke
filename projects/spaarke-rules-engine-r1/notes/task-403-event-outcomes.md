# Task 403: event outcomes, task blocks, completion Actions, undo

Status: implemented and reviewed (one adversarial pass, Opus). Not committed: the main session commits by path. 2026-12-09.

## Scope boundary (operator, 2026-12-09)

No new path writes `sprk_event` status (`statecode`, `statuscode`, `sprk_completeddate`) or `sprk_duedate`: issue #3933 (D1, D2), held by the owner and fixed in a separate session. So:

- **CreateTask** is registered and creates Tasks with every stamp, **without `sprk_duedate`** (`CreateTaskHandler.NotWrittenUntil3933` is asserted by the tests).
- **CloseTask has no handler.** The closure-group and catalog-outcome decisions are built and tested (`ClosureGroupDecision`), but the close itself writes the status triple. The executor holds CloseTask intents (`HeldNoHandler`, nothing written, run `Executed`).
- **Undo is a decision only** (`UndoService.DecideAsync`): what may be cancelled, or a refusal naming the touched rows. The cancel writes the status triple.

## What changed

| File | What |
|---|---|
| `Services/Rules/Execution/Outcomes/Events/CreateTaskHandler.cs` | `IOutcomeHandler` for CreateTask. Columns: `sprk_eventname`, `sprk_eventtypecode` (never clipped), the base date of a system Action, and `sprk_finalduedate` of a Task (Path A). `ApplyAsync` writes nothing, because the claim row is the Task. It is idempotent by construction, and a resumed delivery re-applies nothing (wave 3b K2). |
| `.../ClosureGroup.cs` | `ClosureGroupDecision.SiblingsClosedBy`: a Completed `firstCompletes` member closes its open siblings (same block and group) with Closed by block. `each` and `closedByAction` close none. `OutcomeRefusal` refuses an outcome or Task type not in the catalog. `CompletionOutcomeChoice` maps to the task 300 option values (explicit, never a cast; Not applicable is 100000006). |
| `.../CompletionActionEnqueuer.cs` | `CompletionActions.Decide` decides the completion Action. That Action is created as an engine `sprk_event` row whose intent key is `CompletionActionKey.For(right, code, period)` (no period: `Decide`'s Action id). The row is filed under the completed Task's source Action (C4) and carries the Task's stamps, and `rules.evaluate` is enqueued. Run id per recorder: the same recorder resumes and re-enqueues (the job is once per run), while another recorder (the IP `IpRenewalCompletion` raise) gets `AlreadyRecorded` and nothing new. |
| `.../UndoService.cs` | Rows whose `sprk_sourceaction` is the completion Action. Untouched means all of: engine-stamped, open, `modifiedby` = `createdby`, no reschedule or reassign stamp, and still filed under its source Action. One touched row refuses the whole undo. `Pending` until the completion's run is Completed. |
| `Infrastructure/DI/RulesModule.EventOutcomes.cs` | Registers `CreateTaskHandler` (as `IOutcomeHandler`), `CompletionActionEnqueuer` and `UndoService`. `EngineEventWriter`, the creator and the guard were already registered by 402 in `RulesModule.Executor.cs`, so they are not registered twice. |
| `Services/Rules/Execution/EngineEventCreator.cs` | (402 hand-off) Binds `sprk_SourceAction@odata.bind` to the source Action on every engine row. Plus the 402 fixes below. |

## 402 fixes from the uac-r2 review

- **F4 (ADR-024, C4).** `BodyOf` now enforces an **allowlist**, `EngineEventCreator.OutcomeColumns` (Ordinal): `sprk_eventname`, `sprk_eventtypecode`, `sprk_description`, `sprk_basedate`, `sprk_finalduedate`. Anything else is refused before any write: the regarding pair, `sprk_accesspermission`, any `@odata.bind`, `sprk_eventnumber` (K), the status triple, and case or whitespace variants. Test: `EngineCreate_ColumnsNamingAStampTheOriginOrAFiling_AreRefusedBeforeAnything`, extended with those keys plus a must-not-fire loop over the allowlist. **Fail-before:** 1/5 failed (that test) with the allowlist present but not enforced. It passes after.
- **F3.** New seam tests on the real creator: `ReleaseClaim_OfARowThisRunDoesNotHold_IsFalse_AndDeletesNothing` (other event, other run, no holder) and `ReleaseClaim_OfTheRowThisRunHolds_DeletesExactlyIt`. **Fail-before:** with the guard reduced to `holder is null && eventId == Guid.Empty`, 3/4 failed. Restored, they pass.
- **K (trace).** `RecordCreationService` step 11 now calls `EngineClaimHeldTracedAsync` (in the `EngineRoute` partial). A claim read that faults is recorded as the step's failure, logged by exception type and rethrown. The executor maps it to ClaimFault. There is no test (logging only).

## Task 305 fresh-review constraint (Conflict / deleted row)

No task 403 handler uses `EngineEventWriter`: CreateTask creates through the creator, and there is no update path. The constraint applies to the first handler that does (hand-off to 404 and 413). The writer's `InvalidOperationException` on a deleted row is unchanged here.

## Tests

- New: `tests/unit/Sprk.Bff.Api.Tests/Services/Rules/Execution/Outcomes/Events/`, 4 classes plus test data. The seam tests are in `RecordCreationServicePipelineSeamTests.EngineCreate.cs`. The test world declares `sprk_sourceaction` / `sprk_SourceAction` (`SecureChildOwnershipAiToolTests.cs`, one line).
- **Seeding proof** (5 mutations at once, all restored): unregister the handler; drop the source-action bind; closure policy check removed; undo `modifiedby` check weakened; enqueuer treats any holder as its own. Result: 7 of 42 failed, each mutation caught by at least one test.
- Suites (`~Rules|~RecordCreation|~SecureChildOwnership`): 3,755 / 3,755 pass.
- ArchTests: the first full run failed 1 of 3,148. `ADR-010: Services should be concrete unless seam required` reported a 1:1 count of 178 against a ceiling of 177. The new mapping is `IOutcomeHandler -> CreateTaskHandler`, which is the first handler in 402's registry seam; 404-409 add more, and PlanExecutorTests doubles it with `RecordingHandler`. Raised the ceiling 177 → 178 with an entry for this mapping only, in `tests/Spaarke.ArchTests/ADR010_DITests.cs`. The ceiling drops by 1 when the second handler lands.

## Review (adversarial-reviewer, Opus, one pass)

| Finding | Fix |
|---|---|
| F1 undo: an app-only restamp after a person's re-file reset `modifiedby` | Untouched also requires `sprk_regardingevent` = `sprk_sourceaction`. Test case `refiled`. The remaining limit (an app-only write hiding another column's edit) is documented and handed to 404 (`sprk_fieldprovenance`). |
| F1 undo: an empty `Ready` before the completion's evaluation ran | New `UndoState.Pending` / `rules.undo.evaluation_pending` until the run (`RunRecorder.RunIdFor(action, right, "evaluate")`) is Completed. `DecideAsync` takes the right. Theory over no run, InProgress and Failed. |
| F1 enqueuer: a blank type code made `Decide` throw | Refused with `rules.completion.no_task_type`. Test added. |
| F4 open blocks / notes | These notes. Open blocks: hand-off below. |
| K2 allowlist was case-insensitive | Now Ordinal. Tests cover `SPRK_EventName` and `" sprk_eventname"`. |
| K1 a dead recorder leaves its Action unevaluated; the synthetic run id has no run row | Documented on the class (known limit). |
| K3 `sprk_SourceAction` nav casing is not checked live | Task 700 applies the column and checks the casing. Engine creates fail until the column exists. |

## BFF hygiene (CLAUDE.md §10, `.claude/constraints/bff-extensions.md`)

**Placement:** the BFF (design §16.3). Execution needs the Dataverse write path, the app identity and the ADR-004 job infrastructure (`rules.evaluate`), and all of these live in the BFF. Pure logic (`CompletionActions`, `BlockKeys`) stays in `Spaarke.Rules`.

**Packages:** no package changed, so no publish-size delta applies (the branch measurement of +0.68 MB versus master is in commit 60cd61318e). CVE scan: no package change, so no new CVE.

**§11:** each new class carries its three answers in its remarks.

## Conflict check (2026-12-09)

Open PRs touching these files:

- #3971 is this project's own branch PR.
- #3999 (bff-performance-r1) touches `RecordCreationService.cs` at hunks 94, 104, 174, 2726 and 2750 (`StepTrace`). This task changes line 245 only, so there is no overlap.

## Hand-offs

| Task | Hand-off |
|---|---|
| 404 / #3933 fix | Write `sprk_duedate` at create, and build the CloseTask handler on `ClosureGroupDecision`. That handler must close the target with its catalog outcome, then the `firstCompletes` siblings with Closed by block. Also the undo's cancel write. The handler that uses `EngineEventWriter` handles Conflict (re-read, retry) and a deleted row (writer returns NotFound, with a test). Per-field provenance closes the undo's remaining limit. |
| 401 / 403 follow-up | Open blocks are still `[]` in `EvaluateActionJobHandler`. No stored link from an engine row to its right exists (the right is IP's table; the run record keeps `rightId` only inside its JSON payload), so reading a right's open blocks needs a design decision: a right stamp on engine rows, or IP's regarding link. The evaluation job also does not read a completion Action's regarding member (`ActionRegarding`) or a confirm close's facts. Catalog on evaluation is already set and tested (401, `EvaluateActionJobHandlerTests`). |
| 405 | The IP raise path computes `CompletionActionKey.For(right, code, period)` under its own recorder id (`RunIdFor(key, "<raise id>")`). Record the W5 renewal state for period N BEFORE enqueueing (wave 3b K1), and test complete N → one N+1, no second N. The IP renewal rows are IP's to undo. |
| 409 | Callers: `CompletionActionEnqueuer.RecordAsync` after a person's close (the catalog comes from the rule store), and `UndoService.DecideAsync`. Record the person on the closing route. |
| 700 | Apply `sprk_sourceaction` and check the nav casing `sprk_SourceAction`. Bind `sprk_eventtype_ref` (lookup) if forms need it: the engine writes only the code. |

## Owner questions

- **OQ-403-1:** may an engine Task be created without its working due date until #3933 lands? Today the bar (`sprk_finalduedate`) is set and `sprk_duedate` is empty. The alternative is to hold CreateTask too.
- **OQ-403-2:** file the completion Action under the completed Task's source Action (chosen, inside C4), or under the Task itself, which would be a new parent and need uac-r2 review?
