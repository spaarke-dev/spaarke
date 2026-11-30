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
 *   detectDarkModeFromUrl(), detectDarkModeFromNavbar(),
 *   getDisplaySizePreference(), setDisplaySizePreference()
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

export type ThemePreference = 'light' | 'dark' | 'auto';

// ============================================================================
// Storage Functions
// ============================================================================

/**
 * Get user's theme preference from localStorage
 * @returns ThemePreference ('auto' if not set)
 */
export function getUserThemePreference(): ThemePreference {
  const stored = localStorage.getItem(THEME_STORAGE_KEY);
  if (stored === 'light' || stored === 'dark' || stored === 'auto') {
    return stored;
  }
  return 'auto';
}

/**
 * Set user's theme preference in localStorage
 * Dispatches custom event for same-tab listeners
 */
export function setUserThemePreference(theme: ThemePreference): void {
  localStorage.setItem(THEME_STORAGE_KEY, theme);

  window.dispatchEvent(
    new CustomEvent(THEME_CHANGE_EVENT, {
      detail: { theme },
    })
  );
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
// Detection Utilities
// ============================================================================

/**
 * Detect dark mode from URL `flags` parameter.
 *
 * Code Pages opened via `Xrm.Navigation.navigateTo` can receive a `flags`
 * query parameter containing `themeOption=dark` or `themeOption=light`.
 *
 * @returns `true` if dark, `false` if light, `null` if not specified
 */
export function detectDarkModeFromUrl(): boolean | null {
  try {
    const params = new URLSearchParams(window.location.search);

    // Check `flags` param (URL-encoded key=value pairs separated by &)
    const flags = params.get('flags');
    if (flags) {
      const decoded = decodeURIComponent(flags);
      const flagPairs = new URLSearchParams(decoded);
      const themeOption = flagPairs.get('themeOption');
      // Accept both `dark` and the legacy `darkmode` token — the MDA writer
      // (MDA_DARK_MODE_FLAG) emits `themeOption=darkmode` while callers like the
      // wizard-page navigate flow emit `themeOption=dark`. Tolerate both so
      // writer/reader always agree (VHVU-020 token normalization).
      if (themeOption === 'dark' || themeOption === 'darkmode') return true;
      if (themeOption === 'light') return false;
    }

    // Also check a direct `theme` param as a convenience fallback
    const directTheme = params.get('theme');
    if (directTheme === 'dark') return true;
    if (directTheme === 'light') return false;
  } catch {
    // URL parsing failed
  }
  return null;
}

/**
 * Detect dark mode from the Dataverse navbar background color.
 *
 * When a UI surface is embedded in a model-driven app, the parent frame
 * contains a navbar element whose computed background color indicates the
 * current Dataverse theme. Checks current document first, then parent frame.
 *
 * @returns `true` if dark, `false` if light, `null` if navbar not found or color unrecognized
 */
export function detectDarkModeFromNavbar(): boolean | null {
  try {
    // Check current document first
    let navbar = document.querySelector('[data-id="navbar-container"]');

    // Try parent frame if in an iframe (Code Pages often run in iframes)
    if (!navbar && window.parent && window.parent !== window) {
      try {
        navbar = window.parent.document.querySelector('[data-id="navbar-container"]');
      } catch {
        // Cross-origin access denied — expected in some environments
      }
    }

    if (navbar) {
      const bgColor = window.getComputedStyle(navbar).backgroundColor;
      // Known Dataverse navbar colors
      if (bgColor === 'rgb(10, 10, 10)') return true; // Dark mode
      if (bgColor === 'rgb(240, 240, 240)') return false; // Light mode

      // Luminance-based fallback for custom navbar colors
      const match = bgColor.match(/rgb\((\d+),\s*(\d+),\s*(\d+)\)/);
      if (match) {
        const r = parseInt(match[1], 10);
        const g = parseInt(match[2], 10);
        const b = parseInt(match[3], 10);
        // Relative luminance approximation (ITU-R BT.601)
        const luminance = 0.299 * r + 0.587 * g + 0.114 * b;
        return luminance < 128;
      }
    }
  } catch {
    // DOM access failed
  }
  return null;
}

// ============================================================================
// PCF Theme Resolution
// ============================================================================

/**
 * Get effective dark mode considering all sources (PCF controls).
 *
 * Priority:
 * 1. localStorage (user's explicit preference)
 * 2. URL flags (`themeOption=dark|darkmode|light`) — the switch the Spaarke Dark Mode command sets
 *    (`applyMdaTheme`). Before the context because a STANDARD control's `fluentDesignLanguage.isDarkTheme` reads
 *    false in that dark mode, so the context alone kept TrackingFieldTrio light (owner test 2026-10-07); code pages
 *    already used this order (`resolveCodePageTheme`).
 * 3. Power Platform context (fluentDesignLanguage.isDarkTheme)
 * 4. DOM navbar detection
 *
 * Defaults to false (light mode) when no preference is found.
 * OS `prefers-color-scheme` is intentionally NOT consulted — ADR-021 requires
 * the Spaarke theme system (not the OS) to control all UI surfaces.
 *
 * @param context - PCF context (optional)
 * @returns true if dark mode should be active
 */
export function getEffectiveDarkMode(context?: unknown): boolean {
  const preference = getUserThemePreference();

  // Explicit user choice
  if (preference === 'dark') return true;
  if (preference === 'light') return false;

  // Auto mode: the URL flag the Spaarke Dark Mode command sets, then the Power Platform context.
  const urlDark = detectDarkModeFromUrl();
  if (urlDark !== null) return urlDark;

  const ctx = context as { fluentDesignLanguage?: { isDarkTheme?: boolean } } | undefined;
  if (ctx?.fluentDesignLanguage?.isDarkTheme !== undefined) {
    return ctx.fluentDesignLanguage.isDarkTheme;
  }

  // Navbar DOM detection
  const navbarDark = detectDarkModeFromNavbar();
  if (navbarDark !== null) return navbarDark;

  // Default: light mode (OS prefers-color-scheme is intentionally NOT consulted)
  return false;
}

/**
 * Resolve Fluent UI theme based on effective dark mode (PCF controls)
 * @param context - PCF context (optional)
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
    } else if ((theme === 'light' || theme === 'auto') && hasDarkFlag) {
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
 * Resolve the Fluent UI v9 theme for a Code Page using the 3-level cascade.
 *
 * Priority:
 * 1. **localStorage** (`spaarke-theme` key) - user's explicit dark/light choice
 * 2. **URL flags** (`flags` param with `themeOption=dark|light`)
 * 3. **Navbar DOM** - reads Dataverse navbar background-color luminance
 *
 * Falls back to **light theme** when no preference is found.
 * OS `prefers-color-scheme` is NOT consulted — ADR-021 requires the Spaarke
 * theme system to control all UI surfaces, not the operating system.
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
    // 1. localStorage user preference
    const preference = getUserThemePreference();
    if (preference === 'dark') return webDarkTheme;
    if (preference === 'light') return webLightTheme;

    // 2. URL flags parameter
    const urlDark = detectDarkModeFromUrl();
    if (urlDark !== null) return urlDark ? webDarkTheme : webLightTheme;

    // 3. Navbar DOM color detection
    const navbarDark = detectDarkModeFromNavbar();
    if (navbarDark !== null) return navbarDark ? webDarkTheme : webLightTheme;

    // Default: light theme (OS prefers-color-scheme is intentionally NOT consulted)
    return webLightTheme;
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
 * @param context - PCF context (optional, for re-evaluating effective theme)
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
 * Reads the user's ThemePreference from sprk_userpreference. If it differs
 * from the current localStorage value, updates localStorage and dispatches
 * a theme change event so all listening surfaces re-render.
 *
 * Designed to run async on page load — never blocks rendering.
 * Silently no-ops if Dataverse is unavailable.
 *
 * @param webApi - WebApi interface (Xrm.WebApi or adapter)
 * @param userId - Current user's systemuser GUID
 */
export async function syncThemeFromDataverse(webApi: IThemeWebApi, userId: string): Promise<void> {
  try {
    const select = 'sprk_userpreferenceid,sprk_preferencevalue';
    const filter = `_sprk_user_value eq ${userId} and sprk_preferencetype eq ${PREFERENCE_TYPE_THEME}`;
    const query = `?$select=${select}&$filter=${filter}&$top=1`;

    const result = await webApi.retrieveMultipleRecords('sprk_userpreference', query, 1);

    if (result.entities.length > 0) {
      const dvTheme = result.entities[0].sprk_preferencevalue as string;
      if (dvTheme === 'dark' || dvTheme === 'light' || dvTheme === 'auto') {
        const current = getUserThemePreference();
        if (dvTheme !== current) {
          // Dataverse wins — update localStorage and notify listeners
          setUserThemePreference(dvTheme);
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
 * Creates or updates the user's ThemePreference record in sprk_userpreference.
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
    const select = 'sprk_userpreferenceid';
    const filter = `_sprk_user_value eq ${userId} and sprk_preferencetype eq ${PREFERENCE_TYPE_THEME}`;
    const query = `?$select=${select}&$filter=${filter}&$top=1`;

    const result = await webApi.retrieveMultipleRecords('sprk_userpreference', query, 1);

    if (result.entities.length > 0) {
      // Update existing record
      const id = result.entities[0].sprk_userpreferenceid as string;
      await webApi.updateRecord('sprk_userpreference', id, {
        sprk_preferencevalue: theme,
      });
    } else {
      // Create new preference record
      await webApi.createRecord('sprk_userpreference', {
        sprk_preferencetype: PREFERENCE_TYPE_THEME,
        sprk_preferencevalue: theme,
        'sprk_User@odata.bind': `/systemusers(${userId})`,
      });
    }
  } catch {
    // Dataverse unavailable — localStorage still has the preference
  }
}
