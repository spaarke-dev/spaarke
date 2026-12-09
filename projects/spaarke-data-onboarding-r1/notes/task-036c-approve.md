# Task 036c: import batch approval endpoint

`POST /api/admin/onboarding/batches/{batchId:guid}/approve` (spec FR-03; D-ON-18, D-ON-23; uac-r2 rulings 2026-12-08, `036-BLOCKED.md` items a–l).
Built at FULL rigor. Not committed: the session that launched this task commits.

## What was built

| Surface | File |
|---|---|
| Route, request and response DTOs | `src/server/api/Sprk.Bff.Api/Api/Admin/OnboardingAdminEndpoints.cs` |
| Route filter (ADR-008) | `src/server/api/Sprk.Bff.Api/Api/Filters/ImportBatchAuthorizationFilter.cs` |
| Capability decision (WhoAmI + app-only `teammembership`) | `src/server/api/Sprk.Bff.Api/Services/Onboarding/OnboardingCapabilityAuthority.cs` |
| Options + start-up validator | `src/server/api/Sprk.Bff.Api/Services/Onboarding/OnboardingAdminOptions.cs` |
| Staged-report reader | `src/server/api/Sprk.Bff.Api/Services/Onboarding/OnboardingStagedReportReader.cs` |
| Approval service (the order) | `src/server/api/Sprk.Bff.Api/Services/Onboarding/OnboardingApprovalService.cs` |
| DI module | `src/server/api/Sprk.Bff.Api/Infrastructure/DI/OnboardingAdminModule.cs` (+ `Program.cs`, `EndpointMappingExtensions.cs`) |
| Decision Record entry | `DecisionRecordWriter.WriteImportBatchDecisionAsync`, `ImportBatchDecisionKey`, `ImportBatchDecisionRecordRequest`, `DecisionRecordRefusalReason.ImportBatchLookupFailed`, `KeyedEntry.ImportBatch` (derived id) |
| Catalog | `DecisionActionCatalog.OnboardingActions` / `TryGetOnboarding` (`onboarding.batch.approve`, Judgement, gate Tier2b) |
| Item (a) | `DecisionRecordWriter.ResolveRequestOwnerAsync`: no assignee override when the subject is `sprk_importbatch` |
| Item (i) | `BulkRecordWriter.EnsureImportBatchExistsAsync` requires `sprk_batchstatus == Loading` (`BulkWriteCodes.ImportBatchNotLoading`) |
| Item (l) | `ImportBatchStore.ApprovalIsForThisBatchAsync` also requires action code `onboarding.batch.approve` and outcome Authorized |
| Deployment guide | `docs/guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md` §7.6, "Release order and settings for a BFF that contains … task 036c" |

## The order (`OnboardingApprovalService`)

1. Filter: approver-team member, else one 403 `ONBOARDING_CAPABILITY_REQUIRED` (401 with no token).
2. The caller's own Read first (their token, `GetCallerRightsForAuthorizationGateAsync`, which answers missing and unreadable on one schedule), then the batch app-only: missing or unreadable is one 404 `ONBOARDING_BATCH_NOT_FOUND` (item e). An unreadable batch is never read app-only.
3. State: Validated continues. Approved with the same approved values, approved by this caller, is the repeat (200, nothing written). Anything else is 409 `ONBOARDING_BATCH_WRONG_STATE`.
4. Request vs batch: report hash, mapping version, `PolicyHashOf(sprk_triggerpolicy)` (case-insensitive hex). Mismatch: 409 `ONBOARDING_BATCH_CHANGED`.
5. Four-eyes (switch on): `sprk_stagedby` and `sprk_createdbyperson` of every type-8 run of the batch (at most 500; more fails closed). Unknown person or no run: 409 `ONBOARDING_STAGER_UNKNOWN`. Approver among them: 403 `ONBOARDING_FOUR_EYES_REQUIRED`. Switch off: both recorded, the record says `fourEyes: off`.
6. Staged report: path from the batch id, size cap before the read (properties, then a read pinned to the ETag and capped at cap+1 bytes), SHA-256 vs `sprk_reporthash` before anything is returned, then the report's top-level `triggerPolicyHash` vs the request. Any mismatch: 409 CHANGED, nothing copied. No staging configured: 503 `ONBOARDING_APPROVAL_UNAVAILABLE`.
7. Copy: `StoredFileService.CreateForAppAsync` (purpose ImportReport, parent the batch, container `onboarding-reports`, deterministic id from batch + report hash, requestedBy the approver). Refused: 503.
8. Decision Record: `WriteImportBatchDecisionAsync` (key over batch, report hash, mapping version, policy hash; derived record id). Another approver's record under the key: 409 WRONG_STATE. Other refusal: 503.
9. `TransitionAsync(Validated → Approved)` on the row version read in step 2, writing `sprk_approvedmappingversion`, `sprk_approvedreporthash`, `sprk_triggerpolicyhash` and `sprk_approval` in the one update. Applied or NoOp: 200. Row-version race: 409 CHANGED.

