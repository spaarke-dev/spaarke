# ADR-006: UI Surface Architecture — Code Pages, PCF, and Web Resources (Concise)

> **Status**: Accepted (Revised 2026-03-19; amended 2026-10-08: form-event scripts; 2026-11-30: theme-menu allowance; 2026-12-08: form-level wizard host)
> **Domain**: Frontend Architecture
> **Last Updated**: 2026-12-08

---

## Decision

All Spaarke frontend UI is built using **three surface types**, each chosen based on the hosting context — not as a blanket preference. Code Pages are the **default** for new UI; PCF is used only when Dataverse form binding is required.

| UI Surface | Technology | React | Location | When to Use |
|-----------|------------|-------|----------|-------------|
| **Code Page** (dialog, wizard, full page, side pane) | Standalone HTML web resource (Vite + React 19) | 19 (bundled) | `src/solutions/{Name}/` | **Default for all new UI** — standalone dialogs, wizards, pages, panels |
| **PCF control** (form-embedded) | PCF (TypeScript/React) | 16/17 (platform) | `src/client/pcf/` | Only when Dataverse form binding is needed (bound properties, `updateView()` lifecycle) |
| **Ribbon/command script** | Thin JS (invocation only) | N/A | Webresource JS | Invoke `navigateTo` to open Code Pages, or the form wizard host's opener with a `navigateTo` fallback (revision 2.4); no business logic (one named exception: the theme menu, revisions 2.2 and 2.3) |
| **Form-event script** | Thin JS (form events only) | N/A | Webresource JS | OnLoad / OnSave / OnChange work that only a form script can do: form or field notifications, read-only/required/visible state, calling the BFF through `Spaarke.BffAuth`. No UI of its own, no access decision (2026-10-08 amendment) |
| **Shared components** | React library | peer `>=16.14.0` | `src/client/shared/Spaarke.UI.Components/` | Consumed by all surfaces |

### Legacy Anti-Pattern Rule (Still Active)

**No new legacy JavaScript web resources.** This means no jQuery, no framework-free JS with business logic, no ad hoc scripts. This rule is the origin of ADR-006 and remains in effect.

**Amendment 2026-10-08 — thin form-event scripts.** A framework-free script on form events (OnLoad / OnSave / OnChange / data OnLoad) is allowed ONLY for what no PCF or Code Page can do: form/field notifications and per-record field state (read-only, required, visible). It calls only platform form APIs and the BFF through `Spaarke.BffAuth`, renders no UI of its own, makes no access decision (the server decides; the script displays or locks), fails safe, is namespaced, idempotent and jest-tested, and is registered on forms by a checked-in operator script. Full limits: `docs/adr/ADR-006-prefer-pcf-over-webresources.md` → Exceptions.

**Amendment 2026-11-30 (revision 2.2) — theme-menu allowance.** `sprk_ThemeMenu.js` alone may (a) store the Light/Dark choice in `localStorage`, (b) save it to the user's `sprk_userpreference` row through `Xrm.WebApi` (its only remote call), (c) reload the app shell with the theme URL flag through a parity-tested copy of the shared routine, and (d) swap the header logo image's `src` between the two Spaarke logos. Revision 2.3 (2026-12-07) adds (e): when the switch is used on a record shown in a dialog, note that record in `sessionStorage` before the reload and reopen it once with `navigateTo` after it (at most 30 seconds, same theme only; a Code Page reads the same note through `resumeThemeDialogRecord`). No other chrome change. Every other ribbon script stays invocation-only, with no business logic and no remote calls. Full limits: full ADR → Exceptions rule 1a.

**Amendment 2026-12-08 (revision 2.4) — form-level wizard host.** A main form may carry ONE host PCF, `Spaarke.Wizards.FormWizardHost`, that mounts the shared `InAppWizardHost` and nothing else (no UI until a launch, no wizard logic, auth through `@spaarke/auth`). It publishes one token-free opener on the top window, `__sprkInAppWizardOpener` = `{ version: 1, open(name, data), isAlive() }` (`publishInAppWizardOpener`). A ribbon script or the VisualHost "+" may call `open` with the same `data` it would give `navigateTo`: `closed` → refresh as before; `busy` → nothing; `not-handled`, no opener, another version or any error → `navigateTo` exactly as before. The script builds no wizard state, makes no remote call and touches no DOM; the wizard Code Pages stay deployable for the fallback. Full limits: full ADR → Exceptions rule 1b.

