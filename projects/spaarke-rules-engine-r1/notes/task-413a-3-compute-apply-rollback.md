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
  - A Task that is not open work (status not in `EventStatusCode.IsOpenWork`: Completed, Closed, Cancelled and so on; or statecode not Active; or a status not read) or one Pending confirmation is matched but never moved and never superseded. Under a new version it gets a ClaimOnly item (D12, section 11); otherwise it is counted unchanged.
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
6. **D9, the undo exclusion**: `UndoService.DecideAsync` leaves out rows where `IsUntouchedClaimOnlyRow` is true, that is `ClaimOnlyRow.Is(row) && IsUntouched(row)`. The predicate lives in `Services/Rules/Execution/ClaimOnlyRow.cs`, and the D7 create uses the same class (`ClaimOnlyRow.Create`). It is narrow: an engine stamp, AutoCreated, the exact name `Recalculation claim ({ruleKey})`, and no member key, block id, closure group, event type, assignee, dates or description. A touched claim-only row is still in the set, so the undo is refused (fail closed). Undo now reads the extra columns the predicate needs.
7. **D10/D11 model and report**: the `ClaimOnly` kind (no column, dates or earlier stamp); `NewEngineVersion`/`NewCalendarVersion` on Changed and ClaimOnly items; `claimOnlyCount` and `claimOnly` lines in the `/2` report. Versions and hashes only. A secure Task's ClaimOnly item is only counted (tested).

## 9. Open questions and known limits

The first pass's three questions (undo marker, version bump with no date change, engine/calendar restamp) were decided as D9–D11 and built (section 10).

1. **Decided as D12 and built (section 11):** a closed, completed or Pending matched Task under a version bump is claimed, never moved.
2. **Known limit (D11): a version the plan does not name is not cleared.** The writer cannot clear a stamp column. If the plan at compute names no engine version or no calendar (`CalendarStampOf` gives null for none or over 50 characters), apply leaves the Task's earlier one in place. Rollback likewise cannot clear a version the earlier stamp did not have. Every evaluation sets the engine version, so in practice this is the calendar version only.
3. **Known limit (D10): the `sprk_rulesimulation` row has no claim-only count column.** ClaimOnly items are counted in the report (`claimOnlyCount`, checked on read) and on the set (`ClaimOnlyCount`), not on the row. A claim-only Task is not counted as unchanged either. A row column would be a schema change, which was not asked for.
4. **K3 cost.** Compute runs one K3 check per matched Task and one per Action, several reads each. 413a-4's job should page Actions.
5. **Matching walks intent-id versions 1 to the stamped version, capped at 1000.** Rule versions are small integers and only grow.
6. **Store retry known limit (413a-2 open question 4)** stays harmless: compute is deterministic per run id (tested).
7. Not in this slice: the job, the release handler, DI (413a-4); approval, the Decision Record and four-eyes (413b); secure storage (413c); `sprk_createdbyperson`; the change-set owner (D6, 413a-2b; `ChangeSetStore` ownership untouched).

## 10. D9–D11 (coordinator decisions, `notes/task-413-design-escalation.md`), commit 022429b960

### What changed

- **D9, undo leaves out claim-only rows.**
  - New `Services/Rules/Execution/ClaimOnlyRow.cs:22` holds both sides of the shape: `Create` (`:47`) builds the claim, and `Is` (`:58`) recognises it. Recalculation's D7 claim (`RecalculationService.ClaimAsync`, `:293`) now uses `ClaimOnlyRow.Create`, so the create and the exclusion cannot drift apart.
  - `UndoService.DecideAsync` (`Execution/Outcomes/Events/UndoService.cs:137`) leaves out `IsUntouchedClaimOnlyRow` (`:166`), which is `ClaimOnlyRow.Is && IsUntouched`. Its read adds `ClaimOnlyRow.ReadColumns`.
  - A touched claim-only row stays in the set, so the undo is refused (fail closed).
  - UpdateField claim rows, held items and Tasks are unchanged: their name, confirmation state or columns differ.
- **D10, the `ClaimOnly` kind.**
  - `ChangeSet.cs:23` defines the kind, with the factory at `:159`. `Problem()` requires its Task, intent id and new stamp, and refuses any column, date or earlier stamp. At set level, a Task is claimed at most once and is never also Changed or Superseded.
  - Compute (`RecalculationService.cs:381`) adds a ClaimOnly item when a matched movable Task's dates do not move and the plan's intent id is not yet held by any row under the Action. A Task's own key or an earlier claim counts as held, so a repeat recompute lists nothing.
  - Apply (`:234`) writes only the claim. Rollback skips the item.
  - The report has a `claimOnly` line and `claimOnlyCount` (`ChangeSetReport.cs:70`; a count that does not match the lines is not read). The schema stays `/2`.
  - A secure Task's ClaimOnly item is only counted in `SecureWaiting`.
- **D11, the full new stamp.**
  - Changed and ClaimOnly items carry `NewEngineVersion` (`ChangeSet.cs:115`) and `NewCalendarVersion`, taken from the plan at compute: `plan.EngineVersion` and `PlanExecutor.CalendarStampOf(plan.CalendarVersions)`, as the executor stamps a create.
  - `NewStamp` (`:144`) includes them, so apply and the claim stamp all five. Rollback still writes back the full earlier stamp.
  - The items of one Task must agree on them, and they must fit their 50-character columns.

### Tests

The `Rules.Recalculation` and `UndoService` slice is 121 tests, all passing.

