# Task 407b: the Email-draft outcome

Part B of task 407 (`tasks/407-notify-email-draft-outcomes.poml`). Branch `work/spaarke-rules-engine-r1-t407b`, based on the rules branch at 3ffe04c308 (master plus 407a). 2026-12-13.

**Status: built and gated** (commits b0b821b3cf, 098abe5a00; uac-r2 pass 1 FIX applied, see "uac-r2 pass 1"). Not pushed. F1-a is narrowed to the probed code `0x80040237`. K3 waits on a post-deploy check.

## What it does

An `EmailDraftIntent` (gate Draft; a Manual gate is a review item and the handler is not called) becomes ONE `sprk_communication` row with **Draft status**, for the role's one internal person to review. It is **never sent**: nothing sends a row by its status, and sending stays the user's action in the composer.

The steps run in this order (`EmailDraftHandler.ApplyAsync`):

1. **Resolve.** 407a's `NotifyRecipients.ResolveAsync`: the closed 421 role map, the core record (else the source Action), `ContactUserRepresentation`, and exactly one enabled systemuser. `assignedToExternal` gives `rules.email.external_role`, and nothing is read for it.
2. **Filing check.** The record must be a table a communication can be filed under. Otherwise the code is `rules.email.not_filed`. This branch is defensive: every table `ReadRoleRecordAsync` returns can be filed.
3. **The row at the create-only id (D3).** The handler reads that row app-only, columns `createdby` and `sprk_sentby` only.
   - `createdby` = the BFF app user AND `sprk_sentby` = the recipient: **delivered**. Done, with no recheck and no create.
   - Any other row: the coded, counted drop **`rules.email.id_taken`**. The row is never written.
   - A read that faults (uac-r2 pass 1 F1-b): retried as a transient fault (407a ruling 4), nothing counted; on the final delivery, the coded drop `rules.email.id_taken`. The same holds for the re-read after the create's id-taken answer.
4. **External skip.** `IsExternalOrUnresolvableAsync`.
5. **Recipient access check.** `CheckAsync` on the one record the draft is filed under and links to. Only Allowed drafts; an unverifiable check is retried and dropped on the final delivery.
6. **The create.** `RecordCreationService.CreateAsync` as `ForSystem()`, with no requester and `Grantor = None`, a mapped item, and `CreateOnlyId`.
   - The ownership resolver decides the owner: the record's team, or the Secure team.
   - `sprk_sentby` = the recipient, declared as a server-set lookup, as `EmailDraftToolHandler` does. It is a BFF-owned communication column (fm 054b).
   - The answer `record_creation.record_id_taken` is re-read exactly as in step 3: ours means Done, anything else means `id_taken`.
   - A fault, or a transient refusal, is retried. A definite refusal is `rules.email.create_refused`.

**Columns.** These follow the `EmailDraftToolHandler` contract:
- `sprk_name`, `sprk_communicationtype` = Email, `statuscode` = Draft (1), `statecode` 0, `sprk_direction` = Outgoing, `sprk_bodyformat` = PlainText;
- `sprk_subject` and `sprk_body` (fixed text, D1);
- the `sprk_sentby` bind, the regarding bind, `sprk_associationcount` 1 and `sprk_regardingrecordid`.

**Never written:** `sprk_to`, `sprk_cc`, an address, a name, or any field of the record.

## Rulings applied

- **D1 (owner 2026-12-13): option (a), fixed text only.**
  - The subject is `Rules engine draft: {template}`.
  - The body is "Prepared by the rules engine for your review. It has not been sent.", then the rule key, the template code, the rule's assurance label, and a relative link to the one record that was checked.
  - There is no record-field merge and no template renderer.
  - **Any future field merge needs a new access review.** Every merged field must be readable by every reader of the draft, and the draft is team-owned.
- **D2 (uac-r2 D-11): the resolver's owner stands.**
  - The owner is the filing record's business-unit team, or the Secure team under a secure record. It is never a user (seam tests).
  - `sprk_sentby` is the recipient. No requesting person is recorded.
  - The recipient passes Notify's gates before the create.
