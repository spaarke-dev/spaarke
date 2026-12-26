# Task 405h: the engine Task seal, slices 2 to 4 as built

Slice 1 has its own file, `task-405h-engine-seal.md`. This file holds what slices 2 to 4 require, the reader inventory with a verdict each, and the proofs. The brief is `tasks/405h-intent-key-copy.poml`. Base: `09f5948f53`. Nothing here ran against any environment.

## What is required

1. An engine row carries one value, `sprk_engineseal`, over its id and its stamps. `EventSeal` (`Spaarke.Rules/Plans`) computes it: `v1:sha256:` and 64 hex digits, over 17 named fields that are always present. An empty value and a missing one are the same.
2. `EngineRowSeal.Verify` is the one check. It gives a `VerifiedEngineRow` or one reason: `not_engine`, `not_app_created`, `seal_missing`, `seal_mismatch`. Only the check makes a `VerifiedEngineRow`. Code that acts on an engine row takes that type.
3. The creator chooses the row's id and writes the seal in the one create. It refuses a stamp that starts or ends with a space (`rules.create.stamp_not_sealable`).
4. The writer verifies the row in the read its conditional write is bound to. A write that changes a sealed value stores the new seal in the same write. A field that is held back keeps its stored value in the seal.
5. A close, a group close, a miss and a close by Action verify and write no seal.
6. Nothing else computes a seal for a stored row. A row without a seal is refused and is never given one.
7. A refusal has the code `rules.exec.seal_refused` and the event id `EngineSealRefused` (50534). Logs hold the row's id, the reason and the path; no stamp and no seal.
8. The start of sealing (`EngineSealStart`) is judged by the eight points of slice 1's note. It only names why a row has no seal (`made_before_seal`, `has_no_seal`). The engine's own paths do not ask it.
9. The seal is one of the columns only the engine writes, so every generic write path and the onboarding import refuse it.
10. `EngineEventRegardingLock` locks a row that has a seal, whatever its origin column says, and refuses the base date of an engine row with its own code, `record_update.regarding_locked.base_date` (409). A person's row and a System row keep an editable base date.

11. A completion Action has a third answer beside verified and refused: verified, source deleted (uac-r2, 2026-12-23 and 2026-12-24). The right check of a close or confirm asks for it for any completion Action, and only compares its right. The evaluation and the right check of IP's completion intake ask for it for a renewal period's completion Action alone. See the next section.
12. An overdue engine Task that is not verified is shown to a person once (uac-r2, 2026-12-24). See "An overdue Task that is not verified".

## Verified, source deleted

`SourceDeletedAction` gives it: one private proof (`ProveAsync`) behind two questions. `AskToCompareRightsAsync` is about any completion Action, `AskOfPeriodActionAsync` about a renewal period's alone. In this section K is a completion Action, A its source Action, and T a row whose source Action is K: a Task, or a period's claim.

1. **The answer needs all of this, in this order.** K was created by this application for nobody. Its source link is empty. Its provenance gives one id. The seal of K's values with that id as the source Action is the stored seal. K has a right, a key, a type and a date, and no member and no block. For the question about a period's Action, K's key is the renewal period's, for its own right and type. Dataverse answers "not found" for that id, asked as the application.
2. **The id.** The creator writes it in K's one create, from the value that goes into the link and the seal, as `sourceAction` on the `sprk_sourceaction` entry of `sprk_fieldprovenance`. `CompletionActionEnqueuer.ClaimAndEnqueueAsync` alone asks for it, for every completion Action: a Task close, IP's completion intake, a period paid by another channel. It is the one place that creates a completion Action. A "Task date passed" Action (`RecordMissAsync`) keeps it in the same way since task 405af (`task-405af-date-passed-source-id.md`). No later write adds or repairs the id. An Action that has none keeps none.
3. **Read strictly.** One document of version 1, one entry, one id in the form the engine writes. A name that occurs twice in any case, a text that cannot be read, and an empty id give no id.
4. **Every other write of the provenance keeps the entry**: a rule's update, recalculation, rollback, an accepted held change, a hold, a confirm, a close, a group close, a miss, a close by Action. `FieldProvenance.With` replaces a text it cannot read, and does not carry over an id the strict read does not give.
5. **Who gets the answer.** Three calls, each named in the guard with the question it asks; one more, or the other question, fails the build.
   - `EvaluateActionJobHandler.ActionRightInRunAsync`, a period's Action: the run of K, and the comparison of that run's renewal inputs before a write.
   - `ClosureRight.SourceDeletedProblemAsync`, any completion Action: the right check of a close or confirm of T.
   - `IpRenewalCompletionIntake.SourceDeletedProblemAsync`, a period's Action: the right check of a raise whose claim is T.

   `EngineRowSeal.Verify` refuses K, and so does every other reader. `ActionRightOfAsync` and `CompletionActionEnqueuer.ConfirmedRightOfAsync` (also the path of a Task whose date passed) are unchanged and never ask. The answer is no `VerifiedEngineRow`.
6. **What K gets.** The next period is planned, from a period's Action. A completion Action of no period stays refused and plans nothing; a person is shown it (8). K's right, key and date are checked as always. K is not changed, linked or sealed. A's own Tasks keep their refusal.
7. **Not readable** (refused access, a time-out, an answer without that row) is retried with `rules.action.source_unreadable`, and never taken for deleted.
8. **One review item.** When K stays refused, or the last delivery could not read A, K's run is written Failed with one review item, `CompletionActionUnproven`: the reason, K's id, and `rightUnproven`, because the right comes from a stamp that is not verified. The run id is computed from K, the right and the pass, so a repeat finds the item and writes nothing. A delivery that has K verified takes the run up and removes the item. It is 405n's review item mechanism (a run diagnostic of severity Review). A completion Action of no period gets the item too (uac-r2, 2026-12-24), with the reason `source_link_empty`: one per Action, also after a retry or a redelivery. The evaluation did not ask whether A exists, so the text says what K's row alone tells (`SourceDeletedAction.SourceLinkEmptyDetail`): "The earlier Action this one came from was deleted, or its link was removed, so nothing was planned from this one. Check the matter or right this one is about, and create the Tasks that are still needed by hand." The item holds the code only. Nothing shows words for review items yet, so the text is a constant beside the code, as in `UndoCodes`; the surface that shows the items takes it from there.
9. **Reasons**: `source_id_missing`, `source_id_no_match`, `source_link_empty`, `source_exists`, `source_unreadable`.
10. **Log**: event id `SourceActionDeleted` (50535), Information, ids only.

### The two right checks

1. **T first.** T is verified, and its intent key binds it to K, before K is asked about. The caller's own access checks are where they were.
2. **Compared, nothing else.** K's right is compared with T's own right. It can turn a match into a refusal and is never used in place of T's own: a T without a trusted right keeps its answer (`NoTrustedRight`; for a claim, `rules.ip_completion.no_period_claim`). The right used afterwards is T's own. K is not changed, linked or sealed.
3. **Only K as above.** The question is asked only when K was refused for its seal. A person's Action and a verified Action lead to no read of A. For the intake, neither does a completion Action of no period.
4. **Read on each request.** Whether A exists is asked for each close, confirm and raise. No answer is kept.
5. **The answers.**

