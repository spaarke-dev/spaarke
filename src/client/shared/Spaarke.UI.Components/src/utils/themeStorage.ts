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
 * @returns ThemePreference ('light' unless 'dark' is stored)
 */
export function getUserThemePreference(): ThemePreference {
  return localStorage.getItem(THEME_STORAGE_KEY) === 'dark' ? 'dark' : 'light';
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

/** Store the theme and its change stamp, then notify same-tab listeners. */
function storeThemePreference(theme: ThemePreference, changedAt: number): void {
  localStorage.setItem(THEME_STORAGE_KEY, theme);
  try {
    localStorage.setItem(THEME_CHANGED_AT_KEY, String(changedAt));
  } catch {
    // Blocked storage: no stamp, which reads as "no stamp" on the next sync (spec FR-11)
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
  const stored = localStorage.getItem(DISPLAY_SIZE_STORAGE_KEY);
  if (stored === 'default' || stored === 'large' || stored === 'extra-large') {
    return stored;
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
  localStorage.setItem(DISPLAY_SIZE_STORAGE_KEY, size);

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
// eslint-disable-next-line @typescript-eslint/no-unused-vars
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

const MDA_DARK_MODE_FLAG = 'flags=themeOption%3Ddarkmode';

/**
 * Apply theme to the full MDA application by manipulating the dark mode URL flag
 * and reloading the page.
 *
 * This triggers a full page navigation so the MDA shell (header, nav, form chrome)
 * switches between light and dark mode. The reload also causes all embedded surfaces
 * (PCF controls, Code Pages) to re-initialize with the new theme from localStorage.
 *
 * Call this AFTER setUserThemePreference() has updated localStorage.
 *
 * @param theme - The theme preference that was just set
 */
export function applyMdaTheme(theme: ThemePreference): void {
  try {
    const topWindow = window.top || window;
    const currentUrl = topWindow.location.href;
    const hasDarkFlag = currentUrl.indexOf(MDA_DARK_MODE_FLAG) !== -1;

    if (theme === 'dark' && !hasDarkFlag) {
      const separator = currentUrl.indexOf('?') !== -1 ? '&' : '?';
      topWindow.location.href = currentUrl + separator + MDA_DARK_MODE_FLAG;
    } else if (theme !== 'dark' && hasDarkFlag) {
      topWindow.location.href = currentUrl
        .replace('&' + MDA_DARK_MODE_FLAG, '')
        .replace('?' + MDA_DARK_MODE_FLAG + '&', '?')
        .replace('?' + MDA_DARK_MODE_FLAG, '');
    }
    // If flag already matches theme, no reload needed
  } catch {
    // Cross-origin or top window not accessible — React re-render is still applied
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
 * Designed to run async on page load — never blocks rendering.
 * Silently no-ops if Dataverse is unavailable.
 *
 * @param webApi - WebApi interface (Xrm.WebApi or adapter)
 * @param userId - Current user's systemuser GUID
 */
export async function syncThemeFromDataverse(webApi: IThemeWebApi, userId: string): Promise<void> {
  try {
    const select = `${USER_PREFERENCES_ID},sprk_preferencevalue,modifiedon`;
    const filter = `${USER_PREFERENCES_USER_FILTER} eq ${userId} and sprk_preferencetype eq ${PREFERENCE_TYPE_THEME}`;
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
  } catch {
    // Dataverse unavailable — silently fall back to localStorage
  }
}

/**
 * Persist theme preference to Dataverse for cross-device sync.
 *
 * Creates or updates the user's ThemePreference record in sprk_userpreferences.
 * Runs async after user changes theme — never blocks the UI.
 * Silently no-ops if Dataverse is unavailable.
 *
 * @param webApi - WebApi interface (Xrm.WebApi or adapter)
 * @param userId - Current user's systemuser GUID
 * @param theme - The theme preference to persist
 */
export async function persistThemeToDataverse(
  webApi: IThemeWebApi,
  userId: string,
  theme: ThemePreference
): Promise<void> {
  try {
    // Check if a preference record already exists
    const select = USER_PREFERENCES_ID;
    const filter = `${USER_PREFERENCES_USER_FILTER} eq ${userId} and sprk_preferencetype eq ${PREFERENCE_TYPE_THEME}`;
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
        [USER_PREFERENCES_USER_BIND]: `/systemusers(${userId})`,
      });
    }
  } catch {
    // Dataverse unavailable — localStorage still has the preference
  }
}
