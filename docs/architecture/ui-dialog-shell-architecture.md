# Spaarke UX Management

> **Last Updated**: March 19, 2026
>
> **Purpose**: Documents the Spaarke UX architecture including the three-layer UI model, service abstractions, shell selection, Code Page wrappers, and workspace layout.

> **Last Reviewed**: 2026-04-05
> **Reviewed By**: ai-procedure-refactoring-r2
> **Status**: Verified (accurate)
>
> Verified against `src/client/shared/Spaarke.UI.Components/src/components/` — `WizardShell`, `CreateRecordWizard`, `PlaybookLibraryShell`, `SidePaneShell`, `WorkspaceShell`, and all listed `Create*Wizard` components exist. Service adapters (`createXrmDataService`, `createXrmUploadService`, `createBffUploadService`) verified in `src/client/shared/Spaarke.UI.Components/src/utils/adapters/`. `parseDataParams.ts` verified in `src/utils/`. Code Page wrappers verified in `src/solutions/Create*Wizard/`.

---

## UI Architecture: Three-Layer Model

All Spaarke UI dialogs and wizards follow a three-layer architecture that separates shared components from deployment wrappers and consumers.

```
Layer 1: @spaarke/ui-components (shared library)
├── types/        → IDataService, IUploadService, INavigationService
├── utils/        → resolveCodePageTheme(), parseDataParams(), adapters/
└── components/   → WizardShell, CreateRecordWizard, PlaybookLibraryShell,
                    CreateMatterWizard, CreateProjectWizard, CreateEventWizard,
                    CreateTodoWizard, CreateWorkAssignmentWizard,
                    SummarizeFilesWizard, FindSimilarDialog

Layer 2: Code Page wrappers (~30-50 LOC each)
└── src/solutions/{WizardName}/   → sprk_{wizardname} (web resource)

Layer 3: Consumers
├── Spaarke React surfaces (Console widgets, workspace, code pages, PCFs) → mount the
│   wizard IN-APP inside SprkModal (ADR-050 launch rule, amended 2026-10-07)
├── Entity form command bars (ribbon → sprk_wizard_commands.js → navigateTo) — the ONLY
│   path that uses the Layer 2 wrapper inside a Dataverse dialog (white platform chrome)
└── Power Pages SPA (BFF adapters, direct component import)
```

> **Amended 2026-10-07 (ADR-050, D-26)**: the Layer 2 Code Page wrapper embedded inside a Dataverse `navigateTo`
> dialog is the **ribbon (hostless) path only**. Its title bar and close button are platform chrome — light-only and
> not themeable — so a consumer that already runs Spaarke React opens the wizard in-app instead.

### Why Three Layers?

| Layer | Responsibility | Changes When... |
|-------|---------------|-----------------|
| **Layer 1** (shared library) | All domain logic, UI rendering, service contracts | Business rules change, new fields, new step logic |
| **Layer 2** (Code Page wrapper) | Mount React, resolve theme, create adapters, pass props | Never (boilerplate is stable) |
| **Layer 3** (consumer) | Open the wizard in-app (React hosts) or trigger `navigateTo` (ribbon only) with entity context | New entry points, new button placements |

A bug fix in a wizard component is made once in Layer 1 and automatically available to all consumers without modification.

---

## Service Abstraction (IDataService Pattern)

Shared components accept service interfaces instead of platform-specific APIs. This makes components portable across Dataverse Code Pages, Power Pages SPAs, and test harnesses.

### Why Abstraction?

Direct use of `Xrm.WebApi` or `window.Xrm` in shared components would make them untestable and non-portable. The adapter pattern allows the same component to run in Dataverse (using Xrm adapters), Power Pages (using BFF adapters), and unit tests (using mock adapters) without modification.

### Service Interfaces

| Interface | Purpose |
|-----------|---------|
| `IDataService` | CRUD operations against Dataverse entities |
| `IUploadService` | File upload to SharePoint Embedded via BFF |
| `INavigationService` | Navigate to records, open dialogs, close dialogs |

### Adapter Selection Guide

| Context | Data Adapter | Upload Adapter | Navigation Adapter |
|---------|-------------|----------------|--------------------|
| **Dataverse Code Page** | `createXrmDataService()` | `createXrmUploadService(bffBaseUrl)` | `createXrmNavigationService()` |
| **Power Pages SPA** | none: creates go through `createChildRecordViaBff` (`bffChildWriteAdapter`) | `createBffUploadService(authFetch, bffBaseUrl)` | `createBffNavigationService(navigate)` |
| **Unit Tests** | `createMockDataService()` | `createMockUploadService()` | `createMockNavigationService()` |

