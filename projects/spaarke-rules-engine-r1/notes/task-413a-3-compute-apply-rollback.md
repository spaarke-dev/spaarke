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