- **D3 (uac-r2): the deterministic id per (intent, recipient), with the app-only check.** It is delivered only when `createdby` is the BFF app user AND `sprk_sentby` is the recipient. Both conditions are required: field-mapping-r1 (3) is tested with the app's row for another recipient.
- **D4 (uac-r2), amended by option A: ArchTests** (`EmailDraftOutcomeGuardTests`). Every one has must-fire and must-not-fire control fixtures:
  1. `CreateOnlyRecordId.ForEngineDraft` and the `CreateOnlyId` setter are called only by `EmailDraftHandler`.
  2. **The census ratchet.** System creates of `sprk_communication` through the one server create (`ForSystem` plus the table) come from exactly `EmailDraftHandler`. The direct app-only creates (`CommunicationService` 4, `EmailUploadCaptureService` 1, `IncomingCommunicationProcessor` 1) stay counted by `RecordOwnerAssignmentCensusTests`.
  3. No other type in `Services.Rules` names `sprk_communication`, and the UpdateField outcome's target set `FieldTarget` stays {EngineEvent, IpRight}. So no generic Create or Update Record outcome can target a communication. The rules engine has no CreateRecord handler yet; when one is added, this pin fires if it names the table.
  4. The handler references no send path: no `Send*` method, nothing under `Services.Communication` except its Models, and no Graph.
  5. `statuscode` is written only as Draft (1).
- **D5 (owner 2026-12-13, changed in session): `External = true` is NOT a drop.**
  - The draft goes to the internal person the role resolves to, through the same gates, and is created and owned exactly as an internal draft.
  - The only difference is a fixed marker: the subject prefix `[External] ` and the body line "Intended for an external recipient: review before sending. Add the addressee yourself."
  - The flag is read in ONE place (`ExternalMarked`).
  - `rules.email.external_intent` was **withdrawn**. It was never coded, and a test pins that it does not exist.
  - uac-r2's conditions are tested:
    - (1) No external party identity in any column (`sprk_to` absent, no contact id, no address).
    - (2) The same journal, reads, access check, principal and columns as an internal draft. Only the subject and body differ.
    - (3) No send path (ArchTest), no pre-approval, and no lookup of the external party: the same Dataverse reads and contact reads as an internal draft.
- **Option A (uac-r2): the create-only id.**
  1. `CreateOnlyRecordId` is a sealed type with a private constructor and ONE factory, `ForEngineDraft(intentKey, recipient)`: SHA-256 with v5 bits and the prefix `rules-email-draft|`. It never equals a notice row's id.
     - The ArchTest pins `EmailDraftHandler` as its only caller.
     - `FreshRecordId` and DI-183 are unchanged, and no reflection is used. A request naming both ids is an `ArgumentException`.
  2. `RecordCreationService` step 11 writes a `CreateOnlyId` create ONLY through `IFieldMappingDataverseService.CreateRecordFieldsOnlyAsync`. That is an app-only PATCH with `If-None-Match: *` only, and no `If-Match`.
     - A 412 becomes `RecordIdTakenException`, then the typed refusal `record_creation.record_id_taken` (Conflict).
     - There is no fallback to `UpdateRecordFieldsAsync`, and no retry.
  3. On "id taken" the HANDLER reads the row app-only (D3 rule). The service never reads or judges the row.
  4. Tests: see "Tests" below.
  5. The census lists `EmailDraftHandler` as the one new system-create site.
- **field-mapping-r1's review conditions.**
  - (a) The `CreateOnlyId` create runs the whole pipeline unchanged before the write. A seam test compares the step list and journal with the same create without `CreateOnlyId`: they are equal, apart from the write call.
  - (b) A 412 maps only to the typed result, and the service does no read (seam test: no `sprk_communication` read).
  - (c) Every new ArchTest has controls.
  - (d) 407b does not touch the mapping or stamp code (`RecordCreationService.Mapping.cs` and the stamp code are unchanged).
  - (e) The id-taken read only decides. None of the row's values reach the result or a log: ids and the code only. Tested with a planted subject and creator id that never appear in a log.
  - (f) Nothing writes to that row on either branch. The test asserts the handler's Dataverse calls are reads only, and that the row's fields and owner are unchanged.

## Placement and §11

**Placement.** The BFF, next to the executor, `RecordCreationService` and 407a's recipient pipeline. There is no endpoint, package, background work or Dataverse column. One DI line goes in `RulesModule.NotifyOutcomes.cs` (scoped `IOutcomeHandler`).

