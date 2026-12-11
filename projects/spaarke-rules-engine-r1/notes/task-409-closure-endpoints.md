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
