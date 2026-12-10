/**
 * Theme Storage Utilities
 *
 * Centralized theme persistence, detection, and change listening for ALL
 * Spaarke UI surfaces — PCF controls AND Code Pages.
 *
 * PCF controls use:
 *   getEffectiveDarkMode(context), resolveThemeWithUserPreference(context),
 *   setupThemeListener(onChange, context)
 *
 * Code Pages use:
 *   resolveCodePageTheme(), setupCodePageThemeListener(onChange)
 *
 * Both share:
 *   getUserThemePreference(), setUserThemePreference(),
 *   getDisplaySizePreference(), setDisplaySizePreference()
 *
 * One resolution rule (spec FR-09, FR-10): the theme comes from the stored
 * `spaarke-theme` value only. `'dark'` is dark; `'light'`, a legacy `'auto'`,
 * an unknown value or nothing is light. The URL flag, the navbar colour, the
 * PCF context and OS `prefers-color-scheme` are not inputs. The URL flag
 * remains only as the MDA shell switch (`applyMdaTheme`).
 *
 * Never throws (spec NFR-03): every `localStorage` read and write is guarded (blocked storage reads as light,
 * default, no stamp; a failed write is skipped and the change event still fires), `userId` is validated as a
 * GUID before any Dataverse query, and a failed sync or persist logs one `[Spaarke.Theme]` warning.
 *
 * @see ADR-021 - Fluent UI v9 Design System (dark mode, no OS fallback)
 * @see ADR-012 - Shared component library
 * @see spec FR-06 / design §6.9 (spaarke-modal-system P0.5) - the app-shell
 *   `uiScale` control (persisted "Display size" + auto ≥2560 breakpoint).
 *   getDisplaySizePreference/setDisplaySizePreference below reuse this
 *   file's localStorage + THEME_CHANGE_EVENT mechanism verbatim (no second
 *   storage mechanism or listener). Combination logic (breakpoint + setting
 *   → one effective uiScale) lives in components/SprkModal/uiScale.ts,
 *   consumed via hooks/useUiScale.ts.
 */

import { Theme, webLightTheme, webDarkTheme } from '@fluentui/react-components';
import { normalizeRecordRef } from './guid';
import { getXrm } from './xrmContext';
import { OOB_MODAL_SIZES } from './adapters/oobModalSizes';

// ============================================================================
// Constants
// ============================================================================

export const THEME_STORAGE_KEY = 'spaarke-theme';
export const THEME_CHANGE_EVENT = 'spaarke-theme-change';

/**
 * Dataverse choice value for the ThemePreference preference type.
 * Must match the sprk_preferencetype option set value configured in Dataverse.
 * Used by syncThemeFromDataverse() and persistThemeToDataverse().
 */
export const PREFERENCE_TYPE_THEME = 100000003;

/** Light or Dark only (spec FR-09). There is no "Auto". */
export type ThemePreference = 'light' | 'dark';

/**
 * localStorage key of the local change stamp (epoch ms): when the stored theme last changed on this
 * device (spec FR-11). A Dataverse value wins on load only when its `modifiedon` is later. Written by
 * `setUserThemePreference` (a user change: now) and by `syncThemeFromDataverse` (the row's `modifiedon`).
 * `sprk_ThemeMenu.js` writes the same key. Not exported: the stamp is internal to this module.
 */
const THEME_CHANGED_AT_KEY = 'spaarke-theme-changed-at';

/**
 * Dataverse `sprk_userpreferences` table (spec FR-11): the names Xrm.WebApi needs, as on dev and in
 * `SpaarkeMaster/Entities/sprk_UserPreferences` (logical name plural; entity set `sprk_userpreferenceses`).
 */
const USER_PREFERENCES_ENTITY = 'sprk_userpreferences';
const USER_PREFERENCES_ID = 'sprk_userpreferencesid';
const USER_PREFERENCES_USER_FILTER = '_sprk_userid_value';
const USER_PREFERENCES_USER_BIND = 'sprk_UserId@odata.bind';

// ============================================================================
// Storage Functions
// ============================================================================

/**
 * Get user's theme preference from localStorage.
 *
 * Stored `'dark'` gives `'dark'`; anything else (`'light'`, a legacy `'auto'`,
 * an unknown value, or nothing) gives `'light'` (spec FR-09). The stored value
 * is not rewritten on read (no migration).
 *
 * Never throws: with storage blocked it returns `'light'` (spec NFR-03).
 *
 * @returns ThemePreference ('light' unless 'dark' is stored)
 */
