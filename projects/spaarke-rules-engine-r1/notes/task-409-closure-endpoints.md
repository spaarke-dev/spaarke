# Task 409: closure endpoints, design decisions (2026-12-11)

The first 409 executor (sonnet) stopped before writing any code. The POML names "the task 403 CloseTask handler" as the reference, but no such handler exists: CloseTask intents are still `HeldNoHandler` (Q-404-1 / Q-404-2). Only the decision logic (`ClosureGroupDecision` in `Services/Rules/Execution/Outcomes/Events/ClosureGroup.cs`) and the enqueue (`CompletionActionEnqueuer.RecordAsync`) exist. Q-404-1 proposed 409 as the home of the close write, and this note settles it.

## Split

- **409a: close and bulk close.** It runs now, and it builds the D1 writer extension.
- **409b: confirm.** It uses the same writer extension for the D2 confirm effect. It starts after 409a merges. Q-402-2 (whether a Pending `sprk_event` row is the right shape for a confirmation) is an open owner question. What is built today (the claim row is the Task) is the shape 409b confirms. If the owner answers Q-402-2 differently, 409b changes.

## D1: the close write (main session decision)

**Option 1 is adopted.**
- Add `EngineRunKind.Closure`.
- Add `CompletionOutcome`, status and closed-by members to `EngineEventUpdate`.
- One row-version-conditional SDK update writes, together:
  - the outcome (`sprk_completionoutcome`);
  - the status triple, through an SDK form of `EventStateColumns.AddStatus` (Q-404-2), with the status owner unchanged;
  - the closing person, in the field provenance.

  No closed-by column is added.
- Update the writer-caller and `EventStateWriteOwnerGuard` ArchTests with justified rows and must-fire controls.

**Status mapping:**
- Completed → statuscode Completed (659490002) plus `sprk_completeddate`.
- Every other outcome, and Closed by block → Closed (659490003), with no completed date. The precise outcome stays in `sprk_completionoutcome`.

**Not adopted:**
- Option 2 (the complete core, then the outcome) is not atomic.
- Option 3 (Completed only) weakens FR-07.

## D2: the confirm effect (409b)

**Option 1:**
- Add `EngineRunKind.Confirmation`.
- The route re-reads the run's stored plan, finds the intent by the row's `sprk_intentkey`, and applies the handler's columns plus `sprk_confirmationstate` Confirmed in one conditional update.
- A repeat is a 200 no-op. A run whose plan was not stored answers 409 `rules.closure.plan_not_stored`, failing closed.
- The interactive commit's run binding is respected: confirm acts on runs the engine recorded, never on a body-supplied plan.

## Smaller points (decided)

- **Route slot.** Use the existing empty slot `Api/Rules/RulesClosuresEndpoints.cs` (partial `RegisterClosuresRoutes`).
- **Design §8.7 rules in R1:**
  - refuse a future-dated completion (400);
  - refuse a `decision` member in bulk (400).
  - The Mandatory-member confirm rule is enforced only if the member's closure mode is stored somewhere today. If it is not, record it as a known limit and leave it unbuilt.
- **Bulk cap.** Default 200, from the module's options with a validated default. No new settings table.
- **UndoService Failed-run code (403).** Out of scope: 409 exposes no undo route. It is filed as a follow-up in the project's issue list.

## Authorization (all routes)

- Each route uses an ADR-008 endpoint filter that checks Write on the Task row as the CALLER (the `RecordRouteAccessAuthorizationFilter` pattern).
- No Read gives the uniform 404; Read without Write gives 403.
- A fault or timeout fails closed.
- Only internal callers are allowed (the 422 internal-caller filter is reused once 422 merges; until then, use the same check).
- The route ledger is updated.
- The diff goes to uac-r2 before merge.

## uac-r2 pass 1 on 409a (513405cbe5), 2026-12-11: FIX (queued for the next free agent slot)

**F1: the sibling set is bounded only by columns a person can edit** (`ClosureService.cs:172-187`, `:303-311`). Today it is every row whose `sprk_blockid` and `sprk_closuregroup` match, filtered by `IsEngineStamped`. `sprk_blockid` is predictable, so a forged row can probe whether rows exist, or block a victim's close (a 403, or a 500 through padded provenance).
- Fix:
  - bound the candidates to `createdby == target.createdby` AND `sprk_sourceaction == target.sprk_sourceaction`;
  - refuse a target with 422 when `sprk_blockid != BlockKeys.BlockId(sourceAction, ruleKey, version)`;
  - add a `TopCount` cap;
  - count `siblingsAwaitingConfirmation` over the bounded set only.
- Tests:
  - a forged row from another creator is never a sibling (no 403, not counted);
  - a forged target blockid is refused.

**F2: faults reach the global 500, and bulk aborts after earlier items were written** (`ClosureService.cs:85`, `:111`, `:174`, `:213`; `RulesClosuresEndpoints.cs:335`; date check `:79`).
- Fix:
  - a 400 for a date before 1900-01-01 or before the Task's `createdon`;
  - catch non-cancellation exceptions per close and per bulk item, map them to 503 `rules.closure.unavailable`, and let bulk continue.
- Tests: a thrown fault on a single close, and one in bulk.