**§11, `EmailDraftHandler`.**
1. Existing: `RecordCreationService`, `EmailDraftToolHandler`'s column contract, and 407a's recipient pipeline and #4177 helpers, all called unchanged.
2. Extension: the per-kind slot of the closed registry.
3. Cost of doing nothing: Email outcomes stay `HeldNoHandler` (FR-18).

**§11, `CreateOnlyRecordId` and `RecordCreationRequest.CreateOnlyId`.**
1. Existing: `FreshRecordId` and `PreChosenId`.
2. Extension: `FreshRecordId` cannot carry a fixed id without undoing DI-183, because an upsert with a fixed id overwrites a planted row.
3. Cost of doing nothing: D3 cannot be met. A retry duplicates the draft, or a planted row is overwritten (fields and owner).

**§11, `IFieldMappingDataverseService.CreateRecordFieldsOnlyAsync`.**
1. Existing: `UpdateRecordFieldsAsync`, an upsert, and `UpdateExistingRecordFieldsAsync` and `UpdateRecordFieldsIfUnchangedAsync`, which are update-only.
2. Extension: none of them is create-only. The method mirrors their shape with the one header.
3. Cost of doing nothing: no atomic create-only write.

It has a default interface body (`NotSupportedException`) so test doubles compile. The only implementation is `DataverseWebApiService`, and no decorator exists.

**§11, `RecordIdTakenException`.**
1. Existing: `DBConcurrencyException` (412 to `If-Match`).
2. Extension: reusing it would let any of the 76 existing `DBConcurrencyException` catch sites read an id-taken as a concurrency conflict.
3. Cost of doing nothing: the 412 cannot be told apart, and an untyped 412 would surface as a create fault and be retried.

## Tests

| Suite | File | Count |
|---|---|---|
| Unit | `tests/unit/.../Outcomes/Notify/EmailDraftHandlerTests.cs` | 36 |
| Seam | `tests/integration/seam/RecordCreation/RecordCreationServicePipelineSeamTests.EngineDraft.cs` (the real `RecordCreationService` and the handler over it) | 10 |
| Wire | `tests/integration/auth/UnifiedAccessControl/DataverseWebApiServiceImpersonationTests.cs` (`If-None-Match: *` only; 412 to `RecordIdTakenException` with one PATCH; another failure stays HTTP) | +3 |
| ArchTests | `tests/Spaarke.ArchTests/EmailDraftOutcomeGuardTests.cs` | 10 |

**Ratchet baseline added.** `EventStateWriteOwnerGuardTests` gets `EmailDraftHandler.cs` with 2 sites, for `sprk_communication`'s Draft `statuscode` and `statecode` (not `sprk_event`).

**Test stand-ins.** `NotifyHandlerStandIns` and `NotifyOutcomeSeamTests` register a never-called `RecordCreationService` for the bare `AddRulesModule` containers, as `OfficeModule` does in the host.

Option A's test conditions, and where each is met:
- **A planted row gives `id_taken`, and its fields and owner are unchanged.** Unit tests: `ARowThatIsNotOurs_IsIdTaken` (5 cases) and `ARowPlantedBeforeTheCreate_IsIdTaken`. Seam tests: `EngineDraft_WhoseIdIsHeld…` and `EmailDraftHandler_OverTheRealService_ARowPlantedBeforeTheWrite…`.
- **The app's own row gives delivered, with no second row.** `ARetry_MakesNoSecondDraft`, `OurOwnRow_IsDelivered`, `AConcurrentDeliveryOfTheSameDraft_IsDone`, and seam `…DraftsOnce_AndARetryFindsItsOwnRow`.
- **A 412 never leads to an update call.** Seam `EngineDraft_WhoseIdIsHeld…`: `UpdateRecordFieldsAsync` is called `Times.Never`, with one create-only attempt. Wire test: one PATCH, with no `If-Match`.
- **`FreshRecordId` creates are unchanged (must-not-fire).** Seam `AFreshRecordIdCreate_IsUnchanged…`, plus the existing DI-183 test and all existing seam tests.

## Gates

At `098abe5a00`, on a shared machine, with one suite at a time.