export function getUserThemePreference(): ThemePreference {
  try {
    return localStorage.getItem(THEME_STORAGE_KEY) === 'dark' ? 'dark' : 'light';
  } catch {
    // Blocked or unavailable storage: light (spec NFR-03)
    return 'light';
  }
}

/**
 * Set user's theme preference in localStorage
 * Dispatches custom event for same-tab listeners
 *
 * This is a local change: it also sets the local change stamp to now (spec FR-11).
 */
export function setUserThemePreference(theme: ThemePreference): void {
  storeThemePreference(theme, Date.now());
}

/**
 * Store the theme and its change stamp, then notify same-tab listeners. Blocked storage skips the writes
 * (no stamp reads as "no stamp" on the next sync, spec FR-11) and the event is still dispatched (spec NFR-03).
 */
function storeThemePreference(theme: ThemePreference, changedAt: number): void {
  try {
    localStorage.setItem(THEME_STORAGE_KEY, theme);
    localStorage.setItem(THEME_CHANGED_AT_KEY, String(changedAt));
  } catch {
    // Blocked storage: nothing persists, the in-page change below still happens (spec NFR-03)
  }

  window.dispatchEvent(
    new CustomEvent(THEME_CHANGE_EVENT, {
      detail: { theme },
    })
  );
}

/** The local change stamp (epoch ms), or `null` when none is stored, it is not a number, or storage is blocked. */
function getThemeChangedAt(): number | null {
  try {
    const raw = localStorage.getItem(THEME_CHANGED_AT_KEY);
    if (raw === null || raw === '') return null;
    const value = Number(raw);
    return Number.isFinite(value) ? value : null;
  } catch {
    return null;
  }
}

// ============================================================================
// Display Size (App-Shell UI-Scale Setting) Storage
//
// spec FR-06 / design §6.9 (spaarke-modal-system P0.5): the persisted half of
// the app-shell `uiScale` control (the other half is the auto ≥2560 CSS px
// breakpoint, computed in components/SprkModal/uiScale.ts). Lives here (not
// a new storage module) because it reuses THIS file's localStorage +
// THEME_CHANGE_EVENT mechanism verbatim — per design constraint, no second
// storage mechanism or listener is introduced. setupCodePageThemeListener()
// below already reacts to both this key and THEME_STORAGE_KEY.
// ============================================================================

export const DISPLAY_SIZE_STORAGE_KEY = 'spaarke-display-size';

/** User "Display size" setting — Default (1.0x) / Large / Extra-large. */
export type DisplaySizePreference = 'default' | 'large' | 'extra-large';

/**
 * Get the user's persisted "Display size" preference from localStorage.
 * @returns DisplaySizePreference ('default' if not set or invalid)
 */
export function getDisplaySizePreference(): DisplaySizePreference {
  try {
    const stored = localStorage.getItem(DISPLAY_SIZE_STORAGE_KEY);
    if (stored === 'default' || stored === 'large' || stored === 'extra-large') {
      return stored;
    }
  } catch {
    // Blocked or unavailable storage: default (spec NFR-03)
  }
  return 'default';
}

/**
 * Set the user's "Display size" preference in localStorage.
 *
 * Dispatches the SAME `THEME_CHANGE_EVENT` custom event the theme functions
 * use (reused, not duplicated) so any app shell already listening via
 * `setupCodePageThemeListener` / `setupThemeListener` recomputes in that same
 * callback — no second custom event or listener is introduced.
 */
export function setDisplaySizePreference(size: DisplaySizePreference): void {
  try {
    localStorage.setItem(DISPLAY_SIZE_STORAGE_KEY, size);
  } catch {
    // Blocked storage: skip the write; the change event below still fires (spec NFR-03)
  }

  window.dispatchEvent(
    new CustomEvent(THEME_CHANGE_EVENT, {
      detail: { displaySize: size },
    })
  );
}

// ============================================================================
// PCF Theme Resolution
// ============================================================================

