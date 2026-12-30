# Frontend UI Constraints

> **Domain**: PCF Controls & React Code Pages
> **Source ADRs**: ADR-006, ADR-011, ADR-012, ADR-021, ADR-022
> **Last Updated**: 2026-02-23
> **Last Reviewed**: 2026-04-05
> **Reviewed By**: ai-procedure-refactoring-r2
> **Status**: Verified

---

## When to Load This File

Load when:
- Creating new PCF controls or React Code Pages
- Building model-driven app UI (forms, dialogs, standalone pages)
- Working with shared component library
- Reviewing PCF/frontend code

---

## First Decision: PCF or React Code Page?

| Situation | Use |
|-----------|-----|
| Field bound to Dataverse form (bound property, `updateView()` lifecycle) | **PCF** |
| Opened as a standalone dialog via `navigateTo` | **React Code Page** |
| Dataset embedded on a form (subgrid replacement) | **Dataset PCF** |
| Standalone list/browse page opened as dialog | **React Code Page** |
| Multi-step wizard dialog (Create Matter, etc.) | **React Code Page** |
| Side panel / filter panel inside a custom page | **React Code Page** |

---

## MUST Rules

### Architecture (ADR-006)

- ✅ **MUST** use PCF for field-bound form controls
- ✅ **MUST** use React Code Page for standalone dialogs and custom pages
- ✅ **MUST** place PCF controls in `src/client/pcf/`
- ✅ **MUST** place new React Code Pages in `src/solutions/{Page}/` (root CLAUDE.md §13); `src/client/code-pages/` holds four older pages
- ✅ **MUST** keep ribbon/command bar scripts minimal (invocation only)

### PCF Controls (ADR-022)

- ✅ **MUST** use React 16 APIs (`ReactDOM.render` or ReactControl pattern)
- ✅ **MUST** declare platform libraries in `ControlManifest.Input.xml`
- ✅ **MUST** use `devDependencies` for React in PCF projects (not `dependencies`)
- ✅ **MUST** include `featureconfig.json` with `pcfReactPlatformLibraries: "on"`

### React Code Pages (ADR-006, ADR-021)

- ✅ **MUST** use the `createRoot()` entry point
- ✅ **MUST** bundle React (19 — see `.claude/constraints/react-versioning.md`) + Fluent v9 in Code Page output
- ✅ **MUST** read parameters from `URLSearchParams` (passed via `navigateTo` `data` field)
- ✅ **MUST** open via `Xrm.Navigation.navigateTo({ pageType: "webresource", ... })`

### Code Page Build & Deployment

- ✅ **MUST** run `npm run build` AND `build-webresource.ps1` before deployment
- ✅ **MUST** deploy the inlined HTML from `out/sprk_{name}.html` (NOT index.html or bundle.js separately)
- ✅ **MUST** use `build-webresource.ps1` to produce a single self-contained HTML file
- ❌ **MUST NOT** deploy `index.html` + `bundle.js` as separate web resources
- ❌ **MUST NOT** skip the `build-webresource.ps1` inline step

### Dataset PCF (ADR-011)

