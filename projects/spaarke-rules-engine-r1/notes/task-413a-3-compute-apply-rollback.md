# Task 413a-3: recalculation compute, apply and rollback (non-secure `sprk_event` Tasks)

> spaarke-rules-engine-r1 task 413, sub-slice 413a-3 (FULL rigor). Binding design: `notes/task-413-design-escalation.md` (D1–D8, the 413a decisions, the uac-r2 answers), `notes/task-413a-1-due-date-and-expected-current.md`, `notes/task-413a-2-change-set-store.md`. Branch `work/spaarke-rules-engine-r1-t413a3`. Out of scope: the job, the release handler, DI registration (413a-4); approval and four-eyes (413b); secure storage (413c); the change-set owner (413a-2b, D6).

## 1. What was built

| Piece | Where | What |
|---|---|---|
| D8 model | `Services/Rules/Recalculation/ChangeSet.cs` | `ChangeSetStamp` (rule version, release, content hash; engine and calendar versions when set). `RecalculationChangeSet.ReleaseId` (required). On a Changed item: `NewRuleVersion`, `NewContentHash`, `BeforeStamp`; `NewStamp(release)` and `EarlierStamp()`. `Problem()`: a changed item needs both stamps, writable; a created or superseded item carries none; the set needs its release; the changed items of one Task agree on key, intent and stamps. |
| D8 report | `ChangeSetReport.cs` | Schema `spaarke.rules.recalculation-report/2`: `releaseId`, and per changed line `newRuleVersion`, `newContentHash`, `beforeStamp`. A `/1` report is not read. `Read` returns `ChangeSetReportContent(ReleaseId, Items)`; `ChangeSetStore.LoadAsync` takes the release from it. |
| Compute | `RecalculationService.ComputeAsync` | See section 2. |
| Apply | `RecalculationService.ApplyAsync` | See section 3. |
| Rollback | `RollbackService.RollbackAsync` | See section 4. |
| K3 check reused | `UpdateFieldHandler.HeldSecureReasonAsync` (now `internal`) and `HeldSecureAsync` (new, returns `HeldSecureAnswer(Reason, Roots)`) | The same check, not a copy: `HeldSecureReasonAsync` is `HeldSecureAsync(...).Reason`. The only change is that the secure-root branch returns the roots it found. |
| C1 caller guard | `tests/Spaarke.ArchTests/EngineEventWriterCallerGuardTests.cs` | `AllowedOutsideTheEngine = [RecalculationService]`: a named type, never a namespace. The guard also asserts the exemption is armed and that the type calls `CreateAsync` alone. |

No DI registration, endpoint or package (413a-4 registers), so no publish-size or CVE delta for this slice.

## 2. Compute (`RecalculationService.ComputeAsync(runId, inputs)`)

- **Input seam.** `RecalculationInput(ActionId, OutcomePlan, ReleaseId)` per Action, already evaluated; 413a-4's job evaluates. Refused (ArgumentException) when: there is no run, no input, an Action appears twice, the inputs name more than one release, or a plan is another Action's.
- **Read.** App-only: `sprk_event` where `sprk_sourceaction` = the Action and `sprk_source` = Engine, top 5,001. More than 5,000 rows is one error for the Action.
- **What is a plan's Task (decision 1).** An engine-stamped row with a member key whose `sprk_intentkey` is the CreateTask intent id of its rule key and member key, for some version from 1 up to its stamped rule version (capped at 1000).
  - The walk back is needed because the intent key belongs to the version that created the Task and is never rewritten, while a recalculation stamps a later version. The first test run caught this: without it, a Task moved once is never matched again (seeding M6).
  - Not matched: an UpdateField claim row (another kind), a held-change Task (`hfc:` key) and the D7 claim-only row (no member key).
  - Two rows under one key is an error, and nothing is decided for that key.
- **Diff (decision 2: dates only).**
  - A Task: `sprk_duedate` from the intent's due date and `sprk_finalduedate` from its final due date. A system Action: `sprk_basedate`.
  - A date the plan leaves empty is never cleared.
  - A moved column is one Changed item, with the new version, the hash and the Task's earlier stamp (D8). A Task with no moved column is counted unchanged.
  - Listed, never applied: an intent with no Task (Created) and an open Task the plan no longer has (Superseded).
  - A closed Task (statecode not 0) or one Pending confirmation is matched but never moved: counted unchanged if it is still planned, and not superseded.
