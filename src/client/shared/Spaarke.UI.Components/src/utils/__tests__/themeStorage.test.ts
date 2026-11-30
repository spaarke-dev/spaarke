/**
 * themeStorage Utility Unit Tests
 *
 * Covers all PCF and Code Page theme functions from the unified module.
 *
 * One resolution rule (spec FR-09, FR-10): the stored `spaarke-theme` value is
 * the only input. 'dark' is dark; 'light', a legacy 'auto', an unknown value
 * or nothing is light, whatever the URL flag, navbar colour or PCF context say.
 *
 * @see ADR-021 - No OS prefers-color-scheme fallback
 */

import {
  THEME_STORAGE_KEY,
  THEME_CHANGE_EVENT,
  ThemePreference,
  getUserThemePreference,
  setUserThemePreference,
  getEffectiveDarkMode,
  resolveThemeWithUserPreference,
  setupThemeListener,
  resolveCodePageTheme,
  setupCodePageThemeListener,
  syncThemeFromDataverse,
  persistThemeToDataverse,
  applyMdaTheme,
  buildMdaThemeUrl,
  IThemeWebApi,
} from '../themeStorage';
import * as themeStorageModule from '../themeStorage';
import { webLightTheme, webDarkTheme } from '@fluentui/react-components';

// Mock localStorage
const localStorageMock = (() => {
  let store: Record<string, string> = {};
  return {
    getItem: jest.fn((key: string) => store[key] || null),
    setItem: jest.fn((key: string, value: string) => {
      store[key] = value;
    }),
    removeItem: jest.fn((key: string) => {
      delete store[key];
    }),
    clear: jest.fn(() => {
      store = {};
    }),
  };
})();

Object.defineProperty(window, 'localStorage', { value: localStorageMock });

// ──────────────────────────────────────────────────────────────────────────
// Location mock helpers (task 071)
//
// Newer jsdom marks `window.location` non-configurable, breaking
// `jest.spyOn(window, 'location', 'get')`. Replacement pattern: use jsdom's
// `Location.assign` semantics by navigating via `history.pushState` (changes
// `location.search`) — keeps the real `window.location` object intact and
// works with the strict `Location` interface.
// ──────────────────────────────────────────────────────────────────────────
function setMockLocation(loc: { search?: string }): void {
  // Use history API to mutate window.location.search without redefining
  // the (non-configurable) `location` property.
  const search = loc.search ?? '';
  // History.pushState requires same-origin; build a URL on current origin.
  const url = (window.location.origin || 'http://localhost') + window.location.pathname + search;
  window.history.pushState({}, '', url);
}

function installLocationMock(): void {
  // Reset to clean state
  setMockLocation({ search: '' });
}

function restoreLocation(): void {
  // Reset search to empty
  setMockLocation({ search: '' });
}

