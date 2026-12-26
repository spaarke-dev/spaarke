# Task 041 notes: Console IP section with a type filter (FR-25)

> Branch `ip-r1/task-041`, worktree `C:\wt\ip041`. Rigor FULL, sonnet @ high, directional steps. Dev (`spaarkedev1`) was **not** touched: no live Dataverse write, no deploy (wave rule; deploy is task 048).

## What was built

| File | Change |
|---|---|
| `src/solutions/LegalWorkspace/src/sections/ip.registration.ts` | **New.** Section `ip` ("IP", `data`, 480px, clamped). Copies `matters.registration.ts`: Pattern D shim over `DataverseEntityViewWidget`, per-instance `configIdOverride` / `pageSize` / `availableViews` honoured. `onCreateNew` (the grid's New) calls `navigateToWebResourceSurfaceAsync` for `sprk_createiprightwizard` with `bffBaseUrl=...` and the title "Create New IP Right", the way `WorkspaceGrid.openCreateWizard` opens the matter wizard. |
| `src/solutions/LegalWorkspace/src/sectionRegistry.ts`, `sections/index.ts` | Register `ipRegistration`; barrel export. |
| `src/client/shared/Spaarke.UI.Components/.../WorkspaceShell/sectionMetadataCatalog.ts` | Entry `ip` (`entityName: 'sprk_ipright'`, `widthPreference: 'full'`). Required: the registry's drift guard and the layout wizard's picker read this catalog. |
| `scripts/seed-data/reference/sprk_gridconfiguration.json` | New row `IP Rights (Workspace)`, id `00000000-0000-4000-8000-000000005020` (fixed-id convention of 5001-5003 and 5010), entity `sprk_ipright`. |
| `scripts/seed-data/reference/Export-ReferenceData.ps1` | Id added to the `sprk_gridconfiguration` `Ids` list (17 to 18), so a re-export keeps the row. |
| `Sprk.Provisioning.ControlPlane.Tests/.../DataverseWebApiReferenceDataSeederTests.cs`, `...Core/.../ReferenceDataSet.cs` | The pinned id list and the "17 unchanged" assertion move to 18; one comment. The seed is embedded in the L2 worker, so every customer stamp now receives the row. |
| Tests | `DailyBriefing.Components/test/ipSectionRegistration.test.tsx` (new, 12 tests), `legalWorkspaceSectionRegistry.test.ts` (stub + 1 test), mocks/`tsconfig.test.json`/`jest.config.cjs` (stand-ins for the new imports); `UI.Components/.../DataGrid/__tests__/DataGrid.ipSection.test.tsx` (new, 6 tests). |

## Grid configuration (the row)

Inline FetchXML on `sprk_ipright` (no saved view: the saved views arrive with task 040, and an inline source needs no dev-generated id), active rows, ordered by `modifiedon` descending. Columns: reference number, name, IP type (badge), office, filing type, stage, lifecycle (badge), filing date, last activity. `filterChips: allowlist [sprk_iptype]`: the framework surfaces it as the **Filter by** item of the Type column header menu, with one checkbox per option of the global choice (Patent, Utility model, Design, Trademark, SPC). Command bar: New, Refresh, Export; no delete, no edit columns, no edit filters; `selectionMode: none`; row click opens the entity's default form (`rowOpen: formDialog`).

## Acceptance criteria

| Criterion | Result |
|---|---|
| IP section registered and renders the IP grid in the Console | Met in code and tests (registry test: `ip` once; section test: renders the widget over the IP config id; the Console bundle contains `sprk_createiprightwizard`). Rendering against live data needs the dev row and the deploy: **recorded for task 048** (UI tests below). |
| Filtering by Trademark shows only trademark rights | Met: `DataGrid.ipSection.test.tsx` drives the real header filter on the real seeded row; the request carries `sprk_iptype eq 659490003` and only trademark rows are shown. |
| New calls openCreateWizard with `sprk_createiprightwizard` | Met: `ipSectionRegistration.test.tsx` ("New opens the IP create wizard code page"). |
| Negative: no hard-coded colour, no `Xrm.WebApi` write, build and tests pass | Met: static scan (no colour, no Xrm / WebApi / create / update / delete / fetch in the shim), runtime check with a spy Xrm (never called by mount or New). Console and LegalWorkspace builds pass, tests pass (counts in the report). |
| uac-r2 3c: nothing counts a record the reader cannot access | Met: reads go through the caller's own `Xrm.WebApi` (`XrmDataverseClient`), so Dataverse access decides the rows; the grid's only count is `Rows: N` over the rows it received. Test: an outsider's list equals the insider's minus the walled rights, `Rows: N` follows (6 vs 8, and 2 under Trademark), no "more / hidden / restricted" text, and no query sent carries an aggregate, group or total request. Static test: the seeded FetchXML has no aggregate / group / top / count clause. |

## Decisions

1. **Fixed row id, not a dev-generated one.** The POML asks for the row in dev, then exported. The wave rules forbid a live write, and a fixed id lets task 048 create the dev row with exactly the id the code names (the Apply scripts for the worklist and reconciliation rows do the same). A non-dev-shaped id also keeps `ReferenceRowIdLiteralGuardTests` quiet; the row is a seed key regardless.
2. **No Direct widget registration (`ip-list` in `register-workspace-widgets.ts`).** Optional in the guide (Step 6), not in the POML's file list, and it brings the assistant-contract and registration-contract tests of `@spaarke/ai-widgets`. The section passes `widgetType: "ip-list"` only as a label. Add the registration when an Assistant surface needs to mount the IP grid on its own.
3. **Type filter = column-header filter.** `DataGrid` deliberately mounts no chip strip (comment in `DataGrid.tsx`), so "filter by type" is the Type column's *Filter by* checkbox list. That is the framework's standard; no new UI.
4. **Section id `ip`, label "IP".** The POML names the file `ip.registration.ts`; FR-25 says "one IP section".

## Dev row: needs the owner's OK, recorded for task 048

POST `sprk_gridconfigurations` with the seed row's values verbatim (`sprk_gridconfigurationid` 00000000-0000-4000-8000-000000005020, `sprk_name` `IP Rights (Workspace)`, `sprk_entitylogicalname` `sprk_ipright`, `sprk_configjson` from `scripts/seed-data/reference/sprk_gridconfiguration.json`, `sprk_isdefault` false, `sprk_sortorder` 100); if the row exists, PATCH `sprk_configjson`. Then `Export-ReferenceData.ps1` should reproduce the seed row (check the diff is empty). Needs: the `sprk_ipright` table in dev (task 012, done) and nothing from task 040.

## UI tests (POML) for task 048

IP section renders (add the section to a layout; grid lists rights; type filter offers the five types; no console errors); New opens the wizard (needs task 042 deployed); dark mode (the section sets no colour, so only the framework's tokens apply). Not run: they need the deployed Console and the dev row.

## Verification

See the report. Pre-existing and unrelated: 5 `DailyBriefing.Components` suites fail to compile in a fresh worktree because `Spaarke.UI.Components/dist` is not built (`TS2307 @spaarke/ui-components/types/LookupTypes`); the `dotnet` restore needs `-p:NuGetAudit=false` (advisory warnings as errors); `eslint` is not installed in `LegalWorkspace`, so the lint step is the type-check gate only.

## Known limits (K-class) and deferred items

- K: the grid is not refreshed when the wizard closes (the command bar's Refresh does it); `onCreateNew` is fire-and-forget, as the analysis hub's. Not a defect on a real path.
- K: the layout wizard lists "IP" for every customer once released, including stamps without the IP tables (the seeded row is harmless there; the grid shows its load-failure text). The release gate is the owner's call (task 046/048 order).

Deferred (not filed; the main session decides):

| Title | Failure scenario | Owner |
|---|---|---|
| Open `sprk_createiprightwizard` in-app | The name is not in `IN_APP_WIZARD_NAMES` (`wizardLaunchers.ts`) and the Console's `InAppWizardHost` has no renderer for it, so New opens the white-header `navigateTo` dialog instead of the in-app `SprkModal` (ADR-050 launch rule (a)). Works, but is off-standard for the Console. | Task 042 (it owns the wizard code page and its renderer) |
| Refresh the IP grid after the wizard closes | A created right does not appear until the user presses Refresh. | Task 042 / 048 (needs a refresh seam on the entity-view widget; shared with the analysis hub and matters) |

rework: none task 041
