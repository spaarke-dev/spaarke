# Reuse scan — spaarke-mda-darkmode-theme-r3

> **Run**: 2026-11-29, design-to-spec Step 3. One `code-mapper` agent (model sonnet, effort low, about 56k tokens), read-only. It excluded `projects/`, `.claude/worktrees/`, `node_modules` and build output, and read `.claude/patterns/CAPABILITY-INDEX.md` first.
> **Judged by**: the main session. The agent only found facts.

## Per capability

### 1. `WizardStepHeader` (block-level wizard step title and subtitle)
- **Searched**: `WizardStepHeader`, `StepHeader`, and `stepTitle|step-title|subtitle` across `components/Wizard` (excluding tests).
- **Candidates**:
  - `UIC/components/Wizard/WizardShell.tsx`: it has no step-header element.
  - `scripts/Provision-Customer.ps1:248` `Write-StepHeader`: a PowerShell console helper. The name collides; it does nothing similar.
- **Verdict**: **none found**, so this is a new component in `UIC/components/Wizard/`. Today the 24 step files each copy a `stepTitle`/`stepSubtitle` style pair by hand (evidence A §7). This component replaces those copies.

### 2. Theme sync with Dataverse (`sprk_userpreference`)
- **Searched**: `useThemeDataverseSync`, `sprk_userpreference`, `syncThemeFromDataverse|persistThemeToDataverse`, `getUserPreference`, and `export const use*Theme*`.
- **Candidates**:
  - `UIC/utils/themeStorage.ts:510` `syncThemeFromDataverse`, `:544` `persistThemeToDataverse`: the functions exist but are not a hook.
  - `UIC/hooks/useTheme.ts:38` `useTheme`: a hook that has no sync.
  - `src/client/external-spa/src/widgets/useAmbientTheme.ts:14`: a listener-only hook (external SPA, no Dataverse).
  - The Office add-in `useTheme`/`useOfficeTheme`: excluded by rule.
- **Verdict**: **2 viable extend targets, so this is an owner question (spec Unresolved Questions, design-to-spec Step 5).**
  - (a) Extend `useTheme` with optional `{ webApi, userId }`, so sync runs wherever the toggle hook runs. No new hook.
  - (b) A thin `useThemeDataverseSync` hook over the two existing functions.
  - Main-session recommendation: **(a)**. It adds no new surface. The Console and LegalWorkspace already use `useTheme` or `resolveCodePageTheme`.
  - **Owner decision (2026-11-29): (a), extend `useTheme`.** No `useThemeDataverseSync` hook.

### 3. `usePcfTheme(context)` (PCF theme state with listener and cleanup)
- **Searched**: `usePcfTheme`, `useThemeListener`, `ThemeService.ts`/`ThemeProvider.ts`, `setupThemeListener`, `resolveThemeWithUserPreference`, and CAPABILITY-INDEX row 26.
- **Candidates**:
  - `UIC/utils/themeStorage.ts:263` `resolveThemeWithUserPreference` and `:383` `setupThemeListener`: the shared primitives.
  - Per-PCF wrappers: `RelatedDocumentCount/.../services/ThemeService.ts`, `SemanticSearchControl/.../services/ThemeService.ts`, `VisualHost/control/providers/ThemeProvider.ts`. These are local copies of the same composition.
  - Inline: `ScopeConfigEditor/.../ScopeEditorShell.tsx:65`, `MatterHeaderHost.tsx:79-99`.
- **Verdict**: **extend `themeStorage`.** Add one hook in `pcf-safe` composed of the two shared primitives, adopted by the 8 PCFs that have no listener. The per-PCF wrappers may migrate to it later but are not required to; they work today.

### 4. Single ribbon definition for the Theme switch, with a dry-run / `-Apply` / `-Verify` script
- **Searched**: `*Ribbon*.ps1`, `sprk_ThemeMenu*`, and `-Apply|-Verify|DryRun|WhatIf` under `infrastructure/dataverse/ribbon`.
- **Candidates**:
  - `infrastructure/dataverse/ribbon/CreatePrivilegeRibbons/Set-CreatePrivilegeRibbon.ps1`: dry-run, Apply and Verify, driven by JSON.
  - `infrastructure/dataverse/ribbon/AccessRibbons/Set-AccessRibbon.ps1` and `Merge-AccessRibbon.ps1`: merge from what is live, with fixtures.
  - `NativeCreateRibbons/Merge-NativeCreateRibbon.ps1`, `SecureChildRibbons/Merge-SecureChildRibbon.ps1`.
  - `scripts/Export-ThemeRibbon.ps1`, `infrastructure/dataverse/ribbon/Test-RibbonExportCurrent.ps1`, `scripts/Check-AllRibbons.ps1`.
  - `infrastructure/dataverse/ribbon/sprk_ThemeMenuRibbon.xml`: the r1 template, at a non-rendering location.
- **Verdict**: **copy the `Set-CreatePrivilegeRibbon.ps1` shape** (dry-run, `-Apply`, `-Verify`). Use the AccessRibbons merge-from-live approach for removing the 11 per-entity copies, because entity ribbons hold other actions. Reuse `Export-ThemeRibbon.ps1` and `Test-RibbonExportCurrent.ps1`; add no new tooling families.

