/**
 * usePcfTheme — live Fluent theme for a PCF control's React host (spec FR-16).
 *
 * Composes the two shared primitives in `utils/themeStorage`: the initial state
 * comes synchronously from `getEffectiveDarkMode` (NFR-01, no flash), and an
 * effect subscribes `setupThemeListener` (same-tab `spaarke-theme-change` event
 * and cross-tab `storage` event) and returns its cleanup. So a theme change in
 * another tab, or from the ribbon theme menu, re-renders the control without a
 * reload. Source: the inline block in `MatterHeaderHost.tsx`, minus its
 * high-contrast handling (out of scope here).
 *
 * React 16-safe (ADR-022): `useState` and `useEffect` only. `context` is typed
 * `unknown` so the hook names no `ComponentFramework` type (ADR-012); it is
 * passed through to the primitives, which do not use it for resolution.
 *
 * @example
 *   const { theme, isDark } = usePcfTheme(context);
 *   <FluentProvider theme={theme} style={{ colorScheme: isDark ? 'dark' : 'light' }}>
 */
import { useEffect, useState } from 'react';
import { Theme, webDarkTheme, webLightTheme } from '@fluentui/react-components';
import { getEffectiveDarkMode, setupThemeListener } from '../utils/themeStorage';

export interface UsePcfThemeResult {
  /** `webDarkTheme` when the stored choice is dark, otherwise `webLightTheme`. */
  theme: Theme;
  /** True when the stored choice is dark. Use it for the FluentProvider's `colorScheme`. */
  isDark: boolean;
}

export function usePcfTheme(context?: unknown): UsePcfThemeResult {
  const [isDark, setIsDark] = useState<boolean>(() => getEffectiveDarkMode(context));

  useEffect(() => {
    return setupThemeListener(dark => setIsDark(dark), context);
  }, [context]);

  return { theme: isDark ? webDarkTheme : webLightTheme, isDark };
}