/**
 * Get effective dark mode (PCF controls).
 *
 * The stored `spaarke-theme` value is the only input (spec FR-10): `'dark'`
 * gives true; anything else or nothing gives false (light). The URL flag, the
 * navbar colour and `context.fluentDesignLanguage` are not consulted, so a PCF
 * and a code page give the same answer for the same stored value. OS
 * `prefers-color-scheme` is not consulted either (ADR-021).
 *
 * @param context - PCF context. Unused; kept so PCF callers compile unchanged (ADR-012).
 * @returns true if dark mode should be active
 */
export function getEffectiveDarkMode(context?: unknown): boolean {
  void context; // kept so PCF callers compile unchanged (ADR-012)
  try {
    return getUserThemePreference() === 'dark';
  } catch {
    // Storage blocked or unavailable: light (NFR-03)
    return false;
  }
}

/**
 * Resolve Fluent UI theme based on effective dark mode (PCF controls)
 * @param context - PCF context. Unused; kept so PCF callers compile unchanged (ADR-012).
 * @returns Fluent UI v9 Theme (webDarkTheme or webLightTheme)
 */
export function resolveThemeWithUserPreference(context?: unknown): Theme {
  return getEffectiveDarkMode(context) ? webDarkTheme : webLightTheme;
}

// ============================================================================
// MDA Dark Mode URL Flag
// ============================================================================

/** The key of the shell's theme entry inside the `flags` parameter (`flags=themeOption=darkmode`). */
const THEME_OPTION_KEY = 'themeOption';
const THEME_OPTION_DARK_ENTRY = 'themeOption=darkmode';

/** The top-window path of a model-driven app. `applyMdaTheme` acts only here (spec FR-12). */
const MDA_PATHNAME = '/main.aspx';

/** The key of a `flags` entry: the text before its first `=`. */
function flagEntryKey(entry: string): string {
  const at = entry.indexOf('=');
  return at === -1 ? entry : entry.slice(0, at);
}

/**
 * Build the URL that puts the MDA shell in the given theme: the one implementation of the shell's dark-mode
 * URL flag (spec FR-12). Pure: it reads and writes nothing. `applyMdaTheme` calls it behind the MDA-host guard.
 *
 * The flag is `flags=themeOption=darkmode`, where `flags` holds a comma-separated list of `key=value` entries.
 * - `'dark'` sets the `themeOption=darkmode` entry (replacing any other `themeOption` entry in place, or
 *   appending it); `'light'` removes the `themeOption` entry and removes `flags` when it becomes empty.
 * - Other entries keep their order. A repeated `flags` parameter is merged into the first.
 * - The `#fragment` stays after the query. The raw text of every parameter other than `flags` is kept
 *   byte-identical: the `flags` segment is spliced in, and the query is not re-serialised.
 *
 * `sprk_ThemeMenu.js` holds a hand-synced ES5 copy, `Spaarke.Theme.buildThemeUrl`; `themeMenuUrlParity.test.ts`
 * runs one case table through both and fails when they differ. Change both together.
 *
 * The flag is undocumented and unsupported, so the shell switch is best effort.
 *
 * @param currentUrl - The absolute URL of the top window
 * @param theme - The theme to put the shell in
 * @returns The URL to navigate to, or `null` for "no change" (the flag already matches, or the input is not an absolute URL)
 */
