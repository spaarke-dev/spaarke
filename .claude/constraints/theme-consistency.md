# Theme Consistency Constraints

> **Domain**: UI / Theming
> **Source ADRs**: ADR-021, ADR-012, ADR-006 (revision 2.2, the theme-menu allowance)
> **Last Updated**: 2026-12-08
> **Last Reviewed**: 2026-12-08
> **Reviewed By**: spaarke-mda-darkmode-theme-r3 (task 051, FR-23)
> **Status**: Verified against `src/client/shared/Spaarke.UI.Components/src/utils/themeStorage.ts`

---

## Purpose

This file is the single statement of the Spaarke theme rules for every UI surface: model-driven app (MDA) pages, PCF controls, code pages, the Console, the external SPA and the ribbon theme script. Every other theme document points here; the pattern files hold how-to code only. The code is the source of truth (root CLAUDE.md §2): when this file and `themeStorage.ts` disagree, fix this file.

Each rule ends with **Enforced by**, naming the strongest check that holds it (root CLAUDE.md §16). "UIC" is `src/client/shared/Spaarke.UI.Components/src`. The UIC jest suite runs in CI through `.github/workflows/client-tests.yml`.

---

## Rules

### T1. Light and Dark only

A theme is `'light'` or `'dark'`. There is no "Auto", "follows system" or "follows app" choice in any label, menu, tooltip or type. A stored legacy `auto`, a missing value or an unknown value reads as light, and the stored value is not rewritten on read.

**Enforced by:** the `ThemePreference = 'light' | 'dark'` type in `themeStorage.ts` (compiler); `themeGuards.test.ts` rule `auto-theme-value`; the legacy-`auto` cases in `UIC/utils/__tests__/themeStorage.test.ts`.

### T2. One resolution rule

The theme comes from the stored choice only: `localStorage['spaarke-theme']`, read through `themeStorage` (`getUserThemePreference`, `getEffectiveDarkMode`, `resolveCodePageTheme`, `usePcfTheme`, `useTheme`). `'dark'` is dark; anything else, or nothing, is light. The same stored value gives the same answer in a PCF control and a code page.

These are **not** inputs to resolution: the OS `prefers-color-scheme`, the MDA navbar colour, the URL `flags` value, and the PCF `context.fluentDesignLanguage` dark flag. No surface declares its own theme detector.

**Enforced by:** `themeGuards.test.ts` rules `prefers-color-scheme` (outside `src/client/office-addins/**`) and `local-theme-detector`; `UIC/utils/__tests__/themeStorage.test.ts` and `UIC/hooks/__tests__/usePcfTheme.test.tsx`.

### T3. One storage key

The key is `spaarke-theme` (`THEME_STORAGE_KEY`). `spaarke_theme` (underscore) and any other theme key are not used. Exception: Office add-ins keep their own theme (`sessionStorage` and `Office.context.officeTheme`), because Office controls theming there.

**Enforced by:** `themeGuards.test.ts` rule `spaarke_theme-key`. The Office exception: prose only, because the add-ins never read the Spaarke key, so there is no shape to scan for.

### T4. Changes apply live, and never throw

Every surface follows a change without a reload: PCF hosts through `usePcfTheme(context)` (React hosts, from `@spaarke/ui-components/pcf-safe`) or `PcfThemeHost` (class-based `ReactControl` hosts); code pages through `useTheme()` or `setupCodePageThemeListener`; any other PCF through `setupThemeListener`. Listeners are removed in `destroy()` or the effect cleanup. A blocked `localStorage` reads as light; a failed write is skipped and the change event still fires. `resolveCodePageTheme` also sets CSS `color-scheme` on the page's own root.

**Enforced by:** `UIC/hooks/__tests__/usePcfTheme.test.tsx`, `UIC/utils/__tests__/pcfThemeHost.test.ts`, `UIC/utils/__tests__/themeStorage.test.ts` (blocked storage), `UIC/__tests__/themeMenuBlockedStorage.test.ts` (the ribbon script). Listener cleanup: prose only, because whether a control disposes its listener depends on its lifecycle code, which a scan cannot follow.

### T5. Dataverse sync

The user's choice is also stored in their `sprk_userpreferences` row (theme preference type `PREFERENCE_TYPE_THEME`). `useTheme({ webApi, userId })` owns the sync on a page: on load it reads the row once, and the newer of the Dataverse value and the local value wins, compared by the row's `modifiedon` against the local change stamp. A sync never writes back (no echo). On a change the new value is stored, then written to Dataverse, and the MDA shell reload waits for the write to settle, or 2 seconds. `useTheme()` without `{ webApi, userId }` makes no Dataverse call. Rendering never waits for the sync. The ribbon script `sprk_ThemeMenu.js` writes the same row and the same stamp.

