# Task 031 notes — OS theme removed from SpeDocumentViewer and the EventCommands dialogs; To Do frame recolour retired

Date: 2026-11-30. Working tree only (nothing committed). Regression rows: C20, C21, C22.

## Changes

| File | Change |
|---|---|
| `src/client/pcf/SpeDocumentViewer/control/SpeDocumentViewerHost.tsx` | Deleted the private theme copy (constants, `ThemePreference`, `getUserThemePreference`, local `getEffectiveDarkMode`, OS media-query listener). Imports `getEffectiveDarkMode` and `setupThemeListener` from `@spaarke/ui-components/dist/utils/themeStorage`; listener effect is `useEffect(() => setupThemeListener(setIsDarkTheme, context), [context])`. |
| `src/client/pcf/SpeDocumentViewer/package.json`, `package-lock.json` | Added devDependency `@spaarke/ui-components` (`file:../../shared/Spaarke.UI.Components`), beside `@spaarke/auth`. Lock change kept to the link only (see below). |
| `ControlManifest.Input.xml`, `SpeDocumentViewer.tsx` (`CONTROL_VERSION`), `solution/solution.xml` | 1.0.30 → 1.0.31 (task 013 had already taken 1.0.30). |
| `control/__tests__/SpeDocumentViewerHost.theme.test.ts` (new) | 8 tests: dark init, light init for light/auto/none with OS dark, OS never queried, theme-change event, cross-tab storage event, listener removal on unmount. |
| `src/solutions/EventCommands/dialogs/sprk_event_{complete,reschedule,reassign}_dialog.html` | `@media (prefers-color-scheme: dark)` replaced by `:root[data-theme="dark"]` (same variables + `color-scheme: dark`); `color-scheme: light` on `:root`; one head script sets `data-theme="dark"` only for stored `spaarke-theme === 'dark'`, in try/catch. Nothing else changed. |
| `src/client/webresources/js/sprk_todo_hide_tabnav.js` + SpaarkeMaster mirror | Removed `isAppDark`, step 3 (scrollbar injection) and step 4 (dialog-frame recolour). Steps 1 and 2 and `collectDocs` unchanged. `ns.VERSION` 1.7.0 → 1.8.0; header Purpose corrected, v1.8.0 changelog line, Theme bullet added. Mirror byte-identical. |

## Deviations and decisions

- **Version is 1.0.31, not 1.0.30** (brief: bump from the current value). `pack.ps1` has no hard-coded version: it reads `solution.xml`, so nothing to edit there. `package.json` `version` (1.0.29) and the lock's root version were already out of step with the manifest before this task; left alone.
- **package-lock.json**: `npm install` also bumped the lock's root version 1.0.28 → 1.0.29. I reverted that and kept only what the new dependency needs: the root `@spaarke/ui-components` entry, the `node_modules/@spaarke/ui-components` link, the `../../shared/Spaarke.UI.Components` entry flipping `extraneous` → `dev`, and `esbuild ^0.28.2` recorded from the linked package's own devDependencies.
- **Test stubs Fluent.** The installed `node_modules` of this PCF has no `scheduler` (the lock has no entry for it), so the real `@fluentui/react-components` cannot load under Jest here. The test stubs Fluent (only `FluentProvider` receiving the chosen theme matters) and loads the shared `themeStorage` for real from its TypeScript source (the built `dist/` file is ESM and this Jest config does not transform it). Not fixed here: it is a dependency-tree gap in the PCF, outside this task.
- Solution packaging copies (`solution/Controls/.../bundle.js` and `ControlManifest.xml`, and the SpaarkeMaster mirror of the control) were NOT refreshed: that is the PCF-DEPLOYMENT-GUIDE Step 5 copy at deploy time (task 045).
- EventCommands dialogs keep their hex CSS variables (assumption 5, minimal fix); NFR-06 tokens apply to Fluent surfaces. Record for task 050's baseline.

## Verification