export function buildMdaThemeUrl(currentUrl: string, theme: ThemePreference): string | null {
  try {
    void new URL(currentUrl); // only an absolute URL can be navigated to
  } catch {
    return null;
  }

  const hashAt = currentUrl.indexOf('#');
  const fragment = hashAt === -1 ? '' : currentUrl.slice(hashAt);
  const beforeFragment = hashAt === -1 ? currentUrl : currentUrl.slice(0, hashAt);
  const queryAt = beforeFragment.indexOf('?');
  const path = queryAt === -1 ? beforeFragment : beforeFragment.slice(0, queryAt);
  const rawQuery = queryAt === -1 ? '' : beforeFragment.slice(queryAt + 1);
  const segments = rawQuery === '' ? [] : rawQuery.split('&');

  // The entries of every `flags` parameter, in order, and the positions of those parameters.
  const before: string[] = [];
  const flagsAt: number[] = [];
  segments.forEach((segment, index) => {
    const params = new URLSearchParams(segment);
    if (!params.has('flags')) return;
    flagsAt.push(index);
    (params.get('flags') ?? '').split(',').forEach(entry => {
      if (entry !== '') before.push(entry);
    });
  });

  // Dark: the first `themeOption` entry becomes `themeOption=darkmode` and any other is dropped; with none, append.
  // Light: every `themeOption` entry is dropped.
  const wantDark = theme === 'dark';
  const after: string[] = [];
  let placed = false;
  before.forEach(entry => {
    if (flagEntryKey(entry) !== THEME_OPTION_KEY) {
      after.push(entry);
    } else if (wantDark && !placed) {
      after.push(THEME_OPTION_DARK_ENTRY);
      placed = true;
    }
  });
  if (wantDark && !placed) after.push(THEME_OPTION_DARK_ENTRY);

  // Already as wanted: no change, and no rewrite for an encoding difference alone.
  if (after.length === before.length && after.every((entry, index) => entry === before[index])) return null;

  // Each entry is encoded and the entries are joined with a literal comma: the list form Microsoft documents
  // (`flags=A=true,B=true`), with the "=" encoded as the existing, verified `themeOption%3Ddarkmode` is.
  const flagsSegment = after.length > 0 ? 'flags=' + after.map(entry => encodeURIComponent(entry)).join(',') : null;
  const next: string[] = [];
  segments.forEach((segment, index) => {
    if (flagsAt.indexOf(index) === -1) next.push(segment);
    else if (index === flagsAt[0] && flagsSegment !== null) next.push(flagsSegment);
  });
  if (flagsAt.length === 0 && flagsSegment !== null) {
    if (next.length > 0 && next[next.length - 1] === '') next.pop(); // a trailing "&"
    next.push(flagsSegment);
  }

  const query = next.join('&');
  return path + (query === '' ? '' : '?' + query) + fragment;
}

/**
 * Apply theme to the full MDA application by setting the dark mode URL flag on the top window and
 * reloading the page.
 *
 * This triggers a full page navigation so the MDA shell (header, nav, form chrome)
 * switches between light and dark mode. The reload also causes all embedded surfaces
 * (PCF controls, Code Pages) to re-initialize with the new theme from localStorage.
 *
 * It acts only when the top window is a model-driven app (its path is `/main.aspx`, any case). On any other
 * host (the external SPA, a standalone page, a cross-origin top) it does nothing, so a theme toggle there
 * changes the theme without a navigation (spec FR-12). It never throws.
 *
 * Call this AFTER setUserThemePreference() has updated localStorage.
 *
 * @param theme - The theme preference that was just set
 */
export function applyMdaTheme(theme: ThemePreference): void {
  try {
    const topWindow = window.top || window;
    // A cross-origin top window throws on this read: that is a non-MDA host.
    if (topWindow.location.pathname.toLowerCase() !== MDA_PATHNAME) return;

    const newUrl = buildMdaThemeUrl(topWindow.location.href, theme);
    if (newUrl !== null) topWindow.location.href = newUrl;
  } catch {
    // Cross-origin or top window not accessible — React re-render is still applied
  }
}

/**
 * The sessionStorage key under which `sprk_ThemeMenu.js` notes a record whose dialog a theme change closed
 * (owner, 2026-12-06). The ribbon script is the only writer; its `RESUME_KEY`, value shape and age limit match these,
 * and themeMenuDialogResume.test.ts runs the two together. Value: `{ entityName, entityId, theme, at }`.
 */
export const RESUME_DIALOG_RECORD_KEY = 'spaarke-theme-resume-record';
/** A noted record older than this is dropped, not reopened. */
export const RESUME_DIALOG_RECORD_MAX_AGE_MS = 30000;

/**
 * Reopen, in the standard record dialog (ADR-050 Layout 1), the record whose dialog a theme change closed.
 *
 * The Dark Mode button on a record form shown in a dialog reloads the top page into the new theme, which drops the
 * dialog; the ribbon script notes the record first. A table page reopens it from the ribbon script itself. The
 * Console has no table command bar, so it calls this once when it mounts at full page.
 *
 * The note is removed on every read. It is honoured only when well formed, at most
 * {@link RESUME_DIALOG_RECORD_MAX_AGE_MS} old, and in the theme the page is now in (a reload the user cancelled
 * leaves the old theme, so a later page never opens a stale dialog). Never throws.
 *
 * @returns True when a dialog was requested
 */