New in `RecalculationServiceTests`:
- `D9_UndoAfterARecalculationApply_NeitherListsNorCancelsTheClaimOnlyRow_AndStillListsTheTasks`: the real `UndoService` over the world; the control is that the Tasks are listed.
- `D9_AClaimOnlyRowAPersonTouched_IsStillCheckedAsTouched_FailClosed`.
- `D9_ARowWithAnyOtherShape_IsNotAClaimOnlyRow`: 9 shapes.
- `D9_TheClaimOnlyCreate_WritesNoneOfTheColumnsTheShapeForbids`: through the real `BodyOf`.
- `D10_MustFire_AVersionBumpWithNoDateChange_ThenApply_ThenEvaluate_CreatesNothing` and its control `D10_Control_WithoutTheClaim_…CreatesADuplicate`.
- `D10_OnceClaimed_TheNextRecalculationListsNothing_AndRollbackLeavesTheClaimAlone`.
- `D10_ASecureTaskWithAVersionBumpAndNoDateChange_IsCountedWaiting_AndNotClaimed`.
- `D11_ApplyStampsAllFive_AndRollbackRestoresAllFive`.

Existing tests changed:
- The release-change test now expects a ClaimOnly item for the Task that keeps its dates under v2. A v1 Task gives the unchanged control.
- The apply test asserts engine-2 / USPTO 2027.2 on the Task and the claim, and that `ClaimOnlyRow.Is` holds for the created row.
- The "never applied" test keeps m1 on v1.
- The world's plans carry release-specific engine and calendar versions.

Model and store tests:
- +5 invalid items (ClaimOnly with no Task, a malformed intent, no new version; over-long new engine or calendar version).
- +4 invalid sets (one Task disagreeing on the new engine version; a Task claimed twice; a claim-only Task also changed or also superseded).
- A ClaimOnly fact.
- `Mixed()` now holds a ClaimOnly item, so every store round trip covers it.
- +2 load tampers (claim-only count mismatch; a claim-only line with an earlier date).
- The reflection guard lists the D11 members.

### Seeding proofs

Each mutation was applied with perl, the 121-test slice was run, then the file was restored with `git checkout` and `git diff` showed it clean.

| # | Mutation | Failed (exactly) |
|---|---|---|
| S1 | D9 undo exclusion removed | 1: `D9_UndoAfterARecalculationApply_…` |
| S2 | Claim skipped for ClaimOnly items | 2: `D10_MustFire_…`, `D10_OnceClaimed_…` |
| S3 | Compute never lists ClaimOnly | 4: the release-change test, `D10_ASecureTask…`, `D10_MustFire_…`, `D10_OnceClaimed_…` |
| S4 | New stamp without engine/calendar versions | 6: `D11_ApplyStampsAllFive…`, the apply test, `D10_MustFire_…`, the ClaimOnly model fact, and the two over-long-version item cases |
| S5 | Report `claimOnlyCount` not checked | 1: the "claim-only count that disagrees with its lines" load tamper |

The D10 control (`…CreatesADuplicate`) passes in every run.

### Verification (at 022429b960)

