# Task 024 - run status API

FR-16 (with FR-06b, FR-13, NFR-02). There are two GET routes, and both return the same closed DTO (`IntakeRequestRunStatusDto`):

- `GET /api/intake/requests/{requestId}/runs` is the internal route, for the Console and, through the service, for the MCP status tool (task 044).
- `GET /api/v1/external/servicerequests/{id}/runs` is the external route, for the Front Door, in the existing external collaboration group.

## Placement Justification (bff-extensions, root section 11)

1. **Existing.**
   - `IntakeRunStore` reads runs: the admin list and detail from task 023, which carry admin-attention text.
   - `OfficeJobStatusService` reads Office rows only, and must never return an intake run (FR-06b).
   - `IntakeRunsAdminEndpoints` is open to SystemAdmin only.
   - The message routes' servicerequests requester scope (`ExternalMessageEndpoints.GetRecordRightsDecisionAsync`) and `CallerRecordAccessProbe` already answer the two access questions.
2. **Extension.**
   - The store gets one typed read, `ListRequestRunsAsync`. It reads job type Intake run, linked to the request, and only the status columns.
   - Task 023's admin projection (`ToAdminView`) is reused. No second run reader was added.
   - `IntakeRunStatusService` shapes the read into the closed DTO. It holds the internal record check once, so the internal route and the MCP tool share it.
   - The external filter calls the existing requester scope; it does not copy it.
   - There is one `AddScoped` registration, two endpoint files and one map line in `ExternalAccessEndpoints.cs`.
   - No package, no Dataverse column, and no change to the external group's filters, CIAM rules or module registry.
3. **Cost of doing nothing.** Neither the requester nor the team can see where an intake request is (FR-16). The only view would be the admin route, which shows admin-attention text that no requester may see.

## Contract

- **Internal check.** The caller needs Read on the `sprk_servicerequest`, asked as the caller through `CallerRecordAccessProbe.GetCallerRightsForAuthorizationGateAsync`. The check is `IntakeRunStatusService.CanCallerReadAsync(token, requestId, ct)`, so task 044 can call it with its own caller's token. No token, an empty id, no Read, and any fault all give false.
- **External check.** The caller must pass the servicerequests requester scope of the message routes: the "service-requests" module predicate, `sprk_requestedby` = the caller's contact, and the invoice rule for an invoice-linked request. All reads are app-only, with no OBO. An undecided refusal and any fault (including `DataverseUnavailableException`) give 404.
- **One 404, `INTAKE_REQUEST_NOT_FOUND`.** The detail is fixed, so the body differs only by `correlationId`. These cases all get it:
  - no access, another contact, or no contact;
  - an unknown id;
  - a fault while authorizing;
  - a row that is not an intake request (`sprk_intakestage` empty).
- **503, `INTAKE_STATUS_UNAVAILABLE`.** A read fault after authorization. Only the exception type is logged.
- **The DTO.**
  - The request: its id and its stage name.
  - Each run: id, status name, current stage, created and completed times, and the ten stages. Each stage has a name, a status and a time.
  - Stage statuses: Completed, InProgress, AwaitingApproval, Rejected, Held, Failed, Cancelled, Pending, Skipped and Unknown.
  - Output document ids are given only once a run is approved or returned, and never for a rejected run. "Approved" means `ApprovedOn` is set or the Approve stage is completed. "Returned" means the Return stage is completed. The ids are the same set the approval covers: the documents by role plus the output document.
  - The DTO never carries the error code or message, the hold code, the classification, the route or any text.

## Deviations from the POML

- **Filters live in the endpoint files.** Each route's filter is in its endpoint file (`IntakeRunStatusAuthorizationFilter`, `ExternalIntakeRunStatusAuthorizationFilter`), not in a file of its own. This keeps to the POML's file list.
- **ArchTest ledger.**
  - Two `GovernedFile` entries and two `CreditedForm` entries.
  - The census count goes from 159 to 161.
  - No `DecisionServices` entry: the internal filter tests `AccessRights.Read` itself (review 1, K2).