export function resumeThemeDialogRecord(): boolean {
  let raw: string | null;
  let topWindow: Window;
  try {
    topWindow = window.top || window;
    raw = topWindow.sessionStorage.getItem(RESUME_DIALOG_RECORD_KEY);
    if (raw === null) return false;
    topWindow.sessionStorage.removeItem(RESUME_DIALOG_RECORD_KEY);
  } catch {
    return false; // blocked storage or a cross-origin top
  }

  try {
    const noted = JSON.parse(raw) as { entityName?: unknown; entityId?: unknown; theme?: unknown; at?: unknown } | null;
    const record = normalizeRecordRef(noted?.entityName, noted?.entityId);
    const age = Date.now() - Number(noted?.at);
    const pageIsDark = buildMdaThemeUrl(topWindow.location.href, 'dark') === null;
    if (!record || !(age >= 0 && age <= RESUME_DIALOG_RECORD_MAX_AGE_MS) || (noted?.theme === 'dark') !== pageIsDark) {
      return false;
    }

    const navigation = getXrm('navigation')?.Navigation;
    if (!navigation?.navigateTo) return false;
    void Promise.resolve(
      navigation.navigateTo(
        { pageType: 'entityrecord', entityName: record.entityType, entityId: record.id },
        { target: 2, position: 1, width: OOB_MODAL_SIZES.record.width, height: OOB_MODAL_SIZES.record.height }
      )
    ).catch(() => {
      // The user can open the record again; nothing else depends on it
    });
    return true;
  } catch {
    return false;
  }
}

// ============================================================================
// Code Page Theme Resolution
// ============================================================================

/**
 * Resolve the Fluent UI v9 theme for a Code Page.
 *
 * The stored `spaarke-theme` value is the only input (spec FR-10): `'dark'`
 * gives `webDarkTheme`; `'light'`, a legacy `'auto'`, an unknown value or
 * nothing gives `webLightTheme`. The URL flag and the navbar colour are not
 * consulted, and neither is OS `prefers-color-scheme` (ADR-021).
 *
 * This function does NOT require a PCF `ComponentFramework.Context` and is
 * designed exclusively for Code Page wrappers.
 *
 * It also sets CSS `color-scheme` on this page's own root to match the result
 * (`applyColorScheme`, spec FR-06), so every code page that resolves its theme
 * here, on load and in `setupCodePageThemeListener`, gets native scrollbars and
 * controls in the same theme with no per-page code.
 *
 * @returns Fluent UI v9 Theme (`webDarkTheme` or `webLightTheme`)
 *
 * @example
 * ```typescript
 * import { resolveCodePageTheme } from '@spaarke/ui-components';
 * import { FluentProvider } from '@fluentui/react-components';
 *
 * const App: React.FC = () => {
 *   const [theme, setTheme] = React.useState(resolveCodePageTheme);
 *   return <FluentProvider theme={theme}>...</FluentProvider>;
 * };
 * ```
 */
export function resolveCodePageTheme(): Theme {
  const theme = resolveCodePageThemeFromSources();
  applyColorScheme(theme === webDarkTheme);
  return theme;
}

function resolveCodePageThemeFromSources(): Theme {
  try {
    return getUserThemePreference() === 'dark' ? webDarkTheme : webLightTheme;
  } catch {
    // Fallback to light theme on any error
    return webLightTheme;
  }
}

/**
 * Set CSS `color-scheme` on a root element to match the resolved Spaarke theme
 * so native scrollbars, checkboxes and selects render dark or light with it
 * (spec FR-06, finding F5).
 *
 * Writes only to the supplied `root` (default: this page's own
 * `document.documentElement`); it never reaches into a parent or top window
 * (ADR-050). A no-op when `document` is undefined; never throws.
 *
 * @param isDark - true for the dark theme, false for light
 * @param root - element to write to; defaults to `document.documentElement`
 */
export function applyColorScheme(isDark: boolean, root?: HTMLElement): void {
  try {
    const target = root ?? (typeof document !== 'undefined' ? document.documentElement : undefined);
    if (!target) return;
    target.style.colorScheme = isDark ? 'dark' : 'light';
  } catch {
    // Never throw from theme plumbing (NFR-03)
  }
}

/** Class names that set CSS `color-scheme`; see {@link getColorSchemeClassName}. */
export const COLOR_SCHEME_CLASS_NAMES = {
  dark: 'sprk-color-scheme-dark',
  light: 'sprk-color-scheme-light',
} as const;