| Gate | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api/` | Build succeeded, 0 warnings, 0 errors |
| `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter "FullyQualifiedName~Rules\|FullyQualifiedName~RecordCreation\|FullyQualifiedName~Undo"` | 3828 passed, 0 failed |
| `dotnet test tests/Spaarke.ArchTests` (full) | 3418 passed, 0 failed |
| `dotnet format whitespace . --folder --include <every .cs changed since 11bd07a094> --verify-no-changes` | Clean |

There is still no DI, endpoint or package change; `ClaimOnlyRow` is a static helper.

**Section 11 answers for `ClaimOnlyRow`.**
1. Existing: `PlanExecutor.ClaimOf` and `HeldItemColumns` build other claim rows.
2. Extension: those are per-intent at a gate. The D7 claim has no intent of its own to the executor, and D9 needs its shape recognisable from a stored row, so the definition sits in one place for both the create and the undo.
3. Cost of doing nothing: undo would list the claim, and the next evaluate would create a duplicate Task.

## 11. D12 (coordinator decision), commit 1fe829a0bf

- **Rule built.** Compute (`RecalculationService.cs`, in `ComputeActionAsync`) lists a ClaimOnly item for every matched Task whose new-version intent id is not yet held under the Action, whatever its state: an open Task with no date move, or a Completed, Closed or Pending one. A Task that is not movable is never diffed (`IsMovable(row) ? Changes(...) : []`), so apply writes only its claim, never its dates or status. A secure Task is counted only. A new member key is still listed Created.
- **Defect found and fixed in scope.** The 413a-3 movable check read `statecode == 0` only. In this option set Completed and Closed are Active (`EventStatusCode`: statecode 0), so a recalculation would have moved a completed or closed Task's dates. The D12 must-fire test caught it on its first run: 5 items instead of 3, with the Completed Task's due date Changed.
  - `IsMovable` now requires statecode Active, a status that is open work, and not Pending. Open work is the repo's one definition, `EventStatusCode.IsOpenWork` (Draft, Open, On Hold, Reassigned).
  - A status that was not read is not open work (fail closed), and compute now reads `statuscode`.
  - The test world gives created rows the platform default status, Draft, because the engine never names a status at create (issue #3933).
- **Tests.** 125 in the `Rules.Recalculation` and `UndoService` slice, all passing. New:
  - `D12_MustFire_ACompletedAClosedAndAPendingTask_ThenABump_ApplyAndEvaluate_CreateNothing`: 3 ClaimOnly items and 3 claims; no update at all, so dates and status are as before; the evaluate is AlreadyApplied ×3 with no new row.
  - `D12_Control_WithoutTheClaim_ACompletedAndAPendingTask_AreDuplicatedByTheBump`: Applied ×3, 6 Tasks.
  - `D12_ANewMemberUnderTheBump_IsStillCreated_AndASecureCompletedTaskIsCountedOnly`.
  - `D12_ATaskWhoseStatusWasNotRead_IsNeverMoved_OnlyClaimed_FailClosed`.
- **Seeding.** Each mutation was restored with `git checkout`, and `git diff` was clean afterwards.
  - S6, ClaimOnly limited to open Tasks again (a non-movable Task counted unchanged): fails exactly the 3 D12 tests (must-fire, new member/secure, fail-closed).
  - S7, the movable check reads statecode only (the defect): fails the same 3.
  - The D12 control passes in both runs.
- **Gates at 1fe829a0bf.**

  | Gate | Result |
  |---|---|
  | BFF build | 0 warnings, 0 errors |
  | `Rules\|RecordCreation\|Undo` tests | 3832/3832 passed |
  | ArchTests (full) | 3418/3418 passed |
  | Format (every `.cs` changed since 11bd07a094, `--verify-no-changes`) | clean |
- **For uac-r2.** The movable check is narrower: compute now reads `statuscode` app-only. A non-movable Task gets a claim row only; nothing on the Task itself is written.

## 12. uac-r2 pass 1 fix (on 75dfab647c; binding: `notes/task-413-design-escalation.md`, "uac-r2 pass 1 on 413a-3")

Step 0 merged `work/spaarke-rules-engine-r1` (408b's event lock, the review notes) cleanly: no overlap with the writer or the event writers.

### What changed

| Finding | Before | After | Where |
|---|---|---|---|
| **F1-1** | Apply and rollback wrote a Task compute had seen as open, whatever its state at write time. | `EngineEventUpdate.RequireOpenWork` (always set by recalculation's `WriteAsync`). The writer reads statecode, statuscode and `sprk_confirmationstate` in its row-versioned read and refuses a Task that is not open work: `engine_write.not_open_work`, nothing written. One rule, `EngineTaskRow.IsOpenWork` (moved from the writer, see below); compute's `IsMovable` now calls it. | `EngineEventWriter.cs` `RequireOpenWork` :134, `RefusalOfCallerExpectations` :538 (called :350), read columns in `ReadAsync`; `RecalculationService.cs` `IsMovable` :551 |
| **F1-2 secure** | A Task that became secure or Restricted after compute was written (no hold, so no K3 check ran). | Before a Task's first write in apply and in rollback, `HeldSecureNowAsync` asks `UpdateFieldHandler.HeldSecureAsync` (the K3 check, reused). A reason marks every item of the Task `HeldSecureWaiting` (`rules.field.held_secure_waiting`); nothing is written, no held change is raised, and apply writes no claim for it (as compute treats a secure Task). Nothing about the Task is logged. | `RecalculationService.cs` `HeldSecureNowAsync` :287, apply :252; `RollbackService.cs` :60 |
| **F1-2 key** | A Task whose `sprk_sourceaction` or `sprk_memberkey` changed after compute was still written. | `EngineEventUpdate.ExpectedMatch` (the item's source Action and member key). The writer checks it in the same row-versioned read the conditional update is bound to: `engine_write.match_key_changed`, nothing written. | `EngineEventWriter.cs` `ExpectedMatch` :141; `RecalculationService.WriteAsync` |
| **F1-3** | Rollback restamped a row a later run had taken, and a set that was never applied rewrote the evaluation's stamp. | `EngineEventUpdate.ExpectedRunId`; rollback passes `changeSet.RunId`. The writer accepts `sprk_runid` equal to it or to the route's own run id (a repeat, or the next column of the same row in the same rollback); anything else, or none, is refused. Rollback reports `rules.recalc.rollback_superseded`. | `EngineEventWriter.cs` `ExpectedRunId` :148; `RollbackService.cs` :79; `RecalculationCodes.RollbackSuperseded` `RecalculationService.cs:29` |
| **F1-4** | Rollback leaves apply's held changes open. | **Not built: cannot be fixed as stated.** There is no held-change decline or cancel path in this branch: `HeldFieldChange` only raises, `AcceptHeldChangeService` only accepts, and `UndoService` says the cancel write waits on Q-404-2. The close writer (409a D1, `EngineRunKind.Closure` and an SDK form of `EventStateColumns.AddStatus`) is in the 409a worktree, not merged. Hand-writing the status is forbidden. Reported to the main session. | none |
| **F4-1** | An error about a secure Task (two Tasks under one key, stamps that cannot be carried, a claim that is not valid) was added to `ErrorCount`, which is stored. | `ActionDiff.ErrorTasks` carries the Task ids of each error. Compute K3-checks them; an error naming a secure Task is counted once in `SecureWaiting` (its partitions added), never in `ErrorCount`. Errors that name no Task stay in `ErrorCount`. Under a secure Action, they are counted waiting with its items. | `RecalculationService.cs` :152-185, :379, :411, :429, :443 |
| **F3-1** | `RecalculationWorld.Copy` returned every column, so a column a service forgot to read was still present in the tests. | `Copy(source, query.ColumnSet)` returns only the queried columns (id and row version kept). The 125 existing tests pass under it unchanged. | `RecalculationTestWorld.cs` :274 |

### Tests (new: `RecalculationWriteTimeRecheckTests.cs`, 22 cases)

- F1-1: `F1_1_MustFire_ATaskThatStoppedBeingOpenWorkAfterCompute_IsNotMovedByApply` and `…AfterApply_IsNotMovedByRollback`, each for completed, closed and Pending confirmation.
- F1-2: `F1_2_MustFire_ATaskThatBecameSecureAfterCompute_IsWrittenNothingByApply_AllItsItemsWait` and `…AfterApply_…ByRollback…`, each for Secure-team owner, a secure matter and Restricted. No update, no held change, no claim.
- F1-2: `F1_2_MustFire_ATaskWhoseMatchingKeyChangedAfterCompute_IsRefusedByApply` and `…AfterApply_IsRefusedByRollback`, each for the member key and the source Action.
- F1-3: `F1_3_MustFire_RollingBackRunA_AfterRunBMovedTheSameTask_IsRefusedSuperseded_AndWritesNothing` (A moves the due date, B the final date) and `F1_3_MustFire_RollingBackASetThatWasNeverApplied_IsRefused_AndWritesNothing`. The control `F1_3_Control_ARepeatedRollback_IsARepeat_NotSuperseded` shows that the own-run allowance holds.
- F4-1: `F4_1_MustFire_ASecureTaskThatErrors_AddsToSecureWaiting_NotToTheErrorCount`, with the control `F4_1_Control_AnOrdinaryTaskThatErrors_IsCountedAsAnError`.
- `TheNewCodes_FitTheErrorCodeColumn`.

Fail-before: the new tests use new members, so they do not compile against 75dfab647c. Each guard's fail-before is therefore its seeding run below, which disables only that guard.

### Seeding proofs

Method: `scratchpad/seed/seed.sh` applies the mutation with perl, runs the `Rules.Recalculation|UndoService` slice (147), lists the failures, restores the file with `git checkout`, and checks `git diff --quiet`. Every restore was clean.

| # | Guard | Mutation | Failed (exactly) |
|---|---|---|---|
| S8 | F1-1 | the writer's `RequireOpenWork` check disabled | 6: both `F1_1_MustFire_…` theories × completed, closed, pending |
| S9 | F1-2 secure | `HeldSecureNowAsync` always answers ordinary | 6: both `F1_2_MustFire_ATaskThatBecameSecure…` theories × 3 shapes |
| S10 | F1-2 key | the writer's `ExpectedMatch` check disabled | 4: both `F1_2_MustFire_ATaskWhoseMatchingKeyChanged…` theories × member key, source Action |
| S11 | F1-3 | the writer's `ExpectedRunId` check disabled | 2: `F1_3_MustFire_RollingBackRunA…`, `F1_3_MustFire_RollingBackASetThatWasNeverApplied…` |
| S11b | F1-3 (allowance) | the own-run allowance removed | 2: `Rollback_RestoresTheBeforeValues_AndTheEarlierStamp_AndKeepsTheClaim` (second column refused), `F1_3_Control_ARepeatedRollback…` |
| S12 | F4-1 | an error naming a secure Task counted in `ErrorCount` again | 1: `F4_1_MustFire_ASecureTaskThatErrors…` |
| S13a | F3-1 (new world) | `statuscode` removed from `ReadTasksAsync`'s columns | 38 (21 distinct tests): every apply, rollback, F1 and secure must-fire that needs a movable Task |
| S13b | F3-1 (old world, `c3a528bc5b~1`) | the same mutation | **0: passes.** The old world was blind to an unread column |
| S14a | F3-1 (new world) | `CreateTaskHandler.NameColumn` removed from `ClaimOnlyRow.ReadColumns` (it has no `statuscode`, so its load-bearing column was removed instead) | 1: `D9_UndoAfterARecalculationApply_NeitherListsNorCancelsTheClaimOnlyRow_AndStillListsTheTasks` |
| S14b | F3-1 (old world) | the same mutation | **0: passes** (blind) |

For the b runs the old world was put back with `git show`, and `git checkout` restored it afterwards. The "NOT CLEAN" lines in those logs are the notes file being written at the time; `git status` after the runs showed only this notes file modified.

### uac-r2 K3 ruling (coordinator, mid-run): row selection must not trust the stamp columns alone

`sprk_sourceaction`, `sprk_memberkey`, `sprk_blockid` and provenance are writer-only on BFF paths only. They are not field-secured, and Core User and Office Add In User can PATCH them natively. Commit `fec7e4ab63`:

- **Compute selects a row only when** `EngineTaskRow.IsCreateTaskRowOf(row, action)` holds (its `sprk_intentkey` is the CreateTask intent id the engine derives for this Action, rule key and member key; moved from `RecalculationService.IsCreateTaskRow`, so compute and the re-read share one definition) **and** `EngineTaskRow.IsAppCreated(row, app)` holds (`createdby` is the current app identity and `createdonbehalfby` is empty, the creator half of `RunRecorder.IntegrityOf`).
- **Not selected is counted, never dropped.** A typed engine row (type code and member key) under the Action that fails either check is never matched or written. It is counted under `rules.recalc.row_not_selected`, in the stored `ErrorCount` and in `RecalculationChangeSet.NotSelectedCount`, and logged with the Action id and the code only. A secure one counts only in `SecureWaiting` (the F4-1 rule). Its plan intent is then listed Created, which is never applied.
- **The apply and rollback re-read** (`ExpectedMatch`) asks the same two checks in the writer's row-versioned read: `engine_write.not_engine_task`, nothing written.
- **Deviation:** `NotSelectedCount` is not a separate report field. Adding one means changing `ChangeSetStore.LoadAsync`, which the 413a-2b fix is editing in parallel, so it is counted in the stored error count instead. Requirement for 413a-4: add `notSelectedCount` to the `/2` report and the store round trip.
- **NOT BUILT, escalated: "the source Action itself is engine-stamped and was created by the app user."** A source Action is not always an engine row. FR-07 and FR-19 have Actions a person records (a `confirm` closure "recorded as an Action", a docketed office action), and `rules.evaluate` (`EvaluateActionJobHandler`) evaluates such Actions; only completion Actions are engine-created (`UndoService` refuses anything else, `NotEngineAction`). Built as stated, recalculation would select nothing under every person-recorded Action, so an anchor correction (FR-04) would silently do nothing. Options:
  - (a) Require only `IsAppCreated` of the Action, if every Action, person-recorded ones included, is created through the BFF as the app.
  - (b) Require it only of completion Actions.
  - (c) Rely on the Task-level intent key, which is bound to the Action id.

  Recommendation: (c) now, with (a) once it is confirmed that Actions are created app-only.
- **Tests:**
  - `K3_MustFire_ATaskNativelyRePointedAtThisAction_IsNotSelected_CountedAndNeverWritten`;
  - `K3_MustFire_ATaskAPersonCreatedWithCopiedStamps_IsNotSelected_CountedAndNeverWritten` (with the engine-derivable intent key for a new member);
  - `K3_MustFire_ATaskWhoseIntentKeyWasPatchedAfterCompute_IsRefusedByApply`;
  - `K3_ASecureRowThatIsNotSelected_IsCountedWaitingOnly`.
- **Known limit, until the SpaarkeMaster release after 1.3.9.0 field-secures the non-key stamp columns:**
  - `sprk_intentkey` is the alternate key but is not field-secured either. A person with Write on an app-created Task can re-point `sprk_sourceaction` AND set `sprk_intentkey` to the (computable, unsalted) CreateTask key of the new Action and member key, and the row then passes both checks.
  - `createdby` cannot be forged and `sprk_createdbyperson` is field-secured and BFF-written (uac-r2 pass 2 F1, section 14), so a person's own row and a row the BFF created FOR a person are never selected. **Corrected (pass 2):** app-created rows for nobody (inbound mail, jobs, AI) can still be converted this way until the stamp field security ships.
  - The bound until then is the caller's Write on that Task, plus the K3 secure checks at compute and write time. A keyed (HMAC) intent key or field security on the stamp columns closes it.

### Known limits handed to 413a-4 and 413b (uac-r2 pass 1 on 413a-3; binding requirements, not built here)

The review section lists K1-K3; there is no K4.

- **K1:** apply and rollback take only `ChangeSetStore.LoadAsync` output, never a request body.
- **K2:** a run state machine (computed → applied → rolled back). A re-apply after rollback, or a rollback of a set that was never applied, is refused at the run level. F1-3 now refuses the latter per Task, writer-side, as a second line.
- **K3:** a Restricted Task under a secure root is counted under its Action.
- **F1-4 (not built here):** rollback must decline or cancel the open held changes it raised under `changeSet.RunId` and count them. This needs a held-change close path. Candidate: 409a's D1 close writer (`EngineRunKind.Closure`, the SDK form of `EventStateColumns.AddStatus`), once 409a merges. The held changes of a run are the `SYS.HELD_FIELD_CHANGE` rows under the Task's source Action whose `sprk_runid` is `changeSet.RunId`.

### Open points for the main session

1. A Task refused at apply as not open work (F1-1), as no longer matching (F1-2) or as not an engine Task gets no D7 claim, because claims are written only when every item ended Written, Held or HeldSecureWaiting. For a Task completed after compute under a version bump, the next `rules.evaluate` therefore re-creates that obligation until a recompute lists it ClaimOnly (D12). Should apply claim it anyway, as D12 does at compute?
2. A Task that became secure after compute gets no claim (F1-2, the same as compute). A ClaimOnly item is not re-checked for secure state at apply; it writes only a claim row (an intent hash and stamps, no values).
3. A Task whose apply held every column was never stamped with the run, so its rollback is refused `rollback_superseded`. That is correct, since nothing was changed, but the code reads as "superseded".

### `EngineTaskRow` (new static class, `Services/Rules/Execution/EngineTaskRow.cs`)

The first full ArchTest run failed one test: `EngineEventWriterCallerGuardTests.OnlyTheEngineCallsItsWriteRoutes`. Recalculation called the writer's new static predicates (`IsOpenWork`, `IsCreateTaskRowOf`, `IsAppCreated`), and the guard counts any member of the writer type as a route. Those predicates are read-only, so they moved unchanged into `EngineTaskRow` (the `ClaimOnlyRow` idiom: one definition both sides ask), and the guard is unchanged.

Section 11:
1. Existing: compute's private `IsMovable` and `IsCreateTaskRow`, `RunRecorder.IntegrityOf`, `ClaimOnlyRow`.
2. Extension: the writer's re-read must ask the same rules, and recalculation may not call the writer type (C1), so a shared static is the narrow fit.
3. Cost of doing nothing: apply and rollback move Tasks completed, re-pointed or person-created since compute.

No DI, endpoint or package change, so the publish-size delta is 0.

### K3 seeding

| # | Mutation | Failed (exactly) |
|---|---|---|
| S15 | compute's selection drops `IsAppCreated` | 1: `K3_MustFire_ATaskAPersonCreatedWithCopiedStamps_IsNotSelected_CountedAndNeverWritten` |
| S16 | the writer's re-read drops the `IsCreateTaskRowOf`/`IsAppCreated` check | 1: `K3_MustFire_ATaskWhoseIntentKeyWasPatchedAfterCompute_IsRefusedByApply` |

The re-pointed must-fire test is held by the intent-key half, which compute already had (`IsCreateTaskRow`). Its seeding is S10 for the re-read; at compute it is the same predicate as S16.

### Gates (final tree)

| Gate | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api/` | Build succeeded, 0 warnings, 0 errors |
| `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter "FullyQualifiedName~Rules\|FullyQualifiedName~RecordCreation\|FullyQualifiedName~Undo"` | 3933 passed, 0 failed |
| `dotnet test tests/Spaarke.ArchTests` (full) | 3420 passed, 0 failed (the first run failed 1, the C1 caller guard; fixed by `EngineTaskRow`) |
| `Rules.Recalculation\|UndoService` slice | 151 passed (125 before this fix + 26 new) |
| `dotnet format whitespace . --folder --include <the 8 changed .cs> --verify-no-changes` | clean |