---

## Shell Selection Decision Tree

| Need | Use | Why |
|------|-----|-----|
| Multi-step wizard with file upload + entity creation | **CreateRecordWizard** | Standardized 4-step flow (Add Files, Details, Next Steps, follow-on steps) |
| Multi-step wizard with custom step sequence | **WizardShell** directly | Full control over steps (e.g., CreateWorkAssignment has non-standard flow) |
| Playbook browse + execute | **PlaybookLibraryShell** | Tab UI with browse/custom scope tabs, intent mode for pre-selected playbooks |
| Single-step dialog | **Fluent UI Dialog** | No wizard overhead needed |
| Slide-in side panel | **SidePaneShell** | Used by CalendarSidePane, EventDetailSidePane |

---

## WizardShell Design Principles

WizardShell is a domain-free, reusable wizard dialog shell. It owns layout (sidebar stepper + content area + footer), navigation state, and the finish/success flow.

- **Zero domain imports** — all domain content is injected via callbacks
- **Consumer-owned domain state** — WizardShell tracks only navigation state; uploaded files, form values, API results are managed by the consumer's reducer
- **Dynamic steps** — steps can be added/removed at runtime via imperative `IWizardShellHandle` (e.g., a "Next Steps" selection screen injects follow-on steps)
- **`embedded` prop** — when `true`, renders as full-page layout without the Fluent UI `<Dialog>` overlay. Use when hosted inside a Dataverse dialog that provides its own chrome

---

## Code Page Wrappers

Every Code Page wrapper follows the same pattern (~30-50 lines):

1. Resolve theme via `resolveCodePageTheme()` (the stored Spaarke choice only; see `.claude/constraints/theme-consistency.md`)
2. Parse URL parameters via `parseDataParams()` (handles both Xrm `data` envelope and raw query params)
3. Create **Xrm service adapters** (IDataService, IUploadService, INavigationService)
4. Mount shared wizard component with `embedded={true}` (so WizardShell skips its own Dialog overlay)
5. Listen for theme changes via `setupCodePageThemeListener()`

Key constraint: wrappers use React 18 `createRoot` (bundled). The shared component must NOT import any Xrm or PCF-specific types — all platform interaction goes through the service adapters.

---

## How to Add a New Wizard

1. Create the wizard component in `@spaarke/ui-components` — accept `IDataService`, `IUploadService`, `INavigationService` as props; pass `embedded` through to the shell
2. Create a Code Page wrapper in `src/solutions/{Name}/` following the standard pattern
3. Deploy via code-page-deploy skill
4. Wire consumers: Spaarke React hosts open the wizard **in-app** (ADR-050 launch rule); ribbon command handlers in `sprk_wizard_commands.js` use `navigateTo` to the Layer 2 wrapper
5. If steps are dynamic, use `handle.addDynamicStep(config, canonicalOrder)` inside `renderContent`

---

## Dark Mode Theme Persistence

The theme rules themselves (Light/Dark only, the one resolution rule, sync, placement) are stated once in `.claude/constraints/theme-consistency.md`. This section records the design background.

### Decision

The model-driven app shell (header, navigation, form chrome) shows dark mode when the page URL carries the flag `flags=themeOption%3Ddarkmode`. **The flag is undocumented and unsupported by Microsoft**: the shell switch is best effort, and MDA dark mode itself is not a supported platform feature. There is no API to set it on app load, so the Spaarke choice is enforced by navigating the top window to a URL with or without the flag. `applyMdaTheme` in `@spaarke/ui-components` is the one implementation (the ribbon script `sprk_ThemeMenu.js` holds a parity-tested copy), and it acts only when the top window is a model-driven app (`/main.aspx`). The flag is never read to decide a theme.

### Why a Ribbon EnableRule?

There is no app-level `OnLoad` API that fires reliably on every page navigation in UCI. The Theme switch's enable rule (`Spaarke.Theme.isEnabled`) runs on every table view and main form that carries the switch, compares the stored choice with the URL flag, and redirects when they differ. Pages with no Spaarke command bar (dashboards, platform pages) do not enforce it until the user reaches a table, or a code page that syncs the theme (`useTheme` with Dataverse sync applies the choice to the shell).

### Theme Resolution for Code Pages

