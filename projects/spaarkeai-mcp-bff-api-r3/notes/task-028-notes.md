# Task 028 — project ↔ matter link route; wizard `$ref` writes moved; two global-fetch fallbacks removed

Run by an implementer sub-agent in the shared worktree. Per the brief: no merge of origin/master, no commit, `TASK-INDEX.md` and the POML `<status>` left for the main session, `.claude/` untouched, no stash. Rigor FULL (auth, caller-path write).

## Route shape and access verbs

- `PUT /api/v1/child-records/sprk_project/{projectId:guid}/matters/{matterId:guid}` in the existing `MapChildRecordEndpoints` group (RequireAuthorization, `dataverse-query` rate limit). 204 on success. 401 / 403 / 404 / 503 as ProblemDetails.
- **PUT, not the POML's "e.g. POST"**: the link is idempotent (a second identical call answers 204), and PUT says so.
- **Authorization: the existing record-route decision, nothing new.** `AddRecordRouteAccessAuthorizationFilter` (fixed-entity-set overload) is applied twice:
  - `project.link_matter` on `sprk_projects({projectId})` costs Read + **Append** (the record the `$ref` is written from);
  - `matter.link_project` on `sprk_matters({matterId})` costs Read + **AppendTo** (the record it attaches to).
  - No Read gives the uniform 404 (`sdap.access.deny.record_unavailable`). Read without the right gives 403 `sdap.access.deny.insufficient_rights`. A probe fault is treated as no access, so 404.
  - The two keys are added to `OperationAccessPolicy` (the single table; the filter's remarks name it as the place to add operations). This is data in the existing authority, not a new check. The second filter was the open question in the POML trigger, and it expresses "caller may link these two records" fully, so there was no escalation.
- **Handler `LinkProjectToMatterAsync`**: `IDataverseUserClient.PostAsync("/api/data/v9.2/sprk_projects({p})/sprk_Project_Matter_nn/$ref", {"@odata.id": "{EnvironmentUrl}/api/data/v9.2/sprk_matters({m})"})` runs as the caller (OBO). The absolute `@odata.id` is required by the Dataverse Web API (Microsoft Learn, "Associate and disassociate table rows").
  - **Idempotency**: on any write failure, the caller's own GET of `sprk_projects({p})/sprk_Project_Matter_nn?$filter=sprk_matterid eq {m}&$top=1` runs. If the pair is linked, 204. No parsing of Dataverse's error text.
  - Otherwise: Dataverse 401/403 gives 403 with the filter's own body; 404 gives the uniform 404; anything else (fault, 429, OBO failure, missing environment URL) gives 503 `child_record.link_unavailable` with fixed text (ADR-019).
  - No app-only client is reachable from the handler: no `IGenericEntityService`, no `AssociateAsync`. A strict mock in the tests and `VerifyNoOtherCalls` pin this.
  - Logs carry the two ids, status, `ErrorCode` (a mapped code, never text) and correlation id only (NFR-05; sentinel test).

## §10 placement statement

In the BFF, beside the child-record routes. The BFF is the only server-side writer for the browser and Copilot surfaces (ADR-002 path C, owner 2026-12-13). The route is a request-scoped caller-path Dataverse write. It adds no package, no DI registration (it uses the existing `IDataverseUserClient` and `IOptions<DataverseOptions>`), no background work and no AI dependency. Publish-size: not measured per the brief (the main session measures the wave). CVE: `dotnet list src/server/api/Sprk.Bff.Api/Sprk.Bff.Api.csproj package --vulnerable --include-transitive` found no vulnerable packages.

## §11 justification (from the POML)

- **Existing**: CAPABILITY-INDEX row 4 (write path owners). `ChildRecordEndpoints` POST (binds lookups only) and PATCH (filing only; `ProjectMatterFiling` excludes the N:N). `IGenericEntityService.AssociateAsync` is app-only and used by a job, so it is not usable as the caller.
- **Extension**: added inside the existing group, reusing its filter and caller client. Extending the POST/PATCH bodies with an N:N collection is not a supported shape and would change their contracts.
- **Cost of doing nothing**: the wizards keep writing Dataverse from the browser (ADR-002 WP-3). In the Copilot record-create widget (029), which has no Dataverse cookies, a project linked to a matter fails.
- Client: `linkProjectToMatter` (new export in the existing `bffChildWriteAdapter.ts`) is the one caller of the route, a sibling of `fileProjectUnderMatter`.

## Route-authorization ledger and other guards (same diff)

- `RouteAuthorizationGuardTests.Ledger.cs`: the `Api/ChildRecordEndpoints.cs` GovernedFile reason names the new route, its two credited filters and operations, and the handler's caller-only write. The route is credited by the existing `AddRecordRouteAccessAuthorizationFilter` CreditedForm. No HandlerDecision is needed.
- `InvoiceFamilyCoreLookupWriterGuardTests.Reviewed`: `ChildRecordEndpoints.LinkProjectToMatterAsync` is added as class (a). It writes no column of any row, only the N:N `$ref`. The type names family tables for its other routes, which is why the scan matched.
- `InvoiceFamilyFieldLockGuardTests.CannotCarryALockedColumn`: the same method, for the same reason (an association, no family table).
- `OperationAccessPolicyCompletenessTests` (pre-existing file): InlineData rows for the two keys in the source-scan, least-privilege (Append / AppendTo) and no-Delete/Share theories.

## Client changes

- `CreateProjectWizard.tsx`:
  - The local `associateProjectWithMatter` (a global `fetch` to `window.location.origin/api/data/v9.0/...$ref`) is removed. The matter link is now `linkProjectToMatter(authFetch, bffBaseUrl, ...)`.
  - The existing warning `Association with "X" could not be created: … — You can link the record manually from the project form.` is unchanged.
  - `WorkAssignmentService` no longer falls back to `fetch.bind(window)`. With no `authFetch`/`bffBaseUrl` the assign-work action is not run, and a warning says so.
- `CreateMatterWizard.tsx`:
  - `getDataverseClientUrl` and the `getXrm` import are removed.
  - `associateToRecord(..., bff?)` takes the BFF seam, and its project branch calls `linkProjectToMatter`. With no seam nothing is sent and `{success:false}` produces the existing warning `Matter created, but could not link to "X". …`.
- `useHandoffFileLeg.ts`: `authenticatedFetch` may be `undefined`. Then nothing is fetched.
- `SummarizeFilesDialog.tsx:212`: the `authenticatedFetch ?? fetch` fallback is removed (passes `authenticatedFetch` as given).

## Grep (criterion 6)

Searched `components/Create{Matter,Project,Record}Wizard` (excluding `__tests__`) for `Xrm|getXrm|/api/data|fetch.bind(|bare fetch(`. **No code line matches.** The remaining hits are comments only and are left unchanged to avoid churn:
- `CreateMatterWizard.tsx:90, 156`
- `CreateRecordStep.tsx:350`
- `handoffSeedMapping.ts` (2)
- `matterService.ts:244, 252`
- `CreateProjectWizard.tsx:139, 521, 586`
- `projectService.ts:204, 233, 348`
- `CreateRecordWizard/types.ts:468`

`SummarizeFilesDialog.tsx` has no `?? fetch` left.

## Tests

New tests:
- `tests/integration/auth/ChildRecords/ProjectMatterAssociateAuthTests.cs` (9 tests): 401; unreadable project 404; unreadable matter 404; unknown = unreadable body; 403 without Append; 403 without AppendTo; probe fault 404; both decided as the caller with the caller's token before the write; the policy rights. Every negative case asserts no Dataverse request.
- `tests/integration/contract/Api/ChildRecords/ProjectMatterAssociateContractTests.cs` (7 methods, 11 cases; 20 server cases in all): 204 as the caller with an absolute `@odata.id` and no app-only call; second call already linked gives 204; faults (500/429/400/OBO) give 503 with reason code and fixed text; read-back failure; Dataverse 403/401 gives 403; Dataverse 404 gives 404; log sentinel.
- `CreateProjectWizard/__tests__/CreateProjectWizard.nonXrmHost.test.tsx` (3): link through the injected fetch, global fetch spy never called, no `/api/data`; refused link gives the existing warning and the project stays created; no injected fetch means neither the link nor assign-work is sent.
- `CreateMatterWizard/__tests__/CreateMatterWizard.nonXrmHost.test.tsx` (2): the same pair for the matter wizard.
- `SummarizeFilesWizard/__tests__/SummarizeFilesDialog.noGlobalFetch.test.tsx` (2): no seam means nothing fetched and global fetch not called; plus a control with a seam.

Fail before / pass after:
- **Server**: the new tests do not compile against HEAD (route and constants absent).
- **Seeding proof**: with both `.AddRecordRouteAccessAuthorizationFilter(ChildRecordEndpoints.Link…)` lines commented out, 7 auth tests fail (the 403s, 404s, probe fault and decided-as-caller). Restored from backup.
- **UI**: with the HEAD versions of the 4 changed sources swapped in, 6 of 7 new jest tests fail (the SummarizeFiles control passes, as intended). Restored.

Existing tests edited only because they mocked the old raw Dataverse URL (criterion 7; no behaviour change):
- `CreateMatterWizard/__tests__/CreateMatterWizard.associateToRecord.test.ts` "still uses N:N $ref for sprk_project": it mocked global `fetch` for the `$ref`. It now passes the BFF seam and an injected fetch. Same assertion (success, no updateRecord).
- `CreateMatterWizard/__tests__/CreateMatterWizard.projectFiling.test.tsx`: the N:N was recorded as `dataverse /api/data/v9.0/...$ref` from a global-fetch double. The BFF double now answers the link URL (`/matters/`) from `nnStatus` and records `link PUT …`. The assertions on order (link, then filing), the failed-link warning and no filing are unchanged in meaning.
- `CreateProjectWizard/__tests__/CreateProjectWizard.projectFiling.test.tsx`: the same change. In the secure-refused case, "no filing call" now filters `bff ` lines only, because the link URL also contains `/api/v1/child-records/sprk_project/`.

Counts:
- BFF filter (`ProjectMatterAssociate|OperationAccessPolicyCompletenessTests|OperationPolicyCharacterization|ChildRecord`): 588 passed, 0 failed.
- Wizard jest (CreateRecordWizard, CreateMatterWizard, CreateProjectWizard, SummarizeFilesWizard): 53 suites / 381 tests passed. Baseline 50 / 374, plus the 3 new files and 7 tests.
- UIC `npm run build` (tsc): clean.
- Consumer typechecks: LegalWorkspace src clean, 44 baselined; SpaarkeAi surface-owned 0, 442 pre-existing; both identical to the task-027 baseline. No consumer outside UIC calls a changed symbol (grep). Not re-run: AI.Widgets and the two wizard code pages (scratch tsconfig), because the only changed signatures are widened (`authenticatedFetch | undefined`, an optional `bff` argument).
- ArchTests (full run after the ledger and review entries): 3,402 passed, 1 failed of 3,403. The 1 is Task 167 r1 on task 024's `CreateRecordTool.cs:330`, described next. The remaining failures are in task 024's files (MCP ledger, `CreateRecordTool.cs:330` `ChildRecordEndpoints.MappingSourceOf(...)` read as a route form by Task 167 r1), which are not this task's.
- ESLint on changed TS files: 0 errors. 2 warnings, both pre-existing at HEAD.
- `dotnet format whitespace --verify-no-changes`: clean for the changed C# files, except `OperationAccessPolicyCompletenessTests.cs`, whose working copy is LF throughout at HEAD too (pre-existing; git normalizes it).

UI tests (POML `<ui-tests>`): **not run**. They need a Console deploy.

## Review (code-review + adr-check, self-run)

- **ADR**: compliant with ADR-001, -002 (path C, owner 2026-12-13), -008, -012 (the `getXrm` dependency is removed from the wizard), -019, -028 (OBO; injected `authenticatedFetch`), -029 (no package), -038 (KEEP paths `tests/integration/{auth,contract}`) and -044 (`Guid` route constraint; `cleanId` on the client). No violations.
- **Fixed in review**: `dataverse.Value?.EnvironmentUrl?.` had needless null-conditionals on non-nullable members (smell 3).
- **Known limits (K)**:
  - The 503 "no environment URL" branch has no test. It is unreachable with `ValidateOnStart` + `[Required]`.
  - The read-back runs after any write failure, including 401/403. It reads only what the filter has already proved the caller can read.
- Adversarial passes (two for auth): left to the main session per its plan.

## Found in passing (not fixed; out of scope)

- `CreateEventWizard/CreateEventWizard.tsx:346`: `useHandoffFileLeg(open, initialFileRefs, authFetch ?? fetch, …)` is the same global-fetch fallback class. Now that the hook accepts `undefined`, the fix is to drop `?? fetch`. Needs filing (`/project-defer-issue-tracking`) by the main session. A sub-agent cannot write the GitHub issue and the notes pair under the shared-worktree rules.

## Fix round 1

**F2 — the matter side of the link costs Append, not AppendTo.** Microsoft Learn, "Security roles and privileges for Dataverse" (https://learn.microsoft.com/power-platform/admin/security-roles-privileges, table privileges): "For many-to-many relationships, a user must have Append privilege for both tables being associated or disassociated." `sprk_Project_Matter_nn` is a symmetric N:N (`SpaarkeMaster/Other/Relationships/sprk_Matter.xml:827-851`), so the side the `$ref` is written from does not change the right.
- `OperationAccessPolicy.cs`: `matter.link_project` `AppendTo` -> `Read | Append`. `project.link_matter` is now also `Read | Append` explicitly (it was `Append`; the filter asks Read itself, so the effective right is unchanged; the explicit Read matches `event.attach_regarding` and the ArchTests ledger text, which already said Read+Append). Comment rewritten with the rule, the citation and the symmetry.
- Comments updated to match: `ChildRecordEndpoints.cs` (route comment, `.WithDescription`, the two operation constants) and the `RouteAuthorizationGuardTests.Ledger.cs` entry text.
- Tests: `OperationAccessPolicyCompletenessTests` InlineData (both keys `Read | Append`); `ProjectMatterAssociateAuthTests`: every matter grant is now `Read | Append`, the matter-side 403 case is "readable matter, no Append" (`ReadableMatterWithoutAppend_Is403_...`), new `ReadableMatterWithAppendToButNoAppend_Is403_AndNothingIsWritten`, and the policy-pin test now expects `Read | Append` on both.
- Before (policy reverted to `matter.link_project = AppendTo`): 15 of 75 filtered tests failed, including `ReadableMatterWithAppendToButNoAppend_Is403_...` (answered 204 and wrote), `TheTwoOperations_Cost...` and the completeness InlineData. After: 0 failed.
- Existing shares: `RecordShareLevels.ExternalTeamFilingRights` is `Read | AppendTo` (`RecordShareLevels.cs:92`). An external-team member holding only that share on the matter now gets the 403 `insufficient_rights` at the filter, where before the filter passed and Dataverse refused the `$ref` (-> the handler's 403, unless the pair was already linked). Same outcome for the caller (403, same reason code); only the point of refusal moved earlier, and no write is attempted. A member with the share but whose own role grants Append on `sprk_matter` is allowed, as before.

**K1 — read-back after a refused write is pinned.** Added to `ProjectMatterAssociateContractTests`: `Link_DataverseRefuses_ButPairAlreadyLinked_Returns204` (403 from the write, read-back finds the pair -> 204; requests are exactly POST, GET) and the twin `Link_DataverseRefuses_AndPairNotLinked_Returns403` (read-back finds none -> 403). Before (read-back disabled with `if (false && ...)` at `ChildRecordEndpoints.cs:401`): `Link_DataverseRefuses_ButPairAlreadyLinked_Returns204`, `Link_DataverseRefuses_AndPairNotLinked_Returns403` (expects the GET) and the existing `Link_SecondIdenticalCall_AlreadyLinked_Returns204` fail; restored, all pass.

Results: `dotnet build Sprk.Bff.Api` clean; BFF filter (`ProjectMatterAssociate|OperationAccessPolicy|OperationPolicy|RecordRouteAccess|ChildRecord`) 594 passed, 0 failed; ArchTests filter (`RouteAuthorizationGuard|InvoiceFamily|OperationAccess`) 138 passed, 1 failed (Task 167 r1, `CreateRecordTool.cs`, task 024's); `dotnet format whitespace` clean on the six changed C# files.

## Completion (2026-12-13)

Two opus adversarial passes: client pass no F; server pass F2 (matter verb AppendTo -> Append, per Learn 'Security roles and privileges': N:N needs Append on both tables) fixed in fix round 1, plus K1 read-back tests. One remaining in-tree ArchTests failure (Task 167 r1) is task 024's uncommitted CreateRecordTool.cs, not this task. Publish size measured after commit (see decisions.md). Deferred: #4258 (CreateEventWizard fetch fallback).