## 13. Coordinator decisions and uac-r2 ruling (2026-12-11), commits `4ef4e3f540` and `afda62e28c`

### Decisions recorded

- **K3 source Action: option (c)**, accepted by uac-r2. The Task-level intent key, bound to the Action id, is the check; nothing is required of the source Action's creator.
- **Option (a)**, requiring the Action to be app-created: not needed now. Revisit once Action creation is BFF-only, alongside the SpaarkeMaster release after 1.3.9.0 that field-secures the stamp columns.
- **F1-4:** rollback does not close held changes (there is no decline path). Accepted as a precondition on the accept path; see the binding requirements below.

### Follow-up 1 (open point 1, yes): a Task refused as not open work at apply is claimed

- `RecalculationService.ApplyAsync`: a Task whose every item ended `Refused` with `engine_write.not_open_work` (completed, closed or Pending since compute) now gets its new-version D7 claim-only row, as compute claims one (D12).
  - `ClaimAsync` returns `ClaimHeld` when the intent is already held, so no second row is written.
  - Not for `match_key_changed`, `not_engine_task`, or a secure Task; the secure case returns before the write.
- Before: no claim, so the next `rules.evaluate` re-created the obligation. After: a claim, so the next evaluate returns `AlreadyApplied`.

### Follow-up 2 (open point 3): `rules.recalc.rollback_not_applied`