- **Secure (uac-r2 D2, K3, U-22).**
  - The Action is checked first with `HeldSecureAsync`. If it is secure, Restricted or undecidable, all its items go to `SecureWaiting` and none of its counts are kept.
  - Otherwise each matched Task with an item or an unchanged count is checked. A secure Task's items go to `SecureWaiting`, and it counts in neither unchanged nor errors.
  - Partitions: one per distinct secure root. A secure answer with no root counts as one partition keyed by the source Action.
  - Nothing else about a secure Task is kept: no id, no value, no row.
- **Deterministic.** Actions are processed in id order. Items are sorted by kind, source Action, rule key, member key, then column (ordinal). The same input under the same run id gives a byte-identical report, whatever order the rows come back in (tested). No column was added.
- `HeldCount` is 0 at compute; holds happen at apply.

## 3. Apply (`RecalculationService.ApplyAsync(changeSet, correlationId)`)

- Refused whole, with nothing written, when the set fails `Problem()` (`rules.recalc.invalid`) or is too large (`rules.recalc.too_large`).
- **Each Changed item** goes through `UpdateFieldHandler.WriteFieldAsync`:
  - route `(Recalculation, changeSet.RunId)`, stamp `NewStamp(ReleaseId)`;
  - `ExpectedCurrent = Before` (decision 3), `SourceActionId` = the item's source Action, derivation `Recalculation run {id}` (ids only).
- **Outcomes.**
  - A manual value is held: `manual_value` and a held change.
  - A value changed since compute is held: `engine_write.changed_since` and a held change, through the same path, with the K3 check first.
  - A hold on a secure target is `HeldSecureWaiting` and raises no held change.
  - A row-version conflict is retried up to 3 times, then reported as `rules.recalc.still_changing`.
- **D7 claim.** When every item of a Task ended Written, Held or HeldSecureWaiting, one `EngineEventCreate` is made through `IEngineEventCreator.CreateAsync`:
  - filed under the source Action, with the new-version intent id;
  - only `sprk_eventname` = `Recalculation claim ({ruleKey})`;
  - `IsTask` false (unassigned), AutoCreated / Green, the new stamp;
  - no member key, block id, closure group, dates or description.

  A claim already held (the Task itself when the version did not change, or a repeat) is fine. A refusal is reported. An undecidable check throws `rules.recalc.claim_unavailable`, so the run is retried; every write it made is a repeat on the retry.
- The claim is written for a held Task too: the Task stays the new version's Task, and otherwise the next `rules.evaluate` would create a duplicate.

## 4. Rollback (`RollbackService.RollbackAsync(changeSet, rollbackRunId, correlationId)`)

