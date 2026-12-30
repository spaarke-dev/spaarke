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

## Run 2 (2026-12-13): hideNextSteps + CreateProjectStep fallback (rescoped; the `$ref` writes are task 028)

Executed by an implementer sub-agent in the shared worktree. Per the brief: no merge of origin/master, no commit, TASK-INDEX.md and the POML `<status>` left for the main session. The two `$ref` writes and `getDataverseClientUrl` are untouched.

### Baseline (HEAD aa4d0948b9, before any edit)

- The 43 wizard jest files (14 + 20 + 9): 43 suites passed, 350 tests passed.
- Whole UIC suite: 620 of 625 suites passed, 9,395 tests passed. The 5 failing suites (`recordHeader.integration`, `useDocumentActions`, `VisualizationApiService`, `codePageBootstrap`, `colorScheme`) failed to load because `@spaarke/auth` had no `dist/` in this worktree. Environmental: after `npm install` + `npm run build` in `src/client/shared/Spaarke.Auth` (gitignored output) they pass.

### Files changed (all under `src/client/shared/Spaarke.UI.Components/src/components/`)

- `CreateRecordWizard/types.ts`: `hideNextSteps?: boolean` beside `hideFilesStep`, JSDoc names this project, FR-16, FR-04d.
- `CreateRecordWizard/CreateRecordWizard.tsx`: `nextSteps = config.hideNextSteps ? [] : [nextStepsConfig]`, spread into the three step-list returns (copy of the `filesSteps` pattern); header comment updated. With the step not built, FollowOnGrid never mounts, so no follow-on step can be added and `selectedActions` stays `[]`. Both wrappers gate every follow-on action on `selectedActions` (matter :535/:576/:626, project :631 and siblings), so nothing runs.
- `CreateMatterWizard/CreateMatterWizard.tsx`, `CreateProjectWizard/CreateProjectWizard.tsx`: optional `hideNextSteps` prop, passed into the config and the `useMemo` deps.
- `CreateProjectWizard/CreateProjectStep.tsx`: the `?? ((...args) => fetch(...args))` fallback is replaced by a module-level `NO_AUTHENTICATED_FETCH` (rejects; never called), and `skipIfInitialized` becomes `!authFetch || (old condition)`, so with no host `authenticatedFetch` the pre-fill does not run. `useAiPrefill` itself is unchanged (outside this task's files).
- New `CreateRecordWizard/__tests__/CreateRecordWizard.hideNextSteps.test.tsx` (copy of the hideFilesStep test): generic wizard omitted → Next Steps present / true → absent, Finish from the info step calls `onFinish` with `selectedActions: []` and shows the success screen; the same omitted/true pair for CreateMatterWizard and CreateProjectWizard (real wizard + shell; doubles only for the entity form step and `MatterService` / `ProjectService`), true → Finish on Enter Info creates the record.
- New `CreateProjectWizard/__tests__/CreateProjectStep.noGlobalFetch.test.tsx`: no `authenticatedFetch` + a file → the global fetch is never called; with one → the pre-fill goes through it to `{bff}/api/workspace/projects/pre-fill` and the global fetch is still not called. Second new file (the POML lists one): the brief requires the negative test, and it mirrors `CreateProjectStep.aiDescription.test.tsx` beside it.

### Test results

- Fail-before: with only the two new test files in place, 4 of 8 failed for the expected reasons (Next Steps still rendered with `hideNextSteps`, for the generic, matter and project cases; the global fetch called once with no `authenticatedFetch`). The 4 "omitted"/"seam" cases passed.
- After: the 43 existing wizard files plus the 2 new files: 45 suites, 358 tests passed (350 + 8). With `SummarizeFilesWizard` (wraps CreateProjectStep): 50 suites, 374 tests passed.
- Whole UIC suite after: 627 of 627 suites, 9,477 tests passed.
- `git diff` shows no change under `CreateMatterWizard/__tests__`, `CreateProjectWizard/__tests__` or `CreateRecordWizard/__tests__`; the only test changes are the two new untracked files.

### Greps

- `grep -n "fetch(" CreateProjectStep.tsx`: no matches (exit 1).
- Escalation trigger 2 (other Xrm or `/api/data` use): `grep -rn "getXrm\|Xrm\b\|/api/data\|\bfetch(" CreateMatterWizard CreateProjectWizard CreateRecordWizard` (excluding `__tests__`) finds only the three named sites (`CreateMatterWizard.tsx` :56/:75/:122/:125, `CreateProjectWizard.tsx` :75/:77, both task 028) plus comments. No escalation.

### Build and consumer typechecks (no consumer edited)

- `npm run build` in Spaarke.UI.Components: exit 0 (after building `@spaarke/auth`, see above).
- `src/solutions/LegalWorkspace` `npm run typecheck`: src clean, 44 baselined errors outside src, no new ones.
- `src/solutions/SpaarkeAi` `npm run typecheck`: surface-owned 0; 442 pre-existing shared-lib errors (deferred to Phase B).
- `src/client/shared/Spaarke.AI.Widgets` `tsc --noEmit`: 827 errors, identical before and after (all from `Spaarke.Communication.Components`, which has no `node_modules` in this worktree).
- `src/solutions/CreateMatterWizard`, `src/solutions/CreateProjectWizard`: no typecheck script; vite aliases `@spaarke/ui-components` to UIC `src`, so plain `tsc` cannot resolve it. Checked with a scratch tsconfig that extends the page's and adds the same alias as `paths`: 14 and 11 errors, identical before and after (the HEAD versions of the five changed files swapped in and restored); none in a changed file.
- The swap method was also used for the AI.Widgets, SpaarkeAi and LegalWorkspace comparisons.

### Review gates (Step 9.5)

- code-review: no F-class findings. Notes (K4): `skipIfInitialized` now also carries "no seam" — a `useAiPrefill` `enabled` option would be clearer but is outside this task's files; a host that omits `authenticatedFetch` now gets no pre-fill and no error banner instead of an unauthenticated relative-URL request that failed (intended by FR-16; every Console host passes the seam). Pre-existing lint warnings in passing: `CreateMatterWizard.tsx` config `useMemo` misses `tenantId` in its deps (react-hooks/exhaustive-deps), `CreateProjectWizard.tsx:389` unused eslint-disable directive.
- adr-check: ADR-012 compliant (the step reaches the BFF only through the injected `authenticatedFetch`; no new host coupling); ADR-021 compliant (no JSX or styling change); ADR-002 WP-3 unchanged here (the `$ref` writes are task 028); ADR-028 compliant (no raw token handling; the removed fallback was an unauthenticated global fetch); ADR-038 compliant (tests beside the tests they mirror, doubles at the service / fetch boundary, DOM and call assertions).

### Not run

- The POML `<ui-tests>` (Console Create Matter unchanged, dark mode, high contrast and keyboard) need a Console deploy built with this branch's UIC; not run.

### Deviations

- Not merged origin/master (shared-worktree rule from the brief overrides POML constraint 7 and step 1).
- Two new test files instead of the one the POML lists (see above).
- `npm install` was run in UIC, Spaarke.Auth (plus its build) and the five consumers; no lock file or tracked file changed.

## Review (2026-12-13, one opus pass)

No F findings. Correction to the Run 2 grep claim: the pattern `\bfetch(` did not match `fetch.bind(window)`. Two more global-fetch fallbacks exist: CreateProjectWizard.tsx:664 (`WorkAssignmentService` with `authFetch ?? fetch.bind(window)`) and SummarizeFilesDialog.tsx:212 (`authenticatedFetch ?? fetch`). Neither is reachable with a real host today (all pass authenticatedFetch; with hideNextSteps the assign-counsel action cannot be chosen). Folded into task 028's acceptance criteria. Other notes (K): `NO_AUTHENTICATED_FETCH` exists only to satisfy `useAiPrefill`'s required prop (an `enabled` option would read better); tests do not assert an empty follow-on payload with hideNextSteps (code traced correct).