## Decisions and deviations

- **D-036c-1: the Decision Record is written BEFORE the transition, not last.** `036-BLOCKED.md` step 6 says "DR written LAST". The 036b store (and item l) accepts Validated → Approved only when the linked record already exists, regards the batch and is an Authorized approval, so the record must exist first. Line 182 of the same file already points this way (the derived id lets the link go into the transition). Known limit: if the transition then loses (the batch is re-staged in between), an append-only approval record exists for an approval that did not take effect. It names the exact report, version and policy it covered, and a retry converges through the key and the derived id. **Reviewer (uac-r2) to confirm.**
- **D-036c-2: report name.** The POML and `036-BLOCKED.md` (b) name `report/summary.json`; the job's only path rule (`StagingPaths`) has `{batch}/reports/{name}.json` with no `summary` name. The BFF reads `StagingPaths.Report(batch, StagingReportName.Validation)` = `{batch}/reports/validation.json`, pinned by `tests/Spaarke.ArchTests/OnboardingStagedReportPathTests.cs`. **Task 034 must write the validation summary under `StagingReportName.Validation`** (or change both sides with the pin), with the policy hash as the top-level string property `triggerPolicyHash`, and set `sprk_reporthash` to the SHA-256 of exactly those bytes.
- **D-036c-3: task 040 must reuse or replace `ImportBatchStateMachine.PolicyHashOf`** (lowercase hex SHA-256 of the stored UTF-8 policy). It must not add a second policy hash: the approval compares the request, the stored policy and the report through this one function.
- **D-036c-4: the repeat is the same approver only.** An Approved batch with equal approved values answers 200 `alreadyApproved` only when the record's `sprk_confirmedby` is the caller; anyone else gets 409 WRONG_STATE. Nothing is written in either case.
- **D-036c-5: four-eyes is checked twice.** In the service (the 403/409 answers) and again inside `WriteImportBatchDecisionAsync` (a refusal, as a backstop), so no caller of the writer can record a self-approval while the switch is on.
- **D-036c-6: options validate format only.** An unset team or staging endpoint is a runtime refusal (403 / 503), never a start failure (ADR-032: unconditional registration).
- **D-036c-7: new code `ONBOARDING_APPROVAL_UNAVAILABLE` (503)** for "staging not configured", "the report file was refused" and "the record could not be written". Each writes nothing more than the idempotent steps before it.
- **D-036c-8: `DerivedRecordIdEntriesByDefault` now has three entries.** The pin test (`DerivedId_TheDefaultSwitch_IsExactlyConditionClearedProcedureAndImportBatch`) was updated with the reason.

## Item (f): who owns the batch row — STOPPED, owner decision needed

No code in this repo creates `sprk_importbatch` (task 048 is the create route), and the sources disagree:

- **Option A: the approver team.** The uac-r2 trigger-policy note and the 036a rule ("every row filed under a batch is the approver team's") read naturally this way. 048's create route would set `ownerid` to the resolved approver team.
- **Option B: the migration (onboarding) identity.** `task-036a-platform.md` and the `RecordOwnershipResolver` comment (~:5170) say the batch row stays with the onboarding application user; the approver team owns only what is filed under it.

Recommendation: A. Then a batch's own Read for approvers comes from team ownership, not from a role depth. Nothing in 036c depends on the answer: the approval reads the batch app-only and asks the caller's Read. The resolver comment should be made to match whichever is chosen, in task 048.

## Items (b) and (j): role findings (report only; no XML edited, D-242)

- No role in `src/dataverse/solutions/SpaarkeMaster/Roles/` is designated as the approver team's role.
- (b) Only `Spaarke Office Add In User.xml` grants Create/Write on `sprk_processingjob` (Basic depth, with Delete/Append/Share). That role must not be the approver team's role. `Spaarke Basic User` and `Spaarke Core User` grant `prvReadsprk_ProcessingJob` (Deep) and no write: either is suitable as far as runs go.
- (j) **No role in the repo grants `prvReadsprk_storedfile`.** The approver team cannot open its batch's report through Dataverse until a role grants Read on `sprk_storedfile` (Business Unit depth is enough, since the team owns the file). This is a role change: owner OK, made on DEV, then exported (D-242).

## §11 component justification (new surface)

| Surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `POST /api/admin/onboarding/batches/{id}/approve` | `IntakeRunsAdminEndpoints` (SystemAdmin group) | Different authority (a configured team, not SystemAdmin) and a different resource; its own file keeps the route census one file per surface | FR-03 has no approval path; a batch can never reach Approved, so nothing loads |
| `ImportBatchAuthorizationFilter` + `OnboardingCapabilityAuthority` | `ExternalAccessAdministratorAuthorizationFilter` / `…Authority` (copied shape) | That authority is a field-security-profile check, not team membership; extending it would mix two authorities | Approval would rest on SystemAdmin or nothing, not the per-environment approver team (D-ON-18) |
| `OnboardingAdminOptions` + validator | `ConfiguredOwnerTeamReference` reads the same team keys | The team keys are shared (same `OnboardingAdmin:BatchApproverTeam*`); staging, cap and four-eyes have no home elsewhere | No four-eyes switch (owner decision) and no staging endpoint |
| `OnboardingStagedReportReader` | `StoredFileBlobs`, `BlobGateway` | Reuses `BlobGateway`/`AzureBlobGateway`; the reader adds only the path rule, the cap and the hash check | The report cannot be verified against `sprk_reporthash` before copy (uac-r2 (b)–(d)) |
| `OnboardingApprovalService` | `StoredFileService`, `DecisionRecordWriter`, `ImportBatchStore` | It is the composition of those three; no logic of theirs is copied | The order (and its idempotency) would live in the endpoint |
| `WriteImportBatchDecisionAsync`, key, request, refusal reason, `KeyedEntry.ImportBatch` | `WriteRecordProcedureDecisionAsync` (the D-100 additive entry) | Same shape; reuses `FindKeyedRecordsAsync`, `AlreadyRecordedOrRefuse`, `CreateAsync`, the derived id | The store requires an approval record of this batch; nothing could write one |
| `DecisionActionCatalog` onboarding set | Signals/billing/Procedure sets | Separate set so no other entry point accepts the code | The writer cannot derive the record class |
| `BulkWriteCodes.ImportBatchNotLoading` | `ImportBatchMissing` | A different refusal (the batch exists but is not admitted) | Rows could land on an unapproved batch (item i) |
| DI: `AddOnboardingAdminModule`, `AddImportBatchState()`, `OnboardingStageRunCreator` | — | One module per feature (ADR-010) | The route cannot resolve its services |

## Placement justification (BFF hygiene)

