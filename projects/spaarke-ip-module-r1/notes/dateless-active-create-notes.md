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

## B4: base-date edits (2026-12-19, same branch; uac-r2 option (b))

**Owner rule.** An active right (lifecycle neither Planned nor Closed) has its filing type's matching base date (`IpBaseDateRule`; `NONE` exempt).
B4 closes the edit paths: the two dates are fixed after create on every generic path, a typed route changes them, and a key-field change of the
filing type re-runs the rule.

**0. Wording** (`bdac3088a9`). `Occasion.LeavingPlanned` now reads "Set the ... before moving the right into an active stage. Nothing was changed."
(a reopen included). The create keeps "... before creating the right in an active stage. Nothing was created." Tests that pinned the old text:
`IpStageChangeTests.BaseDate.cs` (5 asserts).

**1. Fixed after create** (`eb9fce5af9`). `IpBaseDateRule.BaseDateColumns` (`sprk_filingdate`, `sprk_nationalphaseentrydate`; one list, also the stage
change's read) joins the right's `FixedAfterCreateColumns` in `RecordTableRules.Ip.cs`. Every path that asks `RecordTableRules.RefuseFixedAfterCreateColumns`
refuses them, set or cleared, before any read. The coverage is NOT mechanical: the ArchTest `CoreRecordPairUpdateCheckGuardTests` forces
the callers of the APIs it scans (`IFieldMappingDataverseService.UpdateRecordFieldsAsync` / `UpdateExistingRecordFieldsAsync`, `IDataverseUserClient.PatchAsync`) to ask the check (or be a listed typed writer), but it does
not cover `IGenericEntityService.UpdateAsync` or a hand-written PATCH (its remarks, "Not covered"). uac-r2's pass checked every dynamic-table
app-only updater and found no hole today (the table below); extending the guard to `IGenericEntityService.UpdateAsync` is a follow-up.

Update paths that can write the two columns on `sprk_ipright`, and how each is covered:

| Path | Covered by |
|---|---|
| Chat update tool (`DataverseUpdateRecordHandler`, `ValidateChat` and `ExecuteChatAsync`) | refuses (`record_update.fixed_after_create`); test `SecureChildOwnershipAiToolTests.ChatUpdate_ARightsBaseDate_*` |
| Update Record node / action seam (`UpdateRecordActionCore`, also `PublicContracts.ActionSeam`) | refuses; `IpBaseDateGenericPathTests.TheUpdateRecordNode_IsRefusedABaseDate` |
| Child-record update core (`ChildRecordEndpoints.UpdateAsync`; the route also refuses `sprk_ipright` as no re-file table) | refuses (403); `ChildRecordUpdateCore_ARightsBaseDate_*` |
| Re-file core (`OwnedChildWrite.RefileAsync`) | refuses; `RefileCore_ARightsBaseDate_*` |
| Playbook output mapping (`DataverseUpdateHandler`), work-product persister (`WorkProductRecordPersister`) | refuse (same check; pinned by the ArchTest) |
| Field mapping on update (the push, `FieldMappingEndpoints` per-child loop and `PushMayWrite`) | **skips** the rule (a `Skipped` result with the reason; the rest of the push applies); `IpBaseDateGenericPathTests.ThePush_SkipsABaseDate` |
| Repair (`RecordCreationService.Repair`) | never fills a fixed-after-create column, so it no longer fills a mapped base date |
| Typed writers (`IpKeyFieldChange`, `IpStageChange`, `IpPartyChange`, `IpAdminService.RenumberAsync`, the renewal writer, the close transaction) | closed column sets without the dates (unchanged) |
| Create paths (child-record create, chat create, one-member family, wizard members) | not affected: fixed-after-create is update-only; create mapping can still supply a date |

Convention (field mapping): a generic UPDATE payload naming a fixed-after-create column is refused whole; the field-mapping PUSH skips the rule
for that column visibly and applies the rest (`FieldMappingEndpoints` "a rule aimed at either is skipped, as above, and the rest applies").
Not BFF: native Dataverse edits (MDA form) and onboarding's import, as before.

Tests: `IpBaseDateGenericPathTests` (registry pin; must-fire: each date in four key forms, alone and with another column; must-not-fire: publication,
grant and registration dates, the title, and the same names on `sprk_matter` / `sprk_ipfamily`; the push; the node set and cleared), the chat
tool, child-record and re-file core cases above, and two `InlineData` on `IpWritePathFoundationTests.RefuseFixedAfterCreateColumns_EveryKeyFieldOfARight_*`.
Mutation (both dates removed from the set): 17 of 27 fail (every must-fire, the pin, the push and the node; the must-not-fire cases pass).

**2. Typed base-date change** (`30f6a85134`). `PATCH /api/ip/rights/{id}/base-date` (`ChangeIpRightBaseDate`, `IpEndpoints.ChangeBaseDateAsync` ->
`Services/Ip/IpBaseDateChange.cs`). Body: `sprk_filingdate` and/or `sprk_nationalphaseentrydate`, each `yyyy-MM-dd` or `null` (logical names, as
the other IP typed routes; anything else 400 `ip_key_change_invalid`).
- Read as the caller (`IpKeyFieldChange.ReadStoredAsync`, the one 404); Write on the right asked as the caller (`CallerRecordAccessProbe`, as the
  non-routine close asks it: denied 403 `record_creation.denied`, unknown 500 `ip_check_failed`); written by the app
  (`IGenericEntityService.UpdateIfRowVersionMatchesAsync`), the two columns only, conditional on the version read.
- Rule: a set or a correction to another date is always allowed (062's K). A clear on an active right (stored lifecycle not Planned/Closed, or a
  stored stage with no readable lifecycle: fail closed) reads the filing type's code AS THE CALLER and decides on the right as it will be:
  clearing the date the code needs is 400 `ip_base_date_required` ("The filing date is required while the right is in an active stage, so it
  cannot be cleared. Nothing was changed."); clearing the other date is allowed (also when the needed date was already missing); no filing type
  400 `ip_filing_type_required`; null/empty/unknown code or a failed read 500 `ip_check_failed`. Planned, Closed and stageless: any change allowed.
- Shared caller side: the stage change's code read and decision moved to `IpStageChange.CallerBaseDateVerdictAsync` (same words and logs; the
  log tag is a parameter); `StoredIsNotActive` is internal. Two new `IpBaseDateRule.Occasion` values (`ClearingBaseDate`, `ChangingFilingType`) and
  `BaseDateClearRefusedDetail`. No new error code.
- **Concurrency: no lease.** The brief asked for "the right's per-right lease (the one stage changes use)". Stage changes use no lease: they are
  the caller's version-conditional PATCH (the only per-right lease in the module is W3's renewal writer, `ip-renewal-write:{id}`). The base-date
  change is conditional on the same `versionnumber`, so a stage change committed between its read and write is 409 `ip_change_conflict` with
  nothing written, and the reverse holds for the stage change. Flagged for the coordinator; a lease would need both routes to take it.
