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

## 409a decisions (2026-12-11)

Coordinator decisions on the points the notes above left open, as built in 409a (`work/spaarke-rules-engine-r1-t409`):

1. **Right source: B2, sharing 408's seam.** `ClosureService.RightSource` is the existing `ActionRightSource` delegate, asked for the Task's own Action (`sprk_sourceaction`, falling back to the regarding Action) and the body's `rightId`. The production default is `InteractiveRulesService.NoActionRightSource` (Unavailable), so in production every close and bulk item answers 503 `rules.closure.unavailable` after the route filters and the shape checks and before any write. A mismatch is the uniform 404. Tests set the internal hook.
2. **Write first, then enqueue.** The close is written, then `CompletionActionEnqueuer.RecordAsync` runs (cause Person, the close's completion date). An enqueue failure answers 503 `rules.closure.completion_not_enqueued` with the close kept. The same outcome again on a closed Task is 200 (`repeated: true`) and re-runs the enqueue (the recorder resumes its own claim). Another outcome is 409 `rules.closure.already_closed`, with nothing written.
3. **Cascade.** The caller needs Write, as the caller, on the target (route filter) and on every sibling the close would write (`ClosureCaller.CanWrite`, the same `DecideRouteRecordAsync`). Every row goes in ONE all-or-nothing `BulkUpdateIfRowVersionsMatchAsync`. Any sibling refusal or fault writes nothing and answers 403 `rules.closure.sibling_not_writable`, naming no sibling.
4. **Run id and stamp.** `ClosureRunId.For(taskId, outcomeChoice)` is SHA-256 over `rules-closure|{taskId:N}|{choice}` (first 16 bytes), in the `RunRecorder.RunIdFor` style. A close writes `sprk_runid` and the provenance entry with `closedBy`; it rewrites no rule stamp. The siblings carry the same run id.
5. **Period.** A known limit: the completion key falls back as today; hand-off to 405.

**Correction to the first 409a report.** That report said the closure mode is stored only on the plan intent. That was wrong: the applied release stores each member's `CloseMode` and `Class` (`RuleTaskMember`) and each group's `Policy` and `CloseGate` (`RuleClosureGroup`). The binding note makes the Mandatory rule conditional on the mode being stored, so 409a enforces it, and the "Mandatory rule as a known limit" adoption no longer applies:
- a Mandatory member closed with any outcome other than Completed is 400 `rules.closure.needs_confirm`;
- a `decision` member is 400 `rules.closure.decision_member`, for single closes as well as bulk (design §8.7: decision members are never quick-closed);
- a Task whose member is not in the applied release is 422 `rules.closure.member_unknown`.

### As built

- **Writer** (`Services/Rules/Execution/EngineEventWriter.cs`, additive):
  - `EngineRunKind.Closure = 6` (line 37);
  - the close members on `EngineEventUpdate` (line 140 on);
  - `ClosureStatusFor` (line 478): Completed → `659490002` + `sprk_completeddate`; every other outcome, Closed by block included → Closed `659490003`, with no date;
  - `CloseAsync` (line 506): one conditional bulk write of the outcome, the status triple built by `EventStateColumns.AddStatus` and translated to SDK values, `sprk_runid`, and the provenance entry (Human, `closedBy`);
  - `UpdateAsync` refuses a Closure route or a close member with `engine_write.close_route` (line 322).
- **Routes** (`Api/Rules/RulesClosuresEndpoints.cs`):
  - `POST /api/rules/tasks/{taskId}/close`: internal callers only (task 422's logic, copied), then `RecordRouteAccessAuthorizationFilter("write", sprk_events, taskId)`;
  - `POST /api/rules/tasks/close-bulk`: internal callers only, then a per-item `DecideRouteRecordAsync` in the handler. No Read gives `notFound` (identical to an absent Task); Read without Write gives `forbidden`; neither is written. The cap is `Rules:Closures:BulkCap` (default 200, validated 1–1000, `ValidateOnStart`).
- **Release:** the catalog, member rules and group policy come from `RuleStore.LoadCurrentAsync` (`ClosureRelease.From`).
- **Siblings:** a block's siblings are read app-only, by `sprk_blockid` and `sprk_closuregroup`. Only the open ones that `SiblingsClosedBy` names are closed, and only when the group's close gate is Auto. Otherwise they stay open and are counted in `siblingsAwaitingConfirmation`.

### Known limits (409a)

- **Period:** → 405 (decision 5).
- **Confirm or Draft close gate:** the siblings of a group with such a gate are left open; confirming them is 409b.
- **Confirm-mode members:** they are quick-closable today. Design §8.7 does not say whether `CloseMode.Confirm` needs the 409b confirm (open question for 409b).
- **Late completion:** a backdated or late completion is accepted and not flagged for review.
- **Release version:** the catalog and member rules are read from the CURRENT applied release, not the release the Task was created under. A Task from an older rule version whose member is gone is refused (422 `member_unknown`).
- **Bulk outages:** in bulk, an outage (503) is reported per item and does not abort the request.

### Placement Justification and component justification (CLAUDE.md §10, §11)

- **Placement:** BFF. Design §16.3 puts the closure routes with the other rules routes, and the close is a Dataverse write through the engine writer (`.claude/constraints/bff-extensions.md`: no new package, no background work).
- **`ClosureService` (new scoped service):**
  - Existing: `InteractiveRulesService` (commit) and `CompletionActionEnqueuer` (record).
  - Extension: neither closes a Task; this service orders the checks, the write and the enqueue.
  - Cost of doing nothing: FR-19 has no close path.
- **`EngineEventWriter.CloseAsync` (new method on an existing component):**
  - Existing: `UpdateAsync`.
  - Extension: `UpdateAsync` writes one row's fields; a close must write the target and its siblings atomically, with the status triple.
  - Cost of doing nothing: a cascade that half-applies.
- **`ClosureOptions` (`Rules:Closures:BulkCap`):** the bulk cap §8.7 requires. Without it, bulk is unbounded.
- **The two routes:** FR-19 and FR-23. No other route closes a Task.

### Tests, seeding proofs and gates (409a)

**New tests (62, all passing):**
- `ClosureServiceTests` (25);
- `EngineEventWriterCloseTests` (20);
- `ClosureReleaseTests` (1, over the committed release);
- `tests/integration/auth/Rules/ClosureAuthTests.cs` (16: real filters and service over the in-memory `sprk_event` rig).

**ArchTests updated:**
- **`EngineEventWriterCallerGuardTests`:** `ClosureService` is the one reviewed outside caller, for `CloseAsync` and the pure `ClosureStatusFor` mapping. Must-fire and must-not-fire controls are included.
- **`EventStateWriteOwnerGuardTests`:** the `EngineEventWriter.cs` baseline goes from 1 to 4 (the due-date and status-triple translations), plus a must-fire control.
- **Route ledger:**
  - a GovernedFile for `RulesClosuresEndpoints.cs`;
  - endpoint file count 166 → 167;
  - a NonDecidingAttachment for `RequireInternalCloserAsync`, with its pin and negative control;
  - a HandlerDecision for `POST /api/rules/tasks/close-bulk` (`RulesClosuresEndpoints.cs:156`).

**Seeding proofs** (each mutation applied, built and run, then restored; source verified restored):

| Mutation | Tests that fail |
|---|---|
| Remove the close route's Write filter | 5 auth tests (no rights 404, fault and timeout, AC1, B2 order). The strengthened `ReadWithoutWrite_Is403` (a lone Task) also fails: 1/1. The first version passed because the sibling check also answered 403; it was fixed. |
| Make the writer's bulk write per row (non-atomic) | 6 (including the cascade all-or-nothing test and "one write") |
| Skip the sibling Write check | 5 (sibling read-only 403, sibling check fault, AC1 in both suites) |

**Gates:**
- BFF and test builds succeeded.
- `--filter Rules`: 2607/2607 (base 2545, +62).
- Auth suite: 1409/1409.
- Full ArchTests: 3420/3420.
- `dotnet format whitespace --verify-no-changes` on the 16 changed `.cs` files: clean.
- No `.csproj` or props change.
- **CVE:** `dotnet list package --vulnerable --include-transitive` reports no vulnerable packages.
- **Publish size:**
  - The method is task 422's: `dotnet publish -c Release`, framework-dependent, then `Compress-Archive Optimal`.
  - This branch: zip 43.25 MB, unzipped 142.73 MB, 188 files.
  - That is +0.11 MB against task 422's measurement of its branch 2407229c3a (43.14 MB). This branch includes that commit plus later rules-engine commits.
  - No new package. Far below the +5 MB, 55 MB and 60 MB thresholds.
  - Master was not rebuilt for this slice.

### For uac-r2 review (409a)

1. **Sibling-exists signal.** A caller with Write on a Task but not on a sibling gets 403 `sibling_not_writable`, which reveals that an unwritable sibling exists. No sibling id is given. `siblingsClosed` / `siblingsAwaitingConfirmation` in a 200 also count siblings. Siblings are read app-only.
2. **Per-item bulk answers.** Per item, `notFound` (no Read, absent, or probe fault) and `forbidden` (Read without Write) are distinct. `notFound` is byte-identical to an absent Task, so it gives no existence signal.
3. **The close run's restamp scope.** A close writes only `sprk_runid` plus a provenance entry with `closedBy` (decision 4); the rule stamps are untouched.
4. **Copied internal-caller filter.** `RequireInternalCloserAsync` copies 422's `RequireInternalCallerAsync` (422 is not merged). Fold the two into one when 422 merges.
5. **App-only sibling reads.** The block's siblings are read app-only to decide the cascade. Writing them still requires the caller's own Write on each.
6. **Allowed outside caller of the writer.** `ClosureService` is the one allowed caller outside `Services/Rules/Execution`, for `CloseAsync` and `ClosureStatusFor` (`EngineEventWriterCallerGuardTests`).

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

## 409a fix round for uac-r2 pass 1 (2026-12-11)

The rules work branch was merged in first (`git merge --no-ff work/spaarke-rules-engine-r1`). The only conflict was this notes file, where both sides were kept. No endpoint file was added, so the ledger count stays at 167.

### F1: sibling bounding (`Services/Rules/Closures/ClosureService.cs`)
- **Candidates:** `ReadBlockAsync` adds the conditions `sprk_sourceaction == the Task's source Action` and `createdby == the Task's creator`. It re-checks both conditions, and the block id, on the rows that come back.
- **Cap:** `TopCount = MaxBlockCandidates + 1` (50 + 1). More than 50 candidates is refused (422 `rules.closure.block_mismatch`), never truncated: a truncated set would close some siblings and leave others open.
- **Target block id:** a block member's `sprk_blockid` must equal `BlockKeys.BlockId(sourceAction "D", ruleKey, version)`, or the close is 422 `rules.closure.block_mismatch`. This check runs before any sibling read.
- **Unknown creator:** a block member with no `createdby` is 422.
- **Awaiting-confirmation count:** `siblingsAwaitingConfirmation` is now counted over the bounded set.
- **Tests:**
  - a forged row from another creator is not checked, not closed and not counted, including under a Confirm gate;
  - a row under another Action is not a sibling;
  - a forged target block id gives 422 with no sibling read;
  - an oversized block gives 422.

### F2: faults and dates
- **Date bounds:** a completion date before 1900-01-01 is 400 `rules.closure.completion_before_task`, and so is a date before the Task's `createdon`.
  - `createdon` is UTC, so the bound is its UTC date less one day: a caller west of UTC can still be on the previous local date.
  - Tests cover 1899-12-31, a date before creation, and the creation eve being accepted.
- **Fault mapping:**
  - `ClosureService.CloseAsync` wraps the close. Any non-cancellation exception answers 503 `rules.closure.unavailable` rather than the global 500.
  - The bulk handler also catches per item (`RulesClosuresEndpoints.cs`, `CloseTasksInBulk` → `CloseBulkItemAsync`): a faulting item answers `failed` 503 `rules.closure.unavailable` and the other items go on. Earlier items' closes stand; each is its own write.
  - Tests: a fault reading the Task (single close, service and HTTP), a fault reading the siblings, and a fault on one bulk item while the others close.

### K2, K3, K4
- **K2:** a Task with exactly one of `sprk_memberkey` / `sprk_blockid` is 422 `rules.closure.block_mismatch`. Tested both ways.
- **K3 (documented, known limit):** the cascade asks the caller's own Write on every sibling. In an organization that grants `sprk_event` Write at USER level, a sibling assigned to another person (task 418, or a reassignment) is not writable by the caller. The close is then 403 `rules.closure.sibling_not_writable` and nothing is written, even though the caller can write the Task itself. A person who can write every sibling, or 409b's confirm flow, closes the group.
- **K4:** a sibling deleted between the read and the write gives 409 `rules.closure.row_changed`, not 404, with nothing written. This holds whether the sibling disappears before the writer's read or at the transaction. Test: `SiblingDeletedMidClose_Is409`.

### Q3: side effect, recorded
- **What a close writes:** a close writes `sprk_runid` = the close's deterministic run id (decision 4) on the Task and its siblings. No run row is recorded for that id.
- **Consequences:**
  - A re-delivery of the run that CREATED the Task finds the row stamped with another run id and reports it AlreadyApplied. It does not re-create or rewrite the row, which is the intended outcome after a person's close.
  - The provenance shows a run id with no run row behind it. The provenance entry's `closedBy` (and `source: Human`) says who closed the Task.
- Accepted by uac-r2.

### Q4: one internal-caller filter
- **Filter:** the closure routes attach task 422's `RequireInternalCallerAsync` (`Api/Rules/RulesFieldOutcomesEndpoints.cs`); the copy `RequireInternalCloserAsync` is removed. A fault is still 403 `system_failure`.
- **Item key:** the filter publishes the caller's systemuserid under `InternalCallerItemKey`. `HeldChangeAcceptorItemKey` (422) and `CloserItemKey` (409a) are properties returning that key: properties, because static field initializer order across partial-class files is unspecified.
- **Wording:** the filter's refusal text no longer names one route ("make this change"), and its log tag is `[RULES]`.
- **Ledger:**
  - the `NonDecidingAttachment` row, its pin and its negative control for `RequireInternalCloserAsync` are removed;
  - the shared row's comment now names the closure routes;
  - the shared negative control matches `InternalCallerItemKey`;
  - the bulk HandlerDecision cites `RulesClosuresEndpoints.cs:142` (`CloseBulkItemAsync`).

### Extra tests
- **Bulk under the production right source:** each authorized item is 503 `rules.closure.unavailable`, an unauthorized item is still `notFound`, nothing is written, and no block is read (`ClosureAuthTests.Bulk_ProductionRightSource_Is503PerItem`).
- **Single close under the production right source:** asserts no block read (`ProductionRightSource_Is503_BeforeAnyWrite`).

### Fix-round seeding proofs and gates
**Seeding proofs** (each mutation applied, built and run, then restored; source verified restored):

| Mutation | Tests that fail |
|---|---|
| Drop the creator and source-Action bound (query conditions and re-check) | 3: the forged-creator sibling, the forged row counted as awaiting confirmation, and the row under another Action |
| Drop the target block-id check | 1: the forged target block id |
| Drop the fault mapping (service wrapper and bulk per-item catch) | 4: a fault reading the Task, a fault reading the siblings, a single-close HTTP fault, and a bulk item fault |

**Gates:**
- BFF and test builds succeeded.
- `--filter Rules`: 2683/2683.
- Auth suite: 1415/1415.
- Full ArchTests: 3421/3421.
- `dotnet format whitespace --verify-no-changes` on the 9 changed `.cs` files: clean.
- No package or project-file change.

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

## 409a fix round for uac-r2 pass 2 (2026-12-11)

The rules work branch was merged in first, bringing 408b's `EngineEventRegardingLock`. The only conflict was this notes file, where both sides were kept. The lock does not touch the closure path, and the full ArchTests below run with it in place.

### F1: a repeat close records under the STORED date (`Services/Rules/Closures/ClosureService.cs`)
- **Writer:** every close now carries `EngineEventUpdate.ClosedOn` (required by the close shape; equal to `CompletedDate` when Completed). The writer records it as `closedOn` (`yyyy-MM-dd`) on the outcome's provenance entry (`FieldProvenanceEntry.ClosedOn`), for the Task and its siblings.
- **Repeat date source:** `ClosureService.StoredCloseDate` reads the date. Completed uses `sprk_completeddate`; the other outcomes use the provenance `closedOn`.
- **Repeat answers:**
  - a repeat with no date records the completion under the stored date;
  - a repeat naming another date is 409 `rules.closure.completed_date_mismatch` and records nothing;
  - a closed Task whose date cannot be read refuses a repeat with the same 409, rather than guess a date.
- **Tests** (`ClosureServiceTests`):
  - Completed on 01-05, then the completion create fails before the claim. A retry naming 01-10 is 409. A retry with no date enqueues with base date 01-05, not the retry's today (01-20).
  - A NotApplicable close stores and reads back `closedOn`: another date is 409, while no date or the same date is a 200 repeat.
  - A missing stored date is 409.
  - Writer shape refusals: no `ClosedOn`, and a `ClosedOn` that differs from `CompletedDate`.

### K2: `sprk_sourceaction` only, no fallback to `sprk_regardingevent`
- **Close:** a Task with no `sprk_sourceaction` is 422 `rules.closure.no_source_action`, before the right seam is asked (`ClosureServiceTests.OnlyARegardingAction_Is422`).
- **Task 403's `CompletionActionEnqueuer`:** the same rule. It returns Refused `NoSourceAction` and no longer reads the regarding column (`CompletionActionEnqueuerTests.ATaskWithOnlyARegardingAction_IsRefused_NoFallback`).

### K4 (optional): both tests added
- **1900 floor without `createdon`:** the floor holds on a row with no `createdon` (`FloorHolds_WithoutCreatedOn`).
- **Bulk per-item catch:** a fault in a bulk item OUTSIDE the close service is answered by the endpoint's per-item catch: that item is 503 `rules.closure.unavailable`, and the other items close (`ClosureAuthTests.Bulk_FaultOutsideTheService_AnswersThatItem_AndGoesOn`). The fault is a throwing log sink on the record decision.

### K1, K3: recorded (known limits)
- **K1:** the creator bound assumes the BFF app user never changes. If the BFF's Dataverse identity changes, Tasks created before the change have the old `createdby`, and a close of a new Task does not see them as siblings. That fails safe: siblings are left open, not wrongly closed. Auth v4's MI-as-FIC keeps the same app registration, so the bound holds through it. A future identity change must migrate or widen this bound.
- **K3:** there is a window of milliseconds between the sibling Write check (as the caller) and the conditional write (as the app). A sibling whose sharing changes in that window is written. The row-version condition does not cover a change of access, since sharing does not change the row. Accepted: the caller held Write when asked, and the write is the engine's own close.

### Pass-2 seeding proofs and gates
**Seeding proofs** (each mutation applied, built and run, then restored; source verified restored):

| Mutation | Tests that fail |
|---|---|
| A repeat uses the request's date (or today) and skips the mismatch check | 2: the Completed retry and the non-Completed retry |
| Restore the `sprk_regardingevent` fallback in the close and in the enqueuer | 2: one K2 test each |

The first F1 mutation used `if (false)`, which does not compile in this build (CS0162 is an error here), so that run tested the unmutated build and proved nothing. It was redone with a non-constant condition, which fails the 2 tests above. After restoring, `ClosureServiceTests` passes 41/41.

**Gates:**
- Builds succeeded.
- `--filter Rules`: 2767/2767.
- Auth suite: 1416/1416.
- Full ArchTests: 3423/3423, with 408b's lock merged.
- `dotnet format whitespace --verify-no-changes` on the 10 changed `.cs` files: clean.
- No package or project-file change.

**Left as is:** `ClosureService`'s read column set still names `sprk_regardingevent`, which is unused now. It is harmless; drop it with the next edit of that file.

## 409a ACCEPTED by uac-r2 (scoped check 22696fad26..d8380907d6), 2026-12-11. Merged into the rules branch.

- **Known limit:** on a Completed Task the repeat date comes from `sprk_completeddate`, which isn't writer-only. A person with native Write could change it between a failed create and the retry, which would change the completion Action's base date. That's the same reach they had at the first close, so accepted. To close it, prefer the provenance `closedOn` for every outcome.
- **Nit:** drop the unused `sprk_regardingevent` from ClosureService's column set on the next edit of that file (409b).
- **To master:** on the owner's go, with Router + Client lint green and the Tier 2 annotations read. It travels with the rules branch.

## 409a K3 follow-up: stop trusting stamp columns a person can forge natively (2026-12-11)

uac-r2's K3 ruling: before 409a goes live anywhere but DEV, the close must not trust engine stamps a person can set by a direct Dataverse PATCH. The stamp columns on `sprk_event` are writer-only on BFF paths only (`EngineEventColumns.WriterOnly`), not field-secured, and Spaarke Core User and Office Add In User hold Create/Write on `sprk_event` at Deep. The rules branch was merged into t409 first (`git merge --no-ff work/spaarke-rules-engine-r1`, f51eed51b3); no conflict.

### What the close and the enqueue now check (`EngineTaskOrigin`, `Services/Rules/Execution/Outcomes/Events/EngineTaskOrigin.cs`)
Before anything acts on the Task's `sprk_sourceaction`:
- **The Task row was created by the BFF app user**, never on behalf of anyone (`IsCreatedBy`: `createdby` = `GetCurrentIdentityIdAsync`, no `createdonbehalfby`).
- **The Task's `sprk_intentkey` is a CreateTask intent of the stated source Action** (`IsCreateTaskRowOf`): the intent id of (Action, rule key, member key) for the stamped rule version or an earlier one, the same derivation as 413a-3's `IsCreateTaskRow`. A Task re-pointed at another Action, or given another member or rule key, keeps the key it was created with and fails.
- **The source Action exists**, read app-only. Its creator and its stamps are NOT required (coordinator correction, confirmed by uac-r2): source Actions include Actions a person records (FR-07, FR-19: docketed office actions, confirm closures).
- On any mismatch the close is 422 `rules.closure.stamp_mismatch` (`ClosureService.cs`, before the right seam), and `CompletionActionEnqueuer` refuses with `rules.completion.stamp_mismatch`. Nothing is written or enqueued.
- **Fold-in at merge:** `IsCreatedBy`, `IsCreateTaskRowOf` and `MaxRuleVersion` are the same predicates as 413a-3's `EngineTaskRow.IsAppCreated`, `IsCreateTaskRowOf` and `MaxRuleVersion` (branch t413a3, not merged; no dependency taken). When the branches meet, they fold into `EngineTaskRow` and `RefusalAsync` calls it.

### Block close (`ClosureService.ReadBlockPlanAsync`, `BlockPlan.Names`)
A sibling is closed only when the stored plan of the Task's run names it.
- **The run:** the Task's `sprk_runid`, read through `RunRecorder.ReadAsync`. It is believed only when `RunRecorder.IsTrustedRunOf` holds under the run's own pass key (intact: created and modified by the app user; not marked tampered; its run id, Action and right are the close's), and the stored plan hashes to the stored hash (`EvaluateActionJobHandler.StoredPlanOf`, made internal for this).
- **A member:** a CreateTask Task intent of the plan whose block id, member key and closure group are the row's, and whose CreateTask intent id from (Action, the PLAN's rule, member key) is the row's intent key.
- **Answers:**
  - an untrusted run (foreign writer, tampered, another right, hash mismatch, a non-run row at the id) is 422 `rules.closure.block_plan_untrusted`; nothing is written;
  - no plan (no run id, run gone, `PlanStored` false, or the plan does not name the Task) closes the Task alone and reports the siblings in the 200 (`siblingsNotClosed`, `siblingsNotClosedCode` `rules.closure.block_plan_unavailable`);
  - a row the plan does not name is left open and reported (`rules.closure.sibling_not_in_plan`), and is never asked about.
- The stored plan carries what is needed (`CreateTaskIntent.BlockId`, `MemberKey`, `ClosureGroup`, `IntentId`), so no new store.
- `TaskCloseResponse` gains `SiblingsNotClosed` and `SiblingsNotClosedCode` (additive, defaulted).

### uac-r2's nit
The unused `sprk_regardingevent` is dropped from `ClosureService`'s column set.

### Not built: the Task's intent key in a stored plan for every close (coordinator's optional addition)
The ask: the Task's intent key must also appear as a CreateTask intent in a trusted stored plan for the stated source Action. Not cheap by the stated rule, so not built:
- The only run read the block check has is the Task's own `sprk_runid`. That column is rewritten by later writes: a close writes its closure run id (so every repeat close, the retry path of a failed enqueue, would be refused), a held-change accept writes the held change's id, and 413a-3's recalculation restamps it. Using it for every close would refuse legitimate closes.
- Finding a run row for the Action independently needs a new read pattern: the run id is `RunRecorder.RunIdFor(action, right, passKey)` and the pass key is not known (`evaluate`, `interactive`, `frontdoor`, a recalculation or docket-build id), and the Action id sits inside `sprk_result` JSON, not in a queryable column.
- So the derived-key check plus the known limit below stands until the stamp field security ships. The block close already requires its plan to name the Task before any sibling closes.

### Known limits (until the next SpaarkeMaster after 1.3.9.0 field-secures the stamp columns)
- **`sprk_intentkey` is not field-secured.** The CreateTask intent id is computable, so a person with native Write on an app-created Task could re-point `sprk_sourceaction` AND set a matching intent key. `createdby` cannot be forged, so only engine-created Tasks within that person's Write reach are exposed. After this fix, rows already in a person's write reach can be mis-stamped natively; that is an integrity issue, not an escalation.
- **Block close after a held-change accept:** the accept rewrites the Task's `sprk_runid`, so its block close closes the Task alone and reports the siblings (`block_plan_unavailable`). Fails safe.
- **A run for another right:** a Task whose run is for another right than the one the close names is 422 `block_plan_untrusted` (fail closed).

### Found, not fixed (reported to the main session)
**409a K2 refuses every non-block engine Task.** The executor writes `sprk_memberkey` on every Task and `sprk_blockid` only for block members (`PlanExecutor.cs:322-323`; `EngineEventCreator.cs:216-219`). CycleSchedule renewal Tasks have a member key and no block id (`CycleScheduleEvaluator.cs:148`). K2 ("exactly one of member key / block id is 422 `block_mismatch`", `ClosureService.cs`) therefore refuses them, so renewal Tasks cannot be quick-closed. The fix needs a design call: which close rules apply to a non-block member (`ClosureRelease.FindMember` covers block members only). Not changed here. The auth tests' lone Tasks were made one-member blocks of their own group so they stay representable.

### Tests
**New or changed:**
- `ClosureServiceTests` (+12 facts and theories):
  - must-fire: a re-pointed source Action; a gone source Action; a person-created Task, member key changed, rule key changed; a row natively joined to the block (block id and member key changed, two rows); a sibling not in the stored plan; an untrusted run (foreign creator, foreign modifier, hash mismatch, another right);
  - fail closed: no stored plan (not stored, no run, no run id, Task not in the plan);
  - must-NOT-fire: a person-recorded source Action (person, on-behalf, not engine-stamped) still closes with its block; the untampered block close reads the run once; a lone Task reads no run;
  - K2 theory: the no-member-key case is now `stamp_mismatch` (no member key means no CreateTask intent).
- `CompletionActionEnqueuerTests`: must-fire for a re-pointed Action, a gone Action, a person-created Task, member changed, no intent key; must-NOT-fire for a person-recorded Action; the version walk.
- `ClosureTestRig`: intent keys, run ids, an app-created source Action, the app identity, and a run row with a real stored plan (`PlanMembers`, `PlanStored`, `RunExists`, `RunCreator`, `RunModifier`, `PlanHashOverride`).
- `ClosureAuthTests`: lone Tasks come from `ClosureTestRig.LoneTask`.

**Seeding proofs** (each mutation applied, built and run over `ClosureServiceTests`, `CompletionActionEnqueuerTests` and `ClosureAuthTests`, then restored with `git checkout`; `git diff` empty afterwards):

| Guard broken | Mutation | Tests that failed (of 100) |
|---|---|---|
| Intent-key match (`EngineTaskOrigin.RefusalAsync`) | the `IsCreateTaskRowOf` refusal made unreachable | 7: closure re-pointed sourceaction; Task rule-changed and member-changed; K2 no-member-key case; enqueuer re-pointed, member-changed, no-intent-key |
| Task created by the app user (`RefusalAsync`) | the `IsCreatedBy(task, app)` refusal made unreachable | 2: closure and enqueuer person-created Task |
| Block plan (`ClosureService`, `plan.Names`) | every candidate sibling treated as named | 2: `RowNativelyJoinedToTheBlock_IsNeverClosed`, `SiblingNotInThePlan_IsNeverClosed` |

Before the coordinator's correction, a fourth proof covered the now-removed Action-creator check: 4 failed (person and on-behalf in both suites).

**Gates (head of the code commits):**
- BFF build: succeeded, 0 warnings, 0 errors.
- `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter "FullyQualifiedName~Rules|FullyQualifiedName~Closure"`: 2977/2977 passed.
- Auth suite (`FullyQualifiedName~Sprk.Bff.Api.Tests.Auth`): 1416/1416 passed.
- ArchTests (full): 3431/3431 passed.
- `dotnet format whitespace . --folder --include <changed .cs> --verify-no-changes`: clean.


## 409a lone members: CycleSchedule renewal Tasks close alone (uac-r2 ruling, 2026-12-11)

uac-r2 approved the lone-member close for the K2 finding above, with one binding rule.

### The rule
A Task with a member key and NO block id closes alone only if the RELEASE says that member key is not a block member. Otherwise it keeps K2's 422 `rules.closure.block_mismatch`, so a real block member whose `sprk_blockid` was blanked natively does not escape its block's rules.
- **Where:** `ClosureService.cs`, step (4), and `ClosureRelease.BlockMembership` (`ClosureModels.cs`).
- **Inputs:** the rule key and member key the Task's intent key binds (`EngineTaskOrigin`), never the row's block column.
- **The release's definition** (`ReleaseMembership`):
  - `BlockMember` when any version of the rule the release holds lists the key in its `members`;
  - `NotBlockMember` when the release holds the rule at the Task's stamped version and no version lists the key;
  - `RuleUnknown` otherwise, which is refused.
  A release built without a membership answer never says `NotBlockMember` (fail closed).
- **Unchanged:** the `EngineTaskOrigin` check; the outcome must be in the Task type's catalog; a block id without a member key is still 422.
- **A lone close:** no block read, no run read, no siblings. The completion is recorded as for any close (`CompletionActionEnqueuer` files it without a block id or member key).

### Tests
- Must-fire: a real block member with its block id blanked is 422 `block_mismatch`, nothing written and the sibling left open; a lone member of a rule the release does not hold is 422 `block_mismatch`.
- Must-not-fire: a CycleSchedule renewal Task (`period:3/due`, no block id or closure group) closes alone, records its completion (`Enqueued`), and reads no block or run.
- Release: `ClosureRelease.From`'s membership over the committed release (every member is `BlockMember`; an unlisted key of a held rule is `NotBlockMember`; an unheld version or rule is `RuleUnknown`); a release without a membership answer never says `NotBlockMember`.
- Fails before the change: the must-not-fire fails on the previous `ClosureService.cs` (K2 refused it), 1 failed of 64.

**Seeding proof:** skipping the release lookup (any lone member closes alone) fails 3 of 105: the blanked-block-id must-fire, the unheld-rule must-fire and the K2 `dropMember: False` case. Restored; `git diff` empty.

**Gates:**
Gates at `463a451bce` (the lone-member and creator-person commits together; run with no edits in flight):
- BFF build: 0 warnings, 0 errors.
- `--filter "FullyQualifiedName~Rules|FullyQualifiedName~Closure"`: 2984/2984 passed.
- Auth suite: 1416/1416 passed.
- ArchTests (full): 3431/3431 passed.
- `dotnet format whitespace --verify-no-changes` on the changed `.cs` files: clean.
- The lone-member commit alone (`6369ca88a1`): build clean, Rules|Closure 2981/2981, auth 1416/1416.

### Known limits (until the release after SpaarkeMaster 1.3.9.0 secures the stamp columns)
- **Plan membership for single closes is not checked.** A lone close, like the target of a block close, is not matched against a stored plan. It rests on `createdby`, the derived intent key and the release's membership, for the reasons under "Not built" above.
- **A lone member's close mode and class are not consulted.** `FindMember` covers block members only, so a CycleSchedule Task is not checked for decision-only close or for a mandatory class needing Completed. The CycleSchedule intent carries both (`CloseMode`, `TaskClass`), and `cycle.CloseMode` / `InstructionCloseMode` may be `Decision`. Reported to the main session; not changed here.

## 409a K3: a Task the BFF created app-only for a person is that person's row (uac-r2 finding, 2026-12-11)

**The gap.** `EngineTaskOrigin.IsCreatedBy` admitted a person's own Task. The BFF creates `sprk_event` app-only FOR people (Office quick-create, the chat create, the child-records POST; `RecordCreatorPerson.cs`), with `createdby` = the application and an empty `createdonbehalfby`. So a person could quick-create a Task, natively patch the stamps and the computable intent key, and pass.

**The fix.** The app-created check also requires `sprk_createdbyperson` to be null.
- That column is field-secured and written only by the BFF.
- The engine creates its Tasks as the system principal with no requester (`EngineEventCreator`, `RecordCreationPrincipal.ForSystem()`), so its rows never carry it.
- It is read in `EngineTaskOrigin.TaskColumns`, which both the closure's and the enqueuer's column sets spread.
- The predicate keeps the same shape as 413a-3's `EngineTaskRow.IsAppCreated`, which takes the same rule separately, so the two fold together at merge.

**Tests:** must-fire on close (422 `stamp_mismatch`, nothing written) and on enqueue (refused, nothing claimed); the column is in the read set.

**Seeding proof:** dropping the check fails 2 of 108: the close and enqueue must-fire tests. Restored; `git diff` empty.

**Known limit, updated.** This replaces the `sprk_intentkey` limit stated above, until the release after SpaarkeMaster 1.3.9.0 secures the stamp columns. A person's own app-created rows are now refused. Rows the application created for nobody (inbound mail, background jobs, AI) and engine-created Tasks within a person's native Write reach can still be converted: re-pointed, with a matching computable intent key. That is an integrity issue of rows the person could already write, not an escalation.

## 409a lone members: close mode and class (uac-r2 ruling, 2026-12-11)

uac-r2 approved the check this file's lone-member section listed under "Found, not fixed". That item is now fixed.

### The rule
The release answers, per (rule, version, member key), the close mode and class a CycleSchedule gives its Task (`ClosureRelease.FindLoneMember`, `ClosureLoneRule`; `ClosureModels.cs`), the way `CycleScheduleEvaluator` plans them:
- `period:{n}/due` takes `closeMode`;
- `period:{n}/grace` takes `closeMode`, only when grace is a tier;
- `period:{n}/instruction` takes `instructionCloseMode`, only when the rule declares an instruction Task;
- every Task takes the rule's `class`.

The answer is read at the Task's OWN version, the one its intent key binds (`EngineTaskOrigin.OwnVersionOf`). Held versions that disagree never mix: v1 Quick and v2 Decision answer v1 for a Task created at v1.

### The refusals (`ClosureService.cs`, the lone branch of step 4)
- **No answer** (no entry, not a CycleSchedule Task key, or the own version not held): 422 `rules.closure.member_unknown`, the block path's code for a member the release does not resolve.
- **Decision mode:** `rules.closure.decision_member` (400), single and bulk.
- **Mandatory, closed other than Completed:** `rules.closure.needs_confirm` (400).

**Codes, a deviation from the brief.** The brief named `rules.closure.decision_required` and `rules.closure.outcome_not_allowed` at 422 and said to reuse existing codes, "the same code as for block decision members". Neither named code exists. The block members' codes are `decision_member` and `needs_confirm` at 400 (design 8.7), so the lone path reuses those codes and that status: one Task kind, one answer. If 422 is wanted, both paths should move together.

### Tests
- **Must-fire:** Decision mode (single and bulk); Mandatory closed as NotApplicable; no answer; own version not held.
- **Must-not-fire:** a Quick, non-mandatory renewal closes (the earlier test); a Mandatory Task closed as Completed closes; disagreeing versions are answered at the own version and close.
- **Release:** `From` over the committed release's 12 CycleSchedule rules (due, grace, instruction, another version, malformed keys) and over a block rule (null).
- **Fails before:** all 5 must-fire cases fail on the previous `ClosureService.cs`.

**Seeding proof:** replacing the release answer with a fixed Quick, Recommended rule fails 5 of 116, the must-fire cases above. Restored; `git diff` empty.

**Gates at `41e7f21459`** (no edits in flight):
- BFF build: 0 warnings, 0 errors.
- Rules|Closure: 2992/2992 passed.
- Auth suite: 1416/1416 passed.
- ArchTests (full): 3431/3431 passed.
- Format: clean.

### Known limit
After a recalculation restamps a Task to a later version and the release no longer holds its own version, its lone close is 422 `member_unknown` (fail closed, as ruled).
## 409b: the confirm route (2026-12-11)

`POST /api/rules/tasks/{taskId}/confirm`, body `{ rightId }`. Filters in 409a's order: `RequireInternalCallerAsync`, then the caller's Write on the Task (`AddRecordRouteAccessAuthorizationFilter("write", "sprk_events", "taskId")`). No new endpoint file (`RulesClosuresEndpoints.cs`; the ledger count stays 168, its comment names the route). Built on what the notes say is built today: the claim row task 402 creates is the Task row. **Q-402-2 is not decided here.**

### Before -> after

| | Before | After |
|---|---|---|
| A Pending `Confirm:` item | No route turned it into its Task | The route does, in one row-version-conditional write through `EngineEventWriter.ConfirmAsync` (new `EngineRunKind.Confirmation`), with the Task's name, type code, base/due/final dates (the `CreateTaskHandler.EffectOf` the create path now also uses, so create and confirm cannot drift), the assignee (task 404 decision, made inside the writer so the caller guard needs no new allowance beyond `ConfirmAsync`), `sprk_confirmationstate` Confirmed, and a provenance entry (`confirmedBy`) |
| The confirmer | Not recorded | Recorded on a run row of this application (see below); the provenance entry is display only |
| Repeat confirm | n/a | 200 `repeated: true`, nothing written |

Order in `ClosureService.ConfirmAsync`: shape (400), item read (404), engine-stamped / source Action (422), `EngineTaskOrigin.RefusalAsync` (422 `stamp_mismatch`) BEFORE the right seam, right seam (production default Unavailable -> 503, B2; mismatch -> uniform 404), state (Confirmed -> 200 repeat; not Pending -> 409 `not_pending`; not Yellow -> 422 `not_confirmable`), stored plan read exactly as the block close reads it (`ReadStoredPlanAsync`: untrusted -> 422 `plan_untrusted`, not stored -> 409 `plan_not_stored`), the plan's own CreateTask intent (422 `intent_not_in_plan`), the confirmer record, the write (conflict -> 409 `row_changed`; refusal `not_held_item` -> 409 `not_pending`). A fault anywhere answers 503 `unavailable`. The body never carries a plan or a person; the confirmer is the authenticated caller (`Closer(http)`).

The writer refuses a row that is not a held item in the read the write is bound to: Pending, Yellow, open status and active state, and no type code, due date, final due date or base date (a person-entered value is never overwritten). The row's stamps and `sprk_runid` are NOT rewritten, so a later block close still finds its plan.

### Binding for 406 (ip-contract-alignment 19.1): who confirmed, where a person cannot write

uac-r2 ruled the field provenance on `sprk_event` is not enough (anyone with Write on the event can PATCH it). The confirmer is recorded on a `sprk_processingjob` row of the rules run kind, which this application alone creates and last modifies (person roles hold Read), proved by the existing `RunRecorder.IntegrityOf`:

- `RunRecorder.RecordConfirmationAsync(actionId, rightId, RunConfirmation)` goes through the recorder's own `StartAsync` (the one create site, owner rule and integrity read; the only change there is the row name) and `FinishAsync` (Completed). No new table, no new column, no new create site: `RulesRunState` gained one optional `Confirmation` block (`ConfirmedBy`, `IntentId`, `TaskId`, `RuleKey`, `RuleVersion`, `PlanHash`). The row id is deterministic over (Action, right, `confirm|intent|confirmer`), so the same person confirming twice is one row; the name is `Rules confirmation {intentId}` (the lookup key). The Action id is the state's `ActionEventId`.
- It is recorded BEFORE the Task write, so a confirmation with no record answers nobody (fail closed), and a record with no confirmation is never current.
- `RunRecorder.ConfirmerOfAsync(intentId)` is the app-only reader for 406. It answers only from rows that are intact (`IntegrityOf`), Completed, hold this intent's confirmation, with the pass key consistent with the confirmer, AND are still current. Provenance is ignored. Several current rows naming the SAME user give that user; rows naming DIFFERENT users give null (never one of them).
- **Staleness** (uac-r2): a row is current only while the Task row still carries the recorded intent key, rule key, rule version and source Action, is still Confirmed, and its creating run (`sprk_runid`) still holds the recorded plan hash (`PlanJson.Hash` of the stored plan the confirm read). Restamped, re-opened, re-planned, run changed, or deleted -> null.
- Rows a person wrote or modified (created, modified, on-behalf) are not trusted and are skipped, so a person can neither name themselves nor displace the genuine confirmer.

### Tests (all added; none removed)

`ClosureConfirmServiceTests` + `ClosureConfirmerTests` (64 cases together; service: happy path writes type, dates, assignee, Confirmed, provenance, keeps run id, one write; repeat; origin before right and before plan read for person-created, `sprk_createdbyperson` set, on-behalf, re-pointed source Action, source Action gone, member/rule changed, no intent key; non-Pending; Red; pre-filled value; production right 503; mismatch 404; plan not stored / run gone / untrusted / intent not in plan / block, group, version differ; fault 503; conflict 409; deleted 404; touches only the item), `ClosureConfirmerTests` (genuine -> confirmer; repeat adds no row; same user twice -> user; two users -> null; PATCHed provenance ignored; no run row -> null; person-created/modified/on-behalf rows -> null; forged row -> null; not Completed -> null; 8 stale cases -> null; the row is the application's), `EngineEventWriterConfirmTests` (one write, route refusals, malformed shapes, identity checks, not-held-item cases, conflict), and 10 auth tests in `ClosureAuthTests` (200, repeat, Read-only 403, no rights uniform 404, access-check fault/timeout, external/contact/lookup-fault 403, anonymous 401, production right 503 after the filters, thrown fault 503, plan not stored 409). ArchTests: `ConfirmAsync` has its own allowance row in the writer caller guard (Q6) with must-fire and must-not-fire controls.

### Seeding proofs (each applied, built, run, restored; `git diff` of the file empty afterwards)

| Mutation | Result |
|---|---|
| `EngineTaskOrigin.RefusalAsync` skipped in the confirm | 8 failures (origin theory, plus the auth suite stayed green as it should) |
| `IsHeldItem` (writer) and the service Pending check removed | 14 failures (not-held-item cases, non-Pending, pre-filled value, ordinary Task, refusal-records-nothing) |
| `IntegrityOf` check removed in `ConfirmerOfAsync` | 5 failures (created, modified, created-on-behalf, modified-on-behalf, no-modifier rows) |

### Gates

Build 0 warnings 0 errors. Unit `Rules|Closure|Auth`: 4910 passed. Full ArchTests: 3442 passed (a first run failed the three create/owner censuses because a second create site was added in the recorder; fixed by reusing `StartAsync`/`FinishAsync` instead of bumping a count). `dotnet format whitespace --verify-no-changes` on every changed .cs: clean. `dotnet list package --vulnerable --include-transitive`: none. Publish (Release, framework-dependent): 44,404,528 bytes zipped (42.3 MB, Optimal), 150,116,186 bytes unzipped (143.2 MB); 409a measured 43.25 / 142.73 MB, so the change is within noise (well under +5 MB); measured against 409a's number, not a fresh master build.

### Component justification (CLAUDE.md 11) and placement (10)

Existing: `ClosureService` (origin, right seam, stored-plan read), `EngineEventWriter` (single engine write route, 409a's `CloseAsync` pattern), `RunRecorder` (run row, integrity). Extension: all three extended; the confirm is a partial of `ClosureService`, the write an `EngineEventWriter` member, the record a partial of `RunRecorder`. No new table, column, DI registration, package or background work. Cost of doing nothing: held items could never become Tasks, and 406 could only trust a column a person can PATCH.

### Known limits

- Manual (Red, "Review:") items are not confirmable here: 422 `not_confirmable`. A conservative reading; decide with Q-402-2.
- The production right source is Unavailable, so the route answers 503 in production until a real right source lands (B2, same as 409a).
- A held item created by an interactive commit has no stored plan: 409 `plan_not_stored`.
- A held item that already carries a type code or date is refused (409 `not_pending`).
- (Superseded by the uac-r2 pass 1 fix below: the record is now completed only after a `Written` result, so a failed write leaves no Completed record and no second-confirmer limit.)
- `sprk_runid` is kept, so the confirmation run id (`ConfirmationRunId`) appears only in the provenance, the same accepted side effect as 409a Q3; it is not a run row.
- **Question, no behaviour change (notes line ~91):** whether `CloseMode.Confirm` members need this confirm. Design 8.7 describes the `confirm` close mode as a facts dialog creating a new Action, not the Pending-item confirm; neither the notes nor 8.7 settles whether a Confirm-mode member may be quick-closed. Owner/coordinator decision needed.

### 409b follow-up: Confirm-mode members (owner decision 2026-12-12)

Owner decision 2026-12-12: confirm-mode members may be quick-closed until 408's interactive commit (the confirm dialog) works in production; then quick close of a confirm member is refused 400 `confirm_member`, mirroring `decision_member` (design 8.7, "the rule sets the minimum"). Until then Confirm-mode Tasks close as Quick ones do. The behaviour is pinned by `ConfirmModeMember_StillQuickCloses` (block and lone), so the later change is a deliberate test edit; the code comment sits at the close-mode checks in `ClosureService`. (A `confirm_member` refusal was built and verified earlier the same day, never committed, and dropped on this decision.)

## 409b uac-r2 pass 1 (4b65eb8f3a): FIX, all in the confirmer record (2026-12-12)

The route's access control was judged sound. Fixed on top of 1787dc86b8:

- **F2-1 (someone recorded for a confirmation that never happened).** (a) The service now applies the writer's whole held-item test (`EngineTaskOrigin.IsHeldItem`, moved there so the writer and the service share ONE test; the writer's call is unchanged in effect) before it records anyone, and reads the date columns for it. (b) The record is split: `BeginConfirmationAsync` (the recorder's `StartAsync`, InProgress) before the write, `CompleteConfirmationAsync` (`FinishAsync`, Completed) ONLY when the write result is `Written`; `ConfirmerOfAsync` ignores non-Completed rows. A refused or conflicted write leaves an open row and no answer. (c) `ConfirmationPassKey` now holds the rule key, rule version and plan hash, so a resumed row cannot keep an earlier attempt's values; `IsConfirmationOf` compares all three.
- **F2-2.** `ConfirmerOfAsync` answers null for the whole call on any fault (rows, the Task read, the creating-run read); only a not-found Task, or a row at the run id that is not this application's, counts as "not current". A lookup that reaches `ConfirmationRowCap` (50) answers null.
- **Tests (must-fire):** writer refusal then native Confirmed -> null; writer conflict then native Confirmed -> null; every refused confirm (not pending, Red, pre-filled date/type, plan not stored, right mismatch) leaves NO Completed row (asserted on the recorder rows); another plan is another row and swapped stored values are no answer; two current users with a fault reading one -> null; row cap -> null.
- **Seeding proofs (applied, run, restored):** completing at Begin (Written-only finish removed) -> 2 failures; plan hash dropped from the pass key -> 1 failure; any fault read as "not current" -> 1 failure.
- **Known limits (uac-r2):**
  - **K4:** the right seam has no caller identity, so a user walled off the right but holding Write on the Task can confirm. The values equal the Auto gate's, so there is no escalation, and it is latent (production answers 503 until the right source lands). Decide whether the real source is caller-scoped when the right link lands.
  - **K2:** a TOCTOU on the origin facts (intent key, source Action, run, block, group are not re-checked in the writer's read). Bounded by the stamps not being field-secured; `IsCurrentAsync` answers stale afterwards.
  - **K2:** a re-open followed by a native re-confirm revives an old record. It closes when `sprk_confirmationstate` is field-secured; added to the planned post-1.3.9.0 FLS set (`task-700-dev-apply-plan.md`, K3 section).
  - A crash between the `Written` result and the completion leaves the record InProgress: the Task is confirmed and nobody is attributed (fail closed). A repeat confirm never completes a record (that would let a native Confirmed complete one).

### 409b uac-r2 pass 2 (8f55fb02b7): FIX, small (2026-12-12)

- **F1:** a fault completing the record after `Written` no longer answers 503 (the Task IS confirmed, and the retry would be a `Repeated` no-op that never records the confirmer). The service answers 200 `repeated: false`, leaves the record InProgress (it never answers, fail closed) and logs an Error "confirmed, confirmer not recorded" with the item id only. A cancellation still propagates. This replaces the "crash between Written and completion" limit above for faults; a process crash there still leaves nobody attributed.
- **K2 (snapshot):** `ConfirmerOfAsync` reads each distinct Task and each distinct creating run ONCE per lookup and judges every row against that snapshot; a native flip mid-lookup can no longer split the rows.
- Tests: completion fault -> 200, no Completed row, null, Error logged by item id (seeding proof: catch removed -> that test fails); cancellation propagates; one Task read and one run read per lookup with two rows. Nit: `RulesRunState` now names `BeginConfirmationAsync`.
