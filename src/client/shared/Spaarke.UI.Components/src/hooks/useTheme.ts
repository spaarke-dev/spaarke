import { useState, useEffect, useCallback, useRef } from 'react';
import { Theme, webDarkTheme } from '@fluentui/react-components';
import {
  setUserThemePreference,
  getUserThemePreference,
  resolveCodePageTheme,
  setupCodePageThemeListener,
  applyMdaTheme,
  syncThemeFromDataverse,
  persistThemeToDataverse,
  IThemeWebApi,
  ThemePreference,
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

/** The MDA shell reload waits at most this long for the Dataverse write (spec NFR-02). */
const PERSIST_TIMEOUT_MS = 2000;

type ThemePersister = (mode: ThemePreference) => Promise<void>;

/**
 * The persister of the mounted sync-configured `useTheme` (spec FR-11). A `useTheme()` without sync
 * config (e.g. LegalWorkspace's `PageHeader` `ThemeToggle`) writes through it. Module scope, not exported;
 * cleared when that instance unmounts.
 */
let registeredPersister: ThemePersister | null = null;

/** Resolves when `work` settles or after `ms`, whichever is first. Never rejects. */
function settleWithin(work: Promise<void>, ms: number): Promise<void> {
  return new Promise<void>(resolve => {
    const timer = setTimeout(resolve, ms);
    const done = () => {
      clearTimeout(timer);
      resolve();
    };
    work.then(done, done);
  });
}

function readStoredPreference(): ThemePreference {
  try {
    return getUserThemePreference();
  } catch {
    return 'light';
  }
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
 * Dataverse sync (spec FR-11), only when `sync` carries both `webApi` and `userId`:
 * - on load, one `syncThemeFromDataverse` read: the newer of Dataverse and local wins; a changing
 *   sync re-renders and applies the choice to the MDA shell. A sync never writes to Dataverse.
 * - on `setDarkLightMode`, the new value is stored, then written to Dataverse; the MDA shell reload
 *   (`applyMdaTheme`) waits for the write to settle, or 2 s. A `useTheme()` without sync config
 *   writes through the persister of the mounted sync-configured instance, if there is one.
 * Theme-change, cross-tab `storage` and Display-size events never write.
 * Without `sync` (or with either field missing) no Dataverse call is made.
 *
 * OS `prefers-color-scheme` is intentionally NOT consulted (ADR-021).
 */
export function useTheme(sync?: { webApi?: IThemeWebApi; userId?: string }): IUseThemeResult {
  const [theme, setTheme] = useState<Theme>(resolveCodePageTheme);
  const themeMode: DarkLightMode = theme === webDarkTheme ? 'dark' : 'light';

  const webApi = sync?.webApi;
  const userId = sync?.userId || undefined;
  const configured = !!webApi && !!userId;
  // Latest webApi without re-running the effects when a caller passes a new object identity.
  const webApiRef = useRef<IThemeWebApi | undefined>(webApi);
  webApiRef.current = webApi;
  const ownPersisterRef = useRef<ThemePersister | null>(null);

  const setDarkLightMode = useCallback((mode: DarkLightMode) => {
    setUserThemePreference(mode);
    // Re-render now (spec NFR-02); the shell reload, if any, follows the write.
    setTheme(resolveCodePageTheme());
    const persist = ownPersisterRef.current ?? registeredPersister;
    if (!persist) {
      applyMdaTheme(mode);
      return;
    }
    let write: Promise<void>;
    try {
      write = persist(mode);
    } catch {
      write = Promise.resolve();
    }
    void settleWithin(write, PERSIST_TIMEOUT_MS).then(() => applyMdaTheme(mode));
  }, []);

  useEffect(() => {
    const cleanup = setupCodePageThemeListener((newTheme: Theme) => {
      setTheme(newTheme);
    });
    return cleanup;
  }, []);

  // Register this instance's persister (sync-configured instances only).
  useEffect(() => {
    if (!configured || !userId) return;
    const persister: ThemePersister = mode =>
      webApiRef.current ? persistThemeToDataverse(webApiRef.current, userId, mode) : Promise.resolve();
    ownPersisterRef.current = persister;
    registeredPersister = persister;
    return () => {
      ownPersisterRef.current = null;
      if (registeredPersister === persister) registeredPersister = null;
    };
  }, [configured, userId]);

  // Sync on load: one read; a changing result re-renders (via the change event) and applies to the shell.
  useEffect(() => {
    const api = webApiRef.current;
    if (!configured || !userId || !api) return;
    let active = true;
    const before = readStoredPreference();
    syncThemeFromDataverse(api, userId)
      .then(() => {
        if (!active) return;
        const after = readStoredPreference();
        if (after !== before) applyMdaTheme(after);
      })
      .catch(() => {
        // syncThemeFromDataverse never rejects; keep the local value regardless (NFR-03)
      });
    return () => {
      active = false;
    };
  }, [configured, userId]);

  return { theme, themeMode, setDarkLightMode };
}