const COLOR_SCHEME_STYLE_ELEMENT_ID = 'sprk-color-scheme-classes';

/**
 * Class name that sets CSS `color-scheme` (spec FR-06), for a PCF host's `FluentProvider` `className`.
 *
 * A PCF on a model-driven form does not own the page root (the platform does), so the scheme has to sit on the
 * provider. It must be a class, not an inline `style`: Fluent copies the provider's class names, but not its style,
 * to every dialog, menu, popover and listbox it portals to `<body>` (`applyStylesToPortals`). With an inline style the
 * native controls in those portals (a date input, scrollbars) drew in the light scheme in Dark (task 046, D-046-1).
 *
 * The two rules are injected once per document; no hook, so a class-based `ReactControl` can call it in
 * `updateView`. Never throws (NFR-03).
 *
 * @param isDark - the resolved choice; defaults to the stored Spaarke choice (FR-10 rule)
 * @param doc - document to inject the rules into; defaults to the current `document`
 */
export function getColorSchemeClassName(isDark: boolean = getUserThemePreference() === 'dark', doc?: Document): string {
  try {
    const target = doc ?? (typeof document !== 'undefined' ? document : undefined);
    if (target && !target.getElementById(COLOR_SCHEME_STYLE_ELEMENT_ID)) {
      const style = target.createElement('style');
      style.id = COLOR_SCHEME_STYLE_ELEMENT_ID;
      style.textContent =
        `.${COLOR_SCHEME_CLASS_NAMES.dark}{color-scheme:dark}` +
        `.${COLOR_SCHEME_CLASS_NAMES.light}{color-scheme:light}`;
      // A document built without a <head> has none (`document.head` is typed non-null); use the root element then.
      (target.querySelector('head') ?? target.documentElement).appendChild(style);
    }
    // eslint-disable-next-line no-restricted-syntax -- NFR-03: theme plumbing never throws; the class name is still returned and only the injected rule is missing
  } catch {
    // Never throw from theme plumbing (NFR-03); the class name is still returned
  }
  return isDark ? COLOR_SCHEME_CLASS_NAMES.dark : COLOR_SCHEME_CLASS_NAMES.light;
}

// ============================================================================
// PCF Event Listeners
// ============================================================================

export interface ThemeChangeHandler {
  (isDark: boolean): void;
}

/**
 * Set up theme change listeners for PCF controls
 *
 * Listens for:
 * - localStorage changes from other tabs
 * - Custom events from same-tab theme menu
 *
 * OS `prefers-color-scheme` changes are intentionally NOT listened to — ADR-021
 * requires the Spaarke theme system (not the OS) to control all UI surfaces.
 *
 * @param onChange - Callback when theme changes
 * @param context - PCF context. Unused for resolution; kept so PCF callers compile unchanged (ADR-012).
 * @returns Cleanup function to remove listeners
 */
export function setupThemeListener(onChange: ThemeChangeHandler, context?: unknown): () => void {
  const handleStorageChange = (event: StorageEvent) => {
    if (event.key === THEME_STORAGE_KEY) {
      onChange(getEffectiveDarkMode(context));
    }
  };

  const handleThemeEvent = () => {
    onChange(getEffectiveDarkMode(context));
  };

  // Add listeners
  window.addEventListener('storage', handleStorageChange);
  window.addEventListener(THEME_CHANGE_EVENT, handleThemeEvent);

  // Return cleanup function
  return () => {
    window.removeEventListener('storage', handleStorageChange);
    window.removeEventListener(THEME_CHANGE_EVENT, handleThemeEvent);
  };
}

// ============================================================================
// Code Page Event Listeners
// ============================================================================

/**
 * Callback signature for Code Page theme change events.
 *
 * @param theme - The newly resolved Fluent UI v9 Theme
 */
export type CodePageThemeChangeHandler = (theme: Theme) => void;