- `npm run build:prod` (SpeDocumentViewer): succeeded before and after. Bundle `out/controls/control/bundle.js`: **446,285 B before, 445,534 B after (-751 B)**; far under the +100 KB and 5 MB triggers. Fresh bundle contains no `prefers-color-scheme`.
- `npx jest` (SpeDocumentViewer): 3 suites, 45 tests pass (37 existing + 8 new). New test against the old host: 3 of 8 fail (stored `auto`, none, and the OS-query check); against the new host: 8 pass.
- EventCommands dialogs, head script run in jsdom for stored dark / light / auto / none / throwing `localStorage`: `data-theme="dark"` only for dark, absent otherwise, in all three files; no `prefers-color-scheme` left in any of them.
- `dotnet test tests/Spaarke.ArchTests --filter WebResourceMirrorParity`: 28 passed, 0 failed.
- `node --check` on the To Do script: OK. Greps on the script: no `isAppDark`, `matchMedia`, `prefers-color-scheme`, injected `<style>` or `setProperty`.
- UI tests (`<ui-tests>`): skipped, owned by task 046.

## Executable `prefers-color-scheme` grep (step 5)

Command: `git grep -n "prefers-color-scheme" -- src` excluding office-addins, node_modules, dist, `__tests__`, test/setup files.

Executable (not comment, not generated):
1. `src/dataverse/solutions/SpaarkeMaster/WebResources/sprk_sidepanespike.html:30` — expected remainder (mirror-only spike page, no source). Defer issue NOT yet filed (see below).
2. **`src/accelerators/core/engines/review_visuals.py:128` — NOT in the FR-15 inventory. Escalation trigger fired.** A Python-generated standalone HTML report stylesheet (`@media (prefers-color-scheme:dark)`) in the legal AI accelerator; shared by `library_grid.py`. Not an MDA surface, so it may be an owner "out of scope" call, but the trigger says to stop and list it. Not edited.

Generated artifacts (not source; refreshed by rebuild/deploy): `solution/Controls/.../SpeDocumentViewer/bundle.js` and `SpaarkeMaster/Controls/sprk_Spaarke.SpeDocumentViewer/bundle.js` (old host; rebuilt bundle is clean), `UpdateRelatedButton` bundle, `EventFormController` bundle, `RegardingLink` bundle, and SpaarkeMaster code-page bundles `sprk_analysisbuilder`, `sprk_documentrelationshipviewer`, `sprk_documentuploadwizard` (stale comment only), `sprk_spaarkeai`. Several of these hold vendor-library matches; confirm with a rebuilt-bundle grep in task 050/045.

Comment-only mentions (left for task 050's guard): DocumentRelationshipViewer/index.tsx:53, PlaybookBuilder/index.tsx:21 and SemanticSearch/index.tsx:22 (these two still say "3. System preference (prefers-color-scheme)" — stale doc comments worth correcting), the PCF ThemeService/ThemeProvider/ScopeConfigEditor comments, shared `themeStorage.ts`, `useTheme.ts`, `xrmContext.ts`, `hostTheme.ts`, `SpaarkeAi/src/App.tsx:275`.

## Deploy list for task 045

SpeDocumentViewer PCF v1.0.31 (`/pcf-deploy`, then the Step 5 copy into `solution/Controls`), the three EventCommands dialog web resources, `sprk_todo_hide_tabnav` v1.8.0. Owner go required for each live action.

## Main-session review (2026-11-30)

- Diff reviewed: host, the three dialogs and the To Do script match the notes above.
- `sprk_sidepanespike.html`: filed as DI-003 / #3401 (out of scope: mirror only, no source).
- `src/accelerators/core/engines/review_visuals.py:128`: **out of FR-15 scope.** It styles a standalone HTML report that a Python engine writes; it is not an MDA surface, runs outside the browser session and cannot read the stored Spaarke choice. Not changed; task 050's guard should exclude `src/accelerators/`.
- Coordination: the smart-todo-r3 coordination required before the PR. `gh pr list --state open` (31 PRs) showed none touching `sprk_todo_hide_tabnav.js` or SpeDocumentViewer, so no escalation fired.