### 5. Form-level in-app wizard host that ribbon scripts can call
- **Searched**: `InAppWizardHost`, `registerInAppWizardHost`, `wizardLaunchers`, `window.*` assignments, and the `navigateTo` fallback.
- **Candidates**:
  - `UIC/components/Wizard/InAppWizardHost.tsx:177`: opens wizards in `SprkModal`; tested.
  - `UIC/components/WorkspaceShell/wizardLaunchers.ts`: `registerInAppWizardHost` / `navigateToWebResourceSurfaceAsync`, the routing seam with the `navigateTo` fallback.
  - `Spaarke.AI.Widgets/.../CreateProjectWizardWidget.tsx:143`: an existing consumer of the seam.
  - Nothing publishes a function on `window` for ribbon scripts. The only one found is the Word add-in's `window.openSpaarke`, which is unrelated.
- **Verdict**: **extend `InAppWizardHost` and `wizardLaunchers`.** Mount the same host in a PCF on main forms. The one new piece is the hand-off from the ribbon script into the seam, which spike A designs. No second host or launcher.

### 6. `ThemeToggle` in full-page code page headers
- **Searched**: `ThemeToggle` usages, `PageHeader`, `DataGridPageShell`, `DisplaySizeMenu`, `AppHeader`.
- **Candidates**:
  - `UIC/components/ThemeToggle/ThemeToggle.tsx`: the shared component.
  - `LegalWorkspace/src/components/Shell/PageHeader.tsx` and `external-spa/src/components/AppHeader.tsx`: these consumers render it.
  - `UIC/components/DataGrid/DataGridPageShell.tsx:60`: the full-page grid shell. It resolves the theme but has no toggle.
  - `UIC/components/DisplaySizeMenu/DisplaySizeMenu.tsx`: the sibling header control.
  - The Console `src/solutions/SpaarkeAi/src/App.tsx` mentions it only in a comment (`:81`), and the main session confirmed it does not render it.
- **Verdict**: **reuse `ThemeToggle`. Put it in `DataGridPageShell`** (full-page only) and the Console header. Other full pages place it per page. No new component.

### 7. URL-flag routine (`flags=themeOption%3Ddarkmode`)
- **Searched**: `themeOption%3Ddarkmode`, `applyMdaTheme`, `ThemeEnforcer`, `setTheme`.
- **Candidates**:
  - `UIC/utils/themeStorage.ts:285` `applyMdaTheme`: shared.
  - `src/client/pcf/ThemeEnforcer/index.ts:15-73`: a duplicate.
  - `src/client/webresources/js/sprk_ThemeMenu.js`: the ribbon side.
- **Verdict**: **extend `applyMdaTheme`** as the one implementation. The web resource keeps a parity-tested copy, because it is plain JS that cannot import. Retire ThemeEnforcer if it turns out to be redundant.

### 8. Setting CSS `color-scheme` from the resolved theme
- **Searched**: `colorScheme`, `color-scheme`, `data-theme`.
- **Candidates**:
  - `SpeDocumentViewer.tsx:359`: a `data-theme` attribute local to one PCF.
  - `external-spa/public/auth-callback.html:11`: static CSS.
- **Verdict**: **none found** that sets it from the resolved theme. Add it to the shared resolution path: the theme hook, `useWizardPageBootstrap`, `DataGridPageShell` and `usePcfTheme`. It is a behaviour, not a new exported surface.

### 9. Source-scan guards for banned client patterns
- **Searched**: `source-scan|sourceScan|ratchet|baseline` across `scripts/quality`, tests, ESLint configs and workflows.
- **Candidates**:
  - `UIC/src/__tests__/wizardLookupPatternGuard.test.ts`: a Jest source-scan guard on wizard code.
  - `UIC/src/utils/__tests__/pcfBundleReactRuntime.guard.test.ts`.
  - `scripts/quality/client-lint/client-lint.mjs` and `.github/workflows/client-lint.yml`.
  - `scripts/quality/*.baseline.txt`: ratchet baselines.
  - `tests/Spaarke.ArchTests/*Guard*`: C#, project-folder scans.
- **Verdict**: **extend the Jest source-scan guard pattern** (`wizardLookupPatternGuard.test.ts`) for UIC-scoped rules, and `client-lint` for cross-package rules, with a baseline file for existing violations. No new guard framework.

## Plan-level duplication check
- The design adds no new package, service, endpoint or Dataverse column.
- It does add two shared items: one component (`WizardStepHeader`) and one PCF hook (`usePcfTheme`). Theme sync extends `useTheme` (owner, 2026-11-29).
- Everything else extends an existing seam: `applyMdaTheme`, `InAppWizardHost`/`wizardLaunchers`, `ThemeToggle`, `DataGridPageShell`, the ribbon script family and the guard tests.
- The phase 6 host is the item most likely to sprawl. The spec restricts it to mounting the existing `InAppWizardHost` (FR-19).

## Not covered by the scan
- Several files were not read in full: `sprk_ThemeMenu.js`, `client-lint.mjs`, the ESLint configs, `wizardLaunchers.ts` and `ThemeToggle.tsx`. The main session read `wizardLaunchers.ts:95-120` and `useTheme.ts:36-52`.
- Grep result caps may have hidden further hits.
- `tests/` was not searched beyond the ArchTests.
