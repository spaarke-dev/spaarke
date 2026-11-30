import { useState, useEffect, useCallback } from 'react';
import { Theme, webDarkTheme } from '@fluentui/react-components';
import {
  setUserThemePreference,
  resolveCodePageTheme,
  setupCodePageThemeListener,
  applyMdaTheme,
} from '../utils/themeStorage';

/**
 * DarkLightMode exposed to consumers: Light or Dark only (spec FR-09).
 */
export type DarkLightMode = 'light' | 'dark';

export interface IUseThemeResult {
  theme: Theme;
  themeMode: DarkLightMode;
  setDarkLightMode: (mode: DarkLightMode) => void;
}

/**
 * React hook for theme management in Code Pages and workspace SPAs.
 *
 * Delegates to shared theme utilities:
 * - setUserThemePreference() for localStorage
 * - resolveCodePageTheme() for Fluent UI v9 theme resolution
 * - setupCodePageThemeListener() for cross-tab and same-tab change events
 *
 * The theme comes from the stored `spaarke-theme` value only (spec FR-10):
 * `'dark'` is dark, anything else or nothing is light. `themeMode` is derived
 * from the same resolved `theme`, so the two cannot disagree (a toggle always
 * shows the mode actually rendered).
 *
 * OS `prefers-color-scheme` is intentionally NOT consulted (ADR-021).
 */
export function useTheme(): IUseThemeResult {
  const [theme, setTheme] = useState<Theme>(resolveCodePageTheme);
  const themeMode: DarkLightMode = theme === webDarkTheme ? 'dark' : 'light';

  const setDarkLightMode = useCallback((mode: DarkLightMode) => {
    setUserThemePreference(mode);
    // Apply to MDA shell — triggers full page reload with dark mode URL flag.
    // After reload, all surfaces re-initialize from localStorage.
    applyMdaTheme(mode);
    // If applyMdaTheme didn't reload (flag already matched), update React state
    setTheme(resolveCodePageTheme());
  }, []);

  useEffect(() => {
    const cleanup = setupCodePageThemeListener((newTheme: Theme) => {
      setTheme(newTheme);
    });
    return cleanup;
  }, []);

  return { theme, themeMode, setDarkLightMode };
}