/**
 * Set up listeners for theme changes relevant to Code Pages.
 *
 * Listens for:
 * - **localStorage changes** from other tabs (`storage` event on the `spaarke-theme`
 *   OR `spaarke-display-size` key — P0.5/FR-06: the SAME listener also drives the
 *   app-shell `uiScale` recompute so no second listener is needed for Display size)
 * - **Same-tab changes** (`spaarke-theme-change` custom event from the theme menu
 *   OR `setDisplaySizePreference()` — both dispatch the SAME event)
 *
 * OS `prefers-color-scheme` changes are intentionally NOT listened to — ADR-021
 * requires the Spaarke theme system (not the OS) to control all UI surfaces.
 *
 * @param onChange - Callback invoked with the newly resolved theme. Callers that
 *   also need to recompute `uiScale` (spec FR-06) do so in this SAME callback —
 *   see `hooks/useUiScale.ts` — rather than registering a second listener.
 * @returns Cleanup function to remove all listeners
 *
 * @example
 * ```typescript
 * import { resolveCodePageTheme, setupCodePageThemeListener } from '@spaarke/ui-components';
 *
 * const App: React.FC = () => {
 *   const [theme, setTheme] = React.useState(resolveCodePageTheme);
 *
 *   React.useEffect(() => {
 *     const cleanup = setupCodePageThemeListener(setTheme);
 *     return cleanup;
 *   }, []);
 *
 *   return <FluentProvider theme={theme}>...</FluentProvider>;
 * };
 * ```
 */
export function setupCodePageThemeListener(onChange: CodePageThemeChangeHandler): () => void {
  const resolveAndNotify = () => {
    onChange(resolveCodePageTheme());
  };

  // Listen for localStorage changes from other tabs — both the theme key AND
  // the Display-size key (P0.5/FR-06) recompute through this SAME handler.
  const handleStorageChange = (event: StorageEvent) => {
    if (event.key === THEME_STORAGE_KEY || event.key === DISPLAY_SIZE_STORAGE_KEY) {
      resolveAndNotify();
    }
  };

  // Listen for same-tab custom theme change events
  const handleThemeEvent = () => {
    resolveAndNotify();
  };

  window.addEventListener('storage', handleStorageChange);
  window.addEventListener(THEME_CHANGE_EVENT, handleThemeEvent);

  return () => {
    window.removeEventListener('storage', handleStorageChange);
    window.removeEventListener(THEME_CHANGE_EVENT, handleThemeEvent);
  };
}

// ============================================================================
// Dataverse Theme Persistence (Cross-Device Sync)
// ============================================================================

/**
 * Minimal WebApi interface for theme persistence.
 * Compatible with both Xrm.WebApi and BFF API adapters (ADR-012).
 */
export interface IThemeWebApi {
  retrieveMultipleRecords(
    entityType: string,
    options: string,
    maxPageSize?: number
  ): Promise<{ entities: Record<string, unknown>[] }>;
  createRecord(entityType: string, data: Record<string, unknown>): Promise<{ id: string }>;
  // The result is never read. `unknown`, not `void`: Xrm.WebApi and LegalWorkspace's IWebApi
  // resolve to `{ id }`, and Promise<{ id }> is not assignable to Promise<void>.
  updateRecord(entityType: string, id: string, data: Record<string, unknown>): Promise<unknown>;
}

const LOG_PREFIX = '[Spaarke.Theme]';

