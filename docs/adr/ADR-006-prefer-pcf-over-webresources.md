# ADR-006: UI Surface Architecture — Code Pages, PCF, and Web Resources

| Field | Value |
|-------|-------|
| Status | **Accepted** (Revised) |
| Date | 2025-09-27 |
| Updated | 2026-12-08 (revision 2.4: form-level wizard host) |
| Authors | Spaarke Engineering |

---

## Related AI Context

**AI-Optimized Versions** (load these for efficient context):
- [ADR-006 Concise](../../.claude/adr/ADR-006-pcf-over-webresources.md) - Decision + constraints + Code Page pattern
- [Frontend Constraints](../../.claude/constraints/pcf.md) - MUST/MUST NOT rules for all frontend surfaces
- [Dialog Patterns](../../.claude/patterns/pcf/dialog-patterns.md) - Code Page dialog opening, WizardDialog, SidePanel

**When to load this full ADR**: Surface selection rationale, exception approval process, migration history

---

## Context

### Origin: Anti-Legacy-JS

ADR-006 originated as an **anti-legacy-JavaScript rule** — preventing untestable "random JS" sprinkled across Dataverse forms. Legacy web resources (no-framework JS, jQuery, ad hoc scripts) are hard to package, test, and lifecycle-manage in Power Platform. This anti-legacy rule remains in full effect.

### Evolution: Two-Tier → Surface Architecture

The original ADR framed the choice as "PCF vs web resources" with PCF as the default. As the codebase matured, the architecture evolved:

1. **React Code Pages** emerged as the preferred surface for dialogs, wizards, and full pages — they bundle React 19, support concurrent features, and are independently deployable
2. **PCF controls** remain essential for form-embedded UI that needs bound properties and the `updateView()` lifecycle
3. The distinction that matters is **hosting context** (form-embedded vs standalone), not technology preference

This revision reflects the current reality: **Code Pages are the default for new UI**, and PCF is the specialized choice for form binding.

---

## Decision

### Surface Architecture

| UI Surface | Technology | React | Location | When to Use |
|-----------|------------|-------|----------|-------------|
| **Code Page** (dialog, wizard, full page, side pane) | Standalone HTML web resource (Vite + React 19) | 19 (bundled) | `src/solutions/{Name}/` | **Default for all new UI** — standalone dialogs, wizards, pages, panels |
| **PCF control** (form-embedded) | PCF (TypeScript/React) | 16/17 (platform) | `src/client/pcf/` | Only when Dataverse form binding is needed (bound properties, `updateView()` lifecycle) |
| **Ribbon/command script** | Thin JS (invocation only) | N/A | Webresource JS | Invoke `navigateTo` to open Code Pages, or the form-level wizard host's opener with a `navigateTo` fallback (rule 1b); no business logic |
| **Form-event script** | Thin JS (form events only) | N/A | Webresource JS | OnLoad / OnSave / OnChange work that only a form script can do: form or field notifications, read-only/required/visible state, calling the BFF through `Spaarke.BffAuth`. No UI of its own, no access decision (2026-10-08 amendment) |
| **Shared components** | React library | peer `>=16.14.0` | `src/client/shared/Spaarke.UI.Components/` | Consumed by all surfaces |
| **Office add-ins** | React | 19 (bundled) | `src/client/office-addins/` | Office integration |
| **Power Pages SPA** | React | 19 (bundled) | `src/client/external-spa/` | External portal |

### Decision Rules