describe('themeStorage', () => {
  beforeEach(() => {
    jest.clearAllMocks();
    localStorageMock.clear();
  });

  describe('constants', () => {
    it('should export correct storage key', () => {
      expect(THEME_STORAGE_KEY).toBe('spaarke-theme');
    });

    it('should export correct event name', () => {
      expect(THEME_CHANGE_EVENT).toBe('spaarke-theme-change');
    });
  });

  describe('getUserThemePreference', () => {
    it('should return "light" when localStorage is empty', () => {
      const result = getUserThemePreference();
      expect(result).toBe('light');
    });

    it('should return "light" when stored', () => {
      localStorageMock.getItem.mockReturnValueOnce('light');
      const result = getUserThemePreference();
      expect(result).toBe('light');
    });

    it('should return "dark" when stored', () => {
      localStorageMock.getItem.mockReturnValueOnce('dark');
      const result = getUserThemePreference();
      expect(result).toBe('dark');
    });

    it('negative: a stored legacy "auto" reads as "light" and is not rewritten', () => {
      localStorageMock.getItem.mockReturnValueOnce('auto');
      const result = getUserThemePreference();
      expect(result).toBe('light');
      expect(localStorageMock.setItem).not.toHaveBeenCalled();
    });

    it('should return "light" for an unknown stored value', () => {
      localStorageMock.getItem.mockReturnValueOnce('garbage');
      const result = getUserThemePreference();
      expect(result).toBe('light');
    });
  });

  describe('setUserThemePreference', () => {
    let dispatchEventSpy: jest.SpyInstance;

    beforeEach(() => {
      dispatchEventSpy = jest.spyOn(window, 'dispatchEvent');
    });

    afterEach(() => {
      dispatchEventSpy.mockRestore();
    });

    it('should store preference in localStorage', () => {
      setUserThemePreference('dark');
      expect(localStorageMock.setItem).toHaveBeenCalledWith(THEME_STORAGE_KEY, 'dark');
    });

    it('a user change also sets the local change stamp to now (FR-11)', () => {
      jest.spyOn(Date, 'now').mockReturnValue(1_700_000_000_000);
      try {
        setUserThemePreference('dark');
      } finally {
        (Date.now as jest.Mock).mockRestore();
      }
      expect(localStorageMock.setItem).toHaveBeenCalledWith('spaarke-theme-changed-at', '1700000000000');
    });

    it('should dispatch custom event with theme', () => {
      setUserThemePreference('light');

      expect(dispatchEventSpy).toHaveBeenCalledWith(
        expect.objectContaining({
          type: THEME_CHANGE_EVENT,
          detail: { theme: 'light' },
        })
      );
    });

    it('should handle all valid themes', () => {
      const themes: ThemePreference[] = ['light', 'dark'];

      themes.forEach(theme => {
        setUserThemePreference(theme);
        expect(localStorageMock.setItem).toHaveBeenCalledWith(THEME_STORAGE_KEY, theme);
      });
    });
  });

  it('no longer exports the URL or navbar detectors (FR-10)', () => {
    expect(themeStorageModule).not.toHaveProperty('detectDarkModeFromUrl');
    expect(themeStorageModule).not.toHaveProperty('detectDarkModeFromNavbar');
  });

  describe('getEffectiveDarkMode', () => {
    it('should return true when preference is "dark"', () => {
      localStorageMock.getItem.mockReturnValue('dark');
      const result = getEffectiveDarkMode();
      expect(result).toBe(true);
    });

    it('should return false when preference is "light"', () => {
      localStorageMock.getItem.mockReturnValue('light');
      const result = getEffectiveDarkMode();
      expect(result).toBe(false);
    });

    it('should default to light (false) when nothing is stored and there is no context', () => {
      localStorageMock.getItem.mockReturnValue(null);
      expect(getEffectiveDarkMode()).toBe(false);
    });

    it('should prioritize localStorage over context', () => {
      localStorageMock.getItem.mockReturnValue('light');
      const mockContext = {
        fluentDesignLanguage: {
          isDarkTheme: true,
        },
      };

      const result = getEffectiveDarkMode(mockContext);
      expect(result).toBe(false); // localStorage 'light' wins
    });
  });

  describe('resolveThemeWithUserPreference', () => {
    it('should return webDarkTheme when effective mode is dark', () => {
      localStorageMock.getItem.mockReturnValue('dark');
      const result = resolveThemeWithUserPreference();
      expect(result).toBe(webDarkTheme);
    });

    it('should return webLightTheme when effective mode is light', () => {
      localStorageMock.getItem.mockReturnValue('light');
      const result = resolveThemeWithUserPreference();
      expect(result).toBe(webLightTheme);
    });
  });

  describe('resolveCodePageTheme', () => {
    let querySelectorSpy: jest.SpyInstance;
    let getComputedStyleSpy: jest.SpyInstance;

    beforeEach(() => {
      installLocationMock();
      querySelectorSpy = jest.spyOn(document, 'querySelector');
      getComputedStyleSpy = jest.spyOn(window, 'getComputedStyle');
      // Default: no URL params, no navbar
      setMockLocation({ search: '' });
      querySelectorSpy.mockReturnValue(null);
    });

    afterEach(() => {
      restoreLocation();
      querySelectorSpy.mockRestore();
      getComputedStyleSpy.mockRestore();
    });

    it('should return webDarkTheme when localStorage is "dark"', () => {
      localStorageMock.getItem.mockReturnValue('dark');
      expect(resolveCodePageTheme()).toBe(webDarkTheme);
    });

    it('should return webLightTheme when localStorage is "light"', () => {
      localStorageMock.getItem.mockReturnValue('light');
      expect(resolveCodePageTheme()).toBe(webLightTheme);
    });

    it('negative: an explicit stored preference still wins over theme=', () => {
      setMockLocation({ search: '?data=x&theme=dark' });
      localStorageMock.getItem.mockReturnValue('light');
      expect(resolveCodePageTheme()).toBe(webLightTheme);
      localStorageMock.getItem.mockReturnValue('dark');
      setMockLocation({ search: '?data=x&theme=light' });
      expect(resolveCodePageTheme()).toBe(webDarkTheme);
    });

    it('should default to light when no signals', () => {
      localStorageMock.getItem.mockReturnValue('auto');

      expect(resolveCodePageTheme()).toBe(webLightTheme);
    });

    it('should NOT consult OS prefers-color-scheme (ADR-021)', () => {
      localStorageMock.getItem.mockReturnValue('auto');
      // No signals → must return light, not OS dark
      expect(resolveCodePageTheme()).toBe(webLightTheme);
    });

    it('should prioritize localStorage over URL flags', () => {
      localStorageMock.getItem.mockReturnValue('light');
      setMockLocation({ search: '?flags=themeOption%3Ddark' });

      expect(resolveCodePageTheme()).toBe(webLightTheme);
    });
  });

  describe('one resolution rule (FR-09, FR-10)', () => {
    const DARK_CONTEXT = { fluentDesignLanguage: { isDarkTheme: true } };
    const LIGHT_CONTEXT = { fluentDesignLanguage: { isDarkTheme: false } };
    let querySelectorSpy: jest.SpyInstance;
    let getComputedStyleSpy: jest.SpyInstance;

    /** Every former input points at `dark` (or `light`): the URL flag, `theme=`, the navbar colour. */
    function signalEverything(dark: boolean, which: 'flags' | 'theme' | 'navbar' | 'all'): void {
      const flags = dark ? 'flags=themeOption%3Ddarkmode' : 'flags=themeOption%3Dlight';
      const theme = dark ? 'theme=dark' : 'theme=light';
      const search =
        which === 'flags' ? `?${flags}` : which === 'theme' ? `?${theme}` : which === 'all' ? `?${flags}&${theme}` : '';
      setMockLocation({ search });
      if (which === 'navbar' || which === 'all') {
        querySelectorSpy.mockReturnValue(document.createElement('div'));
        getComputedStyleSpy.mockReturnValue({
          backgroundColor: dark ? 'rgb(10, 10, 10)' : 'rgb(240, 240, 240)',
        } as CSSStyleDeclaration);
      }
    }

    beforeEach(() => {
      installLocationMock();
      querySelectorSpy = jest.spyOn(document, 'querySelector');
      getComputedStyleSpy = jest.spyOn(window, 'getComputedStyle');
    });

    afterEach(() => {
      restoreLocation();
      querySelectorSpy.mockRestore();
      getComputedStyleSpy.mockRestore();
    });

    const SIGNALS = ['flags', 'theme', 'navbar', 'all'] as const;
    const NOT_DARK: (string | null)[] = ['light', 'auto', 'garbage', null];

    describe.each(NOT_DARK)('stored %p', stored => {
      it.each(SIGNALS)(
        'gives light in all three resolvers when the %s signal says dark and the context says dark',
        which => {
          localStorageMock.getItem.mockReturnValue(stored);
          signalEverything(true, which);

          expect(getEffectiveDarkMode(DARK_CONTEXT)).toBe(false);
          expect(resolveThemeWithUserPreference(DARK_CONTEXT)).toBe(webLightTheme);
          expect(resolveCodePageTheme()).toBe(webLightTheme);
        }
      );
    });

    it.each(SIGNALS)(
      'stored "dark" gives dark in all three resolvers when the %s signal says light and the context says light',
      which => {
        localStorageMock.getItem.mockReturnValue('dark');
        signalEverything(false, which);

        expect(getEffectiveDarkMode(LIGHT_CONTEXT)).toBe(true);
        expect(resolveThemeWithUserPreference(LIGHT_CONTEXT)).toBe(webDarkTheme);
        expect(resolveCodePageTheme()).toBe(webDarkTheme);
      }
    );

    it('negative: a stored "auto" does not throw in any resolver', () => {
      localStorageMock.getItem.mockReturnValue('auto');
      signalEverything(true, 'all');

      expect(() => getEffectiveDarkMode(DARK_CONTEXT)).not.toThrow();
      expect(() => resolveThemeWithUserPreference(DARK_CONTEXT)).not.toThrow();
      expect(() => resolveCodePageTheme()).not.toThrow();
    });
  });

  describe('syncThemeFromDataverse', () => {
    const USER = '11111111-1111-1111-1111-111111111111';
    const STAMP_KEY = 'spaarke-theme-changed-at';
    const ROW_MODIFIED = '2026-11-30T10:00:00Z';
    const ROW_MODIFIED_MS = Date.parse(ROW_MODIFIED);

    // Per-test store, restored afterwards so the shared mock keeps its original behaviour.
    let local: Record<string, string>;
    let originalGet: ((key: string) => string | null) | undefined;
    let originalSet: ((key: string, value: string) => void) | undefined;
    beforeEach(() => {
      local = {};
      originalGet = localStorageMock.getItem.getMockImplementation();
      originalSet = localStorageMock.setItem.getMockImplementation();
      localStorageMock.getItem.mockImplementation((key: string) => local[key] ?? null);
      localStorageMock.setItem.mockImplementation((key: string, value: string) => {
        local[key] = value;
      });
    });
    afterEach(() => {
      if (originalGet) localStorageMock.getItem.mockImplementation(originalGet);
      if (originalSet) localStorageMock.setItem.mockImplementation(originalSet);
    });

    function webApiReturning(value: string, modifiedon: string = ROW_MODIFIED): IThemeWebApi {
      return {
        retrieveMultipleRecords: jest.fn().mockResolvedValue({
          entities: [{ sprk_userpreferencesid: 'p1', sprk_preferencevalue: value, modifiedon }],
        }),
        createRecord: jest.fn(),
        updateRecord: jest.fn(),
      };
    }

    it('a Dataverse "auto" reads as light: it replaces a local dark with light, never with "auto"', async () => {
      local[THEME_STORAGE_KEY] = 'dark';

      await syncThemeFromDataverse(webApiReturning('auto'), USER);

      expect(localStorageMock.setItem).toHaveBeenCalledWith(THEME_STORAGE_KEY, 'light');
      expect(localStorageMock.setItem).not.toHaveBeenCalledWith(THEME_STORAGE_KEY, 'auto');
    });

    it('reads the sprk_userpreferences row by _sprk_userid_value, with modifiedon (dev schema)', async () => {
      const webApi = webApiReturning('dark');

      await syncThemeFromDataverse(webApi, USER);

      const [entity, query] = (webApi.retrieveMultipleRecords as jest.Mock).mock.calls[0];
      expect(entity).toBe('sprk_userpreferences');
      expect(query).toContain('$select=sprk_userpreferencesid,sprk_preferencevalue,modifiedon');
      expect(query).toContain(`_sprk_userid_value eq ${USER} and sprk_preferencetype eq 100000003`);
    });

    it('with no local stamp a differing Dataverse value wins and the stamp becomes modifiedon', async () => {
      local[THEME_STORAGE_KEY] = 'light';

      await syncThemeFromDataverse(webApiReturning('dark'), USER);

      expect(local[THEME_STORAGE_KEY]).toBe('dark');
      expect(local[STAMP_KEY]).toBe(String(ROW_MODIFIED_MS));
    });

    it.each([
      ['later than', ROW_MODIFIED_MS + 1],
      ['equal to', ROW_MODIFIED_MS],
    ])('negative: a local stamp %s modifiedon keeps the local value', async (_label, stamp) => {
      local[THEME_STORAGE_KEY] = 'light';
      local[STAMP_KEY] = String(stamp);

      await syncThemeFromDataverse(webApiReturning('dark'), USER);

      expect(local[THEME_STORAGE_KEY]).toBe('light');
      expect(local[STAMP_KEY]).toBe(String(stamp));
    });

    it('a local stamp earlier than modifiedon lets Dataverse win', async () => {
      local[THEME_STORAGE_KEY] = 'light';
      local[STAMP_KEY] = String(ROW_MODIFIED_MS - 1);

      await syncThemeFromDataverse(webApiReturning('dark'), USER);

      expect(local[THEME_STORAGE_KEY]).toBe('dark');
    });

    it('a rejected query does not throw and keeps the local value', async () => {
      local[THEME_STORAGE_KEY] = 'dark';
      const webApi: IThemeWebApi = {
        retrieveMultipleRecords: jest.fn().mockRejectedValue(new Error('offline')),
        createRecord: jest.fn(),
        updateRecord: jest.fn(),
      };

      await expect(syncThemeFromDataverse(webApi, USER)).resolves.toBeUndefined();
      expect(local[THEME_STORAGE_KEY]).toBe('dark');
    });
  });

  describe('persistThemeToDataverse', () => {
    const USER = '11111111-1111-1111-1111-111111111111';

    it('updates the existing sprk_userpreferences row by sprk_userpreferencesid', async () => {
      const webApi: IThemeWebApi = {
        retrieveMultipleRecords: jest.fn().mockResolvedValue({ entities: [{ sprk_userpreferencesid: 'p1' }] }),
        createRecord: jest.fn(),
        updateRecord: jest.fn().mockResolvedValue({ id: 'p1' }),
      };

      await persistThemeToDataverse(webApi, USER, 'dark');

      const [entity, query] = (webApi.retrieveMultipleRecords as jest.Mock).mock.calls[0];
      expect(entity).toBe('sprk_userpreferences');
      expect(query).toContain(`$select=sprk_userpreferencesid&$filter=_sprk_userid_value eq ${USER}`);
      expect(webApi.updateRecord).toHaveBeenCalledWith('sprk_userpreferences', 'p1', { sprk_preferencevalue: 'dark' });
      expect(webApi.createRecord).not.toHaveBeenCalled();
    });

    it('creates a row bound through sprk_UserId when none exists', async () => {
      const webApi: IThemeWebApi = {
        retrieveMultipleRecords: jest.fn().mockResolvedValue({ entities: [] }),
        createRecord: jest.fn().mockResolvedValue({ id: 'new' }),
        updateRecord: jest.fn(),
      };

      await persistThemeToDataverse(webApi, USER, 'light');

      expect(webApi.createRecord).toHaveBeenCalledWith('sprk_userpreferences', {
        sprk_preferencetype: 100000003,
        sprk_preferencevalue: 'light',
        'sprk_UserId@odata.bind': `/systemusers(${USER})`,
      });
      expect(webApi.updateRecord).not.toHaveBeenCalled();
    });
  });

  describe('buildMdaThemeUrl (the case table is in src/__tests__/themeMenuUrlParity.test.ts)', () => {
    it('is pure: it returns the URL and neither navigates nor changes the current location', () => {
      const errorSpy = jest.spyOn(console, 'error').mockImplementation(() => undefined);
      window.history.replaceState({}, '', '/main.aspx?appid=x');
      try {
        const url = 'https://org.crm.dynamics.com/main.aspx?appid=x';
        const first = buildMdaThemeUrl(url, 'dark');
        const second = buildMdaThemeUrl(url, 'dark');

        expect(first).toBe('https://org.crm.dynamics.com/main.aspx?appid=x&flags=themeOption%3Ddarkmode');
        expect(second).toBe(first);
        expect(window.location.pathname + window.location.search).toBe('/main.aspx?appid=x');
        expect(errorSpy).not.toHaveBeenCalled();
      } finally {
        errorSpy.mockRestore();
        window.history.replaceState({}, '', '/');
      }
    });
  });

  describe('applyMdaTheme (jsdom: the window is its own top; the shell switch acts only on /main.aspx)', () => {
    let errorSpy: jest.SpyInstance;
    // jsdom does not implement navigation: an attempt is reported as "Not implemented: navigation".
    const navigations = () =>
      errorSpy.mock.calls.filter(call => String(call[0]).includes('Not implemented: navigation'));

    beforeEach(() => {
      errorSpy = jest.spyOn(console, 'error').mockImplementation(() => undefined);
    });

    afterEach(() => {
      errorSpy.mockRestore();
      window.history.replaceState({}, '', '/');
    });

    it.each([
      ['http://localhost/', '/'],
      ['/WebResources/sprk_x', '/WebResources/sprk_x?appid=x'],
      ['a path that only ends in main.aspx', '/apps/main.aspx?appid=x'],
    ])('negative: top at %s does not navigate and does not throw', (_label, url) => {
      window.history.replaceState({}, '', url);

      expect(() => applyMdaTheme('dark')).not.toThrow();
      expect(() => applyMdaTheme('light')).not.toThrow();

      expect(navigations()).toHaveLength(0);
    });

    it.each([['/main.aspx?appid=x'], ['/MAIN.ASPX?appid=x']])(
      'top at %s navigates once when the flag must change',
      url => {
        window.history.replaceState({}, '', url);

        applyMdaTheme('dark');

        expect(navigations()).toHaveLength(1);
      }
    );

    it('top at /main.aspx does not navigate when the flag already matches the theme', () => {
      window.history.replaceState({}, '', '/main.aspx?appid=x&flags=themeOption%3Ddarkmode');
      applyMdaTheme('dark');
      window.history.replaceState({}, '', '/main.aspx?appid=x');
      applyMdaTheme('light');

      expect(navigations()).toHaveLength(0);
    });
  });

  describe('setupThemeListener', () => {
    let addEventListenerSpy: jest.SpyInstance;
    let removeEventListenerSpy: jest.SpyInstance;

    beforeEach(() => {
      addEventListenerSpy = jest.spyOn(window, 'addEventListener');
      removeEventListenerSpy = jest.spyOn(window, 'removeEventListener');
    });

    afterEach(() => {
      addEventListenerSpy.mockRestore();
      removeEventListenerSpy.mockRestore();
    });

    it('should add storage event listener', () => {
      const onChange = jest.fn();
      setupThemeListener(onChange);

      expect(addEventListenerSpy).toHaveBeenCalledWith('storage', expect.any(Function));
    });

    it('should add theme change event listener', () => {
      const onChange = jest.fn();
      setupThemeListener(onChange);

      expect(addEventListenerSpy).toHaveBeenCalledWith(THEME_CHANGE_EVENT, expect.any(Function));
    });

    it('should NOT add system preference listener (ADR-021)', () => {
      const onChange = jest.fn();
      setupThemeListener(onChange);

      // Only storage and theme-change events — no matchMedia listener
      const eventNames = addEventListenerSpy.mock.calls.map((call: any[]) => call[0]);
      expect(eventNames).not.toContain('change');
    });

    it('should return cleanup function', () => {
      const onChange = jest.fn();
      const cleanup = setupThemeListener(onChange);

      expect(typeof cleanup).toBe('function');
    });

    it('should remove listeners on cleanup', () => {
      const onChange = jest.fn();
      const cleanup = setupThemeListener(onChange);

      cleanup();

      expect(removeEventListenerSpy).toHaveBeenCalledWith('storage', expect.any(Function));
      expect(removeEventListenerSpy).toHaveBeenCalledWith(THEME_CHANGE_EVENT, expect.any(Function));
    });

    it('should call onChange when storage event fires for theme key', () => {
      const onChange = jest.fn();
      localStorageMock.getItem.mockReturnValue('dark');
      setupThemeListener(onChange);

      const storageHandler = addEventListenerSpy.mock.calls.find((call: any[]) => call[0] === 'storage')?.[1];

      storageHandler({ key: THEME_STORAGE_KEY } as StorageEvent);

      expect(onChange).toHaveBeenCalledWith(true); // dark mode
    });

    it('should not call onChange for unrelated storage events', () => {
      const onChange = jest.fn();
      setupThemeListener(onChange);

      const storageHandler = addEventListenerSpy.mock.calls.find((call: any[]) => call[0] === 'storage')?.[1];

      storageHandler({ key: 'other-key' } as StorageEvent);

      expect(onChange).not.toHaveBeenCalled();
    });

    it('should call onChange when theme event fires', () => {
      const onChange = jest.fn();
      localStorageMock.getItem.mockReturnValue('light');
      setupThemeListener(onChange);

      const themeHandler = addEventListenerSpy.mock.calls.find((call: any[]) => call[0] === THEME_CHANGE_EVENT)?.[1];

      themeHandler();

      expect(onChange).toHaveBeenCalledWith(false); // light mode
    });
  });

  describe('setupCodePageThemeListener', () => {
    let addEventListenerSpy: jest.SpyInstance;
    let removeEventListenerSpy: jest.SpyInstance;

    beforeEach(() => {
      addEventListenerSpy = jest.spyOn(window, 'addEventListener');
      removeEventListenerSpy = jest.spyOn(window, 'removeEventListener');
      installLocationMock();
      setMockLocation({ search: '' });
      jest.spyOn(document, 'querySelector').mockReturnValue(null);
    });

    afterEach(() => {
      addEventListenerSpy.mockRestore();
      removeEventListenerSpy.mockRestore();
      restoreLocation();
      (document.querySelector as jest.Mock).mockRestore();
    });

    it('should add storage and theme change listeners', () => {
      const onChange = jest.fn();
      setupCodePageThemeListener(onChange);

      expect(addEventListenerSpy).toHaveBeenCalledWith('storage', expect.any(Function));
      expect(addEventListenerSpy).toHaveBeenCalledWith(THEME_CHANGE_EVENT, expect.any(Function));
    });

    it('should return cleanup function that removes listeners', () => {
      const onChange = jest.fn();
      const cleanup = setupCodePageThemeListener(onChange);

      cleanup();

      expect(removeEventListenerSpy).toHaveBeenCalledWith('storage', expect.any(Function));
      expect(removeEventListenerSpy).toHaveBeenCalledWith(THEME_CHANGE_EVENT, expect.any(Function));
    });

    it('should call onChange with resolved Theme on storage event', () => {
      const onChange = jest.fn();
      localStorageMock.getItem.mockReturnValue('dark');
      setupCodePageThemeListener(onChange);

      const storageHandler = addEventListenerSpy.mock.calls.find((call: any[]) => call[0] === 'storage')?.[1];

      storageHandler({ key: THEME_STORAGE_KEY } as StorageEvent);

      expect(onChange).toHaveBeenCalledWith(webDarkTheme);
    });

    it('should call onChange with resolved Theme on theme event', () => {
      const onChange = jest.fn();
      localStorageMock.getItem.mockReturnValue('light');
      setupCodePageThemeListener(onChange);

      const themeHandler = addEventListenerSpy.mock.calls.find((call: any[]) => call[0] === THEME_CHANGE_EVENT)?.[1];

      themeHandler();

      expect(onChange).toHaveBeenCalledWith(webLightTheme);
    });

    it('should NOT add system preference listener (ADR-021)', () => {
      const onChange = jest.fn();
      setupCodePageThemeListener(onChange);

      const eventNames = addEventListenerSpy.mock.calls.map((call: any[]) => call[0]);
      expect(eventNames).toEqual(['storage', THEME_CHANGE_EVENT]);
    });
  });
});