**Known limits:**
- **K1** (acceptable after F1): the residual "an open sibling you cannot write exists" signal.
- **K2:** answer 422 when exactly one of `sprk_memberkey`/`sprk_blockid` is null.
- **K3:** document that a cascade gives 403 when a sibling is assigned under user-level Write.
- **K4:** a sibling deleted mid-close gives 409 `row_changed`, not 404.

**Answers to the six questions:**
- Q3 (restamp scope) is acceptable. Record the side effect: a re-delivery of the creating run reports AlreadyApplied, and provenance shows a run id with no run row.
- Q4: fold `RequireInternalCloserAsync` into 422's internal-caller filter. Merge the rules work branch into t409 first. Move the `NonDecidingAttachment` row and its pin, keep 403 on a fault, and keep publishing `CloserItemKey`.
- Q6: 409b's `ConfirmAsync` gets its own allowance row.

**Extra tests:**
- forged-marker bounding;
- thrown faults;
- bulk under the production right source;
- no sibling read before the 503.

**Then:** send uac-r2 the fix head for a scoped check plus pass 2.
## How strong the creator bound is (answer for uac-r2 pass 2, 2026-12-11)

`createdby` is the BFF app user for engine Tasks AND for every person-made `sprk_event` the BFF creates as the app. So the real bound is `sprk_sourceaction` + `sprk_blockid` + `sprk_memberkey`, plus `IsEngineStamped` (origin 5 plus the required stamps).

- **The three columns are writer-only.** They are in `EngineEventColumns.WriterOnly` (`EngineEventColumns.cs:80-86`: SourceAction, BlockId, MemberKey, ClosureGroup, plus the required stamps RuleKey/RuleVersion/ReleaseId/ContentHash), registered as `sprk_event`'s `RecordTableRule.WriterOnlyColumns` at `RecordTableRules.cs:313`.
- **Every BFF generic writer refuses them:**

  | Writer | Where it refuses |
  |---|---|
  | Create pipeline, all callers (generic create, chat create, Create Record node, onboarding through the BFF) | `RecordCreationService.cs:551` (`WriterOnlyColumnsAsked`, `.EngineRoute.cs:63`) and `:2446` |
  | Browser child routes | `ChildRecordEndpoints.cs:863` |
  | Chat update tool | `DataverseUpdateRecordHandler.cs:218`, `:350` |
  | Update Record node | `UpdateRecordActionCore.cs:226` |
  | Re-file core | `OwnedChildWrite.cs:2374` |
  | Field-mapping push / lineage | `ParentLineage.cs:1589` |
  | Work-product persister | `WorkProductRecordPersister.cs:191` |

- **Origin 5 is refused on non-engine creates** (`EngineOriginRefusal`, `RecordCreationService.EngineRoute.cs:73-90`), and `sprk_source` is fixed after create.
- **Only the engine writes the three columns** (`git grep` over `src`): `EngineEventCreator`, `CreateTaskHandler`, `ClosureGroup`, `CompletionActionEnqueuer`; `UndoService`, `ProvenanceService` and `ChangeSet` only read them; `BlockKeys` derives the id.
- **So, through the BFF, a person cannot make a row that passes `IsEngineStamped` with a chosen blockid, memberkey or source Action.**
- **Residual (known limit, same as 408b open point 1, ADR-002 no plugins):** a direct Dataverse client (an MDA form, the Web API with a user token) is not stopped by the BFF.
  - A row created that way has `createdby` = that person, not the app user, so the creator bound excludes it.
  - Only a person editing an EXISTING engine-created row directly (the app user stays createdby) gets past the bound, which needs Write on that row. Field security on these columns would close it; out of scope here, recorded for the security model.
- **Onboarding (SPAARKE-DATA-CLI, tasks 002/003)** writes through its own identity, so its rows' `createdby` is not the BFF app user. It must not set the engine stamps; that is checked before the 002 push.
## uac-r2 pass 2 on 409a (09f3fed5b1), 2026-12-11: FIX, one finding (queued for the next free slot)

Every pass-1 finding is closed.
- **F1: a retried close can record the completion Action under a different date** (`ClosureService.cs:107`, `:207-214`; `CompletionActionEnqueuer.cs:199`, `:210`). The repeat path passes the retry's date (or today), and the claim key leaves the date out.
  - Fix: on a Completed repeat, read `sprk_completeddate` and use the STORED date; a different request date is a 409.
  - For other outcomes, store the close's date in the provenance entry `CloseAsync` writes and read it back on a repeat.
  - Test: a Completed close on 12-01, a failed enqueue, then a retry with no date uses 12-01; a retry naming another date gets 409.
- **K2: fixed with it, by main-session decision.** `sprk_sourceaction` is required, with no fallback to `sprk_regardingevent`: 422 `rules.closure.no_source_action` (`ClosureService.cs:125-126`). The same rule applies to `CompletionActionEnqueuer.cs:194` (task 403's), so the two stay consistent, with tests.
- **Recorded:**
  - **K3:** the millisecond window between the sibling Write check and the write.
  - **K4 (optional):** tests for the 1900 floor on a row without `createdon`, and for the bulk per-item catch. Add them if they are cheap.
  - **K1:** the creator bound assumes the BFF app user never changes. MI-as-FIC keeps the same app registration (auth v4).
- **Then:** the fix sha goes to uac-r2, and a scoped check closes 409a.