/**
 * useEmailDarkColours (spaarke-mda-darkmode-theme-r3 · task 014)
 *
 * Tells an email-body renderer whether it is on the dark theme and, if so, which theme colours the body is drawn with:
 * `EmailDarkColours` in dark mode, `null` in light mode. A renderer passes the result to `adaptEmailColoursForDark`
 * (null means "leave the HTML untouched").
 *
 * How dark is decided: the stored Spaarke choice (`spaarke-theme`) through `getEffectiveDarkMode` / `setupThemeListener`,
 * the same source `useTheme` and `usePcfTheme` read, so a code page, a PCF and a widget agree. It is NOT read from the
 * nearest FluentProvider: Fluent keeps the provider's theme in `ThemeContext_unstable` (package
 * `@fluentui/react-shared-contexts`), which `@fluentui/react-components` does not re-export; importing it here would
 * create a second copy of that context in a bundle that aliases this library to source, so it would read `undefined`
 * silently. `useTheme()` is not used either: it calls `resolveCodePageTheme()` which sets the document colour scheme (a
 * side effect per message row). The colour VALUES are the `webDarkTheme` tokens, never literals (ADR-021).
 * No `prefers-color-scheme`.
 *
 * The result has a stable identity (module constants), so it is safe as a `useMemo` dependency.
 */
import { useEffect, useState } from 'react';
import { webDarkTheme } from '@fluentui/react-components';
import { getEffectiveDarkMode, setupThemeListener } from '../utils/themeStorage';
import type { EmailDarkColours } from '../utils/adaptEmailColoursForDark';

const DARK_EMAIL_COLOURS: EmailDarkColours = {
  background: webDarkTheme.colorNeutralBackground1,
  foreground: webDarkTheme.colorNeutralForeground1,
  link: webDarkTheme.colorBrandForegroundLink,
};

export function useEmailDarkColours(): EmailDarkColours | null {
  const [isDark, setIsDark] = useState<boolean>(() => getEffectiveDarkMode());

  useEffect(() => {
    // Re-read once on mount (a change between the first render and this effect) and follow later changes.
    setIsDark(getEffectiveDarkMode());
    return setupThemeListener(dark => setIsDark(dark));
  }, []);

  return isDark ? DARK_EMAIL_COLOURS : null;
}