| Gate | Result |
|---|---|
| Format (`dotnet format whitespace --folder --include <the 12 changed C# files> --verify-no-changes`) | clean |
| `dotnet build src/server/api/Sprk.Bff.Api/` | 0 errors, 0 warnings |
| Filtered unit (`Rules\|Notify\|Email\|Draft\|Outbox\|RecordCreation`) | 8215 passed, 0 failed, 1 skipped |
| Seam (`.Seam.`) | 3476 passed, 0 failed, 20 skipped |
| ArchTests (full) | 3460 / 3460 |
| Full unit | 65303 passed, 1 failed, 47 skipped |
| `ChatMessageStreamingContractTests`, re-run alone | 7 / 7 |
| Publish size (Release, zipped) | vs `origin/master` 263989db3a: +314 bytes (42.18 MB) |
| Packages | no csproj or package change, so no new CVE |

- **The full-unit failure.** The one failure was the known load flake `ChatMessageStreamingContractTests` (2 m 11 s under load); it passes when run alone.
- **Publish size against the branch base.** Against 3ffe04c308 (master plus 407a) the delta is +7,271 bytes; against `origin/master` it is +314 bytes, as in the table. Both are far below the +5 MB threshold.
- **The first full ArchTests run** found one real issue: `EventStateWriteOwnerGuardTests` flagged the handler's `statuscode`/`statecode` (a `sprk_communication` create in a file that names `sprk_event`). A reviewed baseline entry was added, as that guard instructs for another table's columns.
- **The first seam run** found one real issue: `sprk_sentby` is a BFF-owned communication column, so the one server create refused it until it was declared in `ServerSetLookupColumns`, as `EmailDraftToolHandler` does. The unit tests had bypassed the create, so the seam test caught it. It was fixed before the commit, and the unit test now pins the declaration.


## Seeding (each new must-fire, broken on purpose, then restored)

16 seeds, scripted. For each: apply the break, run the named tests, then `git checkout --` the file and confirm it is clean. All 16 fired, and all were restored clean.

| # | Break | Fired |
|---|---|---|
| S01 | Drop the `If-None-Match: *` line (`DataverseWebApiService`) | wire test `…WithIfNoneMatchStarOnly…` |
| S02 | Stop mapping 412 to `RecordIdTakenException` | wire test `…On412_ThrowsRecordIdTaken…` |
| S03 | On "id taken", fall back to `UpdateRecordFieldsAsync` (upsert) | seam `EngineDraft_WhoseIdIsHeld…` |
| S04 | Ignore `CreateOnlyId` (write by upsert) | seam `EngineDraft_IsWrittenCreateOnly…` |
| S05 | `IsOurs` without the `sprk_sentby` condition | 4 of 7: unit `NotOurs` (app/other recipient; no sentby), `OnTheCreatesAnswer_TheAppAloneIsNotEnough`, and seam `…TheAppsRowForAnotherRecipient…` |
| S06 | A read fault counts as "no row" | `AReadFault_IsIdTaken` |
| S07 | On the create's "id taken", Done without the re-read | unit `ARowPlantedBeforeTheCreate…` and seam `…ARowPlantedBeforeTheWrite…` |
| S08 | Log the row's `createdby` | `ARowThatIsNotOurs_IsIdTaken` (2 cases whose creator is the planter) |
| S09 | No external marker | `AnExternalIntendedDraft…` |
| S10 | No external-user skip | `AnExternalUser_IsSkipped` |
| S11 | No access-check refusal | `ARefusedAccessCheck…` and `AnUnverifiedAccessCheck…` |
| S12 | Write `sprk_to` (an address) | `AnEmailDraftIntent_MakesOneDraft` and `AnExternalIntendedDraft…` |
| S13 | `statuscode` 2 | ArchTest `…WritesOnlyTheDraftStatus` |
| S14 | `NotifyHandler` calls `CreateOnlyRecordId.ForEngineDraft` | ArchTest `OnlyTheEmailDraftHandler_MakesOrSetsACreateOnlyId` |
| S15 | `EngineEventCreator` (a `ForSystem` caller) names `"sprk_communication"` | ArchTests `…AreTheCensus` and `NoOtherRulesOutcome_TargetsACommunication` |
| S16 | The handler calls `ICommunicationChannelSender.SendAsync` | ArchTest `…ReferencesNoSendPath` |