- Rollback tells the two cases apart by evidence, not by the change set's report, which stores no apply outcomes.
- When the writer refuses an item `run_superseded`, rollback reads the held changes the change set's run raised under the item's source Action. These are `SYS.HELD_FIELD_CHANGE` rows with `sprk_runid` set to the change set's run and `createdby` set to the app (K3); their keys are parsed by `HeldFieldChange.TryParseKey`.
  - If one is for this Task and column and proposes the item's after-value, the item is `rules.recalc.rollback_not_applied`, carrying that held change's id: the apply held it and never wrote it.
  - Otherwise the item stays `rollback_superseded`.
  - Nothing is written either way.
- Known limit: if this run's apply found an older run's held change still open (`AlreadyRaised`), that row carries the older run's id and is not found, so the item reads `rollback_superseded`.

### Follow-up 3 (open point 2): known limit

- A ClaimOnly item (D10/D12) is not re-checked for secure state at apply.
- It writes only a claim-only row: the intent hash and the engine stamps, with no field values and no copy of the Task's content.
- It stays as it is; 413c owns secure recalculation.

### uac-r2 F1-4 ruling: rollback lists what it leaves open (built)

- `RecalculationWriteResult.OpenHeldChangeIds` (rollback only) lists the held changes the change set's run raised that are still open. These are the same ids apply returned in `RecalculationItemOutcome.HeldChangeId`, read back because apply's outcomes are not stored.
  - Only app-created rows are listed (K3), and only open ones (statecode Active).
  - The count is `OpenHeldChangeIds.Count`, which the rollback log line also states.
  - 413a-4 puts the ids and the count in the rollback response and report. **Corrected (pass 2 F4):** they are non-secure ids only (secure ones are dropped, section 14); `HeldSecureWaiting` item ids go only to the restricted-team report file, never to a response.
