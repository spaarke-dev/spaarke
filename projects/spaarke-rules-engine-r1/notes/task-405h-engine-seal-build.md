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

## Which writes reseal

| Value | Changed by |
|---|---|
| Rule version, release, content hash | rule field update, recalculation, rollback, accepted held change |
| Type code | confirm of a held item, once |
| Base date | confirm of a held Action, rule field update, recalculation, accepted held change |

`IdentityStamps` now also holds the source Action, the closure group and the office zone: an update may not name them.

## Reader inventory (redone on this base)

The guard `EngineRowSealGuardTests` holds the complete list for the compiled BFF, with a reason for each method that does not ask. Counts: 43 methods ask the check; 73 methods name a sealed column or an older trust question and do not ask it.

Verdict "verify" (43), by file under `Services/Rules/`:

| File | Methods |
|---|---|
| `Execution/EngineEventColumns.cs` | `ReadOfficeTimeZone`, `ReadEngineRight` |
| `Execution/EngineEventCreator.cs` | `FindClaimAsync`, `HolderOf` |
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

Verdicts of the 73 that do not ask, by the reason the guard gives: declares names (9), another table (11), refuses only (11), display only (10), writes a new row or the writer's own values (7), narrows only (5), a query's filter whose rows are verified afterwards (5), the check and its two older questions (6), schema (1), and 8 that name a column or run after a check of the same row.

New since the brief's list, on this base:

- `EngineEventWriter.CloseByActionAsync`, `IpRenewalCompletionIntake`, `ClosureRightSource` and `ConfirmedRightOfAsync`: verify.
- `Sweeps/RenewalCheck/RenewalComparison.cs` (405k) compares plans with IP's rows. It reads no engine row, so it has no verdict to give.
- `IpCreatingActionWriter` changes the base date of IP's own creating Actions only. They carry no engine stamp and no seal.

New with 405n part 1 (merged at `8823571389`):

- `RenewalPeriodTaskGuard.FindAsync`: verify. Only a verified row of the right, Task type and member is the period's Task. A row this application created that is not verified, and that names the member or whose key does, answers `PeriodTaskUnproven`: nothing is created, its id is in the outcome, a person looks. A row a person made stays a look-alike. The look-up reads every engine row of the right.
- `RenewalInputsReader`: reads the Action again through `EvaluateActionJobHandler.ActionRightOfAsync`, which asks the check.
- `RenewalRightGuard.VersionOfAsync`: reads a row's version number only. The writer verifies the row in its own read of that version.
- `RenewalComparison`: reads no row. Its input already has a place for the seal's answer (`RenewalTaskSeal`); 405l fills it from `EngineRowSeal.Verify` and `MissingSealKind`.
- `IpRenewalRowReader`: IP's own table.

The brief left two readers open. Both read as the application and feed a plan, so both verify a row that claims to be the engine's: `ActionPlanEvaluator` and `InteractiveRulesService`.

No file under `Services/Ip/` changed.

## Behaviour to know

- **A missing column is read as empty.** Dataverse leaves an empty column out of an answer. The seal can be selected only together with everything it covers, so a row read without the seal is `seal_missing`, and a sealed value that was left out is a mismatch.
- **Group close.** The rest of the group closes. A sibling that is not verified, or a member the stored plan names and the block does not hold, is reported as not closed with `rules.exec.seal_refused`. A Task alone in its block now reads the stored plan once.
- **Recalculation.** A Task that is not verified is counted as not selected. It is not moved, superseded or claimed, and its intent is not listed as created.
- **A miss.** A claim holder that is not verified is recorded beside and never reused.
- **A period's Task** (405n). A Task whose source link is empty is not verified, so it answers `PeriodTaskUnproven` also when its key names the run's own Action. Before the seal such a Task answered `PeriodTaskExists`. Nothing is created in either case. The look-up finds a row by its engine right.
- **The source Action was deleted.** Its link on the rows made from it is emptied, so those rows no longer match their seal and are refused. Nothing reseals them. See "Open for uac-r2".

## Component justification (CLAUDE.md section 11)

| New | Overlaps with | Why not extended | Without it |
|---|---|---|---|
| `EventSeal`, `EngineRowSeal`, `VerifiedEngineRow` | `IsEngineStamped`, `IsAppCreated`, `EngineTaskOrigin` | They compare a row's columns with one another | Row 7 of `renewal-period-standing.md` is not met |
| `EngineSealStart` | `Get-SealStartGaps` in slice 1's script | The script cannot be called from the BFF | A row without a seal cannot be named |
| Optional app-only reader of `TopicRegistryWorkProductPersister` | the lock's reader on the other paths | This writer read no row | Its base date refusal could not look at the row |

No endpoint, package or service registration was added.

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

The guard's proofs are its own controls: probe classes that must fire (a reader of the right alone, `IsEngineStamped` alone, a shared column list, a write of the seal elsewhere, a read as the signed-in person), the real assembly that must not, and a stale entry that must.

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
- 405n with 405b `ACompletionAction_WritesTheNextPeriod_WithoutItsSourceAction`: the kind "the source Action was deleted" is now `ACompletionAction_WhoseSourceActionWasDeleted_IsRefused`. See "Open for uac-r2".

- Test rows of an engine Task or Action are given their seal (`EngineSeals.Sealed`), as the engine's create does.
- `EngineInvariantTests.TheConfirmedProposal_OtherColumns_AreWritten` named the base date among an engine Task's free columns. It now names the event's name; the base date has its own refusal tests.
- `EngineTaskCommunicationApplyTests.AdHocCreate_WhosePatchLandsOnAnEngineTask_Succeeds` wrote a base date to an engine Task. It now writes the other columns; the base date has its own test (a person's Task takes it, an engine Task refuses it).
- `ClosureAuthTests.RightLinkMismatch_…` seals its changed row, so that the right comparison is the check that answers.
- `RefuseAppOnlyWriteCharacterization.golden.txt` is regenerated: against each parent of the merge, all 60,879 earlier answers are unchanged and 258 calls are new.
- `EventStateWriteOwnerGuardTests`: the creator's baseline is 9 (was 8): the seal is in the create.

## Open for uac-r2

1. A completion Action keyed on a renewal period plans the next period also after its source Action was deleted (ruling of 2026-12-23). Deleting the source empties a sealed link, so the completion Action, or a Task made from the deleted Action, is refused by the exact match the brief asks for. Decide whether that stands or a checked step is needed. The run named by a completion Action's own run stamp is an id computed from its key and its recorder (`CompletionActionKey.RunIdFor`), for a close by a person, for IP's completion intake and for a period paid by another channel. It names no stored run, so it is no source for the deleted Action's id.
2. Slice 5 counts the refusals. The codes and the event id are here.

## Hand-off

- **data-onboarding-r1:** `RecordColumnSets.EventWriterOnlyColumns` (and `NeverDerivedColumns` with it) gained `sprk_engineseal`.
- **405l and 405m:** a refusal is `rules.exec.seal_refused` with the reason `seal_missing` or `seal_mismatch`.