- **Shared handler.** The external handler calls the internal file's `IntakeRunStatusEndpoints.ReadAsync`, so the 404/503 shape is defined once. `ExternalPlaneNoOboGuardTests` follows route statements only, and the shared handler is app-only: it never calls `CanCallerReadAsync`.
- **Test bed.** `IntakeRunTestBed.InMemoryDataverse.Matches` now compares an `EntityReference` condition by its id, as Dataverse does. The run-by-request query needs this.

## Known limits

- The run list per request is unbounded; Dataverse's page cap applies. A request has one run per pass.
- The output-id set copies the expression in `IntakeApprovalService.CaptureVersionsAsync` (private there).
- A request whose `sprk_intakestage` is still empty (submitted but not yet started by a door) answers 404. Today the external submit does not set the stage.
- The internal route's prefix is `/api/intake/...` and not `/api/v1/...`, as the POML names it.

## Verification

- **Seeding proof, external.** With the Read check in `ExternalIntakeRunStatusEndpoints.IsRequesterAsync` replaced by `true`, 2 of 5 external contract tests failed: another contact / no contact / unknown id / fault, and the CIAM switch-off case. Restored, 5 pass.
- **Seeding proof, internal.** With the Read check in `IntakeRunStatusService.CanCallerReadAsync` replaced by `true`, 3 tests failed: the uniform-404 contract test, and the Write-only and None cases of the authorization theory. Restored, all pass.
- **Seeding proof, internal (after review 1).** With the filter's own Read check disabled, the uniform-404 contract test failed (1 of 14). Restored, all pass.
- Publish-size measurement: skipped here. The main session measures it at PR time.
- After review 1: `IntakeRunStatus|OfficeJobStatusIntakeRun` 20 pass, 0 fail; `RouteAuthorizationGuard|AuthenticationSchemeCensus|ExternalPlaneNoObo` 138 pass, 0 fail.

## Review 1 follow-ups

- **K4.** The unknown-id case now gets the probe's answer for that id only. The test also asserts that no run read happens for the unknown id, the no-Read caller or the fault.
- **K2.** `IntakeRunStatusService.GetCallerRightsAsync` returns the caller's rights (None for no token, an empty id or a fault). The filter tests Read. `CanCallerReadAsync` stays as a wrapper.
- **Line endings.** The six files that showed as modified had no content change and were restored.

## Access-control ruling (uac-r2): open

Ruling (a): a new named workforce ceiling set, `ReadServiceRequestRuns` (Read on `sprk_servicerequest` and Read on `sprk_processingjob`), used only by the internal route. The ruling also asks for:

1. The external filter calls the same requester-check method, and an unknown id, a non-requester and a vetoed caller give one answer (a vetoed-case test).
2. Run rows are chosen on the server by request id and job type only.
3. Output document ids: on the external route, only documents filed under the request that the caller could list (the request-documents listing's check); on the internal route, at least only documents regarding the request.
4. A test of the run query's column list, with must-fire and must-not-fire controls.
5. The ledger row reflects the new set.
6. Ceiling tests: the role holds both privileges, 200; it lacks the processing-job Read, 403 `baseline_privilege_missing`.

**Not implemented: stopped on the ruling's precondition.** The ruling says to check, first, that the workforce role's definition in the solution source carries the processing-job Read. The role has no definition in the solution source: `docs/data-model/package-scope.json` excludes it until UAC task 186 closes, and `scripts/ebilling/Grant-EbillingWorkforceSubmissionPrivileges.ps1` says it has no solution source yet. As instructed, the role was not edited and the table was not excused. Items 3 to 6 wait for the coordinator's decision. Items 1 and 2 already hold in code (the external filter calls `ExternalMessageEndpoints.GetRecordRightsDecisionAsync`; the query's only conditions are the request id and the job type), but the vetoed-case test of item 1 is not written yet.

rework: none task 024