- `RollbackService` now takes `IGenericEntityService` (constructor change; no DI registration yet, 413a-4).

### Binding requirements on 413a-4 and 405 (uac-r2 ruling on F1-4)

The first production caller of the held-change acceptance must ship in the same change an accept path that REFUSES:

1. a held change whose run belongs to a recalculation change set in a rolled-back state;
2. a held change whose field's current value or engine stamp no longer matches what the held change was raised against.

**Enforced by** `tests/Spaarke.ArchTests/AcceptHeldChangeUnreachableGuardTests.cs`:

- **How the pin works.** `AcceptHeldChangeService.AcceptAsync` already has one caller, the accept endpoint (422 K1 guard), and that route is mapped only when `RulesModule.AddUpdateFieldOutcomeHandler` ran. The guard therefore pins that NO method of the BFF assembly calls `AddUpdateFieldOutcomeHandler`. Its failure message states both preconditions.
- **Deviation from the ruling's wording.** "No production callers, no route maps it" cannot be pinned on `AcceptHeldChangeService` itself: the 422 K1 guard requires the endpoint to be its one caller, and the endpoint's code stays. The pin is on the gate that maps the route, with the same effect.
- **Test callers.** `BootedBff` and the accept-route auth tests call the gate from test assemblies, which are not scanned.
- **Controls.** Must-fire controls cover a direct call, a lambda and a method group; the must-not-fire control is `nameof`.

### K3 plan binding (uac-r2, "if cheap"): NOT BUILT, not cheap

