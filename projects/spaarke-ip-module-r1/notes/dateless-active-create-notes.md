# Dateless active create (owner decision 2026-12-17)

Branch `ip-r1/dateless-active-create`, from the IP module branch at 60211c8e32. Owner: refuse creating a right directly in an active stage
without its matching base date (uac-r2 recommended it and requires it before the module merges). It extends task 062's rule on leaving
Planned (`task-062-notes.md`, "Gateway and base-date rule" and the uac-r2 pass 2 fixes) to the create path.

## Paths that create a `sprk_ipright` in the BFF

Found by grepping for right creates (`RecordCreationRequest(... RightTable ...)`, `new Entity(... RightTable ...)`, every
`RecordCreationService.CreateAsync` caller, and `sprk_ipright` in the AI handlers). Every BFF create of a right goes through
`RecordCreationService.CreateAsync` with a caller principal, so it runs the right's pre-write rules (`RecordTableRules.Ip.cs`).

| Path | Entry | Covered by |
|---|---|---|
| Generic child-record create (the Create IP Right wizard's create: `ipRightService.ts` -> `createRecordViaBffWithWarnings`) | `POST /api/v1/child-records/sprk_ipright`, `ChildRecordEndpoints.CreateAsync` -> `RecordCreationService.CreateAsync` | the rule (pre-write, before the write) |
| One-member-family create (a right naming no family) | `RecordCreationService.CreateRightWithOneMemberFamilyAsync` (same route, same chat tool) | the rule on the right; the family made first is deleted by the existing compensation |
| Family wizard member create | `IpFamilyWizardService.CommitAsync` -> `IpWizardMemberWriter.CreateAsync` -> `RecordCreationService.CreateAsync` | members are always created at the IP type's Planned stage (`ReadPlannedStageAsync`), so the rule admits them; no change |
| Chat create tool (`dataverse.create_record`) | `DataverseCreateRecordHandler` -> `RecordCreationService.CreateAsync` (`ForCaller`) | the rule (same pipeline) |

Not BFF: onboarding's import (its own host and the shared registry form, `IpStatusDerivation`), and native Dataverse creates (an MDA form
or quick create saved straight to Dataverse). Updates are not creates: the stage change (`IpStageChange`, already 062's rule), the close
writer and the renewal writer only update a right.

## The rule

- One helper, `Services/Ip/IpBaseDateRule.cs`: `Decide(code, hasDate)` (null, empty or whitespace code: `NoCode`; `NONE`: allowed;
  `BaseDateColumnOf` null: `UnknownCode`; else the matching date decides, the other date never counts), `IsActive` (lifecycle neither
  Planned nor Closed), and the refusal words (`BaseDateRequiredDetail`, `FilingTypeRequiredDetail`) by occasion.
- The stage change (`IpStageChange.BaseDateRefusalAsync`) now calls `Decide` and the words; its read, log lines and answers are unchanged.
  `LeavesPlanned` uses `IsActive`.
- The create: `IpBaseDateRule.CreateRule` (`IpActiveCreateBaseDate`), a pre-write rule on `sprk_ipright` after the five right checks
  (so after the status check) and before the reference-number allocator. It is NOT in `IpRightChecks.All`, which the key-field change also
  runs (a key-field change never moves a stage). Order: not a right or a stored status: admit; no stage: admit (unchanged); the lifecycle
  through `IpStatusRules.ResolveAsync` (the derivation the status rule writes, and the lifecycle the raiser's CREATED decision reads); Planned
  or Closed: admit (unchanged); no filing type: 400 `ip_filing_type_required` "Set the filing type before creating the right in an active
  stage. Nothing was created."; the filing type's `sprk_creatingactioncode` read through the create's caller reader; a failed read, no row
  or no column: 500 `ip_check_failed`; then `Decide`: missing matching date 400 `ip_base_date_required` ("Set the filing date ..." /
  "Set the national-phase entry date before creating the right in an active stage. Nothing was created."); null or empty code and unknown
  code: 500 `ip_check_failed` "A check could not be completed, so nothing was created.", with `ip_creating_action.no_code` /
  `ip_creating_action.unknown_code` logged at Warning.
- Logging: the rule is a caller-free core and cannot log, so `PreWriteRefusal` gained `LogCode` (server log only, never in the answer);
  `RecordCreationService.RunPreWriteRulesAsync` logs it at Warning with the rule name, table and code: `[RECORD-CREATE] IpActiveCreateBaseDate
  refused a sprk_ipright: ip_check_failed | Reason: ip_creating_action.no_code`. No id exists before the write; codes only.
- Nothing is written: the rule answers at step 5½, before the one write. Answers render through the existing IP map
  (`RecordCreationProblemMap`: 400 for a refusal, 500 for undecided, the detail verbatim).
- Census and docs: `RouteAuthorizationGuardTests.Ledger.cs` (the child-record create entry), the child-record create endpoint description,
  `IpErrorCodes` / `IpRefusalCodes` comments. The codes are the existing ones; no new code.

### Read identity (differs from the brief's wording)

The brief says the reads are "app-only reference reads ... consistent with 062". 062's stage rule reads the code AS THE CALLER
(`user.GetAsync`, notes "The rule"), and every other check on the create reads reference rows through the create's caller reader. The create
rule follows 062's code: the caller reader. No new failure mode: the classification check on the same create already reads the same filing
type row as the caller. Flagged for the coordinator; switching to app-only would need an app-only reader in the pre-write seam.

## Tests

`tests/integration/seam/RecordCreation/RecordCreationServiceIpRightSeamTests.ActiveCreateBaseDate.cs` (the REAL service and REAL right rules;
partial of the pipeline seam fixture):

- `AnActiveCreate_WithoutTheFilingDate_Is400BaseDateRequired_NamingIt_AndNothingIsWritten` (one-member family and named family)
- `AnActiveNationalPhaseCreate_NeedsTheEntryDate_NotTheFilingDate`
- `AnActiveCreate_WithAFilingCode_AndOnlyTheEntryDate_IsRefused_NamingTheFilingDate`
- `AnActiveCreate_WithNoFilingType_Is400FilingTypeRequired_AndNothingIsWritten` (both family shapes)
- `AnActiveCreate_WhoseFilingTypeCodeIsNullEmptyOrUnknown_Is500CheckFailed_EvenWithADate_AndLogsTheWarningCode` (null, "", "   ",
  `SOMETHING.ELSE`, wrong-case `asset.filing.recorded`)
- `AnActiveCreate_WhoseFilingTypeAnswersWithoutTheCodeColumn_Is500CheckFailed_NeverEmptyOrNone`
- `AnActiveCreate_WithTheMatchingFilingDate_IsCreated_Active_AndTheCreatedRaiseDecidesToRaise` (both family shapes; the raise itself is
  unchanged and covered by `IpCreatingActionRaiseTests.ASingleCreate_WithAFilingDate_RaisesItsCreatingActionExactlyOnce_WithTheActingUser`)
- `AnActiveCreate_OfAFilingTypeWithTheNoneCode_IsCreated_WithNoDate`
- `APlannedClosedOrStagelessCreate_WithNoDate_IsCreatedAsBefore_EvenWithNoFilingType_OrABrokenCode` (planned, closed, no_stage)

Changed: `CreateAsync_ARightAtTheFiledStage_...` (now creates with a filing code and date); `IpWritePathFoundationTests.Registry_TheRight_...`
(the right's rule list pins the new rule between the status check and the allocator). The family wizard path is covered by the existing
`RecordCreationServicePipelineSeamTests.IpWizardMember.cs` (Planned members, unchanged, all pass with the rule). The stage change's 062 tests
(`IpStageChangeTests.BaseDate.cs`, `IpStageChangeTests.CreatingAction.cs`) pass unchanged after the refactor.

## Counts

- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 errors, 0 warnings.
- `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Ip`: 10682 passed, 0 failed, 10 skipped (18 new tests and
  theory cases). With the rule in place and the tests not yet updated, 2 failed: the old Filed-stage create (no date) and the registry pin.
- Full `dotnet test tests/Spaarke.ArchTests`: 3811 passed, 0 failed.
- `dotnet format whitespace . --folder --include <changed .cs>`: clean.

## Mutation evidence

Each mutant applied alone, focused run of `RecordCreationServicePipelineSeamTests`, `IpStageChangeTests` and `IpWritePathFoundationTests`
(433 tests, all pass at baseline), then the file restored with `git checkout`.

- M1a, drop the check on the create (the core admits at its top): 12 fail, every refusal test in the new file
  (`AnActiveCreate_WithoutTheFilingDate_...` both paths, `..._WithAFilingCode_AndOnlyTheEntryDate_...`,
  `..._WhoseFilingTypeAnswersWithoutTheCodeColumn_...`, `..._WhoseFilingTypeCodeIsNullEmptyOrUnknown_...` all 5 cases,
  `..._WithNoFilingType_...` both paths, `AnActiveNationalPhaseCreate_NeedsTheEntryDate_NotTheFilingDate`).
- M1b, drop the rule from the right's registry entry (every create path at once): 12 fail, the registry pin
  `IpWritePathFoundationTests.Registry_TheRight_RunsTheFamilyCheckFirst_ThenTheIdentity_ThenTheSeams` and the same seam refusals (the core
  test that calls the rule directly still passes).
- M2, a missing date is allowed (`Decide` answers Allowed): 9 fail, on both paths: `IpStageChangeTests.BaseDate_PlannedToPending_WithNoDate_...`,
  `BaseDate_PlannedToInForce_WithNoDate_IsRefusedToo`, `BaseDate_AFilingCodeRightWithOnlyTheNationalPhaseEntryDate_...`,
  `BaseDate_AnNpeCodeRightWithOnlyAFilingDate_...`, `Raise_NoStageToPending_WithoutTheMatchingDate_...`, and the create's
  `AnActiveCreate_WithoutTheFilingDate_...` (both paths), `..._WithAFilingCode_AndOnlyTheEntryDate_...`, `AnActiveNationalPhaseCreate_...`.
- M3, NONE requires a date (NONE decided as a filing code): 3 fail, `IpStageChangeTests.BaseDate_AFilingTypeWithTheNoneCode_EpPatUp_IsAllowedWithNoDate`
  (cases) and `AnActiveCreate_OfAFilingTypeWithTheNoneCode_IsCreated_WithNoDate`.

All restored; the tree was clean after each.

## Known limits

- Native Dataverse creates (an MDA form or quick create saved straight to Dataverse, no BFF route) are outside the BFF and not checked; a
  right created there in an active stage with no date is never docketed (062's known limit, unchanged).
- One-member-family path: the family is written first and removed by the existing compensation when the right is refused (the same as for
  every other right refusal on that path; two creates, not one transaction). If the compensating delete fails, the empty family is left
  and logged with its id (pre-existing behaviour). A pre-family check on the raw payload was not built: field mapping (fill-only) can supply
  the date or the stage after the payload, so it could refuse a create the pipeline would admit.
- The create rule reads the stage a second time (the status rule's read is not shared across rules): one more caller read on every right
  create that names a stage.
- ~~The chat create tool creates a right through the same pipeline but does not call the CREATED raise hook~~ (fixed in uac-r2 pass 1, A2 below).
- The import path's rows are not checked here (onboarding, task 070).
- Publish size not measured for this slice (one static class, no package).

## uac-r2 pass 1 fixes (2026-12-19, branch ip-r1/dateless-active-create)

### A. In this slice

**1. F3, a faulting filing-type read** (`c1f68004b0`). `IpBaseDateRule.CheckCreateAsync`: the catch around the caller read of the filing type's
`sprk_creatingactioncode` now returns 500 `ip_check_failed` ("A check could not be completed, so nothing was created.") with
`LogCode = ip_base_date.read_fault` (`IpBaseDateRule.ReadFaultCode`); `RecordCreationService.RunPreWriteRulesAsync` logs it at Warning with the
rule, table and codes only. Before, the catch fell through to the generic undecided answer with no log code. Test:
`AnActiveCreate_WhoseFilingTypeCodeReadFaults_Is500CheckFailed_NothingIsWritten_AndLogsTheReadFaultCode` (one-member family and named family:
the caller reader throws only on the rule's own `sprk_ipfilingtype_refs(...)?$select=sprk_creatingactioncode` read; 500, nothing written, any
one-member family removed, one Warning with the code and without the fault's text). Fail before: the test does not compile without the code
constant. Mutant M9 (the catch returns Admit): both cases fail.

**2. The CREATED raise moved into the create service** (`8e398abbe4`). `RecordCreationService.CreateAsync` raises it in its tail, after the
commit and after step 12 (which can still remove an isolated row), immediately before the Created outcome, through the unchanged
`IpCreatingActionRaiser.AfterCreateHookAsync` (now `HttpContext?`; null does nothing). Whether to call it is decided BEFORE the write
(`principal is CallerPrincipal && table == sprk_ipright`), so the tail names no caller holder (`PostCreateNoCallerAccessGuardTests`).
- Paths (each raises once, from the inner create of the right): child-record route, one-member family (the family's create is not a right; the
  right's inner create raises), the chat create tool (`DataverseCreateRecordHandler` -> `CreateAsync`, a mapped item, `ForCaller`), the family
  wizard's members (Planned: the raiser decides `planned`, writes and calls nothing, as before).
- Removed: the route's hook call (`ChildRecordEndpoints.CreateAsync`). The one-member-family branch had none.
- Kept from 062: after the commit, in the request, never changes the outcome (the hook catches everything); the raiser decides; AppendTo on the
  right as the acting user first (the request's bearer token, as the route hook used). Lazy: the raiser is resolved from the request's services
  inside the hook's try, so the create service takes no raiser dependency (no DI cycle). The request comes from a new OPTIONAL
  `IHttpContextAccessor` on `RecordCreationService` (`OfficeModule` now calls `AddHttpContextAccessor`, a TryAdd, next to the registration).
- App-only / person-less: a `SystemPrincipal` never raises (a right's pre-write rules refuse a system principal anyway, so no such create of a
  right exists), and a create with no request (no `HttpContext`: a scheduled or job host) raises nothing, as 062's hook did with no raiser.
- Pins: `IpCreatingActionWriterGuardTests.EntryPoints` now `(AfterCreateHook, RecordCreationService.CreateAsync)` (was the route);
  ledger entry `POST /api/v1/child-records/{table}` says the service's tail raises it for every caller create of a right, not the handler.
- Tests (`RecordCreationServiceIpRightSeamTests.CreatedRaise.cs`, real service, rules, raiser and writer; counting gateway):
  `AChatCreate_OfAnActiveRightWithItsFilingDate_RaisesItsCreatingActionExactlyOnce` (named family, one-member family),
  `AChildRecordCreate_OfAnActiveRight_RaisesOnce_NotTwice` (through `ChildRecordEndpoints.CreateAsync`),
  `APlannedCreate_ARefusedCreate_OrACreateOutsideARequest_RaisesNothing` (planned: the raiser runs once and calls nothing; refused; no request).
- Mutations: MA (the service's raise disabled) fails 4 of 6 (both chat cases, the child-record test, the planned case); MB (the route's hook call
  kept as well) fails `AChildRecordCreate_..._NotTwice` (two engine calls) and the ArchTest pin.

**Counts (A).** `dotnet build src/server/api/Sprk.Bff.Api/`: 0 errors, 0 warnings. `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter
"FullyQualifiedName~Ip|FullyQualifiedName~RecordCreation|FullyQualifiedName~DataverseCreateRecordHandler|FullyQualifiedName~ChildRecord"`:
12075 passed, 0 failed, 10 skipped. Full `dotnet test tests/Spaarke.ArchTests`: 3811 passed, 0 failed. `dotnet format whitespace` clean on the
changed .cs files. MB against the pin: `IpCreatingActionWriterGuardTests` 1 of 14 fails ("the raiser is entered only from the right's create
and the move out of Planned").

**For uac-r2 to look at (A2).** The raiser's AppendTo question now runs in the tail of `RecordCreationService.CreateAsync`, after the write.
`PostCreateNoCallerAccessGuardTests` (ISS-010 part C) forbids caller-access questions there because the decision commit's access window would
answer them from before the write. This one is sound: `CallerRecordAccessProbe` is not window-served (it asks fresh with the bearer token), and
062's route hook asked the same question at the same point in time. But the guard does not follow calls into `IpCreatingActionRaiser`, so it
does not see this question. Worth a ruling, or an explicit allow entry in that guard. Also: a create run from a job that inherited a request's
ExecutionContext could see that request's `HttpContext` (AsyncLocal); the raiser would then ask with that token and fail closed or decide as
usual, never changing the create.

### B. The same invariant on other paths: NOT done in this slice

Split off by size (the brief's ~100-step limit); nothing of B is on this branch.
- **B3, Closed then reopened** (`IpStageChange`): contained. Generalise `StoredIsPlannedOrHasNoStage` to "stored not active" (Planned, Closed or
  no stage; a stored stage with no readable lifecycle stays not covered, pass 2 K), used by both the base-date gate and the CONFIRMED hook;
  tests in `IpStageChangeTests.CreatingAction.cs` / `.BaseDate.cs` plus the `LeavesPlanned` theory (Closed -> Pending/In force true). No
  conflict found with `IpStatusRules` (a reopen is an allowed routine move that clears the closed reason,
  `ApplyAsync_ReopeningAClosedRight_ClearsTheClosedReason`; its stored right has a filing date, so it stays green). Contract §2.1 defines
  CONFIRMED as "Planned -> Pending"; a reopen raise widens that wording (the writer answers AlreadyRaised when an Action exists).
- **B4, edits after create**: needs a design decision before building. The brief places the check "where the other right update rules run",
  but no such shared step exists for generic updates: DEF-8 (task 023) chose "lock + typed change, no generic update hook". Found so far:
  the chat update tool (`DataverseUpdateRecordHandler`) PATCHes `sprk_ipright` as the caller with column-NAME checks only
  (`RefuseFixedAfterCreateColumns`, `RefuseWriterOnlyColumns`), and `sprk_filingdate` / `sprk_nationalphaseentrydate` are in neither list, so
  chat CAN clear a base date today. The child-record PATCH refuses `sprk_ipright` (not in `RefileTables`). The filing type is in
  `FixedAfterCreateColumns`, so it changes only through `IpKeyFieldChange` (the one place for that half). Still to map: the Update Record
  playbook node, field mapping on update, and any other writer of the two date columns. Choices: (a) a stored-row check in the chat update
  tool (and every other generic updater) that reads lifecycle, filing type and code; (b) make the two dates fixed-after-create and add a typed
  "set base date" change (062 notes: "no BFF route writes a right's base dates"), so a clear is refused by name and a correction goes through
  the typed route; (c) a new generic update rule seam, which reverses DEF-8.

## B3: reopen (2026-12-19, branch ip-r1/dateless-active-create)

**Before.** `IpStageChange.LeavesPlanned` was true only when the stored right was Planned or had no stage, so a Closed right reopened into an
active stage needed no base date and raised nothing. **After.** The stored right is "not active" when its lifecycle (the one `IpStatusRules`
derives and writes, read with the row) is Planned or Closed, or it has no stage; `LeavesPlanned` = stored not active AND moved active
(`IpBaseDateRule.IsActive`). It gates both the base-date rule and the CONFIRMED raise, so a reopen needs the matching date (400
`ip_base_date_required`), a filing type (400 `ip_filing_type_required`), and raises CONFIRMED. A move between active stages, a close and a
move into Planned are unchanged. The writer still holds at most one Action per right: a reopen of a right that has one is AlreadyRaised (the
engine is asked again with that id); a right with none (e.g. created Closed) gets one written. A stored stage with no readable lifecycle stays not
covered (pass 2 K). The method keeps the name `LeavesPlanned` (tests and ledger cite it); its doc says what it now means.
- Commits: `632fa7e4ff` (code and tests), `0cc3d0c61c` (contract §2.1 wording + version-history row "1.4.0 (PATCH clarification, B3)": no member,
  field or payload change, so the number stays, as the earlier clarification rows did; the rules engine session is asked to acknowledge).
- Tests (`IpStageChangeTests.BaseDate.cs` / `.CreatingAction.cs`): `BaseDate_AClosedRightReopenedIntoAnActiveStage_WithoutTheDate_Is400BaseDateRequired_AndSendsNoPatch`
  (FILED, GRANTED), `BaseDate_AClosedRightReopenedWithNoFilingType_Is400FilingTypeRequired_AndSendsNoPatch`,
  `BaseDate_AMoveBetweenActiveStages_RunsNoCheck_EvenWithNoDate`, `Raise_AReopen_WithTheDate_AndNoActionYet_WritesAndRaisesOneConfirmed`,
  `Raise_AReopen_OfARightThatAlreadyHasItsAction_IsAlreadyRaised_AndASecondReopenRaisesNothingNew` (one Action, three engine calls with the
  same CONFIRMED id), `Raise_AReopen_WithoutTheDate_IsRefused_AndRaisesNothing`, `Raise_AMoveBetweenActiveStages_RaisesNothing_EvenWhenAnActionCouldBeWritten`;
  the `LeavesPlanned` theory gained Closed -> Pending / In force (true), Closed -> Planned / Closed and In force -> Pending (false). The existing
  Planned and no-stage tests and `ApplyAsync_ReopeningAClosedRight_ClearsTheClosedReason` stay green.
- Mutations (each alone; `IpStageChangeTests`, 86 tests; restored after each): the check gated on the old Planned-or-no-stage set (Closed
  excluded at the base-date call only): 4 fail (both reopen-without-date cases, `Raise_AReopen_WithoutTheDate_...`, the reopen with no filing
  type). The raise gated the same way: 2 fail (`Raise_AReopen_WithTheDate_AndNoActionYet_...`, `Raise_AReopen_OfARightThatAlreadyHasItsAction_...`).
- Open: the refusal words still say "moving the right out of Planned" on a reopen (`IpBaseDateRule.Occasion.LeavingPlanned`); a reopen wording
  would be a new occasion. Not changed (wording, not asked).

## uac-r2 3a / 3b / 3c (2026-12-19, same branch)

**3a, the acting user is the caller the create authorised** (`60e9b2e5ad`). `RecordCreationService.CreateAsync` decides before the write
`IpCreatedRaiseCaller(ObjectId, SystemUserId)` from the `CallerPrincipal` (its oid when the path carried one; the step-1 WhoAmI systemuserid)
and passes it to `IpCreatingActionRaiser.AfterCreateHookAsync`. With an oid the hook compares the request user's oid
(`CallerResolution.ResolveObjectIdGuid`); without one the raiser compares the token's systemuserid (the one it already resolves for the engine)
with the create's. A mismatch, a request with no oid claim when the create had one, or a caller with neither id: nothing asked, written or
raised; Warning `ip_creating_action.caller_mismatch` with the right id only. Pins in `IpCreatingActionWriterGuardTests` updated
(`AfterCreateHookAsync`, `AfterCreateAsync`, `RaiseAsync`). Tests: `TheCreateHook_ForARequestOfAnotherPerson_RaisesNothing_AndLogsCallerMismatch`
(another_object_id, no_object_id_claim, another_systemuser, no_identity), `TheCreateHook_ForTheSamePerson_ByObjectId_Raises`, seam
`ACreate_RunInTheRequestOfAnotherPerson_RaisesNothing` (real service; the seam request now carries the caller's oid claim). Mutations: oid
comparison off: 3 fail (the two oid cases and the seam test); systemuserid comparison off: 1 fails (another_systemuser).

**3b, no silent miss** (`d82b82b2b0`). `IpCreatedRaiseCaller.ActiveAtCreate` (from the derived lifecycle the create wrote,
`IpCreatingActionRaiser.IsActiveLifecycle`: long, int, OptionSetValue or JSON number; absent is not active). With no `HttpContext` the hook
raises nothing (as before) and, for an active right, logs Warning `ip_creating_action.no_request` with the right id. Planned, Closed and stageless
creates stay quiet; a system principal never reaches the hook (no Warning). Tests: `TheCreateHook_WithNoRequest_LogsNoRequest_OnlyForARightCreatedActive`,
`IsActiveLifecycle_*`, seam `ACallerCreateOutsideARequest_LogsNoRequest_OnlyForAnActiveRight` (active, planned) and
`ASystemCreateOfARight_OutsideARequest_LogsNoNoRequestWarning`. Mutation (the Warning branch off): 2 fail (the hook's active case and the seam's
active case).

**3c, explicit allow entry** (`2bbbb8a592`). `PostCreateNoCallerAccessGuardTests` part 2b: a `Type.Method(...)` call reached from the post-write
tail fails when that method of that BFF class asks a caller-access question (it names a caller-access type, a field/property/primary-ctor
parameter typed with one, or transitively a same-class method that does), unless `AllowedPostCreateCalls` lists it. One entry:
`IpCreatingActionRaiser.AfterCreateHookAsync`, "post-commit AppendTo probe for the creating-Action raise (062), not the decision window". An entry
that no longer asks or is no longer called fails (stale). Method level, not class level: a class-level first cut flagged two pure helpers the
tail already calls (`ChildRecordEndpoints.Noun`, `OwnedChildWrite.ParentsOf`). Controls: must fire on the raiser's other hook, another asking
class (short and qualified), and the same through a reached method; must not fire on the allowed call (short and qualified), a pure helper of an
asking class, a plain class, a comment, or a call before the write. Mutations: entry renamed: the real test fails (stale entry) and the control
fails; entry deleted: the real test fails naming `RecordCreationService.cs ... calls IpCreatingActionRaiser.AfterCreateHookAsync`. Limit: a call
through an instance field is not seen (name match, as the guard's other parts).

**Counts (B3 + 3a-3c).** `dotnet build src/server/api/Sprk.Bff.Api/`: 0 errors, 0 warnings. `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter
"FullyQualifiedName~Ip"`: 10721 passed, 0 failed, 10 skipped. Full `dotnet test tests/Spaarke.ArchTests`: 3812 passed, 0 failed.
`dotnet format whitespace` on the changed .cs files: no content change.
