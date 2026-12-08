# Task 030 notes - DocumentUploadWizard on useWizardPageBootstrap (2026-11-30)

Status: implemented, uncommitted in the working tree. UI tests (task 046) skipped, not run.

## Changes
- `src/solutions/DocumentUploadWizard/src/main.tsx`: `Root` component calls `useWizardPageBootstrap("DocumentUploadWizard").theme` and renders the FluentProvider around `App`; `resolveTheme` and the `webLightTheme`/`webDarkTheme` imports removed. Auth sequence in `bootstrap()` untouched.
- `src/solutions/DocumentUploadWizard/index.html`: inline `detectTheme` script removed.
- `src/client/webresources/js/sprk_wizard_commands.js` (+ mirror): `getTheme()` and the `&theme=` segment removed (this removes the `spaarke_theme` key).
- `src/solutions/DocumentUploadWizard/sprk_subgrid_commands.js` (+ mirror): both luminance blocks and both `theme=` segments removed. Standalone launch (`Spaarke_UploadDocumentsStandalone`) now sends no `data` at all (its envelope held only `theme`); the wizard treats a missing envelope as empty params (`resolveUploadLaunchParams`), same as before.

## Deviations / decisions
- Standalone launch: `data` key omitted rather than `data: ""`. Same wizard behaviour (standalone mode = no parent params).
- Auth: the hook calls `resolveRuntimeConfig()` + `initAuth()` again after `bootstrap()` already did. Same clientId, scope and tenant, so `initAuth` coalesces onto the existing provider (`initAuth.ts` coalesceWithoutDiscovery; if the first provider was on a non-tenant authority the existing documented upgrade path applies, which is what happens for a duplicate init anyway). No second MSAL provider, no change of scopes/tenant. One extra Dataverse environment-variable read at load (the hook's `resolveRuntimeConfig`). Hook also builds its services (memoised, lazy) - unused by this page.
- The hook's `isAuthReady` is ignored: `bootstrap()` has already awaited auth before `Root` mounts.

## Other launchers still sending `theme=` to sprk_documentuploadwizard (escalation trigger 2; NOT edited, other tasks' files)
The wizard now ignores the parameter, so they are harmless but are dead theme guesses:
1. `src/client/pcf/SemanticSearchControl/SemanticSearchControl/services/NavigationService.ts:386-400` (openAddDocument; uses `getEffectiveDarkMode()`), also `buildSemanticSearchUrl`-style helpers at :98/:165/:320/:460 for other pages.
2. `src/solutions/LegalWorkspace/src/components/Shell/WorkspaceGrid.tsx:473-490` (luminance guess + `"&theme=" + theme` in the standalone upload launch).
`sprk_secure_child_ribbon.js` sends no `theme=`. `launchParams.ts` untouched (ignores the key).

## Verification
- `npm run build` (vite) in DocumentUploadWizard: pass. dist/index.html 1,556,676 B vs 1,549,877 B before (prior dist of 2026-11-29) = +6.8 kB (hook's adapters/handoff code; also includes other tasks' concurrent UIC edits).
- `npx jest`: 7 suites, 34 tests pass.
- `npx tsc --noEmit`: 33 errors, all pre-existing environment errors (TS2503 JSX namespace, `__SPAARKE_BFF_BASE_URL__` window typing incl. main.tsx:80 which is the unchanged auth line, sanitizeEmailHtml TrustedHTML); none in code this task added. `vite build` passes.
- `dotnet test tests/Spaarke.ArchTests --filter WebResourceMirrorParity`: 28 passed, 0 failed.
- `git grep spaarke_theme -- src`: zero hits.

## Rebuild / deploy list (task 045)
Code page `sprk_documentuploadwizard`; web resources `sprk_wizard_commands`, `sprk_subgrid_commands`. Anything bundling UIC is rebuilt by its own task; this task changed no UIC file.

## Main-session follow-up (2026-11-30)

Two other launchers of the upload wizard still sent a guessed `theme=` the wizard now ignores. Removed:
- `src/client/pcf/SemanticSearchControl/.../services/NavigationService.ts`: the `theme=` parameter and the `getEffectiveDarkMode` import; SemanticSearchControl 1.1.94 → 1.1.95 (manifest x2, footer, `pack.ps1`, `solution.xml`). Deploy list for task 045.
- `src/solutions/LegalWorkspace/src/components/Shell/WorkspaceGrid.tsx`: the body-luminance guess and `theme=`. LegalWorkspace has no `node_modules` in this worktree; built with task 021's LegalWorkspace changes.