**Enforced by:** `UIC/hooks/__tests__/useTheme.test.tsx` and `UIC/utils/__tests__/themeStorage.test.ts` (newer wins, no echo write, invalid `userId` makes no query). "Rendering never waits": prose only, because timing is not a code shape a scan can check; `useTheme` renders from the stored value and syncs in an effect.

### T6. The URL flag is only the MDA shell switch

`flags=themeOption=darkmode` puts the model-driven app shell (header, navigation, form chrome) in dark mode. Microsoft does not document or support the flag, so the shell switch is best effort. `applyMdaTheme` (with `buildMdaThemeUrl`) is the one implementation: it merges into an existing `flags` value, keeps the `#fragment`, and acts only when the top window is a model-driven app (path `/main.aspx`, any case). On any other host (the external SPA, a standalone page, a cross-origin top) a theme change does not navigate. `sprk_ThemeMenu.js` holds a hand-synced ES5 copy (`Spaarke.Theme.buildThemeUrl`); change both together. The flag is never read to resolve a theme (T2).

**Enforced by:** `UIC/__tests__/themeMenuUrlParity.test.ts` (one case table through both copies) and `UIC/utils/__tests__/applyMdaTheme.topWindow.test.ts`.

### T7. Where the theme switch appears

The switch appears wherever a user is on a main page, and nowhere else:

- **Tables:** the Light/Dark Theme switch is on the home-grid (view) and main-form command bars of every table in a Spaarke app's navigation. One definition (`infrastructure/dataverse/ribbon/ThemeSwitch/theme-switch.template.xml`) is merged into each listed table by `Set-ThemeSwitchRibbon.ps1`. To add a table, add its logical name to `theme-switch.tables.json` and run the script: dry run, then `-Apply` on the owner's go, then `-Verify`. Never hand-write a per-table copy, and never use the retired `sprk.ThemeMenu.*` nodes or the `ThemeMenuRibbons` solution.
- **Code pages:** every full-page code page reachable from an app sitemap shows `ThemeToggle` in its header when it runs full page: through `DataGridPageShell` (`showThemeToggle`), `CodePageThemeBarFrame`, or its own header (the Console puts it in the Workspace header).
- **Never:** sub-grids, wizards, modals and dialogs, side panes, Console tabs, or any embedded part.

**Enforced by:** `Set-ThemeSwitchRibbon.ps1 -Verify` (fails on a sub-grid switch, two switches on one bar, a missing switch on a listed table, or a leftover `sprk.ThemeMenu.*` node) and `tests/scripts/Set-ThemeSwitchRibbon.Tests.ps1` (Pester 5.7.1); `UIC/components/DataGrid/__tests__/DataGridPageShell.themeToggle.test.tsx` and `UIC/components/ThemeToggle/__tests__/CodePageThemeBarFrame.test.tsx`. Whether a page counts as embedded: prose only, because each host decides it from its launch context, which a scan cannot see.

### T8. Stock Fluent themes and tokens

The two themes are Fluent's stock `webLightTheme` and `webDarkTheme` (ADR-021), wrapped in one `FluentProvider` per surface root. Colours come from Fluent design tokens, never hex or `rgb()` literals. There is no Spaarke brand palette theme.

**Enforced by:** `themeGuards.test.ts` rule `hex-colour` (UIC). Outside UIC: prose only, backed by ADR-021 review in `code-review`, because product code there still carries reviewed exceptions (e.g. SVG artwork).

### T9. High contrast

The theme switch offers Light and Dark only. Existing high-contrast handling stays as it is: a high-contrast `fluentDesignLanguage.tokenTheme` on a PCF context wins in `resolvePcfHostTheme` and the RecordHeader host (`teamsHighContrastTheme`), Office add-ins map Office's high-contrast theme, and `forced-colors` / `-ms-high-contrast` media queries are allowed. New high-contrast work is out of scope until a project takes it on.

**Enforced by:** the high-contrast must-not-fire controls in `themeGuards.test.ts` (these uses are never reported as theme violations). "No new high-contrast work": prose only, because it is a scope decision, not a code shape.

### T10. The record dialog frame

A record form opened with `Xrm.Navigation.navigateTo` sits in a platform dialog frame whose title bar stays light in dark mode. That is a platform limit: Spaarke code does not restyle platform chrome. Spaarke React surfaces open records and wizards in-app (`SprkModal`, ADR-050) where they can. After a theme switch on a table page, the dialog that was open comes back (`resumeThemeDialogRecord`, ADR-006 revision 2.3).

**Enforced by:** `UIC/__tests__/themeMenuDialogResume.test.ts` (the resume). The light frame: prose only, because it is platform behaviour outside Spaarke code.

---

## Code patterns

### PCF control, React host (`pcf-safe` import)