---

## Code Page as Default Surface

A **Code Page** is a standalone React 19 app deployed as a Dataverse HTML web resource. It bundles its own React, Fluent v9, and shared library components.

**Use a Code Page when:**
- Building any new dialog, wizard, panel, or full-page UI
- The UI needs to be reusable from multiple contexts (workspace, entity forms, command bars, Power Pages SPA)
- You want React 19 features (concurrent rendering, Suspense, `useId`)
- The component should be independently deployable

**Code Page entry pattern:**
```typescript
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

**Opening a Code Page as a dialog:**
```typescript
Xrm.Navigation.navigateTo(
    { pageType: "webresource", webresourceName: "sprk_creatematterwizard", data: encodedParams },
    { target: 2, width: { value: 70, unit: "%" }, height: { value: 70, unit: "%" } }
);
```

---

## PCF: Only When Form Binding Is Required

Use a **PCF control** only when the UI must:
- Read/write Dataverse bound properties on a form
- Participate in the `updateView()` lifecycle
- Be embedded directly on an entity form as a field or subgrid replacement

**PCF does NOT get React 19** — the platform injects React 16/17. If you need React 19, use a Code Page instead.

```typescript
// PCF entry — React 16 API only
public updateView(context: ComponentFramework.Context<IInputs>): React.ReactElement {
    return React.createElement(FluentProvider, { theme },
        React.createElement(MyComponent, { context })
    );
}
```

---

## Constraints

### MUST

- **MUST** use Code Page for all new standalone dialogs, wizards, and full-page UI
- **MUST** use PCF only for form-embedded controls requiring bound properties
- **MUST** keep ribbon/command bar scripts minimal (invocation only — call `navigateTo`, or the form wizard host's opener with a `navigateTo` fallback per revision 2.4, nothing else), except `sprk_ThemeMenu.js` within the revision 2.2 and 2.3 limits
- **MUST** keep form-event scripts within the amendment's limits (platform form APIs + BFF via `Spaarke.BffAuth`; no own UI; no access decision; tested; registered by an operator script)
- **MUST** use `@spaarke/ui-components` shared library for reusable components

### MUST NOT

- **MUST NOT** create legacy JavaScript web resources (no-framework JS, jQuery, ad hoc scripts) — except thin form-event scripts within the 2026-10-08 amendment
- **MUST NOT** add business logic to ribbon scripts — except the named theme-menu allowance (revisions 2.2 and 2.3), which grants nothing to any other script
- **MUST NOT** add a second in-app wizard host, other UI in `FormWizardHost`, or wizard logic in a ribbon script (revision 2.4 allows the opener call and its fallback only)
- **MUST NOT** use a PCF + custom page wrapper when a Code Page achieves the same result
- **MUST NOT** embed complex dialog UI inline in a PCF when it should be a standalone Code Page (extract to Code Page for reusability)

---

## Integration with Other ADRs

| ADR | Relationship |
|-----|--------------|
| [ADR-012](ADR-012-shared-components.md) | Shared component library consumed by both PCF and Code Pages |
| [ADR-021](ADR-021-fluent-design-system.md) | Fluent v9 for all surfaces; React version differs by surface |
| [ADR-022](ADR-022-pcf-platform-libraries.md) | PCF platform libraries (field-bound controls only) |
| [ADR-026](ADR-026-full-page-custom-page-standard.md) | Build tooling standard for Code Pages (Vite + singlefile) |

---

## Source Documentation

**Full ADR**: [docs/adr/ADR-006-prefer-pcf-over-webresources.md](../../docs/adr/ADR-006-prefer-pcf-over-webresources.md)

---

**Lines**: ~125
