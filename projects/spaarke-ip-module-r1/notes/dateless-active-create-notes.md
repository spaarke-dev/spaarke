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
- The chat create tool creates a right through the same pipeline but does not call the CREATED raise hook (only the child-record route
  does; pre-existing, not changed here).
- The import path's rows are not checked here (onboarding, task 070).
- Publish size not measured for this slice (one static class, no package).
