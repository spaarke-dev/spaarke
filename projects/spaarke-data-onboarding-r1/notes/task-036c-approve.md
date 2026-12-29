# Task 036c: import batch approval endpoint

`POST /api/admin/onboarding/batches/{batchId:guid}/approve` (spec FR-03; D-ON-18, D-ON-23; uac-r2 rulings 2026-12-08, `notes/036-split-and-rulings.md` items a–l).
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

1. Filter, the same as the policy route's (uac-r2, 2026-12-25): the caller is a member of the approver team AND that team owns the batch. A non-member, an unknown batch or a batch of another owner is one 404 `ONBOARDING_BATCH_NOT_FOUND`; an owner that cannot be read, an unresolved caller or team is 403 `ONBOARDING_CAPABILITY_REQUIRED` (401 with no token).
2. The caller's own Read first (their token, `GetCallerRightsForAuthorizationGateAsync`, which answers missing and unreadable on one schedule), then the batch app-only: missing or unreadable is one 404 `ONBOARDING_BATCH_NOT_FOUND` (item e). An unreadable batch is never read app-only. A 404 from the Read probe is logged (batch and approver ids only) so a role without Read can be diagnosed.
3. State: Validated continues, with its validation time (`sprk_statuschangedon`; none: 409 WRONG_STATE). Approved with the same approved values, approved by this caller, is the repeat (200, nothing written). Anything else is 409 `ONBOARDING_BATCH_WRONG_STATE`.
4. Request vs batch: report hash, mapping version, `PolicyHashOf(sprk_triggerpolicy)` (case-insensitive hex). Mismatch: 409 `ONBOARDING_BATCH_CHANGED`.
5. Four-eyes (switch on): `sprk_stagedby` and `sprk_createdbyperson` of every type-8 run of the batch (at most 500; more fails closed). Unknown person or no run: 409 `ONBOARDING_STAGER_UNKNOWN`. Approver among them: 403 `ONBOARDING_FOUR_EYES_REQUIRED`. Switch off: both recorded, the record says `fourEyes: off`.
6. Staged report: path from the batch id, size cap before the read (properties, then a read pinned to the ETag and capped at cap+1 bytes), SHA-256 vs `sprk_reporthash` before anything is returned, then the report's top-level `triggerPolicyHash` vs the request. Any mismatch: 409 CHANGED, nothing copied. No staging configured: 503 `ONBOARDING_APPROVAL_UNAVAILABLE`.
7. Copy: `StoredFileService.CreateForAppAsync` (purpose ImportReport, parent the batch, container `onboarding-reports`, deterministic id from batch + report hash, requestedBy the approver). Refused: 503.
8. Decision Record: `WriteImportBatchDecisionAsync` (key over batch, report hash, mapping version, policy hash, approver and validation cycle; derived record id). The same key with other content (the four-eyes switch toggled between attempts of one approver in one cycle): 409 WRONG_STATE. Other refusal: 503.
9. `TransitionAsync(Validated → Approved)` on the row version read in step 2, writing `sprk_approvedmappingversion`, `sprk_approvedreporthash`, `sprk_triggerpolicyhash` and `sprk_approval` in the one update. Applied or NoOp: 200.
10. Not applied (row-version race or wrong state): the batch is read again. Approved with THIS request's record as `sprk_approval` (a concurrent request of the same approval won): 200 with `alreadyApproved: true`, the repeat's body. Otherwise 409 CHANGED (race) or WRONG_STATE.

## Decisions and deviations