| | Close or confirm | IP's completion intake |
|---|---|---|
| K is about T's right | goes on | goes on |
| K is about another right | 422 `RightLinkMismatch` | Refused, `ClaimRightMismatch` |
| K's link is empty and its provenance gives no id | 422 `rules.closure.source_action_unproven` | Unavailable, `ClaimRightUnconfirmed` |
| K is refused for another reason | 422 `RightLinkMismatch` | Unavailable, `ClaimRightUnconfirmed` |
| Whether A exists cannot be read | 503 `ClosureCodes.Unavailable` | Unavailable, `rules.ip_completion.unavailable` |

   The request's right is still compared last, with the same not-found as for every row. No answer says anything about A. The texts of `source_action_unproven`:
   - close: "The Action this Task was raised by no longer names the Action it came from and could not be verified, so the Task cannot be closed here. Ask an administrator to check that Action."
   - confirm: "The Action this item was raised by no longer names the Action it came from and could not be verified, so the item cannot be confirmed here. Ask an administrator to check that Action."
   - client (`docketClosingService.ts`): "The Action this item was raised by no longer names the Action it came from and couldn't be verified, so nothing was changed. Ask an administrator to check that Action."
6. **A comes back.** With the link set again, K is verified as before and A is not read. With the link still empty, K is refused, because A exists.
7. **Undo of K stays refused.** `UndoCodes.SourceActionDeleted` (`rules.undo.source_action_deleted`) with a text for the person, chosen from K's row alone: it does not match its seal and its source link is empty. Undo does not ask whether A exists, so the text is also true for a link that was removed. No route or screen shows an undo yet; the text is `UndoCodes.SourceActionDeletedDetail` and is in the decision's `Detail`.

8. **The whole way** is one seam test, `ThePeriodsAfter_ArePlannedClosedAndRecorded`: K is made by the real create, A is deleted, K's evaluation plans the next period, a person closes its Task as paid (or IP records it paid elsewhere), the intake answers the raise, there is one completion Action for the period, its evaluation plans the period after, and that Task is closed too. Each case gives the same steps with A there.

### An overdue Task that is not verified

1. **Which rows.** A row that says it is an engine Task (its origin, a stamp, a right or a seal), is open work, and has a stored due date before today in its own stored zone, and that `EngineRowSeal.Verify` refuses. A row another person made, or this application made for a person, is a person's Task and gives nothing. So do a Task that is not due, a closed one, and a row whose zone cannot be read.
2. **What happens.** The miss sweep does not mark the Task, sends no miss notice and records no Action. Task 405ac adds a notice of its own to the people assigned, and a second code for the item when none of them can be told (`task-405ac-build.md`). It leaves one run row with one review item, `OverdueTaskUnproven`: code `miss.task_unproven`, the Task's id, and `rightUnproven`. The run row is Failed and stands under the Task. It names no right, because the Task's own is not proven; a person opens the Task.
3. **Once.** The run id is computed from the Task alone (`MissRunId.ReviewItemOf`). A later sweep, a parallel one, another due date or another right on the row finds the item and writes nothing. A run row that is not intact, or that a sweep began and did not finish, is not taken for the item and is written again.
4. **A write that fails** is counted as `miss.task_unproven.retry`, the row counts for the next run, and the other rows go on.
5. **Log.** Warning when the item is written or could not be written, Information when it is there already. Ids and codes only.
6. **The Task is verified later.** The sweep handles it as any other. The item stays: `CompletionActionUnproven` is settled by the run it stands on, and this run row has no later run of its own. To settle it, the sweep would have to look for an item for every Task it marks.
7. The sweep's query is unchanged: rows whose origin is the engine's, with a rule key and a zone.

## Which writes reseal

| Value | Changed by |
|---|---|
| Rule version, release, content hash | rule field update, recalculation, rollback, accepted held change |
| Type code | confirm of a held item, once |
| Base date | confirm of a held Action, rule field update, recalculation, accepted held change |

`IdentityStamps` now also holds the source Action, the closure group and the office zone: an update may not name them.

## Reader inventory (redone on this base)

The guard `EngineRowSealGuardTests` holds the complete list for the compiled BFF, with a reason for each method that does not ask. Counts: 44 methods ask the check; 77 methods name a sealed column or an older trust question and do not ask it.

Verdict "verify" (44), by file under `Services/Rules/`:

| File | Methods |
|---|---|
| `Execution/EngineEventColumns.cs` | `ReadOfficeTimeZone`, `ReadEngineRight` |
| `Execution/EngineEventCreator.cs` | `FindClaimAsync`, `HolderOf` |
| `Execution/SourceDeletedAction.cs` | `ProveAsync` |
| `Execution/Core/RenewalPeriodTaskGuard.cs` | `FindAsync` (405n) |
| `Execution/EngineEventWriter.cs` | `UpdateAsync`, `CloseAsync`, `MarkMissedAsync`, `CloseByActionAsync`, `ConfirmAsync`, `Verify` |
| `Execution/Outcomes/Events/EngineTaskOrigin.cs` | `RefusalAsync` |
| `Execution/Outcomes/Events/CompletionActionEnqueuer.cs` | both `ResolveAsync`, `RecordAsync`, `RecordMissAsync`, `OwnMissActionBesideAsync`, `HolderVerdictOfAsync`, `ConfirmedRightOfAsync` |
| `Execution/Outcomes/Events/UndoService.cs` | `DecideAsync`, `IsUntouched`, `IsUntouchedClaimOnlyRow`, `IsTaskMissedRecord` |
| `Execution/Outcomes/Fields/AcceptHeldChange.cs` | `AcceptAsync` |
| `Execution/Outcomes/Ip/EngineRenewalTaskConfirmation.cs` | `RefusalAsync` (W5) |
| `Execution/Outcomes/Ip/IpRenewalCompletionIntake.cs` | `ClaimOf`, `TasksToClose`, `Verified` |
| `Closures/` | `ClosureRightSource.CheckAsync`, `ClosureService.CloseCoreAsync`, `ClosureService.ConfirmCoreAsync` |
| `Recalculation/` | `RecalculationService.TaskEngineRightAsync`, `RecalculationService.ComputeActionAsync`, `RollbackService.HeldChangesOfRunAsync` |
| `Evaluation/` | `EvaluateActionJobHandler.ActionRightOfAsync` and `EngineActionRefusalAsync`, `ActionPlanEvaluator.TrustedRightOfAsync`, `EngineOpenBlockReader.Classify` and `BaseDatesAsync`, `RunRecorder.IsCurrentAsync` |
| `Interactive/InteractiveRulesService.cs` | `EvaluateAsync` |
| `Sweeps/Miss/` | `MissDecision.Decide`, `MissNotifier.FallbackRecipientsAsync` |

Verdicts of the 77 that do not ask, by the reason the guard gives: declares names (9), another table (11), refuses only (12), display only (10), writes a new row or the writer's own values (7), narrows only (5), a query's filter whose rows are verified afterwards (5), the check and its two older questions (7), schema (1), and 10 that name a column or run after a check of the same row.

The guard also pins who may use the answer "verified, source deleted" and its id: who makes it, the two questions and who asks which, who calls each of the three, who reads its right, which create keeps the id, who writes and who reads the member. It also holds that the path of a Task whose date passed, `ConfirmedRightOfAsync`, `ActionRightOfAsync` and undo lead to no call of it.

Readers of the provenance and the new member: `FieldTrustOrder`, `ClosureService.StoredCloseDate` and `CompletionRegarding` read other members, each on its own entry. `EngineManualValueGuard`, `UndoService` and `CandidatePayload` read no provenance entry.

New since the brief's list, on this base:

- `EngineEventWriter.CloseByActionAsync`, `IpRenewalCompletionIntake`, `ClosureRightSource` and `ConfirmedRightOfAsync`: verify. `IpRenewalCompletionIntake` and `ClosureRightSource` compare the right of K as in "The two right checks".
- `Sweeps/RenewalCheck/RenewalComparison.cs` (405k) compares plans with IP's rows. It reads no engine row, so it has no verdict to give.
- `IpCreatingActionWriter` changes the base date of IP's own creating Actions only. They carry no engine stamp and no seal.

New with 405n part 1 (merged at `8823571389`):

- `RenewalPeriodTaskGuard.FindAsync`: verify. Only a verified row of the right, Task type and member is the period's Task. A row this application created that is not verified, and that names the member or whose key does, answers `PeriodTaskUnproven`: nothing is created, its id is in the outcome, a person looks. A row a person made stays a look-alike. The look-up reads every engine row of the right.
- `RenewalInputsReader`: reads the Action again through `EvaluateActionJobHandler.ActionRightInRunAsync`, as the run does.
- `RenewalRightGuard.VersionOfAsync`: reads a row's version number only. The writer verifies the row in its own read of that version.
- `RenewalComparison`: reads no row. Its input already has a place for the seal's answer (`RenewalTaskSeal`); 405l fills it from `EngineRowSeal.Verify` and `MissingSealKind`.
- `IpRenewalRowReader`: IP's own table.

The brief left two readers open. Both read as the application and feed a plan, so both verify a row that claims to be the engine's: `ActionPlanEvaluator` and `InteractiveRulesService`.

No file under `Services/Ip/` changed.

## Behaviour to know

- **A missing column is read as empty.** Dataverse leaves an empty column out of an answer. The seal can be selected only together with everything it covers, so a row read without the seal is `seal_missing`, and a sealed value that was left out is a mismatch.
- **Group close.** The rest of the group closes. A sibling that is not verified is reported as not closed with `rules.exec.seal_refused`, and a member the stored plan names and the block does not hold (it was deleted, or names another block) with `rules.closure.sibling_not_found`. All are counted; the code is the first reason that applies, in the order not verified, not found, not in the plan, another right. The client words the note by the code, and with several Tasks says only what is true of at least one of them. A Task alone in its block now reads the stored plan once.
- **Recalculation.** A Task that is not verified is counted as not selected. It is not moved, superseded or claimed, and its intent is not listed as created.
- **A miss.** A claim holder that is not verified is recorded beside and never reused.
- **A period's Task** (405n). A Task whose source link is empty is not verified, so it answers `PeriodTaskUnproven` also when its key names the run's own Action. Before the seal such a Task answered `PeriodTaskExists`. Nothing is created in either case. The look-up finds a row by its engine right.
- **The source Action was deleted.** Its link on the rows made from it is emptied, so those rows no longer match their seal and are refused. Nothing reseals them. The one exception is a completion Action: for the right check of a close or confirm, and, when it is a renewal period's, for its evaluation and IP's intake ("Verified, source deleted").
- **A Task or held item that is not verified** cannot be closed or confirmed: 422 `rules.closure.stamp_mismatch` with the reason `rules.exec.seal_refused`, and a text that asks for an administrator to check it. A Task from before the seal gets the same.
- **A reseal refuses a text that starts or ends with a space**, as a create does (`HasOuterSpace`).
- **The look-up of a period's Task** logs each row it skips because it is not verified, by id and reason, also a row of another member.
- **The Tasks of the next period.** Their source Action is K. While A is deleted they are closed and confirmed, and IP's completion of their period is recorded. That completion's own Action has K as its source Action, which exists, so it is verified the normal way and the period after is planned and closed.
- **Undo while A is deleted** is a known limit: refused, with a text that says what the person can still do by hand.

## Component justification (CLAUDE.md section 11)

| New | Overlaps with | Why not extended | Without it |
|---|---|---|---|
| `EventSeal`, `EngineRowSeal`, `VerifiedEngineRow` | `IsEngineStamped`, `IsAppCreated`, `EngineTaskOrigin` | They compare a row's columns with one another | Row 7 of `renewal-period-standing.md` is not met |
| `EngineSealStart` | `Get-SealStartGaps` in slice 1's script | The script cannot be called from the BFF | A row without a seal cannot be named |
| `SourceDeletedAction` | `EngineRowSeal`, `VerifiedEngineRow` | A verified row's source Action exists, and every reader relies on that | A paid period whose source Action is deleted plans no next period, and a Task of a completion Action whose source was deleted cannot be closed |
| `OverdueTaskUnproven`, one more kind of run diagnostic, and `MissDecision.TaskUnprovenCode` | `CompletionActionUnproven`, `RunRecorder` | It is that mechanism; the kind says which row it is about | An overdue Task that is not verified is in the log only |
| `rules.closure.source_action_unproven`, `rules.closure.sibling_not_found` | `right_link_mismatch`, `rules.exec.seal_refused` | The texts of these say something else | A person is told that two rights do not agree, or that a deleted Task could not be verified |
| `FieldProvenanceEntry.SourceAction` | the members of the entry for a closer, a confirmer and a held change | It extends that entry; no column is added | K gives no id to check with |
| Optional app-only reader of `TopicRegistryWorkProductPersister` | the lock's reader on the other paths | This writer read no row | Its base date refusal could not look at the row |

No endpoint, package or service registration was added. `MissSweepService` takes the registered `RunRecorder`.

## Proofs: each negative test seen to fail

Each seed changes the production code as described, runs the affected suites, and is restored byte for byte. All tests pass without a seed.