```typescript
import { usePcfTheme } from "@spaarke/ui-components/dist/pcf-safe";
import { FluentProvider } from "@fluentui/react-components";

const Host: React.FC<{ context: unknown }> = ({ context }) => {
  const { theme, colorSchemeClassName } = usePcfTheme(context);
  return (
    // color-scheme as a class, not an inline style: Fluent copies the provider's classes (not its style) to dialogs,
    // menus and popovers it portals to <body>; on a form the page root is the platform's (task 046, D-046-1).
    <FluentProvider theme={theme} className={colorSchemeClassName}>
      ...
    </FluentProvider>
  );
};
```

Class-based `ReactControl` hosts use `PcfThemeHost` (`UIC/utils/pcfThemeHost.ts`): create it in `init`, call `refresh(context)` in `updateView`, `dispose()` in `destroy`, and give the provider `className: getColorSchemeClassName()` (`UIC/utils/themeStorage.ts`). Every PCF `FluentProvider` carries that class (guard rule `pcf-color-scheme`).

### Code page

```typescript
import { useTheme, ThemeToggle, type IThemeWebApi } from "@spaarke/ui-components";
import { FluentProvider } from "@fluentui/react-components";

const App: React.FC<{ webApi?: IThemeWebApi; userId?: string; isFullPage: boolean }> = (props) => {
  const { theme } = useTheme({ webApi: props.webApi, userId: props.userId }); // sync only with both fields
  return (
    <FluentProvider theme={theme}>
      {props.isFullPage && <ThemeToggle />}
      ...
    </FluentProvider>
  );
};
```

A page without React state can use `resolveCodePageTheme()` with `setupCodePageThemeListener(onChange)`.

---

## `themeStorage.ts` exports

| Export | Used by | Purpose |
|--------|---------|---------|
| `getUserThemePreference()` | All | Read the stored choice (`'light'` unless `'dark'` is stored) |
| `setUserThemePreference(theme)` | All | Store the choice and its change stamp; dispatch `THEME_CHANGE_EVENT` |
| `getEffectiveDarkMode(context?)` | PCF | Dark or not, from the stored choice (`context` unused) |
| `resolveThemeWithUserPreference(context?)` | PCF | `webDarkTheme` or `webLightTheme` from the stored choice |
| `resolveCodePageTheme()` | Code pages | Same, and sets CSS `color-scheme` on the page root |
| `applyColorScheme(isDark, root?)` | Code pages | Set CSS `color-scheme` on one root |
| `getColorSchemeClassName(isDark?, doc?)` | PCF | Class for a `FluentProvider` that sets `color-scheme` (reaches its portals); default is the stored choice |
| `COLOR_SCHEME_CLASS_NAMES` | PCF, tests | The two class names (`sprk-color-scheme-dark` / `-light`) |
| `setupThemeListener(onChange, context?)` | PCF | Same-tab event and cross-tab `storage` listener; returns cleanup |
| `setupCodePageThemeListener(onChange)` | Code pages | Same, for the theme and Display size keys; returns cleanup |
| `buildMdaThemeUrl(url, theme)` | `applyMdaTheme`, tests | Build the shell URL with the flag (pure) |
| `applyMdaTheme(theme)` | Theme changes | Navigate a model-driven top window to the flag URL (T6) |
| `resumeThemeDialogRecord()` | The Console | Reopen the record dialog a theme switch closed (T10) |
| `syncThemeFromDataverse(webApi, userId)` | `useTheme` | Load-time sync, newer wins (T5) |
| `persistThemeToDataverse(webApi, userId, theme)` | `useTheme` | Write the choice to Dataverse (T5) |
| `getDisplaySizePreference()` / `setDisplaySizePreference(size)` | App shells | The "Display size" setting, on the same event |
| `THEME_STORAGE_KEY`, `THEME_CHANGE_EVENT`, `PREFERENCE_TYPE_THEME`, `DISPLAY_SIZE_STORAGE_KEY`, `RESUME_DIALOG_RECORD_KEY` | All | Constants |

Hooks: `useTheme` (`UIC/hooks/useTheme.ts`) and `usePcfTheme` (`UIC/hooks/usePcfTheme.ts`). Component: `ThemeToggle`, `CodePageThemeBarFrame` (`UIC/components/ThemeToggle/`).

---

## Related

- [ADR-021](../adr/ADR-021-fluent-design-system.md): Fluent v9, the theme table
- [ADR-012](../adr/ADR-012-shared-components.md): shared component library
- [ADR-006](../adr/ADR-006-pcf-over-webresources.md): revision 2.2, the theme-menu allowance for `sprk_ThemeMenu.js`
- [PCF theme management pattern](../patterns/pcf/theme-management.md) and [Fluent v9 theming pattern](../patterns/ui/fluent-v9-theming.md): how-to code only
- `infrastructure/dataverse/ribbon/ThemeSwitch/README.md`: the ribbon procedure
- `docs/architecture/ui-dialog-shell-architecture.md` "Dark Mode Theme Persistence": the design background