- **D-036c-1: the Decision Record is written BEFORE the transition, not last.** `notes/036-split-and-rulings.md` step 6 says "DR written LAST". The 036b store (and item l) accepts Validated → Approved only when the linked record already exists, regards the batch and is an Authorized approval, so the record must exist first. Line 182 of the same file already points this way (the derived id lets the link go into the transition). Known limit: if the transition then loses (the batch is re-staged in between), an append-only approval record exists for an approval that did not take effect. It names the exact report, version and policy it covered, and a retry by the same approver in the same validation cycle converges through the key and the derived id. After review pass 1 it never blocks a later approval (another approver or a later cycle has another key) and never approves the batch by itself (the store accepts only the record named in the transition, and each request names only its own key's record). **Reviewer (uac-r2) to confirm.**
- **D-036c-2: report name.** The POML and `notes/036-split-and-rulings.md` (b) name `report/summary.json`; the job's only path rule (`StagingPaths`) has `{batch}/reports/{name}.json` with no `summary` name. The BFF reads `StagingPaths.Report(batch, StagingReportName.Validation)` = `{batch}/reports/validation.json`, pinned by `tests/Spaarke.ArchTests/OnboardingStagedReportPathTests.cs`. **Task 034 must write the validation summary under `StagingReportName.Validation`** (or change both sides with the pin), with the policy hash as the top-level string property `triggerPolicyHash`, and set `sprk_reporthash` to the SHA-256 of exactly those bytes.
- **D-036c-3: task 040 must reuse or replace `ImportBatchStateMachine.PolicyHashOf`** (lowercase hex SHA-256 of the stored UTF-8 policy). It must not add a second policy hash: the approval compares the request, the stored policy and the report through this one function.
- **D-036c-4: the repeat is the same approver only.** An Approved batch with equal approved values answers 200 `alreadyApproved` only when the record's `sprk_confirmedby` is the caller; anyone else gets 409 WRONG_STATE. Nothing is written in either case.
- **D-036c-5: four-eyes is checked twice.** In the service (the 403/409 answers) and again inside `WriteImportBatchDecisionAsync` (a refusal, as a backstop), so no caller of the writer can record a self-approval while the switch is on.
- **D-036c-6: options validate format only.** An unset team or staging endpoint is a runtime refusal (403 / 503), never a start failure (ADR-032: unconditional registration).
- **D-036c-7: new code `ONBOARDING_APPROVAL_UNAVAILABLE` (503)** for "staging not configured", "the report file was refused" and "the record could not be written". Each writes nothing more than the idempotent steps before it.
- **D-036c-8: `DerivedRecordIdEntriesByDefault` now has three entries.** The pin test (`DerivedId_TheDefaultSwitch_IsExactlyConditionClearedProcedureAndImportBatch`) was updated with the reason.

## Item (f): who owns the batch row — DECIDED 2026-12-09: option A, the approver team (D-ON-24)

No code in this repo creates `sprk_importbatch` (task 048 is the create route), and the sources disagree:

- **Option A: the approver team.** The uac-r2 trigger-policy note and the 036a rule ("every row filed under a batch is the approver team's") read naturally this way. 048's create route would set `ownerid` to the resolved approver team.
- **Option B: the migration (onboarding) identity.** `task-036a-platform.md` and the `RecordOwnershipResolver` comment (~:5170) say the batch row stays with the onboarding application user; the approver team owns only what is filed under it.

Recommendation: A. Then a batch's own Read for approvers comes from team ownership, not from a role depth. **036c does depend on the answer (corrected after review pass 1, finding 3):** the approval asks the caller's OWN Read on the batch before anything else, so the depth at which the approver role must grant `prvReadsprk_importbatch` follows from who owns the row (A: User/Business Unit through the team; B: a depth that reaches the onboarding identity's rows, typically Organization). With no Read, every approval is a 404. The prerequisite is in the deployment guide §7.6 ("Approver-role prerequisites"); no role in the repo grants it today. The resolver comment should be made to match whichever is chosen, in task 048.

## Items (b) and (j): role findings (report only; no XML edited, D-242)

**RESOLVED 2026-12-09 (owner OK):** the SpaarkeMaster role **Spaarke Onboarding Approver** (`49a3a33f-a5e3-4a5f-8e00-b8d92e5626fa`) was created on DEV by `scripts/onboarding/Deploy-OnboardingApproverRole.ps1 -Apply` (Read on `sprk_importbatch`, `sprk_processingjob`, `sprk_storedfile`, first applied at Local; nothing else beyond the platform defaults every new role gets; no write on either table, nothing on `sprk_decisionrecord`), `-Verify` PASS, and exported into the solution source (role file + one RootComponent line, D-242). The DEV export was rejected by the F12 dependency check for an unrelated leak (a SpaarkeMaster form on DEV needs control `sprk_Spaarke.Records.RecordSection`, not in the solution); only our role was copied from it. Not yet assigned to any team: the approver team is configured per environment (`BatchApproverTeamId`). **Depth is Basic (User), not Local** (uac-r2 reply 2026-12-09: AGREED at User (Basic) depth, NO at Local (Business Unit): Local reads every `sprk_storedfile` row anyone in the unit owns, including other features' files, while User depth reads rows owned by the user or an owner team they belong to, and the report is owned by the approver team (`ImportBatchFilingLookups`); owner side, D-ON-24: the approver team owns the batches and their stage runs, so `sprk_importbatch` and `sprk_processingjob` are Basic too). The plan, the script (`-Apply -NarrowFromLocal` lowers the first apply's Local Reads) and the Spaarke guard (`ProcedureRolePrivilegeGuardTests.ApproverStoredFileRead`: exactly that role, `prvReadsprk_StoredFile`, Basic; every other role and depth stays dark) now say Basic; the narrowing run on DEV and the re-export of the role file follow.

- No role in `src/dataverse/solutions/SpaarkeMaster/Roles/` is designated as the approver team's role.
- (b) Only `Spaarke Office Add In User.xml` grants Create/Write on `sprk_processingjob` (Basic depth, with Delete/Append/Share). That role must not be the approver team's role. `Spaarke Basic User` and `Spaarke Core User` grant `prvReadsprk_ProcessingJob` (Deep) and no write: either is suitable as far as runs go.
- (j) **No role in the repo grants `prvReadsprk_storedfile`.** The approver team cannot open its batch's report through Dataverse until a role grants Read on `sprk_storedfile` (Business Unit depth is enough, since the team owns the file). This is a role change: owner OK, made on DEV, then exported (D-242).


**Live access check: PASSED on DEV 2026-12-09 (owner OK; uac-r2 design).** Test User 1 (base roles Basic, Core, Office Add In; none grant Read on importbatch or storedfile) read by impersonation; two test owner teams in its business unit, both holding the role, one with Test User 1 as member, each owning one batch, one stored file and one stage run. Results (HTTP): before joining, every batch and file 403; after joining, the approver team's batch and file 200, the OTHER same-unit team's batch and file 403 (proves Basic, not Local). Stage runs 200 throughout: Core/Basic already grant `prvReadsprk_ProcessingJob` at Deep, so this table cannot show the role's depth (pre-existing, out of scope). All test rows, memberships and role assignments removed; 0 left. Findings: (1) Dataverse refuses a team as OWNER of a row unless the team holds Read on that table (0x80040299): the approver team must hold this role BEFORE the BFF files batches, runs or reports under it (guide §7.6; task 048). (2) After assigning a role to a team, the owner check lagged about 15 s on DEV.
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

The approval runs in the BFF because the approver's identity, resolved from their own token, goes into the Decision Record and four-eyes, and the BFF is the only writer of the report's `sprk_storedfile` and of the approval statuses (task 011 writer split). No background work. No new package (`Azure.Storage.Blobs` is already referenced). `dotnet list package --vulnerable --include-transitive` (2026-12-09): no vulnerable packages. Publish size (BFF Hygiene §10 + NFR-01, `.claude/constraints/azure-deployment.md` per-task rule; measured 2026-12-09 after review pass 1):

| Field | Value |
|---|---|
| Command | `dotnet publish -c Release src/server/api/Sprk.Bff.Api/ -o deploy/api-publish/`, each side from a fresh short-path worktree (`C:\tmp\bffm`, `C:\tmp\bffb`), both removed afterwards with `Remove-WorktreeSafe.ps1` |
| RID / deployment mode | framework-dependent linux-x64 (the csproj's RID) |
| Configuration | Release |
| Compression | PowerShell `Compress-Archive -CompressionLevel Optimal` over `deploy/api-publish/*` |
| PDBs | included (4 PDBs on each side) |
| File count | 186 = 186 (both publishes complete) |
| Master | `origin/master` @ `905dd6309f`: **42.21 MB** (44,262,560 bytes) |
| Branch | `cba70cac21` + the review-pass-1 source fixes: **42.33 MB** (44,386,204 bytes) |
| Delta | **+0.12 MB** (+123,644 bytes): the whole branch against master, not 036c alone; master also has 5 commits the branch lacks. Far below the +5 MB escalation; 42.33 MB is below the 55 MB review and 60 MB ceiling. |

No new package, so no new HIGH CVE.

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

## Adversarial review pass 1 (2026-12-09): findings and fixes

| # | Class | Finding | Fix |
|---|---|---|---|
| 1 | F1 | A batch could become permanently unapprovable: the record key covered batch, report hash, mapping version and policy hash, but the content hash also covered the approver, stagers, run persons, four-eyes and the file, so a later approval of the same inputs with other content met `IsOtherContent` (409 for ever): (A) A's record written, A's transition failed, B refused; (B) approve, re-map, re-validate with the same deterministic hash and version, nobody can approve; (C) four-eyes toggled between attempts | `ImportBatchDecisionKey.Of/IdOf` now also take the approver and the validation cycle; `ImportBatchDecisionRecordRequest.ValidatedOn` (required; in the content hash and the facts); the service passes the batch's `sprk_statuschangedon` and refuses a Validated row without one (409 WRONG_STATE) |
| 2 | F1 | A double submit reported failure for an approval that succeeded: the loser of the row-version race returned 409 CHANGED | On Changed or WrongState from the transition the service reads the batch again; Approved with `sprk_approval` equal to this request's record is the repeat's 200 (`alreadyApproved: true`, same record and file ids). A race lost to another approval stays 409 |
| 3 | F4 | Approvers need Read on the batch; no SpaarkeMaster role grants it, and the 404 gave no clue | Deployment guide §7.6 "Approver-role prerequisites" (Read on `sprk_importbatch`, Read on `sprk_storedfile`, Read on `sprk_processingjob`, no Create/Write/Delete/Assign on `sprk_processingjob`); item (f) above corrected (036c does depend on it); an Information log line (batch and approver ids only) when the 404 comes from the caller's Read probe. The HTTP answer is unchanged. No role XML edited |
| 4 | F4 | Publish-size delta not measured | Measured (table above) |
| 5 | F4 (low) | A wrong-type body (`{"mappingVersion":"x"}`) got the framework's 400 with no `errorCode` | The route reads the body itself (`HasJsonContentType` + `ReadFromJsonAsync` in try/catch `JsonException`); every unreadable body, a non-JSON content type included, is the route's own 400 `ONBOARDING_INVALID_REQUEST` with `errorCode` and `correlationId`. (Pass 2 corrected this: `.Accepts<>` made routing answer a bare 415 for a non-JSON type, so it was removed; see pass 2.) The contract test's `errorCode` assertion is now unconditional |
| 6 | K3 + comments | The report buffer was allocated at `MaxReportBytes + 1`; the arch-test comments said "four admin mechanisms" | Buffer `min(ContentLength, cap) + 1`, the cap check kept (a blob that grew is refused by the cap or the hash). `RouteAuthorizationGuardTests.cs` comments and its violation message (and the must-fire test that matches it) say seven |

**Why the cycle marker is `sprk_statuschangedon`, not the stage-run ids.** The store stamps `sprk_statuschangedon` on EVERY status write (`BuildWrite`), in the same conditional update as the status, so each entry into Validated has its own value, and a retry reads the same value for as long as the batch stays Validated. Stage runs are not guaranteed to change between cycles: re-validating after a re-map need not create a new type-8 run (the job, task 034, owns that), so (B) would collide again; and a 500-row run list is a worse key input than one column the approval already reads. Known limit: Dataverse keeps the column to the second, so two entries into Validated within the same second would share a cycle; a re-map plus a job re-validation cannot happen that fast. A Validated row with no value was not written by the store and is refused (409), not approved under a key no cycle owns.

**Invariants re-checked.** The derived-id prefix holds: `onboarding-dr-sprk_importbatch-{batchId:D}-…` (pinned in `ImportBatch_TheKey_CoversTheApprovalAttempt`). Item (l) is unchanged: the store accepts Validated → Approved only for the record named in the transition, regarding this batch, code `onboarding.batch.approve`, outcome Authorized. Each request names only the record of ITS key, so an orphan from a failed attempt is linked only by a retry of that same attempt (same approver, same cycle, same content): it never approves the batch for anyone else and never blocks another approver or a later cycle. Still refused: the same approver in the same cycle with other content (the four-eyes switch toggled between that person's attempts), 409; another approver or a re-validation clears it.

**Tests added or changed.**

| Test | File | Proves |
|---|---|---|
| (i) `AFailedAttempt_DoesNotBlockAnotherApprover` | `OnboardingApprovalServiceTests.cs` | A's record written, A's transition fails, B approves; A's orphan not linked |
| (ii) `AReValidatedBatch_IsApprovedAgain_WithANewRecord` | same | Approve, Approved → Staged → Validated through the real store with the same hash and version, approve again: a NEW record |
| (iii) `TheSameApprover_RetryingInOneCycle_ConvergesOnOneRecord` | same | Control: the same record, nothing duplicated |
| `AValidatedBatch_WithNoValidationTime_IsWrongState` | same | The cycle guard |
| `ALostRace_WonByThisSameApproval_IsSuccess` / `ALostRace_ToAnotherApproval_IsStillChanged` | same | Finding 2, must-fire and control |
| `A404FromTheReadProbe_IsLogged` | same | Finding 3: logged with ids for the probe's 404, not for a readable missing batch; the answers are equal |
| Writer: another approver writes their own record; a later cycle writes a new record; same key with other content refused; no cycle refused; key coverage and prefix | `DecisionRecordWriterTests.ImportBatch.cs` | Finding 1 at the writer (replaces "another approver is refused") |
| Bad bodies `{"mappingVersion":"x"}`, `{"reportHash":7,…}`, `not json`; `errorCode` and `correlationId` asserted always | `OnboardingAdminEndpointsContractTests.cs` | Finding 5 |
| `TheReadBuffer_IsSizedByTheReport_NotByTheCap` | `OnboardingStagedReportReaderTests.cs` | K3 (records the first read's buffer length) |

**Seeding (review pass 1).** One scripted run disabled every fix at once: the key call given `Guid.Empty`/`default` for approver and cycle (the pre-fix key), the lost-race re-read made never to match, the probe log line removed, the cycle guard made never-true, the 036c commit's route file copied back (framework `[FromBody]` binding), and the cap-sized buffer restored. Rebuilt; `Onboarding|ImportBatch` suites: **11 failed / 798 passed (809)**, exactly the new must-fire tests (finding 1: service (A), (B), no-cycle guard, writer other-approver and later-cycle; finding 2: lost race won by this approval; finding 3: probe log; finding 5: the three bad bodies; K3: buffer). Controls (iii), lost race to another approval, and same-key-other-content passed both ways, as intended. The four files were copied back, touched, and matched their pre-seed MD5s; no disable marker remains.

## Adversarial review pass 2 (2026-12-09): findings and fixes

Pass 2 found no F-class defect in authorization, four-eyes, the item-(l) check, the report reader or pass 1's key and race fixes (re-verified: the approver and the Validated `sprk_statuschangedon` are in the key and the derived id; Validated→Validated always rewrites the status time; an orphan record is never linked).

| # | Class | Finding | Fix |
|---|---|---|---|
| 1 | F1 (low) | `ReadBodyAsync` caught only `JsonException`: an unknown charset (`InvalidOperationException`) or an unreadable/oversized body (`BadHttpRequestException`) became the global 500 | Catch `JsonException or InvalidOperationException or BadHttpRequestException`, as `IntakeRunsAdminEndpoints` does; contract row `application/json; charset=bogus` → 400 |
| 2 | F2 | `.Accepts<>("application/json")` let routing answer a bare 415 (no ProblemDetails, before the 401) for another content type, so "every non-2xx has errorCode" did not hold | `.Accepts<>` removed (the body is described in `WithDescription`, as IntakeRuns); contract rows `text/plain` and no Content-Type → the route's 400 |

Known limits recorded: K2, a lost race whose winning approval has already moved the batch on (Approved→Loading/Staged) before the re-read answers 409 (fails closed); K1, the store accepts any approve-coded Authorized record regarding the batch, not one matching the row's values (only our own service passes the id, always its own key's record); K4, with four-eyes off and more than 500 stage runs the record lists no runs (four-eyes on refuses correctly).

## ebilling-r1 review of the stored-file use (2026-12-09): OK

- `CreateForAppAsync` is the intended path (a caller that has already authorized the work); the row's owner is the approver team (`ImportBatchFilingLookups`). `FlipToServableAsync`, the reconcile job (maps ImportBatch to `onboarding-reports`) and retention (the batch's lifetime) assume no billing parent. The report reader has no findings.
- Cardinality: the file id is keyed on batch + report hash only (`OnboardingApprovalService` ~:140), so there is ONE stored file per (batch, report), not one per approval attempt. Any approver's attempt on the same report reuses the row, which keeps the first attempt's approver as `sprk_createdbyperson`; the Decision Record names the real approver. A report copied by an attempt that then lost the transition stays Servable under the batch beside a later cycle's report; nothing assumes one file per batch.
- Decided (fail closed): the generic eBilling download route `GET /api/finance/files/{fileId}/content` never serves `ImportReport` (`StoredFileEndpoints.DecideRowAsync`; the uniform 404, after the parent Read check, as the copy rule). Before, any internal caller with Read on the batch could download it, behind the eBilling kill switch. Test `ImportReport_WithBatchRead_404`. A report download, if wanted, is its own onboarding route behind the approver capability (out of scope).
## uac-r2 gate (2026-12-09): conditions

uac-r2 approved 036c on three conditions (K-a, K-b, K-d). All three are implemented; none is committed here.

| # | Condition | Change |
|---|---|---|
| K-a | The approver team is bound by its immutable id | `OnboardingAdminOptionsValidator` (`OnboardingAdminOptions.cs`:96-101): a team name or business unit without `BatchApproverTeamId` fails options validation, so the BFF does not start (`ValidateOnStart`). This replaces the old rule "id, or name together with business unit". Defence in depth: `OnboardingCapabilityAuthority.RequiresTeamId` (:70) and its check in `DecideAsync` (:87-96). For `ApproveBatch` with no configured id, no team is read and the decision is `TeamUnresolved`, which the filter turns into the uniform 403. With the id set, a name or unit beside it only narrows the id (the query is by id AND name/unit). A renamed team then refuses everyone (fail closed) and is never replaced by another team. |
| K-b | The approval record must state the values being approved | `ImportBatchStore.ApprovalIsForThisBatchAsync` (:681; binding built at :486) also reads `sprk_factsnapshot` on Validated→Approved. `RecordStatesTheApproval` (:717) requires the record's `facts.reportHash`, `facts.mappingVersion`, `facts.triggerPolicyHash` and `facts.validatedOn` to equal the approved columns this move writes (`ApprovalBindingAsWritten`) and the snapshot's `sprk_statuschangedon`. A missing, mistyped or unparsable fact is refused. A mismatch is the existing refusal: `WrongState` / `ONBOARDING_BATCH_WRONG_STATE` from the state check, and nothing is written. The fact names are now public constants (`ImportBatchStore.ApprovalFact*`, :256-270), and `DecisionRecordWriter.ImportBatchFactsOf` writes under those constants, so the writer and the reader cannot drift apart. |
| K-b doc | Approver-role prerequisites | `docs/guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md` §7.6 adds two rows: no Write on `sprk_importbatch` and no Create on `sprk_decisionrecord`. The settings table now says the team id is required, and that four-eyes off logs a Warning at start. |
| K-d | Warn when four-eyes is off | The same validator (:77, :103-109) takes an optional `ILogger`, following the `IdentityConfigurationValidator` pattern. It is still directly constructible. With `RequireFourEyes=false` it logs one Warning at start. The Warning names the section, the switch and the approver team id, and nothing else. |

**K-a scope: the ownership resolver is unchanged.** `ConfiguredOwnerTeam` / `ConfiguredOwnerTeamReference` and
`RecordOwnershipResolver.ImportBatchApproverTeamAsync` keep their name-and-business-unit path in code. Task 054's crosswalk signer
team, or any later configured team, can still use it. The id requirement is scoped to the onboarding approver capability:
`OnboardingCapabilityAuthority.RequiresTeamId` and `OnboardingAdminOptionsValidator`. That scoping has one consequence. The resolver
reads the same `OnboardingAdmin:BatchApprover*` keys, and the options validation now stops the BFF on a name-only configuration. So
in a running BFF, the approver team that owns batch records is in practice also configured by id. The resolver's own tests
(`ImportBatchDecisionOwnerTests`, `StoredFileServiceOwnershipTests`, `DecisionRecordWriterTests.ImportBatch`) still configure it by
name and pass unchanged.

**K-b scope: the approval move only.** The cycle is compared only on Validated→Approved. On a load (Approved/Failed→Loading) the
row's `sprk_statuschangedon` is the approval's time or later, not the validation cycle. There the record is bound transitively: it
was checked against the approved columns when it was linked, a re-map voids the link, and `ApprovedFieldsMatch` holds the approved
columns equal to the batch's own. This supersedes known limit K1 from pass 2: the store no longer accepts just any approve-coded
Authorized record that regards the batch.

**Tests.**

| Test | File | Kind |
|---|---|---|
| `ANameOnlyTeam_FailsValidation`; `MalformedOptions_Fail(name-and-unit-without-id)` | `OnboardingStagedReportReaderTests.cs` | K-a must-fire (validation) |
| `TheStartUpValidation_RefusesANameOnlyTeam` (real `AddOnboardingAdminModule` + `IStartupValidator`; with the id it starts) | same | K-a must-fire / must-not-fire (start-up) |
| `WellFormedOptions_Validate` (id alone; id with name and unit) | same | K-a must-not-fire (replaces "name and unit validates") |
| `ANameOnlyConfiguration_RefusesEveryone_TheImpostorsMemberIncluded` (rename scenario: the impostor team carries the configured name) | `OnboardingApproveAuthTests.cs` | K-a must-fire (capability 403, no membership read) |
| `AnIdConfiguration_IsUnmovedByARename` | same | K-a must-not-fire (member granted, impostor's member `NotAMember`) |
| `AnUnusableTeam_RefusesEveryone(no-such-id)` | same | Replaces the `ambiguous` case: a team found by id cannot be ambiguous. The class's default configuration is now id + name + unit |
| `Store_ValidatedToApproved_UnderARecordThatDoesNotStateTheApproval_IsRefused_AndNothingIsWritten` (9 cases: an earlier cycle of this batch, another report hash, mapping version or policy hash, mapping version as text, no cycle stated, no facts, facts not JSON, a row with no cycle) | `ImportBatchStateMachineTests.cs` | K-b must-fire |
| `Store_ValidatedToApproved_UnderARecordStatingTheApproval_IsApplied_AndTheFactsAreRead` (upper-case hex; cycle read as Unspecified kind) | same | K-b must-not-fire |
| `Store_ApprovedToLoading_DoesNotCompareTheCycle` | same | K-b scope control |
| `FourEyesOff_LogsAWarning_WithIdsAndFlagsOnly` / `FourEyesOn_LogsNothing` | `OnboardingStagedReportReaderTests.cs` | K-d must-fire / must-not-fire (capturing logger; the structured values are exactly Section, RequireFourEyes, BatchApproverTeamId) |

The store rig now gives every row `sprk_statuschangedon` and every approval record facts in the writer's shape. The service tests
(`OnboardingApprovalServiceTests`) run the real writer against the real store, so they prove that the facts as written are accepted
as read.

**Seeding (2026-12-09).** One scripted run disabled all four guards, each with a non-constant never-true condition: the store's
facts check, the validator's id rule, the authority's id check and the four-eyes Warning. The BFF and the tests were rebuilt and the
filtered suites run. Result: **16 failed / 7418 passed (7440, 6 skipped)**. Every failure was one of the new must-fire tests or an
existing one guarded by the same clause:

- K-a validator, 5 failures: name-only, start-up, `name-and-unit-without-id`, and the existing `name-without-unit` and `unit-without-name`. The new clause replaced the old one, so disabling it removes those checks too.
- K-a authority, 1 failure: the impostor test.
- K-b, 9 failures: all nine cases.
- K-d, 1 failure: the Warning test.

All must-not-fire tests passed both ways. The three files were copied back and touched, and matched their post-change MD5s. No
disable marker remains.

**Known limits accepted by uac-r2 (recorded, not fixed).**

- **K-e:** a Dataverse fault in the caller's Read probe answers 404 `ONBOARDING_BATCH_NOT_FOUND`, the same as a missing or unreadable batch. That is the shared rights gate's design (`GetCallerRightsForAuthorizationGateAsync`), not 036c's. The approval writes nothing, and the probe's 404 is logged with ids.
- **K-f:** a team member removed while their approval is in flight can still complete it, within about 1 s. Membership is read on every call, never cached, but not re-read between the filter and the transition.

## Out of scope

Item (k) (task 045), batch create (048, and item f's implementation), stage start (042), the report download route, the role changes for (b)/(j).