- Route `(Recalculation, rollbackRunId)`. An empty rollback run is refused (`engine_write.route_unknown`).
- Each Changed item is written back to its before-value with `ExpectedCurrent = After` and `EarlierStamp()` (rule version, release, hash, engine and calendar versions), through the same `WriteFieldAsync` path.
  - A field changed since the apply is held (`changed_since`, a held change under the Task's own source Action), never overwritten.
  - A field the apply had held still holds its before-value, so the write is a repeat and is Written.
- **Empty before-value (main-session decision).** Not rolled back. It is reported per item as `rules.recalc.rollback_empty_before` (state `EmptyBefore`), counted, logged with ids only, and never cleared.
- The D7 claim rows are kept, so a re-evaluation stays AlreadyApplied (tested).

## 5. Tests

`tests/unit/Sprk.Bff.Api.Tests/Services/Rules/Recalculation/`:

- **`RecalculationTestWorld.cs`** (new). An in-memory `sprk_event` table with row versions. Tasks are created by the real `PlanExecutor` + `CreateTaskHandler` and written by the real `EngineEventWriter` (trust-order guard), `UpdateFieldHandler` (K3 check) and `HeldFieldChange`. One in-memory intent-key alternate key holds every claim, through the real `EngineEventCreator.BodyOf`. The Secure Record setup is the one `UpdateFieldHandlerTests` uses.
- **`RecalculationServiceTests.cs`** (new, 24 tests including theory rows):
  - acceptance 1: an anchor change gives before/after items with the stamps; a release change lists created and superseded items and counts unchanged ones;
  - acceptance 2 and D7: apply moves the Task, stamps v2 and writes the claim-only row (shape checked column by column);
  - **must-fire:** a re-evaluate after the version bump creates nothing new;
  - its **control:** without the apply, the same re-evaluate does create a duplicate;
  - the next recalculation finds exactly one match;
  - undo is not stopped by the claim row or by the moved Task;
  - a repeated apply writes nothing new;
  - negative: a manual due date is not overwritten (held change under the Task's own source Action);
  - a value changed since compute is held as `changed_since`;
  - acceptance 3: rollback restores the values and the earlier stamp, keeps the claim, and a re-evaluate after it stays AlreadyApplied;
  - negative: a Task edited after the apply is held, not rolled back (its other column is still rolled back);
  - an empty before-value gives `rules.recalc.rollback_empty_before`, counted and not cleared;
  - **secure must-fire** (4 shapes: Task owned by the Secure team, filed under a secure matter, Restricted; source Action secure). The target is counted (1, 2), and neither value nor the Task id appears in the report, the stored row or blob, the log, or any other row. Nothing is written or created;
  - partitions: 2 matters plus 1 rootless Task gives 3 partitions and 8 items, with only the ordinary Task listed;
  - an ordinary target is listed as before;
  - **determinism:** byte-identical report with reversed row and input order;
  - matching ignores held changes and claim rows;
  - created and superseded items are never applied;
  - invalid or too-large sets are refused by apply and rollback;
  - invalid compute inputs are refused;
  - code lengths.
- **413a-2 tests updated for D8:**
  - `ChangeSetTestSupport` (stamps, `ReleaseId`, `Of`, `ChangedItem`);
  - `ChangeSetModelTests`: +4 invalid-item cases (no earlier stamp; an earlier stamp with no release; a malformed new hash; a blank new version), +3 invalid-set cases (no release; an over-long release; one Task's items disagreeing on their stamps), and the reflection guard now lists the D8 members and checks that `ChangeSetStamp` is ids and hashes only;
  - `ChangeSetStoreTests`: +2 load tampers (a `/1` report; a changed line without its earlier stamp).
- **`tests/Spaarke.ArchTests/EngineEventWriterCallerGuardTests.cs`:** the named exemption, an armed check, and a create-only check.

Fail-before: the first run of the new tests failed 4 of 74. Two were test errors, which I fixed: the column order of the anchor test, and the reflection guard seeing the private `HasStamps` property, now a method. Two were a real defect: a Task moved by a recalculation was never matched again (`TheNextRecalculation_FindsExactlyOneMatch…`, `OnlyAPlansTasks_AreMatched…`). The matching fix made all 74 pass; seeding M6 re-proves it.

## 6. Seeding proofs

Method: each mutation is applied with perl to `RecalculationService.cs`, then the `Rules.Recalculation` suite (74 tests) is run. The file is then restored from `git show HEAD:` and checked with `cmp`; all six restores were equal. Afterwards `git checkout` restored the CRLF working-tree form, and `git status` is clean.

| # | Mutation | Failed (exactly) |
|---|---|---|
| M1 | Apply's expected current set to null | 1: `Apply_ExpectsTheBeforeValue_AValueChangedSinceComputeIsHeld_NotOverwritten` |
| M2 | Rollback's expected current set to null | 1: `Rollback_OfATaskEditedAfterTheApply_IsNotRolledBack_AHeldChangeIsCreatedInstead` |
| M3 | Task-level secure check disabled | 4: the secure must-fire for the three Task shapes (Restricted, secure matter, Secure team) and `SecurePartitions_…` |
| M4 | Action-level secure check disabled | 1: the secure must-fire for "the source Action is owned by the Secure Record owner team" |
| M5 | D7 claim write skipped | 6: `MustFire_AReEvaluationAfterAVersionBump_CreatesNothingNew…`, `Apply_UpdatesTheTasks…ClaimOnlyRow`, `Rollback_Restores…KeepsTheClaim`, `Undo_IsNotStopped…`, `ARepeatedApply…`, `Apply_DoesNotOverwriteAManualDueDate…` |
| M6 | Matching takes the stamped version only (the defect the first run found) | 2: `TheNextRecalculation_FindsExactlyOneMatch…`, `OnlyAPlansTasks_AreMatched…` |

The duplicate-creation control (`Control_WithoutTheApply_…DoesCreateADuplicate`) passes in every run. It is the "can fail" half of the must-fire test: the executor really would create a second Task without the claim.

## 7. Verification (at 11bd07a094)

| Gate | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api/` | Build succeeded, 0 warnings, 0 errors |
| `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter "FullyQualifiedName~Rules\|FullyQualifiedName~RecordCreation"` | 3546 passed, 0 failed |
| `dotnet test tests/Spaarke.ArchTests` (full) | 3418 passed, 0 failed |
| `Rules.Recalculation` slice | 74 passed (4 failed on the first run, see section 5) |
| `dotnet format whitespace . --folder --include <12 changed .cs> --verify-no-changes` | Clean (CRLF fixed in the new test world before commit) |

No DI, endpoint, package or background-work change, so the publish-size delta is 0 by construction (413a-4 registers the services).

## Locations (file:line at 11bd07a094)

- Compute: `Services/Rules/Recalculation/RecalculationService.cs:125` (`ComputeAsync`); plan-Task test `:439` (`IsCreateTaskRow`), cap `:472`.
- Apply: `RecalculationService.cs:210` (`ApplyAsync`); shared write `:248` (`WriteAsync`); D7 claim `:291` (`ClaimAsync`).
- Rollback: `Services/Rules/Recalculation/RollbackService.cs:38` (`RollbackAsync`).
- Codes: `RecalculationService.cs:14` (`RecalculationCodes`).
- K3 reuse: `Execution/Outcomes/Fields/UpdateFieldHandler.cs:72` (`HeldSecureAnswer`), `:293` (`HeldSecureReasonAsync`), `:300` (`HeldSecureAsync`).
- D8: `ChangeSet.cs:41` (`ChangeSetStamp`), `:127` / `:130` (`NewStamp` / `EarlierStamp`), `:218` (`ReleaseId`); `ChangeSetReport.cs:18` (schema `/2`).

## 8. For uac-r2 (the diff goes to uac-r2 before merge)

1. **The claim-only row kind (D7)**: `RecalculationService.ClaimAsync`. It is a new engine row on `sprk_event`, created through the one server create (`EngineEventCreator`, so the owner, filing and Access Permission come from the source Action as for every engine row). Its columns are a name only; it is not a Task, so it is unassigned.
2. **The stamp fields (D8)**: `ChangeSetStamp`, the three Changed-item members, `ReleaseId` and the `/2` report. They hold ids, versions and hashes only. The report is written only for non-secure items.
3. **The C1 caller-guard entry**: `EngineEventWriterCallerGuardTests.AllowedOutsideTheEngine = [RecalculationService]`. It names one type, not a namespace, and is checked to call `CreateAsync` only. The engine update route is still reached only through `UpdateFieldHandler.WriteFieldAsync`, which is inside `Services/Rules/Execution`.
4. **`UpdateFieldHandler.HeldSecureReasonAsync` became `internal`**, plus `HeldSecureAsync`, which returns the roots. The logic is unchanged apart from returning the roots; its existing tests pass unchanged.
5. **Compute reads all engine rows of an Action app-only** and checks each matched Task with the K3 check. A secure Task is only counted (D2). The must-fire test covers four secure shapes and finds neither value nor the Task id in any report, stored row, stored blob, log, held change, claim or other row.

## 9. Open questions and known limits

1. **Undo has no claim-row marker.** D7 says "undo ignores it, the way it ignores UpdateField claim rows, using the same marker". `UndoService` has no such marker. It lists every untouched engine row whose `sprk_sourceaction` is the completion Action, UpdateField claim rows included, among the rows it may cancel. The claim-only row is treated exactly as those are: it is untouched (tested), so it never makes an undo refuse, but it is listed among the cancellable rows. Excluding it from `Rows` would need a new marker in `UndoService` (task 403's area). **Main session to decide** whether that is wanted; the cancel write itself still waits on Q-404-2.
2. **Defect path, not fixed here (a decision is needed): a version bump that moves no date writes no claim.** Decision 2 applies only date changes, and a Changed item must change a date. A matched Task whose dates are unchanged under the new rule version is counted unchanged, gets no item and so no new-version claim. The next `rules.evaluate` of that Action then creates a duplicate Task for the new intent id. Options:
   - (a) A claim-only item kind (listed, applied as the D7 claim only).
   - (b) Apply writes the claim for every matched Task whose new intent id differs. This needs the unchanged matches stored, which is a model and report change.

   **Recommendation: (a).** Not built here, because it changes the change-set model again (uac-r2).
3. **Apply does not restamp the engine and calendar versions.** D8 lists rule version, content hash and release for the new stamp, so the Task keeps its earlier engine and calendar versions after apply. Rollback writes back the earlier stamp in full.
4. **K3 cost.** Compute runs one K3 check per matched Task and one per Action, several reads each. 413a-4's job should page Actions.
5. **Matching walks intent-id versions 1 to the stamped version, capped at 1000.** Rule versions are small integers and only grow.
6. **Store retry known limit (413a-2 open question 4)** stays harmless: compute is deterministic per run id (tested).
7. Not in this slice: the job, the release handler, DI (413a-4); approval, the Decision Record and four-eyes (413b); secure storage (413c); `sprk_createdbyperson`; the change-set owner (D6, 413a-2b; `ChangeSetStore` ownership untouched).
