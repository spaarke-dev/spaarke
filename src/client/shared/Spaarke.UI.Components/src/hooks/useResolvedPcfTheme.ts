/**
 * useResolvedPcfTheme — live Fluent theme for a PCF React host that resolves its own theme (#2866).
 *
 * `usePcfTheme` covers a host whose theme is the stored light/dark choice. A host that also honours the OS
 * high-contrast mode (RecordHeader, RecordSection) passes its own resolver instead, and this hook re-runs it:
 *   - on first render (lazily, so there is no flash);
 *   - on a stored theme change (`setupThemeListener`: same-tab `spaarke-theme-change` event, cross-tab `storage`
 *     event, Power Apps context);
 *   - when the `(forced-colors: active)` media query changes, which the shared listener does not cover.
 * Both listeners are removed on unmount and re-subscribed when `context` (or `resolve`) changes. Where
 * `window.matchMedia` is missing, only the shared listener runs.
 *
 * Source: the identical effect RecordHeaderHost and RecordSectionHost each carried. The resolver stays with the
 * host, because the hosts' high-contrast checks differ.
 *
 * React 16-safe (ADR-022): `useState` and `useEffect` only. `context` is typed `unknown` so the hook names no
 * `ComponentFramework` type (ADR-012). Pass a module-level `resolve` (a new function each render re-subscribes).
 *
 * @example
 *   function resolveTheme(context?: unknown): Theme {
 *     return isHighContrast() ? teamsHighContrastTheme : resolveThemeWithUserPreference(context);
 *   }
 *   const theme = useResolvedPcfTheme(resolveTheme, context);
 *   <FluentProvider theme={theme} className={getColorSchemeClassName()}>
 */
import { useEffect, useState } from 'react';
import type { Theme } from '@fluentui/react-components';
import { setupThemeListener } from '../utils/themeStorage';

/** The `matchMedia` query whose changes re-resolve the theme. */
export const FORCED_COLORS_QUERY = '(forced-colors: active)';

export function useResolvedPcfTheme(resolve: (context?: unknown) => Theme, context?: unknown): Theme {
  const [theme, setTheme] = useState<Theme>(() => resolve(context));

  useEffect(() => {
    const update = (): void => setTheme(resolve(context));
    // Shared listener covers localStorage + custom event + Power Apps context.
    const cleanupShared = setupThemeListener(update, context);

    // High-contrast media-query listener (not covered by the shared listener).
    let hcQuery: MediaQueryList | null = null;
    try {
      hcQuery = window.matchMedia(FORCED_COLORS_QUERY);
      hcQuery.addEventListener('change', update);
      // eslint-disable-next-line no-restricted-syntax -- deliberate: without matchMedia only the shared listener runs (see header)
    } catch {
      // matchMedia unavailable
    }

    return () => {
      cleanupShared();
      if (hcQuery) hcQuery.removeEventListener('change', update);
    };
  }, [resolve, context]);

  return theme;
}
