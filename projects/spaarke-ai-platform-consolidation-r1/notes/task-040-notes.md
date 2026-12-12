# Task 040 — Similar documents callable as the caller (FR-18, D6)

Rigor: FULL (bff-api, api, auth, authorization). Status cell in TASK-INDEX and the POML `<status>` are left to the main session.

## What changed

- `src/server/api/Sprk.Bff.Api/Api/Filters/VisualizationAuthorizationFilter.cs`
  - New public result type `VisualizationAccess` and enum `VisualizationAccessOutcome` (zero value `UserContextRequired`, so `default` is never `Allowed`), modelled on `SemanticSearchAccess`. No `IResult`, no ProblemDetails: a non-HTTP host renders it itself.
  - New `public static VisualizationAuthorizationFilter.GetRelatedDocumentsAsCallerAsync(HttpContext?, Guid documentId, VisualizationQueryParameters?, Func<Guid, VisualizationOptions, CancellationToken, Task<DocumentGraphResponse>> findRelated, CancellationToken)`, plus an overload without the delegate that resolves `IVisualizationService.GetRelatedDocumentsAsync` from `RequestServices` inside the delegate (only after the source is authorized).
  - The request-level decision moved out of `InvokeAsync` into one private `DecideRequestAsync` (oid, bearer token, uploaded-content branch, empty id, the caller's own held upload, Read on the source as the caller). `InvokeAsync` now only reads the route id, calls it, publishes the obligation and maps refusals with `ToProblem` to the exact status/title/detail/type it always sent. The 500 "Authorization check failed" for an exception escaping the handler is kept by a try around `next` on the document route (the handler ran inside the filter's try before).
  - The shared method fails closed before any Dataverse or search call on: null context, no authenticated identity, no request services (`UserContextRequired`); no oid (`MissingCallerIdentity`); no bearer token (`MissingCallerToken`). Never app-only. Writes nothing to `HttpContext.Items`.
  - Held uploads (GitHub #3405) stay route-only: the method builds the filter with no `IVisualizationService`, so `IsCallersHeldUploadAsync` answers false and an upload id takes the document check (refused).
- `src/server/api/Sprk.Bff.Api/Api/Ai/VisualizationEndpoints.cs`
  - New `internal static FindAndAuthorizeRelatedAsync` = the result phase (tenant from the token, options, one search call, `AuthorizeRowsAsync` per-neighbour Read trim, hub/edge trim, counts, `PARTIAL_RESULTS`, `countOnly` projection). The handler `GetRelatedDocuments` and the shared method both call it; the handler keeps its forcing function, its empty-id 400, the upload-vs-document choice (as the delegate) and its exception mapping (503/404/500). `AuthorizeRowsAsync` is unchanged and stays in this file (see Deviations).
- `tests/integration/auth/Ai/VisualizationAuthorizationSharedMethodTests.cs` (new): real filter, handler, `AiAuthorizationService` and narrowing (internal caller) over a TestServer host; substitutes only the access-data source (deny by default) and `IVisualizationService`.

One check, two hosts: request phase = `DecideRequestAsync` (filter + method), result phase = `FindAndAuthorizeRelatedAsync` → `AuthorizeRowsAsync` (handler + method). No second copy (ADR-008).

## Placement Justification (bff-extensions.md / root CLAUDE.md §10)

Extends the existing `VisualizationAuthorizationFilter` and `VisualizationEndpoints` (reuse-scan row 6, verdict "extend"). New surface: one public method (+ delegate-free overload) and its result type/enum. No new service, registration, package or project reference. Host: the BFF (ADR-052): synchronous, request-scoped work that must run as the caller with the caller's token, beside `SearchDocumentsAsCallerAsync` (design.md D6 table). No AI call, no background work, no config field. ADR-013: no caller outside the BFF changed; MCP/Assistant consumers come later through a facade.

## Checks

- BFF build (`--artifacts-path C:\code_files\art040`): succeeded, 0 warnings, 0 errors.
- First related-test run (artifacts path, 197 tests): 178 passed, 19 failed. 18 failures were source-scan suites (`OperationAccessPolicyCompletenessTests` x17, `TenantSelectionByRequestTests.NoBffSourceFileResolvesTenantFromTheRequest`) that locate the repo from the test binary and cannot run under an artifacts path; they are re-run in-repo below. The 19th was my own test comparing search options: minimal-API binding makes an absent `string[]` query parameter an empty array, the direct call passes null (both mean "no filter"). The test now compares every other option exactly and both filter lists as empty. Not an access difference.
- `VisualizationRowAuthorizationContractTests` (11), `VisualizationBudgetWarningContractTests` (3), `Issue3405_FindSimilarUploadTests` (7), `Issue975` visualization cases, `AiDocumentNarrowingTests` visualization cases, `TenantSelectionByRequestTests` route cases, `VisualizationServiceTests`: all passed, unchanged (test files not edited).
- **Final related-test run, in-repo (Debug, after the seeding bypass was removed and the options assertion fixed)**: filter `Visualization | TenantSelectionByRequestTests | MalformedMultipartUploadReturns400Tests | Issue975_ResultsWrappedProblemDetailsTests | Issue3405_FindSimilarUploadTests | RateLimiterPipelineContractTests | OperationAccessPolicyCompletenessTests | AiDocumentNarrowingTests | SearchAuthorizationSharedMethodTests`: **212 total, 212 passed, 0 failed**. Includes `VisualizationAuthorizationSharedMethodTests` 10/10, `VisualizationRowAuthorizationContractTests` 11/11, and the 47 source-scan cases that could not run under the artifacts path.
- **`tests/Spaarke.ArchTests`, final run in-repo, no `--artifacts-path`** (`-c Release`, because another session held the Debug `Sprk.Bff.Api.dll`): **3125 total, 3125 passed, 0 failed, 0 skipped** (25 m 40 s). Includes `RouteAuthorizationGuardTests`, `SearchAuthorizationPhaseCallerGuardTests` and `ExternalDocumentNarrowingGuardTests` with no rule or entry change. The working tree also held other sessions' uncommitted changes (tasks 032/033/041) at the time.
- Note: one intermediate test build failed on another session's in-progress file (`AnalysisWriterAnchorTests.cs` vs `AppOnlyAnalysisService`); it cleared when that session finished its edit. Not related to this task.
- CVE scan: no package or project reference added or changed, so no new advisory is possible from this task.
- Publish size: not measured here (see Owed). Source-only change to two existing files plus one test file; no package, reference, content or embedded resource added, so the delta is limited to `Sprk.Bff.Api.dll` (expected well under 0.1 MB).

## Acceptance criteria

1. Readable source → related documents minus every neighbour the caller cannot read: PASS ("Readable source ..." test; Write-without-Read, orphan, hub and edges covered).
2. No Read on the source → `DocumentAccessDenied`, search delegate never called: PASS ("Unreadable source ..."; only the source id is asked).
3. No authenticated user / no bearer token → fail-closed before any Dataverse or search call: PASS (UserContextRequired theory x3: null context, unauthenticated, no request services; MissingCallerToken; MissingCallerIdentity).
4. Route and method produce the same rows for the same caller and input: PASS (JSON deep-equal bodies, same Dataverse questions in the same order, same search options; also for `countOnly`).
5. `VisualizationRowAuthorizationContractTests` pass unchanged: PASS (11/11, file untouched).
6. Seeding proof: PASS (9 failures with the trim bypassed, green after restore; above).
7. Stated contract plus edge cases; extras justified: PASS (Deviations 3).
- **Seeding proof** (acceptance criterion 6): the first line of `VisualizationEndpoints.AuthorizeRowsAsync` was temporarily made `return response;` (trim bypassed) and `VisualizationAuthorizationSharedMethodTests` + `VisualizationRowAuthorizationContractTests` were run: 21 tests, 12 passed, **9 failed** — my two trim tests ("Readable source ...": the denied ids `...040a`/`...040b`, the matter hub and the orphan were served; "countOnly ...": `TotalResults` 4, expected 1) and 7 of the contract tests. The bypass was then removed (no `SEEDING` marker left in the file) and the tests re-run green (below). The refusal tests (unreadable source, no token, no oid, no tenant, no context, upload id) pass with the trim bypassed, as they should: they never reach the trim.

## Deviations

1. **The neighbour trim stays in `VisualizationEndpoints.AuthorizeRowsAsync`** instead of moving into the filter (design.md says "lift the endpoint's row check ... on the existing filter"). `tests/Spaarke.ArchTests/ExternalDocumentNarrowingGuardTests.cs:930` names `VisualizationEndpoints::AuthorizeRowsAsync` as a grant site its non-vacuity check must see; moving it would need an ArchTest edit outside this task. The constraint is still met: the filter's public method calls the same result-phase method the handler calls, so there is one copy.
2. TASK-INDEX step 6 not done here (main session owns TASK-INDEX and the POML status).
3. Beyond the named cases, two extra tests, each one line of justification: the held-upload id test (the POML note says uploads stay route-only; this pins that the method refuses them rather than silently comparing against an upload) and the missing-tenant test (the tenant is part of the route's decision since task 059; pins that the method never searches without it).

## Owed by the main session

- **Publish-size delta** (NFR-01, `bff-hygiene.md` item 4): needs fresh master and branch publishes from short-path worktrees, which this agent did not create (shared worktree rules). Expected delta: the `Sprk.Bff.Api.dll` growth only. Measure before the PR.
- **TASK-INDEX / POML status** for 040.
- Possible follow-up (not done, not required by the POML): a guard like `SearchAuthorizationPhaseCallerGuardTests` that keeps `VisualizationEndpoints.FindAndAuthorizeRelatedAsync` callable only from `VisualizationEndpoints.cs` and `VisualizationAuthorizationFilter.cs`. Today it is `internal`, like the existing internal `GetRelatedDocuments` handler, so the internal surface is no wider than before; a guard would stop a future MCP tool calling the result phase without the request phase.
- No MCP-facing or `Services/Intake/**` change; no notice to mcp-r2 or intake-r1 is required by this task. When NDA review / intake start calling the method (through a facade, ADR-013), that task owes the notice.
