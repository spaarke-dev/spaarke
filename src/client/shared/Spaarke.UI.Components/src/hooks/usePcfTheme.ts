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
 * `color-scheme` (FR-06) is returned as a class, not an inline style. Fluent
 * copies the provider's class names, but not its `style`, to every portal it
 * opens (dialogs, menus, popovers, listboxes: `applyStylesToPortals`). On a
 * model-driven form the document root belongs to the platform, so a portal only
 * gets the scheme from that class; with an inline style the native controls
 * inside a Spaarke dialog (date input, scrollbars) drew in the light scheme in
 * Dark (task 046, D-046-1).
 *
 * @example
 *   const { theme, colorSchemeClassName } = usePcfTheme(context);
 *   <FluentProvider theme={theme} className={colorSchemeClassName}>
 */
import { useEffect, useState } from 'react';
import { makeStyles, Theme, webDarkTheme, webLightTheme } from '@fluentui/react-components';
import { getEffectiveDarkMode, setupThemeListener } from '../utils/themeStorage';

export interface UsePcfThemeResult {
  /** `webDarkTheme` when the stored choice is dark, otherwise `webLightTheme`. */
  theme: Theme;
  /** True when the stored choice is dark. */
  isDark: boolean;
  /**
   * Class that sets CSS `color-scheme` to `dark` or `light`. Put it on the host's
   * `FluentProvider` (`className`) so the provider root and every Fluent portal it
   * opens carry the scheme.
   */
  colorSchemeClassName: string;
}

const useColorSchemeStyles = makeStyles({
  dark: { colorScheme: 'dark' },
  light: { colorScheme: 'light' },
});

export function usePcfTheme(context?: unknown): UsePcfThemeResult {
  const [isDark, setIsDark] = useState<boolean>(() => getEffectiveDarkMode(context));

  useEffect(() => {
    return setupThemeListener(dark => setIsDark(dark), context);
  }, [context]);

  const colorSchemeStyles = useColorSchemeStyles();
  return {
    theme: isDark ? webDarkTheme : webLightTheme,
    isDark,
    colorSchemeClassName: isDark ? colorSchemeStyles.dark : colorSchemeStyles.light,
  };
}
