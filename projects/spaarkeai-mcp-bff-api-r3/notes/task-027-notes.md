# Task 027 notes: wizard seam fixes + hideNextSteps (FR-16)

## 2026-12-13: blocked at the gate (no code changed)

The owner decided that the project-to-matter `$ref` write becomes a BFF call (ADR-002 path C; notes/decisions.md row "ADR-002 WP-3"). The POML and the brief both say to STOP if no existing BFF route writes that association. None does.

### Client sites (both write the same N:N, `sprk_Project_Matter_nn`)

- `CreateProjectWizard.tsx:73-91` `associateProjectWithMatter`: global `fetch` to `window.location.origin/api/data/v9.0/sprk_projects({id})/sprk_Project_Matter_nn/$ref`. Called at :725. A failure throws and surfaces as the existing "Association with ... could not be created" warning.
- `CreateMatterWizard.tsx:103-160` `associateToRecord`, `sprk_project` branch (:116-140): global `fetch` to the same `$ref`, with `@odata.id` built from `getDataverseClientUrl()` (:72-80, `getXrm('clientUrl')`). The `account` branch already goes through `dataService`.
- `CreateProjectStep.tsx:313`: global `fetch` fallback when `authFetch` is absent. This is not a Dataverse write and is not blocked by the decision.

### BFF routes checked (none write an N:N association)

- `POST /api/v1/child-records/{table}` (`ChildRecordEndpoints.cs:265`): the create body takes single-valued lookup binds (`{nav}@odata.bind` strings). A collection-valued N:N bind is not a supported or tested shape, and it would change the outcome: today the record is created even when the link fails.
- `PATCH /api/v1/child-records/{table}/{id}` (`:287`): for `sprk_project` it accepts the regarding pair only (filing). `Services/Dataverse/ProjectMatterFiling.cs:31` states the N:N "is never read or written here".
- Other routes that match "associat" (`CommunicationEndpoints` suggest-associations, `ExternalWorkforceLinkEndpoints` workforce/link, OBO, documents, `/api/dataverse/*` metadata, grid config and saved-query routes) are unrelated.
- Server-side capability exists without a route: `IGenericEntityService.AssociateAsync` (`src/server/shared/Spaarke.Dataverse/IGenericEntityService.cs:259`), used for example by `FlaggedUserPlacementJob.cs:417`.

### What unblocks it (main session decides)

A new BFF route that writes `sprk_Project_Matter_nn` as the caller (Append on the project, AppendTo on the matter), for example under `/api/v1/child-records/sprk_project/{projectId}/matters/{matterId}`. It needs a §10 placement decision and a §11 justification (existing: none found above; extension: the child-records PATCH is filing-only by contract; cost of doing nothing: FR-16 and the task 029 widget cannot link a project to a matter outside Dataverse). After that route lands, task 027 can proceed. The hideNextSteps prop and the `CreateProjectStep` fallback do not depend on the route and could be split out if the owner wants them earlier.