- ✅ **MUST** use the **DataGrid framework** for list-based record/document UX:
  `<DataGrid configId=… />` from `@spaarke/ui-components` + a `sprk_gridconfiguration` Dataverse record.
  See [`docs/architecture/SPAARKE-DATAGRID-FRAMEWORK-ARCHITECTURE.md`](../../docs/architecture/SPAARKE-DATAGRID-FRAMEWORK-ARCHITECTURE.md)
  and the maker recipe in [`docs/guides/DATAGRID-FRAMEWORK-CONFIGURATION-GUIDE.md`](../../docs/guides/DATAGRID-FRAMEWORK-CONFIGURATION-GUIDE.md).

  > 🔴 **Corrected 2026-09-01** (`unified-access-control-r2`). This read: *"**MUST**
  > implement/extend src/client/pcf/UniversalDatasetGrid/"* — **a directory that does not exist.**
  > `UniversalDatasetGrid` was deleted when the DataGrid framework superseded it. A binding **MUST**
  > commanding a dead path is worse than a missing rule: an agent either invents the folder or stalls,
  > and either way the DataGrid framework gets bypassed. This is
  > [`FAILURE-MODES.md` AP-1](../FAILURE-MODES.md#ap-1-skill-prescribes-x-but-x-is-wrong) in a constraints
  > file. Six `.claude/patterns/` files carried the same dead path as their primary exemplar and are
  > corrected alongside this.
- ⚠️ **Coverage is an OBSERVATION, never a gate.** The former *"MUST achieve 80%+ test coverage on PCF
  controls"* contradicted [ADR-038](../../docs/adr/ADR-038-testing-strategy.md), which makes coverage
  non-gating and **binds directives not to reintroduce coverage-% targets** (binding ≥6 months from
  2026-06-26). Chasing a percentage on a PCF is what produces the B10 coverage-filler tests ADR-038 §7
  bans. Test the behaviour that would break; do not test to a number.

### Shared Components (ADR-012)

- ✅ **MUST** use Fluent UI v9 components exclusively
- ✅ **MUST** import shared components via `@spaarke/ui-components`
- ✅ **MUST** use semantic tokens for theming (no hard-coded colors)
- ✅ **MUST** support dark mode and high-contrast
- ✅ **MUST** export TypeScript types alongside components
- ✅ **MUST** ship tests for the behaviour a consumer of each shared component would notice (`tests/CLAUDE.md` for .NET; RTL inside a `FluentProvider` for components). Coverage is observed, never targeted (ADR-038 — the former "90%+ coverage" MUST here was removed 2026-10-07 for the same reason as the PCF 80% target above)

### Shared Library Build Chain (CRITICAL)

PCF controls and Code Pages consume the shared libraries differently:

| Consumer | Resolution | Source |
|----------|-----------|--------|
| **Code Pages** (Vite) | aliases set by `createCodePageViteConfig` (`src/solutions/vite.wizard.shared.ts`); a page with `sharedLibsFromSource: false` uses the built package instead | TypeScript **source** (`src/`) by default |
| **PCF Controls** (webpack) | `package.json` `main` field | Compiled **dist/** (`dist/index.js`) |

**This means:**

- ✅ **MUST** rebuild shared lib `dist/` before building any PCF control if shared lib source changed
- ✅ **MUST** rebuild in dependency order: `Spaarke.Auth` → `Spaarke.UI.Components` → PCF control
- ✅ **MUST** rebuild `@spaarke/auth` dist if auth code changed (PCF uses compiled dist)
- ❌ **MUST NOT** assume a PCF build picks up shared lib source changes — it reads `dist/` only
- ❌ **MUST NOT** skip the shared lib rebuild when deploying PCF controls after shared lib changes

**Build commands:**
```bash
# 1. Rebuild @spaarke/auth (if auth code changed)
cd src/client/shared/Spaarke.Auth && rm -rf dist/ && npm run build

# 2. Rebuild @spaarke/ui-components (if UI component code changed)
cd src/client/shared/Spaarke.UI.Components && rm -rf dist/ && npm run build

# 3. Then build the PCF control
cd src/client/pcf/SemanticSearchControl && npm run build
```

Code Pages do NOT need this — Vite reads source directly via alias. But Code Pages DO need `npm install` if the shared lib added new dependencies.

**Automated guard for `@spaarke/ui-components` (added 2026-07-07)**: the 9 PCFs that import deep `dist/*` subpaths run `src/client/shared/Spaarke.UI.Components/scripts/ensure-dist-fresh.js` as a `prebuild`/`prebuild:prod` npm script — it rebuilds the shared lib automatically when `dist/` is older than `src/`, and no-ops when fresh. This does NOT cover `@spaarke/auth` — the manual rebuild commands above are still required for auth changes. See `.claude/skills/pcf-deploy/SKILL.md` § Shared Library Dependency for the incident this closes.

---

## MUST NOT Rules

### Architecture (ADR-006)

- ❌ **MUST NOT** create legacy JavaScript webresources (no-framework JS, jQuery, ad hoc scripts)
- ❌ **MUST NOT** add business logic to ribbon scripts
- ❌ **MUST NOT** make remote calls from ribbon scripts
- ❌ **MUST NOT** wrap a standalone dialog in custom page + PCF when a Code Page is simpler

### PCF Controls (ADR-022)

- ❌ **MUST NOT** use React 18 APIs in PCF controls (`createRoot`, concurrent features)
- ❌ **MUST NOT** import from `react-dom/client` in PCF code
- ❌ **MUST NOT** bundle React/Fluent in PCF output

### Dataset PCF (ADR-011)

- ❌ **MUST NOT** add new native subgrids without tech lead approval
- ❌ **MUST NOT** create bespoke JS webresources for list UX
- ❌ **MUST NOT** duplicate UI primitives (use shared library)

### Shared Components (ADR-012)

- ❌ **MUST NOT** mix Fluent UI versions (v9 only)
- ❌ **MUST NOT** reference PCF-specific APIs in shared components
- ❌ **MUST NOT** hard-code Dataverse entity names or schemas
- ❌ **MUST NOT** use custom CSS (Fluent tokens only)
- ❌ **MUST NOT** use React 18-only APIs in components intended for PCF consumption

---

## Quick Reference: Opening a Dialog

### PCF → React Code Page dialog

```typescript
// NavigationService.ts
Xrm.Navigation.navigateTo(
    {
        pageType: "webresource",
        webresourceName: "sprk_documentrelationshipviewer",
        data: `documentId=${documentId}`,
    },
    { target: 2, width: { value: 85, unit: "%" }, height: { value: 85, unit: "%" } }
);
```

### Code Page: reading the parameter

```typescript
// index.tsx
const params = new URLSearchParams(window.location.search);
const documentId = params.get("documentId") ?? "";
```

---

## Directory Structure

```
src/solutions/{Page}/                       # React Code Pages — where new pages go (bundled React 19)
src/client/
├── pcf/{Control}/                          # Field-bound PCF controls (platform React 16.14.0)
├── code-pages/                             # Three older code pages (DocumentRelationshipViewer,
│                                           #   PlaybookBuilder, SemanticSearch); CommunicationPage retired
│                                           #   2026-11-22 to docs/archive/code-pages/ (#2908)
├── shared/                                 # Shared TS packages (@spaarke/ui-components, @spaarke/auth, …)
└── office-addins/                          # Office add-ins (React 19)

(UniversalDatasetGrid is deleted — use the DataGrid framework; see the note above and src/client/pcf/CLAUDE.md.)
```

---

## Pattern Files

- [Dialog Patterns](../patterns/pcf/dialog-patterns.md) — PCF dialog close, Code Page dialog opening
- [PCF Control Initialization](../patterns/pcf/control-initialization.md) — Lifecycle and React root
- [Theme Management](../patterns/pcf/theme-management.md) — Dark mode and theme resolution
- [Dataverse Queries](../patterns/pcf/dataverse-queries.md) — WebAPI and environment variables
- [Error Handling](../patterns/pcf/error-handling.md) — Error boundaries and user experience

---

## Source ADRs

| ADR | Focus | When to Load |
|-----|-------|--------------|
| [ADR-006](../adr/ADR-006-pcf-over-webresources.md) | Two-tier: PCF vs Code Page | Surface selection |
| [ADR-011](../adr/ADR-011-dataset-pcf.md) | Dataset PCF vs subgrids | List/grid decisions |
| [ADR-012](../adr/ADR-012-shared-components.md) | Shared library | Component governance |
| [ADR-021](../adr/ADR-021-fluent-design-system.md) | Fluent v9 + React version split | Styling, theming |
| [ADR-022](../adr/ADR-022-pcf-platform-libraries.md) | PCF platform libraries | PCF-specific React rules |

---

**Lines**: ~165
**Purpose**: Single-file reference for all frontend UI development constraints