| Seed | Failing tests |
|---|---|
| The check accepts any stored seal | 118: `EngineRowSealTests` (each value alone, left out of the read, other type, exact form, another row's stamps), `EngineEventWriterSealTests` (the leading condition, 9 writes by 3 changes; Conflict), `ClosureSealTests` (close, confirm, source Action, group close, second send of a close, W5), `CompletionActionEnqueuerTests`, `EngineEventCreatorClaimHolderTests`, `DoNotRenewExecutionTests`, `RecalculationServiceTests`, `RecalculationWriteTimeRecheckTests`, `EvaluateActionJobHandlerRightSourceTests`, `ActionPlanEvaluatorTests`, `InteractiveRulesServiceTests`, `EngineOpenBlockReaderTests`, `CompletionRegardingEvaluationTests`, `ClosureConfirmerTests`, `UndoServiceTests`, `UpdateFieldHandlerTests`, `MissSweepServiceTests`, `TaskMissedTests`, `TaskMissedRegardingTests`, `IpRenewalCompletionIntakeTests`, `EngineEventWriterActionCloseTests`, the pipeline seam tests |
| The check accepts a row with no seal | 20: `EngineRowSealTests`, `EngineEventWriterSealTests` (9 writes), `ClosureSealTests` (close, confirm, group close, W5), `RecalculationServiceTests`, `EngineEventCreatorClaimHolderTests`, `TaskMissedTests`, `EvaluateActionJobHandlerRightSourceTests`, `CompletionActionEnqueuerTests` |
| The creator does not refuse a stamp with a leading or trailing space | `EngineCreate_OfAStampThatCannotBeSealed_IsRefused` (7) |
| The creator leaves the seal out of the create | `EngineCreate_SealsTheRow_InTheOneCreate` (6 row shapes), `EngineCreate_SealsTheRowsOwnId` |
| The writer keeps the old seal in a write that changes a sealed value | 58: `ASealingWrite_ResealsInTheSameWrite` (4), `ABaseDate_IsSealedAsStored` (2), and the confirm, recalculation, rollback and accept suites |
| A claim holder is verified on its creator only | `AHolderThatDoesNotMatchItsSeal_IsNotVerified` (2), `AnyOtherHolder_IsNotVerified`, `AnOpenTaskThatIsNotVerified_DoesNotKeepTheOpenSide` |
| `ClaimsEngine` does not look at the seal | `ARowWithOnlyItsSealLeft_IsRefused`, `ASourceActionThatIsNotVerified_ClosesNothing` (2) |
| A group close does not name the seal code | `AGroupClose_ClosesTheRest_AndReportsTheOther` (3: member key, block id, no seal) |
| A row created at the start of sealing counts as older | `AMissingSeal_IsNamedByTheRowsCreation` |
| The lock does not look at the seal | `TheBaseDateOfAnEngineRow_IsRefused` (2), `ARowWithASeal_IsLocked`, `ABaseDate_OfAnEngineRow_IsRefusedOnEachPath` |
| The lock does not refuse the base date | `TheBaseDateOfAnEngineRow_IsRefused` (4), `ABaseDate_OfAnEngineRow_IsRefusedOnEachPath` (2: output mapping, Update Record node, confirmed proposal, field-mapping push, re-file core), `UpdateTool_ABaseDate`, `ARepairThatFillsTheBaseDate_IsSkippedOnAnEngineEventOnly`, `PersistAsync_RegistryRowTargetingAnEventsBaseDate_IsWrittenOnlyOffAnEngineEvent` |
| The seal is not among the writer-only columns | `EngineInvariantTests` (8), `ChildRecordUpdateCore_…_Is403_BeforeAnyReadOrWrite` (2), `ChatUpdate_…_IsRefused_AtValidationAndOnExecute` (2), `PersistAsync_RegistryRowTargetingTheEngineSeal_IsRefusedBeforeAnyWrite`, `TheWriterOnlyArm_Fires` and `AnEventRow_NamingTheEngineSeal_IsRefused` (the onboarding import's rule), `NonEngineSystemCreate_NamingAStamp_IsRefusedAsWriterOnly`, `ChildCreate_AnEventNamingTheEngineRight_Is403_AndNothingIsCreated`, `CreateAsync_ARuleTargetingTheEngineSeal_…`, `ASeamPayloadNamingAStamp_IsRefused`, `NeverDerivedColumns_Snapshot` |

| The period Task look-up takes a row that is not verified for a look-alike | `ATaskThatIsNotVerified_…_AndGivesNoSecond` (12), `ATaskWithNoSource_NotProven_CreatesNoSecond` (3), `ARowThatIsNotVerified_IsLoggedByIdAndReason` |
| The period Task look-up takes it for the period's Task | the same 16, and `AProvenTask_WinsOverAnUnprovenOne` |
| The period Task look-up passes over it | the same 16 |
| The writer keeps the old seal in a write that names its version | `AnExpectedVersion_IsWrittenWithTheNewSeal_OrNotAtAll`, `ADateWrite_IsForTheVersionTheGuardRead` |

Seeds of "verified, source deleted". Each runs the 220 to 222 tests of its suites.

| Seed | Failing tests |
|---|---|
| The create does not write the id | 4: the whole way through the real create, `ThePeriodsAction_IsCreatedWithItsSourceActionsId`, `OnlyAPeriodsAction_KeepsItsSourceActionsId` (2) |
| Every completion Action gets the id | 1: `OnlyAPeriodsAction_KeepsItsSourceActionsId` |
| Existence is not asked | 7: the source Action exists; not readable (4); another reason later; one read of A |
| The seal is not compared | 3: the base date changed as well, the rule version changed as well, the entry names another Action |
| The id is read as the other members are | 36: the strict cases (12), the writes that may not repair it (12, and one per writer: 10), the empty id and the entry that is there twice in the evaluation (2) |
| A write carries over an id the strict read does not give | 17: `AWrite_NeverRepairsTheEntry` (7), `AWrite_NeverAddsTheSourceActionsId` (10 writers) |
| A write drops the entry | 14: `AWrite_KeepsTheSourceActionsId` (10 writers), the readers' premise (4) |
| Every fault of the read counts as not found | 4: `ASourceThatCannotBeRead_IsRetried_ThenShown` |
| A second reader gets the answer | 10: `EveryOtherReader_RefusesIt`, and the evaluation's own cases |
| The renewal inputs are read without the answer | 2: the whole way, `ACompletionAction_WritesTheNextPeriod` |
| The question is never asked | 25: every case above that names A |
| No review item is written | 20: `ARefusedAction_LeavesOneReviewItem` (12), not readable (4), and 4 more |
| A repeat writes the item again | 12: `ARefusedAction_LeavesOneReviewItem` |
| The item does not say that the right is not proven | 20: the same as without an item |
| A verified delivery leaves the item | 1: `ABegunRun_RefusedInBetween_IsFinishedOnItsPlan_WithoutTheItem` |

The guard's proofs are its own controls: probe classes that must fire (a reader of the right alone, `IsEngineStamped` alone, a shared column list, a write of the seal elsewhere, a read as the signed-in person), the real assembly that must not, and a stale entry that must.

Seeds of the two right checks. Each runs the 1,055 tests of the closure, intake, undo, evaluation and pipeline seam suites.

| Seed | Failing tests |
|---|---|
| Close: a source Action that cannot be read is a mismatch | 8: `ASourceThatCannotBeRead_IsUnavailable` (4 ways, close and confirm) |
| Close: it is a match | the same 8 |
| Close: K's right is not compared | 2: `AnActionAboutAnotherRight_IsRefused` |
| Close: every refused K passes | 18: `AnyOtherRefusedAction_ClosesNothing` (16), `AnEmptyLink_WhileTheSourceExists_IsRefused_OnEachRequest` (2) |
| Close: K's provenance is not read | 15: every close and confirm after a deletion, the whole way |
| Close: the request's right is not compared | 2: `ARequestForAnotherRight_IsNotFound` |
| Close: a missing right of the row's own is taken from the request | 5: `ATaskWithoutItsOwnRight_HasNoTrustedRight` and 4 of `ClosureRightTests` |
| Close: the question is not asked | 16: as without the provenance, and `EveryOtherReader_RefusesIt` |
| Intake: a source Action that cannot be read is an unconfirmed right | 4: `ASourceThatCannotBeRead_IsUnavailable` |
| Intake: it is a match | the same 4 |
| Intake: K's right is not compared | 1: `ASourceDeletedClaimAction_AboutAnotherRight_IsRefused` |
| Intake: every refused K passes | 9: `AnyOtherRefusedClaimAction_IsUnconfirmed` (8), `AnEmptyLink_WhileTheSourceExists_IsUnconfirmed_OnEachRaise` |
| Intake: K's provenance is not read | 9: every raise after a deletion, the whole way (2) |
| Intake: the question is not asked | the same 9 |
| Intake: a read that failed is not a Warning | 4: `ASourceThatCannotBeRead_IsUnavailable` |
| Undo: no code and text of its own | 1: `ACompletionActionWithoutItsSourceLink_IsRefusedInPlainWords` |
| Undo: that text for every row that does not match its seal | 1: `ACompletionActionThatIsNotVerified_IsRefused` |
| The question: every fault of the read counts as not found | 16: not readable, for the evaluation (4), the close (8) and the intake (4) |
| The question: a deletion is remembered | 22: among them both "on each request" tests |
| The question: existence is not asked | 25 |
| `ConfirmedRightOfAsync` asks the question | guard: 3: `OnlyTheListedMethods_UseTheSeal`, `NoOtherPath_LeadsToTheQuestion` (itself, and the path of a Task whose date passed) |
| `ActionRightOfAsync` asks the question | guard: 2: `OnlyTheListedMethods_UseTheSeal`, `NoOtherPath_LeadsToTheQuestion` (itself) |
| The close and the intake do not first ask whether the question is for the row | guard: 1: `OnlyTheListedMethods_UseTheSeal`. No behaviour test fails, because the question itself refuses such a row before it reads A |

Seeds of any completion Action, the overdue Task, the conditions no test held before, and the texts. Each runs the suites of its files (389 to 2,710 tests; the client's 147).

| Seed | Failing tests |
|---|---|
| The close asks the question about a period's Action | 15: `ClosureSourceDeletedTests` for an Action of no period (14: closed and confirmed, not readable, the source exists, another right), `ATaskOfAnOrdinaryCompletionAction_IsClosed_AfterItsSourceActionIsDeleted` |
| The evaluation asks the question about any | 3: `AnActionOfNoPeriod_PlansNothing_AndHasOneItemOfItsOwn` (2), `TheItemOfAnActionOfNoPeriod_IsThereOnceAfterARetry` |
| The intake asks the question about any | 1: `AnyOtherRefusedClaimAction_IsUnconfirmed` |
| No id in the provenance is a mismatch of rights | 10: `AnActionWithNoId_HasItsOwnAnswer` (2), `AnyOtherRefusedAction_ClosesNothing` (8) |
| An Action of no period has the reason of a seal that does not match | 3: the same as the evaluation's |
| The id is kept for no completion Action | 12: `EveryCompletionAction_KeepsItsSourceActionsId` (3), both seam tests, and the intake, renewal and period suites |
| The seal is not compared with the id | 15: `AnyOtherRefusedAction_ClosesNothing` (8), `ARefusedAction_LeavesOneReviewItem` (4), `AnyOtherRefusedClaimAction_IsUnconfirmed` (3) |
| Miss: the overdue Task is not told apart | 16: `MissUnprovenTaskTests` (15), `ATaskWhoseSourceActionWasDeleted_IsShownToAPerson` |
| Miss: a person's Task is shown | 5: `AnyOtherRow_IsNotShown` (2), `ARowWithNoTrustedZone_IsSkipped_AndCounted` (3) |
| Miss: a row that does not say it is the engine's is shown | 1: `AnyOtherRow_IsNotShown` |
| Miss: a closed Task is shown | 2: the same |
| Miss: a Task that is not due is shown; one that is due today is shown | 2 each: the same |
| Miss: overdue by UTC, not the row's zone | 1: the same |
| Miss: the item's id also depends on why the Task is not verified | 3: `ALaterSweep_FindsTheItem`, `AnOverdueTaskThatIsNotVerified_IsShownOnce`, `ARowOfAPerson_IsNotTheItem` |
| Miss: every sweep writes the item | 4: `ALaterSweep_FindsTheItem` |
| Miss: a run row that is not intact is taken for the item | 1: `ARowOfAPerson_IsNotTheItem` |
| Miss: a run row that was begun and not finished is taken for it | 1: `AFailedFinish_IsFinishedByTheNextSweep` |
| Miss: a write that was not applied counts as shown | 1: `AWriteThatWasNotApplied_IsCountedForARetry` |
| Miss: a fault of the item stops the row's handling | 3: `AFailedCreate_IsRetriedByTheNextSweep`, `ARowOfAPerson_IsNotTheItem`, `AWriteThatWasNotApplied_IsCountedForARetry` |
| Miss: the failed write has no count of its own | 2: `AFailedCreate_IsRetriedByTheNextSweep`, `ARowOfAPerson_IsNotTheItem` |
| Miss: the new item is logged as Information | 5: `ALaterSweep_FindsTheItem` (4), `AnOverdueTaskThatIsNotVerified_IsShownOnce` |
| Miss: the item does not say that the right is not proven | 1: `AnOverdueTaskThatIsNotVerified_IsShownOnce` |
| The inputs of a renewal are read although the source Action cannot be read | 4: `TheInputsReader_ThrowsForASourceThatCannotBeRead` |
| Undo takes the type of a row that is not verified | 2: `Undo_ARowThatOnlySaysItIsATaskMissedRecord_RefusesTheUndo` |
| The writer's version is that of a second read | 4: `ARowChangedAfterItWasVerified_IsWrittenNothing` |
| A reseal takes a text with an outer space; a create takes it | 3 each: `ATextWithAnOuterSpace_IsNotSealed` |
| The look-up does not log a row of another member | 1: `ARowThatIsNotVerified_IsLoggedByIdAndReason` |
| Group close: a member the block does not hold has the seal's code | 3: `AGroupClose_ClosesTheRest_AndReportsTheOther` (2), `AGroupClose_WithSeveralReasons_GivesTheFirst` |
| Group close: that code comes before one that is not verified; after one the plan does not name | 1 each: `AGroupClose_WithSeveralReasons_GivesTheFirst` |
| Client: no sentence for `source_action_unproven` | 2 of `docketClosingService.test.ts`, "documented codes" |
| Client: no note for `sibling_not_found` | 1: "closeNotes says why related Tasks were not closed" |
| Client: the note ignores the code; several Tasks have the note of one | 4 each: the same |
| One of the three callers asks the other question | guard: 2 each: `OnlyTheListedMethods_UseTheSeal`, `ThePathsToTheQuestion_AreFound` |

## Test runs

Counts as printed, on the final production code (`2af8bac57e`; the later commits hold tests only).

| Run | Result |
|---|---|
| `Spaarke.Rules.Tests` | Failed: 0, Passed: 3003, Skipped: 0, Total: 3003 |
| `Sprk.Bff.Api.Tests`, `~Services.Rules` | Failed: 0, Passed: 3521, Skipped: 0, Total: 3521 |
| `Sprk.Bff.Api.Tests`, `~Services.Ip`, data mutation, auth, record creation, field mapping, work product | Failed: 4, Passed: 16704, Skipped: 3, Total: 16711 |
| The three classes of that run this change concerns, after their update | Failed: 0, Passed: 63, Skipped: 0, Total: 63 |
| `Spaarke.ArchTests`, engine, rules, closure, renewal and recalculation classes | Failed: 1, Passed: 460, Skipped: 0, Total: 461 |
| `Spaarke.ArchTests`, lock census, seal and right guards, after the census wording | Failed: 0, Passed: 24, Skipped: 0, Total: 24 |

Two failures come from the worktree's sparse checkout, which has no client sources: `PortalRecordTokensAgreementTests` (the 4th above) and `D7EngineImageSourceGuardTests.RealRepo_HasNoCopyOfAnEngineModule`. The full suites and the publish size are measured by the session that merges this.

On the merge with IP's branch and the changes to 405n's readers (`1b24786d0b`):

| Run | Result |
|---|---|
| BFF build | 0 Warning(s), 0 Error(s) |
| `Spaarke.Rules.Tests` | Failed: 0, Passed: 3035, Skipped: 0, Total: 3035 |
| `Sprk.Bff.Api.Tests`, `~Services.Rules` | Failed: 0, Passed: 3772, Skipped: 0, Total: 3772 |
| `Sprk.Bff.Api.Tests`, `~.Ip.` (no test is under `Services.Ip`) | Failed: 0, Passed: 3999, Skipped: 0, Total: 3999 |
| `Sprk.Bff.Api.Tests`, data mutation, closure, record creation, invariants, golden file | Failed: 1, Passed: 18505, Skipped: 3, Total: 18509 |
| `Spaarke.ArchTests`, engine, rules, closure, renewal and recalculation classes | Failed: 1, Passed: 485, Skipped: 0, Total: 486 |

The two failures are the two of the sparse checkout named above.

With "verified, source deleted":

| Run | Result, as printed |
|---|---|
| BFF build | 0 Warning(s), 0 Error(s) |
| `Spaarke.Rules.Tests` | Failed: 0, Passed: 3035, Skipped: 0, Total: 3035 |
| `Sprk.Bff.Api.Tests`, `~Services.Rules` | Failed: 0, Passed: 3887, Skipped: 0, Total: 3887 |
| `Sprk.Bff.Api.Tests`, `~.Ip.` | Failed: 0, Passed: 4001, Skipped: 0, Total: 4001 |
| `Sprk.Bff.Api.Tests`, data mutation, closure, record creation, Dataverse invariants | Failed: 2, Passed: 18513, Skipped: 3, Total: 18518 |

The two failures: `PortalRecordTokensAgreementTests.TheServerTokens_AreTheSpaRecordLinkTokens` (client sources that are not in the sparse checkout) and `ProvisionProjectIdempotencyTests.ProvisionProject_WhenRecordingTheContainerTimesOut_FailsLoudlyAndLogsTheContainerId` (`System.TimeoutException : The operation has timed out.`, the test's own wait of 30 seconds). Its class alone: Failed: 0, Passed: 55, Total: 55. `Spaarke.ArchTests` runs whole on the last commit; its result is in the hand-off report.

With the two right checks:

| Run | Result, as printed |
|---|---|
| BFF build | 0 Warning(s), 0 Error(s) |
| `Spaarke.Rules.Tests` | Failed: 0, Passed: 3035, Skipped: 0, Total: 3035 |
| `Sprk.Bff.Api.Tests`, `~Services.Rules` | Failed: 0, Passed: 3954, Skipped: 0, Total: 3954 |
| `Sprk.Bff.Api.Tests`, `~.Ip.` | Failed: 0, Passed: 4022, Skipped: 0, Total: 4022 |
| `Sprk.Bff.Api.Tests`, data mutation, closure, record creation, invariants | Failed: 2, Passed: 16579, Skipped: 3, Total: 16584 |
| `Sprk.Bff.Api.Tests`, the rest of `~Dataverse` | Failed: 6, Passed: 4796, Skipped: 0, Total: 4802 (each of the 6 reads a client source file that is not in the sparse checkout) |

The two failures are the two of the run above; the class of the second alone: Failed: 0, Passed: 55, Total: 55. `Spaarke.ArchTests` runs whole on the last commit; its result is in the hand-off report.

With any completion Action, the overdue Task and the texts (on the last commit that changes production code, the one that takes the right out of the overdue Task's item):

| Run | Result, as printed |
|---|---|
| BFF build | 0 Warning(s), 0 Error(s) |
| `Spaarke.Rules.Tests` | Failed: 0, Passed: 3035, Skipped: 0, Total: 3035 |
| `Sprk.Bff.Api.Tests`, `~Services.Rules` | Failed: 0, Passed: 4022, Skipped: 0, Total: 4022 |
| `Sprk.Bff.Api.Tests`, `~.Ip.` | Failed: 0, Passed: 4024, Skipped: 0, Total: 4024 |
| `Sprk.Bff.Api.Tests`, data mutation, closure, record creation, invariants | Failed: 1, Passed: 16605, Skipped: 3, Total: 16609 |
| Client `DocketClosing` tests | 184 passed, 184 total before one line was wrapped by the formatter; `docketClosingService.test.ts` after it: 147 passed, 147 total |
| Client typecheck, ESLint and Prettier of `DocketClosing` | no finding |

The one failure is `PortalRecordTokensAgreementTests`, which reads `src/client/external-spa/src/components/detail/record-targets.ts`; the sparse checkout does not have it. The client runs used a copy of the package outside the worktree, with the packages of a full checkout. `Spaarke.ArchTests` runs whole on the last commit; its result is in the hand-off report.

## Generic writes that refuse the seal

Every one of these is refused, or skips the column, whoever the write acts for. `EngineInvariantTests.EveryStamp_IsRefused_ForEveryIdentity` and the golden file ask the shared refusal for the application, a caller and a playbook.

| Write | As the application | For a person |
|---|---|---|
| Record create | `NonEngineSystemCreate_NamingAStamp_IsRefusedAsWriterOnly`, `ACreateNamingTheSeal_IsRefused` | `ChildCreate_AnEventNamingTheEngineRight_Is403_AndNothingIsCreated` |
| Record update | `TheUpdateRecordNode_IsRefusedAStamp` | `TheConfirmedProposal_IsRefusedAStamp`, `ChildRecordUpdateCore_TheEngineRight_Is403_BeforeAnyReadOrWrite`, `ChatUpdate_TheEngineRight_IsRefused_AtValidationAndOnExecute` |
| Field mapping | `CreateAsync_ARuleTargetingTheEngineSeal_IsSkippedWithTheWarning_AndAnOrdinaryRuleIsStillFilled` | `TheFieldMappingPush_SkipsASealRule` |
| Playbook output | `TheOutputMapping_IsRefusedAStamp` | `PersistAsync_RegistryRowTargetingTheEngineSeal_IsRefusedBeforeAnyWrite` |
| Data import | `AnEventRow_NamingTheEngineSeal_IsRefused`, `TheWriterOnlyArm_Fires` | the import writes as the application only |
| Communication apply | it writes for a person only | `ASeamPayloadNamingAStamp_IsRefused` |

## Changed tests of earlier tasks

- 405n's test rows are given their seal, and their base date is stored as Dataverse gives it back.
- 405n `ATaskWithNoSource_ProvenByItsKey_IsThePeriodsTask` (2) is now part of `ATaskThatIsNotVerified_IsShownToAPerson_AndGivesNoSecond`: `PeriodTaskUnproven` in place of `PeriodTaskExists`.
- 405n `ALookalike_DoesNotSuppressTheTask`: a Task whose member was changed answers `PeriodTaskUnproven`. A verified Task under another right's Action is still a look-alike.
- 405n with 405b `ACompletionAction_WritesTheNextPeriod`: the kind "the source Action was deleted" plans the next period, as ruled; its row keeps the id. Beside it, `ACompletionAction_WhoseDeletedSourceActionIsNotNamed_IsRefused`: no id, no next period, one review item.
- 405h `AnEngineActionWhoseSourceActionIsGone_IsRefused` is now `AnEngineActionOfNoPeriod_WhoseSourceActionIsGone_IsRefused`: an engine Action that is no renewal period's.
- `CreatorPersonProvenanceOnlyGuardTests`: three files no longer name the creator person's column and left the list. The one column set an engine row is read with is `EngineTaskRow.CreatorColumns`; `EngineRowSealGuardTests` pins that only the check's own list takes it.
- `OverriddenCreatedOnWriteGuardTests`: its list also holds the two files of the seal that read the column (`EngineRowSeal`, `EngineSealStart`), and a new test holds every mention there to a read.
- `EventStateWriteOwnerGuardTests`: the creator writes the provenance at one more place (10, was 9), and `FieldProvenance` is listed because an entry of its document is named after a column.
- `EngineRightStampGuardTests`: `SourceDeletedAction` is a reviewed file and type (it compares the right, and writes nothing).
- Test rows of an engine Task or Action are given their seal (`EngineSeals.Sealed`), as the engine's create does.
- `EngineInvariantTests.TheConfirmedProposal_OtherColumns_AreWritten` named the base date among an engine Task's free columns. It now names the event's name; the base date has its own refusal tests.
- `EngineTaskCommunicationApplyTests.AdHocCreate_WhosePatchLandsOnAnEngineTask_Succeeds` wrote a base date to an engine Task. It now writes the other columns; the base date has its own test (a person's Task takes it, an engine Task refuses it).
- `ClosureAuthTests.RightLinkMismatch_…` seals its changed row, so that the right comparison is the check that answers.
- `RefuseAppOnlyWriteCharacterization.golden.txt` is regenerated: against each parent of the merge, all 60,879 earlier answers are unchanged and 258 calls are new.
- `EventStateWriteOwnerGuardTests`: the creator's baseline is 9 (was 8): the seal is in the create.

With any completion Action, the overdue Task and the texts:

- `ClosureTestRig`: its default source Action is a completion Action with a source link and its id, as the enqueuer creates it.
- `CompletionActionEnqueuerTests.OnlyAPeriodsAction_KeepsItsSourceActionsId` is now `EveryCompletionAction_KeepsItsSourceActionsId`.
- `EvaluateActionJobHandlerSourceDeletedTests`: a completion Action of no period leaves the one review item (it left none).
- `MissFallbackTests`: the case "no source Action" sealed its row again after the link was emptied, which nothing does. It is now `ATaskWhoseSourceActionWasDeleted_IsShownToAPerson`.
- `MissSweepServiceTests`: an overdue Task that is not verified is counted as `miss.task_unproven`, not `rules.exec.seal_refused`; its case moved to `MissUnprovenTaskTests`. One that is not due keeps the old count.
- `RenewalGuardTests.ARowThatIsNotVerified_IsLoggedByIdAndReason`: a row of another member is logged too.
- `ClosureSealTests.AGroupClose_ClosesTheRest_AndReportsTheOther`: a row that names another block has the code `sibling_not_found`; a deleted one is new.

With the two right checks:

- `EveryOtherReader_RefusesIt`: the right check of a close now answers `Matches` for a Task whose source Action is K. Every other reader in it still refuses K.
- `UndoServiceTests`: its completion Action has a source link, as every engine Action is created with. `ACompletionActionThatIsNotVerified_IsRefused` keeps its answer.
- `DoNotRenewExecutionTests.JobPath` also takes a plan of period 3.

## Open for uac-r2

1. Slice 5 counts the refusals: see "Slice 5, server part".
2. No surface shows words for a review item yet. `source_link_empty` has its text (`SourceDeletedAction.SourceLinkEmptyDetail`); `miss.task_unproven` has a code only.
3. Done in task 405af: a "Task date passed" Action keeps its source id. One recorded before that has none, and a close of a Task it raised still answers `source_action_unproven` when its source Action was deleted.
4. A K that is refused for another reason than a missing id still answers `right_link_mismatch`.

## Hand-off

- **data-onboarding-r1:** `RecordColumnSets.EventWriterOnlyColumns` (and `NeverDerivedColumns` with it) gained `sprk_engineseal`.
- **Whoever shows run diagnostics:** two kinds hold an engine row that is not verified, `CompletionActionUnproven` (the reasons of `SourceDeletedAction`) and `OverdueTaskUnproven` (`miss.task_unproven`). Both have `rightUnproven`.
- **405l and 405m:** a refusal is `rules.exec.seal_refused` with the reason `seal_missing` or `seal_mismatch`.

## Slice 5, server part: counting, codes and texts

Base `d84e0af163`. Nothing here ran against any environment. The base date in the forms (slice 5a) has its own note.

### What is required

1. One refusal by one check gives one log event `EngineSealRefused` (50534): the row's id, the reason, the code `rules.exec.seal_refused` and the check's name; no stamp, no seal, no other value. `EngineRowSeal.LogRefused` is the one place that writes it.
2. A rules run (the evaluation job, an interactive commit) counts each refused row once in its stored result, `RulesRunState.RefusedRows` (`refusedRows`: code, count and at most 50 row ids), whatever checks met the row.
3. A later delivery of the same run compares with the stored ids and adds only a row that is not there. An attempt that evaluates again starts its own count. An evaluated Action that is verified in a later delivery is taken out.
4. The secure-row rule stays. A row is counted only after `UpdateFieldHandler.HeldSecureAsync` answered that it is an ordinary one. Otherwise the stored result has nothing about it. When the answer cannot be read the row is not counted, the run ends as it would, and the next write of the run asks again.
5. In a recalculation and a rollback the event is logged after that same answer. The change set's error count takes an ordinary row once; a secure row is only counted as waiting.
6. The count changes no run status. When the result is too long, the row ids go first, then the plan, then the diagnostics.
7. A person's close, confirm, accept or undo is refused with a 4xx, the existing code and a fixed text.

### Inventory: where a seal's refusal is met

"Run" in the third column is `RefusedRows`. "Was" says what slice 5 changed.

| Place | Event logged | Counted | What the caller or person gets |
|---|---|---|---|
| Close, its own Task (`ClosureService`) | yes, `close` | no run | 422 `rules.closure.stamp_mismatch`, reason code `rules.exec.seal_refused`, fixed text |
| Group close, a sibling | yes, `group close` | the answer's `siblingsNotClosed` | the close goes on; `siblingsNotClosedCode` is `rules.exec.seal_refused` |
| Confirm (`ClosureService.Confirm`) | yes, `confirm` | no run | as the close, with its own text |
| Close or confirm, the seal no longer fits at the write | yes, by the writer | no run | 422 `ClosureCodes.WriteRefused` with the reason code. Was a general text; now the same text as above |
| Close or confirm, the source Action (`ClosureRightSource`) | yes. Was no event | no run | 422 `right_link_mismatch` or `source_action_unproven`, 503 when not readable (unchanged) |
| Bulk close | as the close, for each Task | no run | each item has its status and code |
| Accept a held change (`AcceptHeldChangeService`) | yes | no run | 422 `rules.exec.seal_refused`. Was a general text; now one of its own. The route is not mapped today |
| Undo, the completion Action (`UndoService`) | yes, `undo` | no run | refused with the code; now with a text. No route calls it today |
| Undo, a row the completion created | yes. Was no event | in the decision's rows left as touched | nothing is undone |
| Interactive preview and commit, the Action | yes, `interactive evaluation` | no run is started | 422 `rules.exec.seal_refused`, fixed text |
| The evaluated Action (`EvaluateActionJobHandler`) | yes, `evaluated Action`. Was an error line of its own only | the run an earlier delivery left open; without one there is no run | the job is refused; a source-deleted completion Action keeps its review item |
| Open blocks, a member (`EngineOpenBlockReader`) | yes, `open blocks` | run | the block is left out |
| Open blocks, the creating Action | yes. Was no event | run | the base date is not used |
| Renewal inputs, the Action (`RenewalInputsReader`) | yes. Was no event | run | the comparison says "changed" |
| A stored plan's Action (`RunRecorder.StoredPlan`) | yes. Was no event | run, when a run asks | the plan is not used |
| A period's Task (`RenewalPeriodTaskGuard`) | yes, `period Task` | run | `PeriodTaskUnproven`; no second Task |
| The source Action of a period's Task | yes. Was no event | run | the answer is unchanged |
| A claim's holder (`EngineEventCreator`), a write (`EngineEventWriter`), a field (`UpdateFieldHandler`) | yes | run | the intent is refused with the code |
| Completion Actions (`CompletionActionEnqueuer`) | yes | run, when a run asks | the record is refused with the code |
| The source Action of a missed Task (`ConfirmedRightOfAsync`) | yes. Was no event | the sweep's own counts | the miss is recorded as before |
| IP's completion intake, the claim's Action | yes, after the source-deleted question. Was no event | the raise's own line | `ClaimRightUnconfirmed` |
| IP's completion intake, a Task | yes, `renewal completion` | the `left` counts of the raise's line | the Task stays open |
| Recalculation, a row under the Action | yes, after the secure answer | the change set's error and not-selected counts, once | not in the change set |
| Recalculation or rollback, a write | yes. Was a warning without the event | the item | refused with the code |
| Rollback, a held change | yes, after the secure answer | no | the held change is left |
| Miss sweep, a Task that is not overdue | yes. Was an information line | the sweep's counts, `rules.exec.seal_refused` | nothing |
| Miss sweep, an overdue Task | its own warning `miss.task_unproven`, once with its review item | the sweep's counts | a review item and the notice to its assignees |
| `RenewalPeriodTaskGuard.FindHeldAsync` | no: `FindAsync` reads the same rows and logs them | by `FindAsync` | as `FindAsync` |

One row that two different checks refuse gives one event for each check, under its own name, and one in the count.

There is no snooze in the repository, so there is no such route to check.

### Texts

- Accept: "This held change cannot be applied: the rules engine cannot use the Task, because its record is not verified. Ask the rules administrator."
- Undo: "This can't be undone here: the rules engine cannot use the Action, because its record is not verified. Ask the rules administrator."
- Close and confirm keep their texts of slice 4.

### Component justification (CLAUDE.md section 11)

`EngineSealRefusals` (one internal class, no registration) and the member `RulesRunState.RefusedRows`. No new service, interface, registration, endpoint, column, table or package.

1. **Existing:** the log event, and the run's diagnostics.
2. **Extension:** the rows are met by seven components with a result type each; the log call is the one thing they share, so that call is extended. A diagnostic can be cut by the cap, and each of the seven results would have to carry the row.
3. **Cost of doing nothing:** a run's result does not say that rows were left out, and criterion 331 (one count in the run result) is not met.

`InteractiveRulesService` takes the registered `UpdateFieldHandler` as an optional parameter, for the secure answer.

### Client

No client file changed. `TaskReconcileTab.tsx` shows the server's text when it refuses a base date (tests "405h: a proposal the BFF refuses" and "405h: a new task the BFF refuses" in `TaskReconcileTab.test.tsx`).

### Start of sealing

Built before this slice, on master (PRs #4513, #4521, #4558): `-RecordSealStart` and the second part of `-Verify` in `scripts/rules/Deploy-RulesEventSchema.ps1`, the definition `sprk_RulesSealStartedOn` in `src/dataverse/solutions/SpaarkeMaster/environmentvariabledefinitions/`, tests in `tests/scripts/Deploy-RulesEventSchema.Tests.ps1`. This branch gets them when it takes master.

### Hand-off to 405l and 405m

The daily renewal check:

1. Reads the seal's result for each engine row: `EngineRowSeal.Verify`, and `EngineSealStart` for why a row has none (`MissingSealKind`).
2. Raises "this Task was changed outside the system" for `seal_mismatch` only.
3. Raises `made_before_seal` and `has_no_seal` each under its own code and wording. `has_no_seal` is a fault.
4. Above a set number of rows without a seal, gives one alert instead of a Task for each row. Periods due within 30 days keep their own lines.
5. Takes the right from the run record, never from the row. Without a run record it raises the row to the rules administrator.
6. Lists completions made outside the system.
7. Reads renewal Tasks only.

These are only in a run's result, a count or the log today, and have to reach a person:

| Answer | Where it is today |
|---|---|
| `RefusedRows` (`rules.exec.seal_refused`) | the run's result |
| `CompletionActionUnproven` | a review item in a Failed run's diagnostics |
| `RenewalPeriodReview` with `PeriodTaskUnproven` | the run's diagnostics and intent outcome; a person sees it only as the 409 of a confirm |
| `OverdueTaskUnproven` (`miss.task_unproven`) | a review item in the run's diagnostics; the assignees get a notice |
| Open blocks left out | the log's counts, and `RefusedRows` |
| Tasks IP's completion intake left open | the raise's log line |
| Not selected in a recalculation | the change set's counts |

### For uac-r2

1. For engine rows other than renewal Tasks a refusal is counted and logged and raises no finding (the brief's last bullet of slice 5).
2. A secure row that a run refuses is in no stored count, and the result does not say so.

### Proofs

Each row is one change of the production code in a scratch copy, run, and restored byte for byte.

The scratch copy is no git checkout, so two tests that look for the repository root fail there without any change too (828 tests, 2 failed); they pass in the worktree. The table leaves those two out.

| Seed | The one change | Tests that fail |
|---|---|---|
| S1 | a refused row is not collected | 6 |
| S2 | one check logs a row each time | 1 |
| S3 | the secure answer is not used | 2 |
| S4 | a fault of the secure read ends the run | 19 |
| S5 | a delivery adds its count to the stored one | 2 |
| S6 | the finished run is written without the count | 5 |
| S7 | the evaluated Action is not logged | 1 |
| S8 | the ids are kept when the result is too long | 1 |
| S9 | an attempt keeps the earlier count | 1 |
| S10 | a commit collects nothing | 1 |
| S11 | recalculation logs before the secure answer | 3 |
| S12 | rollback logs without the secure answer | 1 |
| S13 | a write of recalculation logs no event | 2 |
| S14 | the source Action of a close is not logged | 2 |
| S15 | the writer refusal of a confirm has the general text | 1 |
| S16 | the accept has the general text | 1 |
| S17 | undo has no text | 1 |
| S18 | undo does not log a created row | 1 |
| S19 | the creating Action of an open block is not logged | 1 |
| S20 | the renewal inputs log nothing | 4 |
| S21 | a miss does not log the source Action | 1 |
| S22 | the intake logs an Action before its last question | 1 |
| S23 | the intake does not log a refused Action | 2 |
| S24 | the sweep logs no event for a Task that is not overdue | 1 |
| S25 | a stored-plan Action is not logged | 1 |
| S26 | the Action of a period Task is not logged | 1 |
| S27 | a verified Action stays in the count | 1 |

No seed: the count is taken before the check that the plan fits the column, so that the check measures what is written.

### Runs

On the final code, built with `-warnaserror`:

- `Sprk.Bff.Api.Tests`, the rules filter (`Services.Rules`, `Api.Rules`, `Auth.Rules`, `Seam.Rules`, `Domain.Rules`, `DataMutation.Ip`, `DataMutation.Rules`, `Mcp.Rules`): 7,626 passed, 0 failed.
- `Spaarke.ArchTests`, the 25 guard classes that name a changed type or the log templates: 509 passed, 0 failed. No guard list changed.