- **Why it is not cheap.** The run row (`sprk_processingjob`, type 9) has no queryable Action column: the Action id is only in `sprk_payload`, `sprk_name` and the `sprk_result` JSON. `RunRecorder` reads a run only by its id.
- **Why the Task's own run id does not help.** The Task's `sprk_runid` is the last writer, which after any recalculation apply is a recalculation run with no stored plan; the creating evaluation's run id is not on the Task.
- **Conclusion.** Finding "the stored plans of runs for this Action" on compute selection and on the writer's re-read needs a new read pattern: a text search on the payload, or a new indexed column on the run row. Option (c) plus the K3 known limit (section 12) stands until the stamp field security ships.

### Tests (new, in `RecalculationWriteTimeRecheckTests.cs`; 7 cases, 158 in the slice)

- `NotOpenWorkAtApply_MustFire_TheNewVersionIntentIsClaimed_SoTheNextEvaluateIsAlreadyApplied` (completed, closed, pending confirmation)
- `RollbackOfATaskTheApplyHeldWhole_MustFire_IsNotApplied_NotSuperseded_AndNamesTheHeldChange`
- `Rollback_MustFire_ListsTheOpenHeldChangesTheApplyRaised` (apply holds a change; rollback reports that id)
- `Rollback_Control_AClosedHeldChangeIsNotListed`
- `Rollback_MustFire_AHeldChangeAPersonCreated_IsNotListed_AndDoesNotMakeAnItemNotApplied`
- Strengthened: the F1-2 key-changed apply test and the K3 intent-key-patched test now assert that no claim is written.

ArchTests (new): `AcceptHeldChangeUnreachableGuardTests`, 2 facts.

### Seeding

| # | Mutation | Failed (exactly) |
|---|---|---|
| S17 | apply's not-open-work claim branch disabled | 3: `NotOpenWorkAtApply_MustFire_…` (closed, completed, pending confirmation) |
| S18 | rollback never finds the held change (not_applied disabled) | 1: `RollbackOfATaskTheApplyHeldWhole_MustFire_…` |
| S19 | `OpenHeldChangeIds` always empty | 2: `Rollback_MustFire_ListsTheOpenHeldChangesTheApplyRaised`, `Rollback_Control_AClosedHeldChangeIsNotListed` |
| S20 | held-change read drops `IsAppCreated` | 1: `Rollback_MustFire_AHeldChangeAPersonCreated_…` |
| S21 | open filter dropped (closed ones listed) | 1: `Rollback_Control_AClosedHeldChangeIsNotListed` |
| S22 | a production call to `AddUpdateFieldOutcomeHandler` in `RulesModule.AddFieldOutcomes` | 1: `NothingInTheBff_MapsTheAcceptRoute`, naming `RulesModule.AddFieldOutcomes` |

All were restored, with `git diff` clean.

### Gates (at `afda62e28c`)