The ArchTests' own must-fire and must-not-fire control fixtures run in every build.


## Conflict check (2026-12-13, against 34 open PRs and `origin/master`)

- **`RecordCreationService.cs`**: no open PR touches it. Since the merge base, `origin/master` has no change to any file of this branch. The field-mapping-server-write-path-r1 and unified-access-control-r2 worktrees have no uncommitted or unmerged edits to it (their branch commits on it are master merges).
- **`IFieldMappingDataverseService.cs`, `RecordIdTakenException.cs`, the rules and test files**: no overlap.
- **`DataverseWebApiService.cs`**: overlaps **PR #4196** (`fix/query-dataverse-node-caller-identity`, "QueryDataverse node evaluates its query as the run's user", #4179). Its hunks are at lines about 1077-1290 and 1717-1930. This branch inserts one new method before `UpdateRecordFieldsIfUnchangedAsync`, at about line 2057. They are different regions, so a textual conflict is unlikely, but whichever merges second should rebase and re-run the wire tests.

## Known limits (none holds a confirmed defect)

Renumbered at uac-r2 pass 1. The old K1 (a faulting re-read is `id_taken`) is gone: F1-b retries it. The old K2 (only 412 maps to "id taken") was wrong and is corrected as K1 below.

- **K1 (corrected at pass 1; narrowed after the probe).** Any 412 on a PATCH is treated as an alternate-key duplicate (`RecordCreationService.IsAlternateKeyDuplicate`, about lines 198 and 2420). The create-only write now maps only a 412 with the probed code `0x80040237` to `RecordIdTakenException` (`DataverseWebApiService.IsCreateOnlyIdTaken`). Any other 412 is a create fault. But `0x80040237` ("A record with matching key values already exists.") is also Dataverse's alternate-key duplicate code. So an alternate-key 412 on this path would still map to "id taken": the re-read finds no row of ours, and the draft is dropped as `rules.email.id_taken`. This fails closed: never an upsert, never a send. `sprk_communication` has no alternate key today; if one is ever added, revisit this.
- **K2.** `rules.email.not_filed` cannot be reached with today's role-record read. It is kept as a defensive branch, so a future role record of another table is refused instead of being filed wrongly.
- **K3 (recorded at pass 1; still open).** "Ours" compares the row's `createdby` (written by the create-only PATCH on the Web API connection) with `GetCurrentIdentityIdAsync` (WhoAmI on the SDK connection). That assumes both connections run as the same application user. If they do not, every retry of a delivered draft is `id_taken` (fails closed and counted; no duplicate). The probe ran under a delegated user, not the BFF's app identity, so it showed only that `createdby` is the writing connection's WhoAmI. The SDK comparison is settled only by the post-deploy check in "F1-a DEV probe".
- **K4 (recorded at pass 1; accepted).** The draft is not shared to its `sprk_sentby` person. The recipient reads it through the team owner's business unit (D2). This is narrower than D-11, and it is accepted.

## uac-r2 pass 1 (FIX), 2026-12-13

Base: local head 97ba5837a6 (which already fixed the duplicate inheritdoc, K2 of the review).

- **F1-b. A read fault retries.** `ReadExistingAsync` now returns a distinct `ExistingDraft.Faulted`, with the fault (its type is logged, never its message). Before the final delivery the handler throws `EmailDraftTransientFaultException` (code `rules.email.id_taken`, the fault as the inner exception), so the run is retried as 407a ruling 4 sets. Nothing is created or counted. On the final delivery it is the coded, counted drop `rules.email.id_taken`, as ruled. The re-read after the create's 412 does the same.
- **Ratchet. The closed set of system-create sites.** A new ArchTest, `OnlyTheReviewedTypes_MakeTheSystemPrincipal`, lists every BFF type that calls `RecordCreationPrincipal.ForSystem()` or builds `SystemPrincipal` directly, whatever table it builds at run time. The IL scan found **`EngineEventCreator` and `EmailDraftHandler`** only. `EngineTaskOrigin` names `ForSystem()` only in a doc comment and is not a caller, so the brief's expected set of three was two. Controls: must-fire for a run-time table and for the record built directly; must-not-fire for a caller-principal create and for `nameof`. The table census (`SystemCreatesOfCommunications_AreTheCensus`) is kept. This closes open question 1 below for new sites.
- **F1-a, prepared only.** The 412 mapping is now one named check, `DataverseWebApiService.IsCreateOnlyIdTaken(status, errorCode)`, with one constant, `CreateOnlyIdTakenErrorCode` (null until the probe). To narrow it, set the constant to the probed code and update the first assertion of the wire test `IsCreateOnlyIdTaken_IsAny412UntilProbed_ThenOnlyTheProbedCode`. The test already proves the narrowed behaviour with an explicit code. The script `scripts/Probe-CreateOnlyCommunication.ps1` is written and Pester-tested for its dry run only. It has not been run against Dataverse.