1. **Building a new dialog, wizard, or standalone page?** → Code Page
2. **Need to embed a control on a Dataverse form with bound properties?** → PCF
3. **Need a command bar button to launch something?** → Thin JS ribbon script that calls `navigateTo` to open a Code Page; for a wizard the form-level host can open in-app, it calls the host's opener first and falls back to `navigateTo` (Exceptions rule 1b)
4. **Building reusable UI components?** → `@spaarke/ui-components` shared library
5. **Need to react to a form event in a way no PCF or Code Page can** (a form or field notification, locking or requiring a field from the record's data)? → Thin form-event script, within the limits under Exceptions
6. **None of the above?** → Ask — don't create legacy JS

---

## What Is a Code Page?

A **Code Page** is a standalone React 19 app deployed as a Dataverse HTML web resource. It bundles its own React, Fluent v9, and shared library components into a single HTML file via Vite + `vite-plugin-singlefile`.

**Key characteristics:**
- Self-contained (no external dependencies at runtime)
- React 19 with `createRoot` entry point
- Opened via `Xrm.Navigation.navigateTo` as a dialog or page
- Parameters passed via URL `data` envelope
- Gets Dataverse modal chrome when opened with `target: 2` (title bar, expand button, close button)
- Independently deployable — update the wizard without redeploying the workspace

```typescript
// Code Page entry point
import { createRoot } from "react-dom/client";
import { FluentProvider } from "@fluentui/react-components";
import { resolveCodePageTheme, parseDataParams } from "@spaarke/ui-components/utils";

const params = parseDataParams();
const theme = resolveCodePageTheme(); // stored Spaarke choice only
createRoot(document.getElementById("root")!).render(
    <FluentProvider theme={theme}>
        <App {...params} />
    </FluentProvider>
);
```

**Opening a Code Page dialog:**
```typescript
Xrm.Navigation.navigateTo(
    {
        pageType: "webresource",
        webresourceName: "sprk_creatematterwizard",
        data: `matterId=${matterId}`,
    },
    { target: 2, width: { value: 70, unit: "%" }, height: { value: 70, unit: "%" } }
);
```

---

## Why Code Pages Are the Default

| Factor | Code Page | PCF |
|--------|-----------|-----|
| React version | 19 (bundled, full features) | 16/17 (platform-constrained) |
| Reusability | Callable from any context (workspace, entity forms, ribbon, SPA) | Tied to the form it's embedded on |
| Deployment | Independent — update without redeploying parent | Coupled to solution deployment |
| Dialog support | Native via `navigateTo({ target: 2 })` | Cannot open directly as dialog |
| Bundle isolation | Own bundle, no impact on other pages | Shares bundle with form |
| Shared library | Full barrel import (React 19 safe) | Deep imports required (React 16 limitation) |

### Why PCF Still Matters

PCF controls are essential when you need:
- **Bound properties**: Reading/writing Dataverse field values directly
- **`updateView()` lifecycle**: Reacting to form context changes
- **Form embedding**: Controls that replace standard form fields or subgrids
- **Platform integration**: Dataset API, navigation context, user settings

**Do NOT use PCF** just because the UI appears on an entity form. If it's a dialog launched from a button, use a Code Page.

---

## Consequences

**Positive:**
- Code Pages get React 19 concurrent features, Suspense, `useId`
- Wizards and dialogs are reusable across all contexts
- Independent deployment reduces change risk
- Shared components (`@spaarke/ui-components`) work in both surfaces
- Clear decision criteria eliminate ambiguity

**Negative:**
- Two build systems to maintain (PCF + Vite for Code Pages)
- Code Pages have slightly larger bundles (~500KB+ vs ~50KB for PCF)
- Code Pages opened as dialogs get Dataverse modal chrome (title bar, expand button) — this is a side effect, not controllable

---

## Exceptions

### Allowed Web Resources

| Type | Purpose | Status |
|------|---------|--------|
| React Code Pages (`.html`) | Standalone React apps | Default for new UI |
| Ribbon/command scripts (`.js`) | Invocation only — calls `navigateTo`, or the form-level wizard host's opener with a `navigateTo` fallback | Allowed (minimal JS; rule 1b, 2026-12-08) |
| Form-event scripts (`.js`) | OnLoad / OnSave / OnChange work only a form script can do | Allowed within the limits below (2026-10-08) |
| Theme menu script (`sprk_ThemeMenu.js` only) | Saves the user's Light/Dark choice and reloads the model-driven app shell | Allowed within rule 1a's limits (2026-11-30) |
| Legacy SPE utility JS | Historical utility | Legacy — no new features |

### Exception Rules

1. **Ribbon/Command Bar Scripts**: Invocation only. No business logic, no remote calls. Invocation means calling `navigateTo`, or (rule 1b) the form-level wizard host's opener with a `navigateTo` fallback. Rule 1a names the one exception to "no business logic"; it grants nothing to any other ribbon script.
1a. **Theme menu script** (amendment 2026-11-30, revision 2.2). The model-driven app's dark mode is a URL flag read when the shell loads, so switching the theme needs a script that saves the choice and reloads the shell; no PCF or Code Page runs at that level. The allowance names `sprk_ThemeMenu.js` only (the source and its SpaarkeMaster mirror). It permits exactly:
   - (a) reading and writing the `spaarke-theme` choice and its change stamp in `localStorage`;
   - (b) saving the choice to the current user's `sprk_userpreference` theme row through `Xrm.WebApi`, its only remote call;
   - (c) reloading the top-level model-driven app window with the theme URL flag, through a hand-synced copy of the shared routine in `@spaarke/ui-components` that a parity test keeps equal;
   - (d) swapping the `src` of the Spaarke logo image in the app header between the two Spaarke logo web resources (black for Light, white for Dark), in `Spaarke.Theme.updateLogo` and `initLogo`, failing quietly when the image is not found;
   - (e) (revision 2.3) keeping a record dialog open across its own theme reload: when the switch is used on a saved record shown in a dialog over another page, it writes that record's table, id, the new theme and a timestamp to `sessionStorage` (`spaarke-theme-resume-record`) just before the reload; the reloaded page reopens that record once with `Xrm.Navigation.navigateTo` in the standard record dialog (ADR-050), only when the note is at most 30 seconds old and its theme matches the page, and removes the note. It stores nothing else and makes no remote call. A Code Page that hosts its own record dialogs reads the same note through `resumeThemeDialogRecord` in `@spaarke/ui-components`, and a test keeps the writer and that reader on one key and value shape.
   Apart from item (d), it makes no CSS or DOM change to platform chrome: no styles, no other elements, no attributes other than the logo image's `src` (ADR-050). It is plain ES5, framework-free, in one namespace (`Spaarke.Theme`), and covered by jest tests, including the parity test.
1b. **Form-level wizard host** (amendment 2026-12-08, revision 2.4). A ribbon script runs in its own script instance and cannot reach a React host by import, and the `navigateTo` dialog frame is platform chrome that cannot be themed (ADR-050). So a model-driven main form may carry a host that opens the record-launched wizards in-app. The allowance permits exactly:
   - **one host per main form**: the PCF `Spaarke.Wizards.FormWizardHost` (`src/client/pcf/FormWizardHost/`), which mounts the shared `InAppWizardHost` from `@spaarke/ui-components` and nothing else. It renders no UI until a launch, holds no wizard logic and no launcher list of its own, and authenticates through `@spaarke/auth` (ADR-028);
   - **one published opener**: the host publishes `{ version: 1, open(name, data), isAlive() }` on its own window (the top window) as `__sprkInAppWizardOpener`, through `publishInAppWizardOpener` in `wizardLaunchers.ts`. The opener carries no token and no other member;
   - **the caller's side**: a ribbon script (and the VisualHost "+", a PCF) may read `window.top.__sprkInAppWizardOpener` and call `open(webresourceName, data)` with the same `data` string it would pass to `navigateTo`. On `'closed'` it does what the `navigateTo` success path did (refresh); on `'busy'` it does nothing; on `'not-handled'`, a missing opener, another version, or any error, it calls `navigateTo` exactly as before. It builds no wizard state, makes no remote call and touches no DOM;
   - **the fallback stays**: the wizard Code Pages stay deployable, because the hand-off is same-origin platform behaviour that is not documented, and every launch must still work without the host.
   No other form UI may live in the host, and no ribbon script gains any other behaviour from this rule.
2. **Form-event scripts** (amendment 2026-10-08). Allowed only when no PCF or Code Page can do the job — the platform exposes form/field notifications and per-record field state (`setDisabled`, `setRequiredLevel`, `setVisible`) to form scripts only, and a PCF cannot raise form notifications or change another control. Limits:
   - registered on form events (OnLoad, OnSave, OnChange, data OnLoad); never a ribbon command;
   - calls only platform form APIs and the BFF through the shared `Spaarke.BffAuth` helper (ADR-028); no other network calls;
   - renders no UI of its own (no DOM injection, no dialogs — open a Code Page with `navigateTo` instead);
   - makes no access or security decision: the server decides, and the script only displays or locks; a value the script relies on must come from, or be pinned by a test to, the server's rule;
   - framework-free, one namespace per script, handlers registered idempotently, fails safe (shows "unavailable" or nothing, never a false all-clear), covered by jest tests;
   - registered on forms by a checked-in, idempotent operator script (dry run, snapshot, `-Verify`), not by hand.
   Existing scripts of this kind (`sprk_bff_auth.js`, `sprk_assignedaccess_postsave.js`, `sprk_noaccessentry_postsave.js`, `sprk_todo_regarding_presave.js`, `sprk_accessstatus_banner.js`, `sprk_accesspermission_inherited.js`) are in scope of this rule.
3. **Other new legacy JS web resources**: Require explicit approval with documented justification.
4. **Embedding complex dialogs inline in PCF**: Extract to Code Page for reusability. Only simple inline dialogs (e.g., confirm/cancel) should remain in PCF.

---

## AI-Directed Coding Guidance

- New standalone dialog or wizard → **Code Page** under `src/solutions/{WizardName}/`
- New full page or side pane → **Code Page** under `src/solutions/{PageName}/`
- New form-embedded control with bound properties → **PCF** under `src/client/pcf/`
- Command bar button to launch a wizard → **Thin JS** that calls `navigateTo` to open a Code Page; on a form with the wizard host, call its opener first and fall back to `navigateTo` (Exceptions rule 1b)
- Record-launched wizard in-app on a form → the existing **`FormWizardHost`** PCF and the shared `InAppWizardHost` only: add the wizard name to the `wizardLaunchers` seam and a branch to `InAppWizardHost`; never a second host or wizard logic in a PCF or ribbon script
- Reusable component → Add to `@spaarke/ui-components` shared library
- If you think you need a PCF for a dialog: **stop and use a Code Page instead**
- Form notification or per-record field locking on a form → **thin form-event script** within the Exceptions limits (no UI, no access decision, BFF via `Spaarke.BffAuth`, registered by an operator script)
- Light/Dark theme switch → the existing **`sprk_ThemeMenu.js`** within Exceptions rule 1a only; never a second theme script, and never theme logic in another ribbon script
- If you think you need any other legacy JS: **stop and write an explicit exception with justification**

---

## Success Metrics

| Metric | Target |
|--------|--------|
| New legacy JS web resources | Zero (without approval) |
| Custom page + PCF dialog wrappers | Zero (use Code Pages) |
| New standalone dialogs using Code Pages | 100% |
| Wizard components in shared library | 100% (single source of truth) |

---

## Revision History

| Date | Version | Changes | Author |
|------|---------|---------|--------|
| 2025-09-27 | 1.0 | Initial ADR: PCF preferred over legacy webresources | Spaarke Engineering |
| 2026-02-23 | 1.1 | Revised to two-tier architecture: PCF for forms, React Code Pages for dialogs | Spaarke Engineering |
| 2026-03-19 | 2.0 | Reframed as UI Surface Architecture. Code Pages are now the default for all new UI. PCF is specialized for form binding only. Added Power Pages SPA and Office add-ins to surface matrix. Updated React version to 19 per ADR-021. Added guidance on extracting inline PCF dialogs to standalone Code Pages for reusability. | Spaarke Engineering |
| 2026-10-08 | 2.1 | Amendment: thin **form-event scripts** allowed within stated limits (platform form APIs and the BFF via `Spaarke.BffAuth` only; no own UI; no access decision; tested; registered by an operator script). Owner-approved ADR conflict resolution (path B), unified-access-control-r2 round 86 (tasks 153 and 173). | Spaarke Engineering |
| 2026-11-30 | 2.2 | Amendment: named **theme-menu allowance** (Exceptions rule 1a). `sprk_ThemeMenu.js` alone may store the Light/Dark choice, save it to the user's `sprk_userpreference` row through `Xrm.WebApi` (its only remote call), reload the app shell with the theme URL flag through a parity-tested copy of the shared routine, and swap the header logo image's `src` between the two Spaarke logos. No other chrome change; every other ribbon script stays invocation-only. Owner-approved ADR conflict resolution (path B), spaarke-mda-darkmode-theme-r3 (task 024; spec FR-23, FR-26). | Spaarke Engineering |
| 2026-12-07 | 2.3 | Amendment: theme-menu allowance item **(e), dialog resume** (Exceptions rule 1a). When the theme switch is used on a record shown in a dialog, `sprk_ThemeMenu.js` notes that record in `sessionStorage` before the reload and reopens it once with `navigateTo` after it (at most 30 seconds, same theme only); a Code Page reads the same note through `resumeThemeDialogRecord`. No remote call, no chrome change. Owner-approved ADR conflict resolution (path B), spaarke-mda-darkmode-theme-r3 (task 041). | Spaarke Engineering |
| 2026-12-08 | 2.4 | Amendment: **form-level wizard host** (Exceptions rule 1b). One host PCF per main form (`FormWizardHost`) mounts the shared `InAppWizardHost` and publishes one token-free opener on the top window; ribbon scripts and the VisualHost "+" may call it and must fall back to `navigateTo` on `not-handled`, a missing opener or any error; the wizard Code Pages stay deployable. No other host UI; every other ribbon script stays invocation-only. Owner-approved ADR conflict resolution (path B), spaarke-mda-darkmode-theme-r3 (tasks 060-062; spec FR-20, FR-23; ADR Tensions row 1). | Spaarke Engineering |