| Gate | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api/` | Build succeeded, 0 warnings, 0 errors |
| `Rules.Recalculation\|UndoService` slice | 158 passed (151 + 7) |
| `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter "FullyQualifiedName~Rules\|FullyQualifiedName~RecordCreation\|FullyQualifiedName~Undo"` | 3940 passed, 0 failed |
| `dotnet test tests/Spaarke.ArchTests` (full) | 3422 passed, 0 failed (3420 + the 2 new facts) |
| `dotnet format whitespace . --folder --include <the 5 changed .cs> --verify-no-changes` | clean |

## 14. uac-r2 pass 2 on 413a-3 (at `31d0a8b402`: FIX), commits `8b216c274e`, `5ab03f4cfb` and the F3 guard commit

### What changed

- **F1, person-owned Task.**
  - Before: `EngineTaskRow.IsAppCreated` checked only `createdby` = app and an empty `createdonbehalfby`. The BFF creates `sprk_event` app-only FOR people (Office quick-create, the chat create, the child-records POST) with exactly that shape, so a person's own Task was selectable.
  - After: it also requires `sprk_createdbyperson` (`RecordCreatorPersonColumn.LogicalName`, field-secured, BFF-written) to be empty. It is read in compute's `ReadTasksAsync`, the writer's `ReadAsync` and `HeldChangesOfRunAsync` (`EngineTaskRow.CreatorColumns`).
- **F1, refusal order.**
  - Before: `RefusalOfCallerExpectations` asked open work first, so a row both re-pointed and completed was refused `not_open_work`, and apply then claimed it for an Action it no longer belongs to.
  - After: the matching key, then the engine-Task check, then open work.
- **F3, the pin's bypasses.** `AcceptHeldChangeUnreachableGuardTests` also fails on:
  - any reference to `RulesEndpoints.AcceptHeldChange` outside `RegisterFieldOutcomesRoutes` (a `MapPost` elsewhere would also skip the route's auth filters);
  - any reference to the marker `RulesModule.UpdateFieldOutcomeHandlerRegistered` (a method on it, a generic argument, a `typeof`) outside `AddUpdateFieldOutcomeHandler` and `RegisterFieldOutcomesRoutes`.

  Both are pinned by metadata identity, armed (each allowed site must be found) and have must-fire and must-not-fire controls.
- **F4, secure ids in results.** Rollback asks the K3 check of each open held change's Task and drops secure, Restricted or undecidable ones from `OpenHeldChangeIds` and its count.
- **K1.**
  - Apply and rollback ask the K3 check once per source Action (`RecalculationService.SecureSourceActionsAsync`), as compute does. A secure Action's Tasks are written nothing, and its Changed and ClaimOnly items get no claim.
  - `WriteAsync` asks the K3 check again before each conflict retry.
  - Once any item of a Task comes back `HeldSecureWaiting` (a retry, or the hold path), the Task's remaining items are not written. Before, the next item of the same Task was still written; the conflict test found this.
- **K2.** The held-change read filters `createdby` = app, `createdonbehalfby` null and `sprk_createdbyperson` null in the query, before `TopCount`, and still asks `IsAppCreated` of each row.
- **Claim-only row and member key (cheap, built).**
  - `IsCreateTaskRowOf` also requires a type code. Every plan Task has one (`PlanIntent.TypeCode` is required); a D7 claim-only row has none.
  - So a member key added to a claim row natively does not make it a Task. The type code is not field-secured either, so this narrows the gap; it closes when the stamp field security ships.

### Binding on 413a-4 (uac-r2 pass 2 F4)

- `HeldSecureWaiting` ids (items and anything else naming a secure Task) go ONLY into the restricted-team report file. They never go into an HTTP response, the `sprk_rulesimulation` row, or any stored count.
- `OpenHeldChangeIds` holds non-secure ids only. It and its count may go into the response and the report.
- Section 13's "413a-4 puts the ids and the count in the rollback response" is corrected accordingly.

### Recorded only (uac-r2 pass 2)

- 413a-4 mints `rollbackRunId` on the server, never from a request.
- A Task that becomes secure between the per-Task check and the claim can still be claimed. Claim rows carry no content: an intent hash and the stamps.
- The version walk-back cost when `sprk_ruleversion` is patched: `IsCreateTaskRowOf` hashes up to `MaxRuleVersion` (1000) times per row. Consider capping the walk at the release's current version for the rule key; not built.
- Inherent: the totals minus the visible rows imply that secure ones exist.

### Tests (new: 14 cases; slice 172)

| Test | Fix |
|---|---|
| `Pass2F1_MustFire_ATaskTheBffCreatedForAPerson_IsNotSelected_CountedAndNeverWritten` | F1 createdbyperson, compute |
| `Pass2F1_MustFire_ATaskMarkedCreatedForAPersonAfterCompute_IsRefusedByApply_AndNotClaimed` | F1 createdbyperson, writer re-read |
| `Pass2F1_MustFire_ATaskRePointedAndCompletedAfterCompute_IsRefusedForItsKey_AndNotClaimed` | F1 order |
| `Pass2F4_MustFire_AnOpenHeldChangeOfATaskThatBecameSecure_IsNotListedOrCounted` | F4, 3 secure shapes |
| `Pass2K1_MustFire_AnActionThatBecameSecureAfterCompute_IsWrittenNothingAndClaimedNothing` | K1, apply (3 secure shapes; a Restricted Action is also caught by the Task check via its parent lookup, the other two only by the per-Action check) |
| `Pass2K1_MustFire_AnActionThatBecameSecureAfterApply_IsNotRolledBack` | K1, rollback (3 secure shapes) |
| `Pass2K1_MustFire_ATaskThatBecameSecureDuringAConflict_IsNotWrittenOnTheRetry` | K1, conflict retry; the world gained a `BeforeUpdate` hook |
| `Pass2_MustFire_AClaimOnlyRowGivenAMemberKeyNatively_IsNotTakenForATask` | type code |

ArchTests: `AcceptHeldChangeUnreachableGuardTests` now has 5 facts (3 new).

### Seeding (pass 2)

| # | Mutation | Failed (exactly) |
|---|---|---|
| S23 | `IsAppCreated` ignores `sprk_createdbyperson` | 3: both `Pass2F1_..._ForAPerson` tests, `K3_MustFire_ATaskAPersonCreatedWithCopiedStamps_...` |
| S24 | the writer asks open work first again | 1: `Pass2F1_MustFire_ATaskRePointedAndCompletedAfterCompute_...` |
| S25 | rollback lists secure held changes | 3: `Pass2F4_MustFire_...` (all 3 shapes) |
| S26 | apply's per-Action check disabled | 2: `Pass2K1_..._AfterCompute_...` (secure matter, secure owner team). The first run, with a Restricted Action only, failed 0: the Task check catches that shape; the tests became a theory over all 3 shapes (`5ab03f4cfb`) |
| S26r | rollback's per-Action check disabled | 2: `Pass2K1_..._AfterApply_...` (secure matter, secure owner team) |
| S27 | the conflict-retry re-check disabled | 1: `Pass2K1_MustFire_ATaskThatBecameSecureDuringAConflict_...` |
| S28 | `IsCreateTaskRowOf` ignores the type code | 1: `Pass2_MustFire_AClaimOnlyRowGivenAMemberKeyNatively_...` |
| S29 | `AddFieldOutcomes` registers the marker directly | 1: `TheMarker_IsReferencedOnlyAtItsTwoSites`, naming `RulesModule.AddFieldOutcomes` |
| S30 | a second method of `RulesEndpoints` references `AcceptHeldChange` | 1: `TheAcceptHandler_IsReferencedOnlyBehindTheGate`, naming `RulesEndpoints.SeededElsewhere` |

All restored; `git diff` of each mutated file clean (the seed script's "NOT CLEAN" lines were these notes and the guard file, uncommitted at the time).

### Gates (pass 2, at `436b4fff17`)

| Gate | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api/` | Build succeeded, 0 warnings, 0 errors |
| `Rules.Recalculation\|UndoService` slice | 172 passed |
| `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter "FullyQualifiedName~Rules\|FullyQualifiedName~RecordCreation\|FullyQualifiedName~Undo"` | 3954 passed, 0 failed |
| `dotnet test tests/Spaarke.ArchTests` (full) | 3425 passed, 0 failed (3422 + 3 new guard facts) |
| `dotnet format whitespace . --folder --include <the 7 changed .cs> --verify-no-changes` | clean |