The approval runs in the BFF because the approver's identity, resolved from their own token, goes into the Decision Record and four-eyes, and the BFF is the only writer of the report's `sprk_storedfile` and of the approval statuses (task 011 writer split). No background work. No new package (`Azure.Storage.Blobs` is already referenced). `dotnet list package --vulnerable --include-transitive` (2026-12-09): no vulnerable packages. No `*Publish*Size*` script exists in `scripts/`, so publish size was not measured; the change is source only.

## Tests

| Suite | What it proves |
|---|---|
| `tests/unit/Sprk.Bff.Api.Tests/Services/Onboarding/OnboardingApprovalServiceTests.cs` | The order over the real store, reader, stored-file service and DR writer: success, item (g), repeat, other approver, item (e) one answer, wrong state, CHANGED (request, report hash, report policy, stored policy, race), four-eyes (stager, earlier run, unknown, off), cap, unconfigured, one blob read |
| `tests/unit/Sprk.Bff.Api.Tests/Services/Onboarding/OnboardingStagedReportReaderTests.cs` | Path, hash, cap before open, changed-during-read, options validation |
| `tests/unit/Sprk.Bff.Api.Tests/Services/Signals/DecisionRecordWriterTests.ImportBatch.cs` | The record, catalog isolation, retry, other approver, key, writer four-eyes backstop, item (a) |
| `tests/integration/auth/Admin/OnboardingApproveAuthTests.cs` | The real authority: member, by id, no cache, non-member, unresolved caller, unusable team, fault, timeout; the filter's one 403 |
| `tests/integration/contract/Api/Admin/OnboardingAdminEndpointsContractTests.cs` | Real host: 401, 403 per reason, item (g) at the route, 400 bodies, outcome map, 404 wording |
| `tests/unit/domain/Dataverse/ImportBatchStateMachineTests.cs` | Item (l) |
| `tests/unit/domain/Dataverse/Bulk/BulkRecordWriterTests.cs` | Item (i) |
| `tests/Spaarke.ArchTests/OnboardingStagedReportPathTests.cs` | The BFF's report path equals the job's |
| ArchTests ledgers (route census, admin mechanisms and admin-only routes, decision services, IOptions, file-store census, DR create entry points) | The new route, filter, options and DR entry are classified. The admin-mechanism pin moves from six to seven: `AddImportBatchAuthorizationFilter` is a new admin credit and needs the security review that pin asks for. The DR create-site controls gained must-fire cases for the import batch entry (not reaching the shared create; renamed away) |

### Seeding proofs (2026-12-09)

Each guard was disabled by a scripted edit (a condition made never-true, or removed), the BFF and tests were rebuilt, the suites run, and the
originals were copied back and touched. The seven guarded files matched their pre-seed MD5 afterwards, and no disable marker remains.

| Group | Guard disabled | Tests that failed (expected) |
|---|---|---|
| A | (l) store: action code + outcome; (i) bulk writer: Loading | 7 store cases (5 not-an-approval, 2 load-under-rejection); 7 bulk writer not-Loading cases |
| B | (a) assignee skip; authority membership check; filter refusal | item (a) must-fire; non-member; never-cached; filter one-403 (5 reasons) |
| C | four-eyes match; caller Read (then at the old position); repeat by another approver | stager refused; earlier run refused; item (e) one answer; Read asked with token; other approver refused |
| D | stager/run person unknown; size cap; report hash | unknown person (3 shapes); cap (reader and service); hash mismatch (reader) |
| E | request vs stored policy hash; report-stated policy | stored-policy-only; report-states-other-policy; request-differs (policy) |
| F | caller Read (final position, before the batch read) | item (e) one answer; unreadable batch not read app-only |

Defence in depth seen while seeding: with the filter's refusal disabled, the contract 403 tests still pass, because the endpoint refuses
again when no granted decision is present; the filter's own test (`OnboardingApproveAuthTests`) is the one that fails. The writer's
four-eyes backstop turns a disabled service check into 503 (and a stored report), which the service tests catch as the wrong code and
"something was written".

## Out of scope

Item (k) (task 045), batch create (048, and item f's implementation), stage start (042), the report download route, the role changes for (b)/(j).
