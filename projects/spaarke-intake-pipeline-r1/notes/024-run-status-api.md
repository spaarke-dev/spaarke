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

## Access-control ruling (uac-r2): implemented; role source pending #2393

Ruling (a): a new named workforce ceiling set, `ReadServiceRequestRuns` (Read on `sprk_servicerequest` and Read on `sprk_processingjob`), used only by the run-status route. The workforce ceiling applies on the external plane, so that route is `GET /api/v1/external/servicerequests/{id}/runs`.

- **Role source pending #2393.** The workforce role is not yet in the solution source; #2393 sources it and already lists the processing-job Read. Until #2393 lands, any environment whose role lacks that privilege refuses the route with 403 `workforce_baseline_privilege_missing` (fail closed). The role was not edited here and the table was not excused.

How each item is met:

1. **Same requester check.** The external filter calls `ExternalMessageEndpoints.GetRecordRightsDecisionAsync` (not a copy). A new test shows a request vetoed by its invoice gives the same 404 body as an unknown id, with no run read; its control (the invoice visible) is 200.
2. **Server-side row choice.** The run query's only conditions are the request id and the intake-run job type.
3. **Output document ids.**
   - External: only the ids the requester's own `GET /servicerequests/{id}/documents` would list. `ExternalProjectDataEndpoints.ListedDocumentIdsAsync` runs that route's parent check, query and invoice rule; the list route now calls the same `VisibleDocumentsAsync`. A check that cannot be made is 503, never a partial list.
   - Internal: only documents that exist, are active and are filed on the request (`IntakeRunStore.IsRequestContentAsync`, the check the run applies to its inputs), and, since review 2, readable as the caller (below).
   - Asked only when a run has released outputs.
4. **Column list.** A test pins the run query to exactly the eight status columns. Its check fires on every-column and on an added admin column, and not on the status list.
5. **Ledger.** The `GovernedFile` row of the external route names the set and the output rule.
6. **Ceiling tests.**
   - Contract tests: a role holding both privileges is 200; a role without the processing-job Read is 403 `workforce_baseline_privilege_missing`, before the requester check or any run read.
   - The route-family theory has the route's two rows.
   - The owner-prerequisite table in the test fixture gains the processing-job Read.

Known limit: an output document beyond the document list's row cap is not shown (the list is cut short, so it is dropped, not guessed). Since #3519 the drop is no longer silent: when the list was cut short (its row cap, or a narrowing, invoice-hiding or ancestor read failed part-way), EVERY run carries `outputsMayBeIncomplete: true` (a per-run boolean beside `outputDocumentIds`, omitted from the JSON when false; never set by the internal route) and one Information log line gives the request id and counts. The flag is deliberately not per-run-precise: an output can be absent because the requester may not see it (internal-only, Restricted, hidden invoice), and flagging only the runs that lost an id would tell the requester which run holds such an output. Known limit (K, accepted by uac-r2 2026-12-06 on ceda0f1a53): the filter is asked only when some run has released outputs, so the flag can appear only on a request where some run released outputs; the run stage (approved or returned) already shows that, so it tells the requester nothing new.

## Review 2 follow-ups

- **F4, list ceiling.** The external output ids now also need the document list route's own workforce ceiling (Read on the request and on `sprk_document`).
  - Without it, a role that passes the runs route but not the list route saw ids that the list itself refuses.
  - `ExternalProjectDataEndpoints.ReadCeiling(kind)` is the one definition. The four document list routes declare it, and `ListedDocumentIdsAsync` checks it (`WorkforceRoleCeilingGate.AdmitsAsync`).
  - A role without document Read sees no ids.
- **K1, taken as a fix: internal outputs the caller cannot open.** Intake outputs are created Restricted, so Read on the request does not imply Read on them.
  - The internal rule, `IntakeRunStatusService.CallerReadableOutputs(token)`, keeps an id only when its document is filed on the request and the caller's own rights on it include Read.
  - The rights are asked as the caller, for the set at once.
  - An answer Dataverse did not give is 503, never a partial list.
  - `GetAsync` now requires an output rule, so the MCP status tool (044) must pass this one or another.
- **F2, ledger.** The citations of the internal filter's credited form are corrected, and its governed-file row names `GetCallerRightsAsync`.
- **K2, cost.** Once a run has released outputs, every external status call also runs the request's document list (its parent check, query and invoice rule). Internally, each status call makes one document read per released output and one set question for the caller's rights. Before release, neither happens.
- **K3.** A fault in the filed-on-the-request read is now tested: 503.

rework: none task 024