/** Any GUID inside text, so an error message that echoes the query never reaches the log with a user id in it. */
const GUID_IN_TEXT = /\{?[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\}?/gi;

/** One `console.warn` for a failed sync or persist (spec NFR-03). The text never includes a GUID. Never throws. */
function warnThemeSync(operation: 'sync' | 'persist', detail: unknown): void {
  try {
    const raw = detail instanceof Error ? detail.message : String(detail);
    console.warn(`${LOG_PREFIX} Theme ${operation} failed: ${raw.replace(GUID_IN_TEXT, '[id]')}`);
  } catch {
    // Logging must not throw either
  }
}

/** `userId` as a bare lower-case systemuser GUID (the shared `normalizeRecordRef` rule), or `undefined` when invalid. */
function validUserId(userId: unknown): string | undefined {
  return normalizeRecordRef('systemuser', userId)?.id;
}

/**
 * Sync theme preference from Dataverse to localStorage.
 *
 * Reads the user's ThemePreference row from `sprk_userpreferences` with its
 * `modifiedon`. The newer of Dataverse and local wins (spec FR-11): with no
 * local change stamp a valid Dataverse value wins; with a stamp it wins only
 * if `modifiedon` is later. A winning value that differs from local updates
 * localStorage, sets the stamp to `modifiedon` and dispatches a theme change
 * event so all listening surfaces re-render. A Dataverse `'auto'` (written
 * before Auto was removed) reads as `'light'` (spec FR-09).
 *
 * Never writes to Dataverse (no echo). Server `modifiedon` vs client stamp
 * clock skew is accepted, not corrected.
 *
 * Designed to run async on page load — never blocks rendering. Never throws (spec NFR-03): an invalid
 * `userId` makes no WebApi call, and a failed query keeps the local value; each logs one `[Spaarke.Theme]` warning.
 *
 * @param webApi - WebApi interface (Xrm.WebApi or adapter)
 * @param userId - Current user's systemuser GUID (any case, braces allowed; validated before the query)
 */
export async function syncThemeFromDataverse(webApi: IThemeWebApi, userId: string): Promise<void> {
  const user = validUserId(userId);
  if (user === undefined) {
    warnThemeSync('sync', 'invalid user id');
    return;
  }
  try {
    const select = `${USER_PREFERENCES_ID},sprk_preferencevalue,modifiedon`;
    const filter = `${USER_PREFERENCES_USER_FILTER} eq ${user} and sprk_preferencetype eq ${PREFERENCE_TYPE_THEME}`;
    const query = `?$select=${select}&$filter=${filter}&$top=1`;

    const result = await webApi.retrieveMultipleRecords(USER_PREFERENCES_ENTITY, query, 1);

    if (result.entities.length > 0) {
      const row = result.entities[0];
      const dvValue = row.sprk_preferencevalue as string;
      if (dvValue === 'dark' || dvValue === 'light' || dvValue === 'auto') {
        const dvTheme: ThemePreference = dvValue === 'dark' ? 'dark' : 'light';
        const modifiedAt = typeof row.modifiedon === 'string' ? Date.parse(row.modifiedon) : NaN;
        const localChangedAt = getThemeChangedAt();
        // With a local stamp, Dataverse wins only when it is strictly newer (NaN never is).
        if (localChangedAt !== null && !(modifiedAt > localChangedAt)) return;
        if (dvTheme !== getUserThemePreference()) {
          // Dataverse wins — update localStorage (stamp = modifiedon) and notify listeners
          storeThemePreference(dvTheme, Number.isFinite(modifiedAt) ? modifiedAt : Date.now());
        }
      }
    }
  } catch (error) {
    // Dataverse unavailable — fall back to localStorage, with one warning
    warnThemeSync('sync', error);
  }
}

/**
 * Persist theme preference to Dataverse for cross-device sync.
 *
 * Creates or updates the user's ThemePreference record in sprk_userpreferences.
 * Runs async after user changes theme — never blocks the UI. Never throws (spec NFR-03): an invalid
 * `userId` makes no WebApi call, and a rejected query, update or create is caught; each logs one
 * `[Spaarke.Theme]` warning and localStorage keeps the preference.
 *
 * @param webApi - WebApi interface (Xrm.WebApi or adapter)
 * @param userId - Current user's systemuser GUID (any case, braces allowed; validated before the query)
 * @param theme - The theme preference to persist
 */
export async function persistThemeToDataverse(
  webApi: IThemeWebApi,
  userId: string,
  theme: ThemePreference
): Promise<void> {
  const user = validUserId(userId);
  if (user === undefined) {
    warnThemeSync('persist', 'invalid user id');
    return;
  }
  try {
    // Check if a preference record already exists
    const select = USER_PREFERENCES_ID;
    const filter = `${USER_PREFERENCES_USER_FILTER} eq ${user} and sprk_preferencetype eq ${PREFERENCE_TYPE_THEME}`;
    const query = `?$select=${select}&$filter=${filter}&$top=1`;

    const result = await webApi.retrieveMultipleRecords(USER_PREFERENCES_ENTITY, query, 1);

    if (result.entities.length > 0) {
      // Update existing record
      const id = result.entities[0][USER_PREFERENCES_ID] as string;
      await webApi.updateRecord(USER_PREFERENCES_ENTITY, id, {
        sprk_preferencevalue: theme,
      });
    } else {
      // Create new preference record
      await webApi.createRecord(USER_PREFERENCES_ENTITY, {
        sprk_preferencetype: PREFERENCE_TYPE_THEME,
        sprk_preferencevalue: theme,
        [USER_PREFERENCES_USER_BIND]: `/systemusers(${user})`,
      });
    }
  } catch (error) {
    // Dataverse unavailable — localStorage still has the preference; one warning
    warnThemeSync('persist', error);
  }
}