Code pages do not use the ribbon mechanism. They resolve the theme with `resolveCodePageTheme()` or `useTheme()` from `@spaarke/ui-components`, from the stored choice (`localStorage['spaarke-theme']`) only: `dark` is dark, anything else or nothing is light. The URL flag, the navbar colour and the OS `prefers-color-scheme` are not inputs.

### Adding the Theme switch to a Table

Every table in a Spaarke app's navigation carries the Light/Dark Theme switch on its own home-grid and main-form command bars, never on a sub-grid. There is one definition for all tables (`infrastructure/dataverse/ribbon/ThemeSwitch/`), merged into each table's own ribbon by `Set-ThemeSwitchRibbon.ps1`:

1. Add the table's logical name (lower case, one line) to `theme-switch.tables.json`.
2. Run the script with no switch: a dry run that validates the template, the table list and the command-bar standard, and writes nothing.
3. Run `-Apply` on the owner's go. It records a before-list, exports each table's ribbon fresh, merges the template (a FlyoutAnchor with Light and Dark buttons calling `Spaarke.Theme.setTheme()`, and the `Spaarke.Theme.isEnabled()` enable rule), imports, publishes the touched tables only, and verifies.
4. After the import the app's ribbon cache can still serve the old bar: run Command Checker > Regenerate ribbon metadata in the app (about 15 minutes), then clear the browser cache.
5. Run `-Verify -BeforeList <WorkDir>/before.json`. It fails on a sub-grid switch, two switches on one bar, a missing switch, a leftover `sprk.ThemeMenu.*` node, or any command or control lost since the before-list.

Never hand-write a per-table copy, and never use the retired `ThemeMenuRibbons` solution or `sprk.ThemeMenu.*` nodes. Detail: `infrastructure/dataverse/ribbon/ThemeSwitch/README.md`.

---

## WorkspaceShell Architecture

WorkspaceShell is a **full-page declarative layout container** for workspace dashboards. Unlike WizardShell (imperative dialog container), WorkspaceShell consumes a `WorkspaceConfig` object and renders a responsive multi-row grid of section panels.

### Why Declarative Config (Not Imperative Props)?

Workspace layouts are user-configurable and persisted in Dataverse (`sprk_sectionsjson`). A declarative config object (describing rows, columns, and section IDs) can be serialized/deserialized and edited without code changes. Dialog shells by contrast have ephemeral state (open/close) that doesn't need persistence.

### Key Design

- **Section Registry Pattern**: Sections self-register via `SectionRegistration` objects (id, label, factory function). `buildDynamicWorkspaceConfig()` reconciles the persisted `LayoutJson` with the registry at render time
- **Layout switching**: WorkspaceHeader provides a dropdown to switch between system and user layouts. The `SYSTEM_DEFAULT_LAYOUT_JSON` is used as fallback
- **Row overflow**: handled gracefully — unknown section IDs are warned and skipped; row overflow when more sections exist than column slots is managed by `buildDynamicWorkspaceConfig()`
- **Coexistence**: WorkspaceShell and dialog shells coexist in `@spaarke/ui-components` but serve different UX patterns. Workspace sections may themselves open dialog shells (e.g., "Add" button opens `sprk_createtodowizard`)

---

## Troubleshooting

| Issue | Cause | Solution |
|-------|-------|----------|
| Theme doesn't persist on a table | Table not in the Theme switch list | Add it to `theme-switch.tables.json` and run `Set-ThemeSwitchRibbon.ps1` (dry run, `-Apply`, `-Verify`) |
| Dark mode flickers on load | EnableRule not triggering | Verify EnableRule references `Spaarke.Theme.isEnabled` |
| Code Page opens in wrong theme | Stored choice not set, or the page resolves its own theme | Verify `spaarke-theme` in localStorage; the page must use `resolveCodePageTheme()` or `useTheme()` |
| Wizard buttons missing on entity form | Ribbon solution not deployed | Import ribbon solution and publish `sprk_wizard_commands` |

---

## Related Documentation

- [ADR-006: PCF over Web Resources](../adr/ADR-006-prefer-pcf-over-webresources.md)
- [ADR-012: Shared Component Library](../adr/ADR-012-shared-component-library.md)
- [ADR-021: Fluent UI v9 Design System](../adr/ADR-021-fluent-ui-design-system.md)
- [ADR-026: UI Dialog Shell Standardization](../adr/ADR-026-full-page-custom-page-standard.md)