### Pass 1 tests, gates and seeding

Tests changed at pass 1:
- Unit `EmailDraftHandlerTests`: 36 → 39. `AReadFault_IsIdTaken` and `OnTheCreatesAnswer_AReadFault_IsIdTaken` are replaced by `AReadFault_IsRetried_NotDropped`, `AReadFault_ThenARecoveredRead_MakesTheDraft`, `AReadFault_OnTheFinalDelivery_IsIdTaken`, `OnTheCreatesAnswer_AReadFault_IsRetried` and `OnTheCreatesAnswer_AReadFault_OnTheFinalDelivery_IsIdTaken`.
- Wire: +2, `IsCreateOnlyIdTaken_IsAny412UntilProbed_ThenOnlyTheProbedCode` and `CreateRecordFieldsOnlyAsync_On412WithAnErrorBody_ThrowsRecordIdTaken`.
- ArchTests `EmailDraftOutcomeGuardTests`: 10 → 12, the ratchet and its controls.
- Pester `tests/scripts/Probe-CreateOnlyCommunication.Tests.ps1`: 10 tests, dry run only. It found a real script defect before the commit: `Write-Output` lines leaked into the function's return value, so `exit` received an array. The script now uses `Write-Host`, as `Invoke-RulesSmokeTest.ps1` does.

Gates (one suite at a time, shared machine):