- No engine raise. Engine re-evaluation on a base-date correction is pending rules-engine-r1's answer.
- Pins: ledger `HandlerDecision` "PATCH /api/ip/rights/{id:guid}/base-date" and the `IpEndpoints.cs` governed-file text;
  `ExternalDocumentNarrowingGuardTests.GenericWritersThatUpdateNoDocument` (the app-only generic writer, task 188 r4e); new
  `IpBaseDateChangeFieldSecurityGuardTests` (the two dates must stay unsecured while the app writes them; column set pinned; must-fire on a secured
  copy). The CREATED/CONFIRMED raise pins are untouched.
- Tests `IpBaseDateChangeTests` (32): shape (7), set and correct, clear refused on Pending and In force, NPE code, clear-plus-set, other date allowed
  (both codes, and when the needed date is already missing), Planned/Closed/stageless, stage without lifecycle (fail closed), NONE, null/empty/
  whitespace/unknown code, failed read, no filing type, no Write 403, unverified Write 500 (probe null and not wired), unreadable right 404 before the
  probe, a stage change committed in between 409, a faulted write 500.
- Mutations: the clear refusal dropped: 11 of 32 fail; the Write check dropped: 1 fails (`ACallerWithoutWrite_Is403_*`).

**3. Key-field change of the filing type** (`017c9dacc1`). `IpKeyFieldChange.ApplyAsync`: when a right's filing type changes (named and different
from the stored one) and the stored right is active, the rule runs against the NEW type's code (read as the caller) with the STORED dates
(read with the row, `ReadStoredAsync` extra columns): missing matching date 400 `ip_base_date_required` ("Set the national-phase entry date before
changing the filing type of a right in an active stage. Nothing was changed."); null/empty/unknown code 500; `NONE` allowed. After the IP checks,
before the write. The key-field body carries no date (`FieldsByTable` has none), so the user sets the date first through the route in item 2;
the error detail does not name routes (no existing detail does), the route description says so. Tests `IpKeyFieldChangeTests.BaseDate.cs` (9).
Mutation (the re-run dropped): 5 fail.

**Unresolved / for the coordinator.**
- The lease (above): version-conditional writes used instead; say if a real per-right lease is wanted on both routes.
- The base-date route's unverified-Write answer is 500 `ip_check_failed` (no new code); the close uses its own 403 `ip_close_access_unverified`.
- The Create IP Right wizard client and any client that PATCHes the dates through the generic route will now get `record_update.fixed_after_create`
  (client not touched, per the brief). No client caller was changed.
- Native edits stay open: the right's MDA form script (`Spaarke.UI.Components` `ipRightForm`, test `ipRightForm.test.ts`) leaves `sprk_filingdate`
  editable (not in `RIGHT_READ_ONLY`), and a native save goes straight to Dataverse, so a user can still clear an active right's base date on the
  form. Same known limit as native creates; making the two dates read-only on the form (and pointing at the route) is a client change, not done here.

**Counts (B4).** `dotnet build src/server/api/Sprk.Bff.Api/`: 0 errors, 0 warnings. `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter
"FullyQualifiedName~Ip|FullyQualifiedName~RecordCreation|FullyQualifiedName~DataverseUpdateRecordHandler|FullyQualifiedName~UpdateRecord|
FullyQualifiedName~ChildRecord|FullyQualifiedName~SecureChildOwnershipAiToolTests|FullyQualifiedName~FieldMapping"`: 13242 passed, 0 failed,
10 skipped. Full `dotnet test tests/Spaarke.ArchTests`: 3815 passed, 0 failed. `dotnet format whitespace` on the changed .cs files: clean.

## B4: uac-r2 pass fixes (2026-12-19, same branch)

**1. Base dates locked on the form** (`e0e870311f`). `sprk_filingdate` and `sprk_nationalphaseentrydate` join `RIGHT_READ_ONLY` in
`sprk_ipright_form.js` (and the identical SpaarkeMaster web-resource copy), carry `disabled="true"` in both SpaarkeMaster form XML copies
(`{b1f27f03-...}.xml` and `_managed.xml`), and join the deploy script's `$RightMustBeLocked` (its -Verify also derives the disabled check from
`RIGHT_READ_ONLY`). This closes the "native edits stay open" item above for the form; a native write outside the form (e.g. onboarding's import)
is unchanged. `ipRightForm.test.ts`: the two dates are in the must-lock set; the editable cases now use the publication and grant dates; a new
test pins both form XML copies and the deploy list. Fail before (old script, XML and deploy script restored): 2 of 38 fail; after: 38 pass.

**2. A form UI for the base-date route: NOT built (stop condition).** No form UI changes a right's stage either: the right's `RibbonDiff.xml`
has only the New buttons (the Create IP Right wizard), `sprk_stageid` is disabled on the form, and no web resource, code page, PCF or shared
component calls `/api/ip/rights/{id}/stage` (or any `/api/ip/rights/` route; the only client IP calls are the wizard's `/api/ip/lookups/*`
and IP Administration's admin routes). So there is no pattern to copy, and a new surface needs a decision. Consequence: with the dates now locked,
a Planned right gets its base date only through the API (`PATCH /api/ip/rights/{id}/base-date`) or at create.

**3. Dates before 1753** (`fccfdadaaf`). `IpBaseDateChange.ParseChange` refuses a date before 1753-01-01 with 400 `ip_key_change_invalid`
(the route's existing bad-body code): "Nothing was changed: '<column>' must be on or after 1753-01-01.", before any read. Route description and
remarks updated. Tests `IpBaseDateChangeTests.ADateBefore1753_Is400KeyChangeInvalid_BeforeAnyRead` (both columns, 1752-12-31) and
`TheFirstDateDataverseStores_1753_01_01_IsAccepted`. Mutations: check dropped: 2 of 35 fail; `<` to `<=`: 1 fails (the 1753-01-01 case).

**4. Corrections.** The "mechanical" wording in item 1 of B4 above is replaced: the guard does not cover `IGenericEntityService.UpdateAsync`;
uac-r2's pass found no hole today; extending the guard is a follow-up. Ledger (`c1b816f4b0`): the B4 re-run citation is `IpKeyFieldChange.cs:280-286`.
Still stale, not changed (not asked): the same ledger entry cites `IpKeyFieldChange.cs:143 ParseChange`; `ParseChange` is at :119.

**Counts.** `dotnet build src/server/api/Sprk.Bff.Api/`: 0 errors, 0 warnings. `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter
"FullyQualifiedName~Ip"`: 10795 passed, 0 failed, 10 skipped. Full `dotnet test tests/Spaarke.ArchTests`: 3811 passed, 0 failed (the ledger
test included). Jest `ipRightForm.test.ts` (main checkout's `node_modules`, scratch config): 38 passed. ESLint on `ipRightForm.test.ts`: clean;
`node --check` on the form script: clean. `dotnet format whitespace` on the changed .cs files: no change.

## B4: engine base-date sync (2026-12-19, same branch; rules-engine-r1's two asks, uac-r2 constraints 1-3)

**Problem.** The typed base-date change corrected the right but left its creating Action (062's app-written `sprk_event`) on the old
`sprk_basedate`, so the engine's base-date check (#4392) refused it as `base_date_mismatch` for good.

**1. The Action in step** (`IpBaseDateChange.ActionsToSyncAsync`, commit in `ApplyAsync`).
- When the change SETS the date the right's filing-type code names (`IpCreatingActionRaiser.BaseDateColumnOf`, the code read AS THE CALLER
  through the new `IpStageChange.CallerCreatingActionCodeAsync`, the read half extracted from `CallerBaseDateVerdictAsync` with no change of
  behaviour) and the right has a creating Action, the Action's `sprk_basedate` is set to the SAME `DateTime` written to the right
  (uac-r2 constraint 1: one normalised value from `fields`, never the body separately), as the application, in ONE `ExecuteTransaction`
  with the right's version-conditional update (`UpdateRequest`, `RowVersion` = the version read, `IfRowVersionMatches`; 063's
  `IpRenewalPeriodWriter` / the close's pattern). A version mismatch in the transaction is 409 `ip_change_conflict` (detected through the
  fault, `SignalWriter.IsConcurrencyVersionMismatch`), any other failure 500; neither row changes.
- Found only at 062's deterministic ids (`IpCreatingActionWriter.ActionIdOf`, CREATED and CONFIRMED), read app-only by primary key
  (`IpCreatingActionWriter.ReadAtAsync`, the writer's own read, now shared). Trust: `IpCreatingActionWriter.IsAppWrittenActionOf` (created
  by the application, `createdonbehalfby` null, regarding this right: the half of 062's `IsOurs` without the code; `IsOurs` now calls it).
  A row there that fails it, with no trusted row, refuses the whole change: 500 `ip_check_failed`, Warning `ip_base_date.action_untrusted`
  (right and row ids), nothing written. A foreign row at one id beside the application's Action at the other is left alone (as the writer
  leaves it) and the Action is synced.
- Only `sprk_basedate` (uac-r2 constraint 2): `IpCreatingActionWriter.BaseDateUpdate(actionId, baseDate)` is THE one update of an existing
  Action: the target carries `sprk_basedate` only, no row version, keys or related entities, and the request carries `Target` only; the
  code, right, name, owner, creator and origin stamps are never in it.
- Left alone: a clear, a change of the other date only, a `NONE` code, a right with no Action (e.g. Planned since create; no code read
  then). An Action present with a code that cannot be decided (no filing type, null/empty or unknown code, a failed read) fails closed:
  500 `ip_check_failed`, nothing written.

**2. The gap made visible.** After a committed sync: Warning `ip_base_date.engine_not_told` with the right id and the Action id (no
dates). TODO in `IpBaseDateChange.ApplyAsync` names the rules engine's future gateway method `BaseDateChanged(rightId, actionEventId)`.

**Writer-only (uac-r2 constraint 3)**, `IpCreatingActionWriterGuardTests`: `BaseDateUpdate`'s one caller is `IpBaseDateChange.ApplyAsync`;
`ActionIdOf`'s callers are only the writer's `WriteAsync` and `IpBaseDateChange.ActionsToSyncAsync` (nothing else addresses a creating
Action by id); `IpBaseDateChange`'s `IGenericEntityService` members are pinned to `UpdateIfRowVersionMatchesAsync`, `ExecuteTransactionAsync`,
`GetCurrentIdentityIdAsync`. Must-fire control: fixture `ForeignBaseDateUpdate` (calls both from elsewhere: both reported); must-not-fire:
the same fixture as the allowed caller passes. Not covered (as before): reflection, `dynamic`, and a hand-built `sprk_event` update that does
not use `ActionIdOf` (it could not know the Action's id without it, short of a query).
Ledger: the base-date route's `HandlerDecision` rewritten with the sync and current line citations; `ExternalDocumentNarrowingGuardTests`
reason for `IpBaseDateChange::ApplyAsync` names the Action's column.

**Tests** (`IpBaseDateChangeTests.ActionSync.cs`, 19 cases; the fake transaction is all-or-nothing and a write outside the right's
transaction is applied on its own, so it shows): matching date with an Action (CREATED filing, CONFIRMED filing, CONFIRMED NPE): one
transaction of two requests, the right conditional on version 7 with only the date, the Action only `sprk_basedate` equal to the right's
value, no separate right write, one `engine_not_told` Warning with both ids and no date in any log line; both dates set (only the matching
one copied); a foreign row beside the Action; the transaction failing (version moved 409, fault 500): neither row, no Warning; untrusted
(another creator, on a user's behalf, another right): 500, nothing written, `action_untrusted` Warning; non-matching date, no Action, `NONE`,
a clear: the right alone, Action untouched, no Warning; Action present with null/unknown code, no filing type, failed code read: 500;
`BaseDateUpdate` shape. The existing 35 cases pass unchanged (the class gained default setups: no Action, the identity, the transaction).

**Mutations** (`IpBaseDateChangeTests`, 54): Action update dropped (right written alone): 5 fail (the 3 matching-date cases, both-dates,
foreign-beside). Action written outside the right's transaction (its own transaction, then the right's conditional update): 6 fail (both
transaction-failure cases, the 3 matching-date cases, both-dates). Trust check dropped: 4 fail (the 3 untrusted cases, foreign-beside).

**Open (for the coordinator).** (a) The matching date comes from the right's CURRENT filing-type code, as briefed; an Action written under
another code (the filing type changed after the raise) is synced from the current code's date; the engine refuses such an Action on its code
anyway. (b) A clear of the matching date of a Planned/Closed right that has an Action leaves the Action on the old date (a clear is not a
set). (c) The sync makes a set of a matching date on a right with an Action read the code as the caller: such a right with no filing type, or
a null/unknown code, now gets 500 on a set that was allowed before.

**Counts.** `dotnet build src/server/api/Sprk.Bff.Api/`: 0 errors, 0 warnings. `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter
"FullyQualifiedName~Ip"`: 10814 passed, 0 failed, 10 skipped (10795 + 19). Full `dotnet test tests/Spaarke.ArchTests`: 3818 passed, 0 failed
(3815 + the 3 new guard facts). `dotnet format whitespace` on the changed .cs files: clean. The route description (`IpEndpoints.cs`) now
says the Action is kept in step and the engine is not told yet.

**ArchTests count (3815 at `4e421dc835`, "3811" in the pass-fix counts above).** No test is gone. `git diff 4e421dc835 668d035b8f --
tests/Spaarke.ArchTests` is two ledger text edits only. Full runs with TRX at both commits (temporary worktree): 3815 and 3815, the same 3815
test names (0 gone, 0 added). The "3811" was a stale figure: 3811 is the count of runs made before `2bbbb8a592` (02:44, +1: "uac-r2 3c: a
post-create call to a caller-access method fails unless allow-listed...") and `30f6a85134` (04:10, +3: `IpBaseDateChangeFieldSecurityGuardTests`:
"the column set is exactly the 2 reviewed base dates", "neither base date is field-secured...", "field security control (must fire / must
not fire)..."), e.g. the 02:03 verification log; all four run at both commits.

### uac-r2 scoped fixes (review of `668d035b8f..6ad8238b54`)

1. **Version-conditional Action update** (`384d2702d5`). `IpCreatingActionWriter.ReadAtAsync` also selects `versionnumber`; `VersionOf`
   reads it with the trust check; `BaseDateUpdate(actionId, baseDate, rowVersion)` sets `RowVersion` and `IfRowVersionMatches` in the right's
   `ExecuteTransaction`. An Action changed since its read is 409 `ip_change_conflict`, neither row changes; an Action whose version cannot be
   read is 500, nothing written. Guard signature updated. Tests: `AnActionChangedBetweenItsReadAndTheCommit_Is409ChangeConflict_AndNeitherRowChanges`,
   `AnActionWhoseRowVersionCannotBeRead_Is500CheckFailed_AndNothingIsWritten`; the matching-date and builder tests assert the condition and
   version. Mutation (condition dropped from `BaseDateUpdate`): 5 of 56 fail (the 409 test, the 3 matching-date cases, the builder test).
2. **No filing type is 400** (`cb3d3c8dbd`). With an Action present, no filing type answers 400 `ip_filing_type_required` ("Set the filing
   type before changing a base date of a right whose creating Action has been raised. Nothing was changed."; new
   `IpBaseDateRule.Occasion.SettingRaisedBaseDate`); a null, empty or unknown code stays 500. Test:
   `WithAnAction_NoFilingType_Is400FilingTypeRequired_AndNothingIsWritten` (the case left the 500 theory). Mutation (back to 500): 1 fails.
3. **The skipped foreign row is visible** (`b86dff421b`). A foreign row at one id beside the application's Action at the other is still
   skipped and the Action synced, with a Warning `ip_base_date.action_untrusted` naming the foreign row's id only. Test: the foreign-beside
   case asserts that Warning (and one `engine_not_told`). Mutation (Warning dropped): 1 fails.

Ledger (`018ceb6237`): version-conditional Action update, 400 without a filing type, the foreign-row Warning, current line citations.
Counts: build 0 errors, 0 warnings; `--filter "FullyQualifiedName~Ip"` 10816 passed, 0 failed, 10 skipped (10814 - 1 moved case + 3 new);
full ArchTests 3818 passed, 0 failed; `dotnet format whitespace` on the changed .cs files: clean.


## Item 1: wizard date field (owner 2026-12-20)

Branch `ip-r1/wizard-date` (from `bd94eb0812`). The Create IP Right wizard now asks for the base date the server requires when the user picks an
active stage (neither Planned nor Closed), so the 400 `ip_base_date_required` the dateless-active-create rule gives can be fixed in the wizard.
No server file changed.

### What the lookup returns (and where the code comes from)

`GET /api/ip/lookups/filing-types` returns `{ id, code, name, parentRule, parentSameOffice }`: `code` is the filing type's OWN code (`sprk_code`, e.g.
`UTILITY`), NOT its `sprk_creatingactioncode`. The date cannot be decided from the lookup. The wizard reads the creating Action code of the picked
filing type the way it already reads stages, as the caller through the data service: `retrieveRecord('sprk_ipfilingtype_ref', id,
'?$select=sprk_creatingactioncode')` (the server reads the same column as the caller for its own check, so a caller that can create can read it).
Only read when the stage is active. No server change was needed; if a deployment's field security hid the column from callers, the read would fail and
the form says so and blocks Create (fail closed). Flagged for the owner: an alternative is to add `creatingActionCode` to the lookup row.

### Behaviour

- Active stage (lifecycle neither Planned `659490000` nor Closed `659490003`; Closed is never offered) and a filing type whose code is
  `ASSET.FILING.RECORDED` or `ASSET.NATIONAL_PHASE_ENTRY.RECORDED`: ONE required date field, labelled "Filing Date" or "National Phase Entry Date"
  (the columns' display names), `<Input type="date">` (value `yyyy-MM-dd`).
- Hidden and not sent for: Planned, no stage or filing type yet, code `NONE`, and an empty or unknown code (the server refuses those itself, 500
  `ip_check_failed`; its message shows).
- Next/Create is blocked until the date is a real `yyyy-MM-dd` date. While the code is being read, or if the read fails, the form is blocked with the
  reason (no guessed date).
- Payload: the date goes under `sprk_filingdate` or `sprk_nationalphaseentrydate` as `yyyy-MM-dd` (same as the report-card wizard's `sprk_duedate`).
  A date typed earlier is dropped when the stage returns to Planned or the filing type changes.
- A server refusal (e.g. `ip_base_date_required`) is shown verbatim by the shell, as before; the form stays open with the value.

### Files (`src/client/shared/Spaarke.UI.Components/src/components/CreateIpRightWizard/`)

- `ipRightService.ts`: `IP_BASE_DATE_COLUMNS`, `baseDateOfCreatingActionCode` (mirrors `IpCreatingActionRaiser.BaseDateColumnOf`), `isActiveIpLifecycle`
  (mirrors `IpBaseDateRule.IsActive`), `fetchIpFilingTypeActionCode`; `IIpRightCreateInput.baseDate`; `buildIpRightPayload` sends it.
- `ipRightRules.ts`: `baseDate` on the form, `ipBaseDateNeed`, `isDateOnly`; `ipFormProblem` (required date, pending code) and `toCreateInput` take the need;
  a filing type change clears the date.
- `CreateIpRightStep.tsx`: reads the code (keyed list; the list state now records the key it answered), shows the field; snapshot carries `baseDateNeed`.
- `CreateIpRightWizard.tsx`: passes the need to `toCreateInput`.

### Tests

`__tests__/ipRightService.test.ts` (payload under each column, none for Planned/NONE, code map, lifecycle, the read), `__tests__/ipRightRules.test.ts`
(need, required, `isDateOnly`, input, clearing), `__tests__/CreateIpRightWizard.test.tsx` (the real wizard: field only for an active stage with a dated
code and only that one, required, payload column for both codes, hidden and not sent for Planned and NONE, unreadable code blocks, server refusal
verbatim, no write through the data service). 
Counts (library `jest`, `src/components/CreateIpRightWizard`): ipRightService 20 + ipRightRules 32 = 52 passed (was 40: +12), CreateIpRightWizard 14 passed (was 6: +8); with
`CreateRecordWizard.hideNextSteps` and `ipCreateLaunchers`: 5 suites, 77 passed, 0 failed. Mutation: the one line of `buildIpRightPayload` that adds the date removed:
4 fail (2 payload tests in `ipRightService.test.ts`, 2 wizard post tests), restored, all pass. `tsc --noEmit` of the library: no error in the wizard files (10 existing errors
elsewhere: `@spaarke/auth` is not resolvable in this worktree). `eslint src/components/CreateIpRightWizard`: 0 errors, 1 existing warning
(`CreateIpRightWizard.tsx` `useMemo` dependency `snapshot`). Page build `src/solutions/CreateIpRightWizard` `npm run build` (no `build:prod` script there): OK.

One defect caught while writing the wizard tests: the step's snapshot effect depended on a new `baseDateNeed` object each render, so the wizard re-rendered without end (the
suite hung); the need is now memoised.

uac-r2 edits (approved the field; two changes):

1. **Filing type id validated before the read.** `bareGuidOrEmpty` moved from `IpRightActions/ipRightActionsService.ts` into `utils/guid.ts` (the Right actions service imports and
   re-exports it, so its callers and `IpRightActions/index.ts` are unchanged; importing it from `IpRightActions` into the wizard would have been circular, since Right actions
   already imports `IP_LIFECYCLE` from the wizard's service). `fetchIpFilingTypeActionCode` calls it; an id that is not exactly one GUID sends nothing and throws, so the step shows
   the reason and Create stays blocked. Tests: must-fire (path-like ids, `x/<guid>`, `?$expand`, empty: no `retrieveRecord`), must-not-fire (a braced upper-case GUID is read as the
   bare lowercase id). Mutation (`bareGuidOrEmpty` back to `cleanGuid`): the must-fire test fails.
2. **Dates before 1753-01-01 refused on the client** in the server's words (`IpBaseDateChange.cs`: `'<column>' must be on or after 1753-01-01.`), e.g.
   `'sprk_filingdate' must be on or after 1753-01-01.`, shown under the field; Create stays blocked. `EARLIEST_DATAVERSE_DATE` moved to the wizard's service (re-exported by Right
   actions). Tests: 1752-12-31 refused and 1753-01-01 accepted (rules, and the real wizard).

Counts: `CreateIpRightWizard` + `IpRightActions` + `guid` suites: 6 suites, 119 passed, 0 failed (wizard folder 70). Lint: 0 errors (same one existing warning). tsc: nothing in the
changed files. Page build `CreateIpRightWizard`: OK. The `IpRightActions` page has no `node_modules` here and was not built; its tests (library) pass.