| Gate | Result |
|---|---|
| Format (`--verify-no-changes`, the 5 changed C# files) | clean |
| `dotnet build src/server/api/Sprk.Bff.Api/` | 0 errors, 0 warnings |
| Filtered unit (`Rules\|Email\|Draft\|RecordCreation` plus `DataverseWebApiServiceImpersonationTests`) | 8218 passed, 0 failed, 1 skipped |
| Seam (`.Seam.`) | 3476 passed, 0 failed, 20 skipped |
| ArchTests (full) | 3462 / 3462 |
| Pester (Probe-CreateOnlyCommunication, 5.7.1) | 10 / 10 |

Seeds S17-S25 and P1 were each applied, run and restored from a backup copy (the work was uncommitted). All 10 fired, and all were restored clean.

| # | Break | Fired |
|---|---|---|
| S17 | A read fault is `Taken` (the old behaviour) | 3 of 5 `AReadFault*` and `OnTheCreatesAnswer_AReadFault*` tests |
| S18 | The re-read after the 412 drops on a fault before the final delivery | 1 of 2: `OnTheCreatesAnswer_AReadFault_IsRetried` |
| S19 | The pre-create read drops on a fault before the final delivery | 2 of 3: `AReadFault_IsRetried_NotDropped`, `…ThenARecoveredRead…` |
| S20 | The final delivery retries instead of dropping | `AReadFault_OnTheFinalDelivery_IsIdTaken` |
| S21 | `NotifyHandler` calls `ForSystem()` | ArchTest `OnlyTheReviewedTypes_MakeTheSystemPrincipal` |
| S22 | The ratchet list loses `EmailDraftHandler` | the same ArchTest |
| S23 | The detector cannot see `SystemPrincipal` built directly | ArchTest `SystemPrincipal_Detector_MustFireAndMustNotFire` |
| S24 | `IsCreateOnlyIdTaken` ignores the probed code | wire `IsCreateOnlyIdTaken_IsAny412UntilProbed_ThenOnlyTheProbedCode` |
| S25 | The create-only write bypasses the named check | wire `…On412_ThrowsRecordIdTaken…` and `…On412WithAnErrorBody…` |
| P1 | The dry run requests a token | Pester: 4 of 10, including `requests no token and makes no call` |

The pre-pass-1 S06 row above describes the old behaviour. S17 replaces it.

## F1-a DEV probe (done, 2026-12-13)

The coordinator ran `scripts/Probe-CreateOnlyCommunication.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -Apply` on spaarkedev1, under the operator's delegated `az` identity. The results as reported:

- WhoAmI 200, UserId 1d02f31c-1872-f011-b4cb-7c1e52671ad0.
- Step 1: PATCH If-None-Match:* on a new id → 204.
- Step 2: the same again → 412, error.code 0x80040237, message "A record with matching key values already exists.".
- Step 3: createdby = WhoAmI of that connection: True. -SdkWhoAmIUserId not given, so K3's SDK comparison isn't made.
- Step 4: DELETE → 204. Overall: every expectation met.

Applied: `DataverseWebApiService.CreateOnlyIdTakenErrorCode = "0x80040237"`. `IsCreateOnlyIdTaken` is now true only for a 412 with that code (hex case ignored). A 412 with any other code, or with no readable code, leaves the service as an `HttpRequestException` (412). The one server create treats that as a create fault: it propagates once, with no update, no retry and no id-taken refusal. The handler then retries it as a transient create fault, or drops it as `create_failed` on the final delivery. It fails closed and is never an upsert. Tests:
- wire `IsCreateOnlyIdTaken_IsOnlyA412WithTheProbedCode` (must fire and must not fire);
- wire `…On412_ThrowsRecordIdTaken…` (the probed body);
- wire `…On412WithAnotherCode_IsACreateFault_NotIdTaken` (another code; no body);
- seam `EngineDraft_On412WithAnotherCode_IsACreateFault_NeverIdTaken_NeverAnUpdate`.

The probe steps, for a re-run: (1) PATCH `sprk_communications(<new id>)` with `If-None-Match: *`, expect 204; (2) PATCH again, expect 412 and record `error.code`; (3) compare the row's `createdby` with WhoAmI on this connection and, given `-SdkWhoAmIUserId`, with the BFF's SDK connection; (4) delete the probe row (in `finally`).

**Post-deploy check (K3, open).** After 407b is deployed to DEV, let the engine make one real draft. Then confirm, read-only, that the draft's `createdby` equals the systemuserid that `GetCurrentIdentityIdAsync` (WhoAmI on the BFF's SDK connection) returns. If they differ, K3 becomes a defect: every retry of a delivered draft would be `id_taken`.


### Narrowing after the probe: gates and seeding

Gates, one suite at a time: format (`--verify-no-changes`, the 3 changed C# files) clean; `dotnet build src/server/api/Sprk.Bff.Api/` 0 errors, 0 warnings; filtered unit (`Email|Draft|RecordCreation` plus `DataverseWebApiServiceImpersonationTests`) 4831 passed, 0 failed, 1 skipped; ArchTests (full) 3462 / 3462.

Seeds, each applied, run and restored from a backup copy. All fired, and all were restored clean.

| # | Break | Fired |
|---|---|---|
| S26 | Any 412 is id taken again (the pre-probe behaviour) | wire `IsCreateOnlyIdTaken_IsOnlyA412WithTheProbedCode` and `…On412WithAnotherCode…` (both cases) |
| S27 | The wrong code (`0x80060892`) as the probed constant | wire `…IsOnlyA412WithTheProbedCode`, `…On412_ThrowsRecordIdTaken…` and `…On412WithAnotherCode…` (the other-code case) |
| S28 | The server create maps any create-only fault to the id-taken refusal | seam `EngineDraft_On412WithAnotherCode_IsACreateFault_NeverIdTaken_NeverAnUpdate` |

## Open questions for uac-r2

1. The census ratchet counts system creates through the one server create by the IL shape `ForSystem()` plus the `"sprk_communication"` literal in the same type. A writer that builds the table name at run time is beyond a static scan, as for every `IlCallScan` rule. Is that acceptable as the pin's stated limit? (Pass 1: the `ForSystem` ratchet now catches any NEW system-create site whatever its table; a run-time table in one of the two reviewed sites stays beyond the scan.)
2. Is the team-owned draft visible to the filing record's business unit acceptable for the content the engine writes (fixed text, the rule key, the template code and a link)? This is D2 as ruled; it is restated because the E1 concern runs the other way for user drafts.
