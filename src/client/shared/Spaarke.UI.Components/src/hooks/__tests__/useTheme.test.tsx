/**
 * One theme rule for the hook, the toggle and the ribbon theme menu (spec FR-09, FR-10).
 *
 * - `useTheme`: `themeMode` and `theme` come from one stored read, so they always agree; a stored `'dark'` is dark, and
 *   `'light'`, a legacy `'auto'`, an unknown value or nothing is light, whatever the URL flag or navbar colour say.
 * - `ThemeToggle`: shows the mode actually in effect (sun + "Light theme" for a stored `'auto'`); no label or tooltip
 *   says "Auto", "follows system" or "follows app".
 * - `sprk_ThemeMenu.js` (a classic web resource): injected into jsdom as a <script>, the way the ribbon loads it
 *   (pattern: src/__tests__/accessRibbon.secureCommands.test.ts). `setTheme('auto')` from a ribbon button not yet
 *   removed stores light; `init()` with a stored `'auto'` behaves exactly as with `'light'`.
 */
import * as fs from 'fs';
import * as path from 'path';
import * as React from 'react';
import { act, fireEvent, render, renderHook, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, webDarkTheme, webLightTheme } from '@fluentui/react-components';
import {
  THEME_CHANGE_EVENT,
  THEME_STORAGE_KEY,
  DISPLAY_SIZE_STORAGE_KEY,
  applyMdaTheme,
  setDisplaySizePreference,
} from '../../utils/themeStorage';
import type { IThemeWebApi } from '../../utils/themeStorage';

// applyMdaTheme would navigate the top window (not supported in jsdom).
jest.mock('../../utils/themeStorage', () => ({
  ...jest.requireActual('../../utils/themeStorage'),
  applyMdaTheme: jest.fn(),
}));

// Named stand-ins so the test can tell which icon the toggle renders: the half-filled circle in both modes
// (owner, 2026-12-06), never a sun or moon.
jest.mock('@fluentui/react-icons', () => ({
  ...jest.requireActual('@fluentui/react-icons'),
  DarkThemeRegular: () => <span data-testid="icon-circle" />,
  WeatherSunnyRegular: () => <span data-testid="icon-sun" />,
  WeatherMoonRegular: () => <span data-testid="icon-moon" />,
}));

import { useTheme } from '../useTheme';
import { ThemeToggle } from '../../components/ThemeToggle/ThemeToggle';

const CLIENT_ROOT = path.resolve(__dirname, '../../../../..');
const THEME_MENU_SCRIPT = path.join(CLIENT_ROOT, 'webresources/js/sprk_ThemeMenu.js');
const DARK_FLAG = 'flags=themeOption%3Ddarkmode';
const FORBIDDEN_LABEL = /auto|follows system|follows app/i;

function setStored(value: string | null): void {
  if (value === null) window.localStorage.removeItem(THEME_STORAGE_KEY);
  else window.localStorage.setItem(THEME_STORAGE_KEY, value);
}

/** Every former resolution input says dark: the MDA flag, `theme=`, and a dark navbar in this document. */
function signalDarkEverywhere(): void {
  window.history.replaceState({}, '', `/?${DARK_FLAG}&theme=dark`);
  const navbar = document.createElement('div');
  navbar.setAttribute('data-id', 'navbar-container');
  navbar.style.backgroundColor = 'rgb(10, 10, 10)';
  document.body.appendChild(navbar);
}

beforeEach(() => {
  window.localStorage.clear();
  window.history.replaceState({}, '', '/');
  document.body.innerHTML = '';
});

describe('useTheme', () => {
  it("stored 'dark' gives themeMode 'dark' with webDarkTheme", () => {
    setStored('dark');
    const { result } = renderHook(() => useTheme());
    expect(result.current.themeMode).toBe('dark');
    expect(result.current.theme).toBe(webDarkTheme);
  });

  it.each(['light', 'auto', 'garbage', null])(
    "stored %p gives themeMode 'light' with webLightTheme, even when the URL flag, theme= and the navbar say dark",
    stored => {
      setStored(stored);
      signalDarkEverywhere();
      const { result } = renderHook(() => useTheme());
      expect(result.current.themeMode).toBe('light');
      expect(result.current.theme).toBe(webLightTheme);
    }
  );

  it('themeMode and theme stay in agreement after a change event and after setDarkLightMode', () => {
    setStored('auto');
    signalDarkEverywhere();
    const { result } = renderHook(() => useTheme());
    const agree = () =>
      expect(result.current.theme).toBe(result.current.themeMode === 'dark' ? webDarkTheme : webLightTheme);
    agree();

    act(() => {
      setStored('dark');
      window.dispatchEvent(new CustomEvent(THEME_CHANGE_EVENT));
    });
    expect(result.current.themeMode).toBe('dark');
    agree();

    act(() => result.current.setDarkLightMode('light'));
    expect(result.current.themeMode).toBe('light');
    agree();
  });
});

// ---------------------------------------------------------------------------
// Dataverse sync inside useTheme (spec FR-11, NFR-01..03)
// ---------------------------------------------------------------------------

const USER_ID = '33333333-3333-3333-3333-333333333333';
const STAMP_KEY = 'spaarke-theme-changed-at';
const ROW_MODIFIED = '2026-11-30T10:00:00Z';
const ROW_MODIFIED_MS = Date.parse(ROW_MODIFIED);

type Row = { sprk_userpreferencesid: string; sprk_preferencevalue: string; modifiedon: string };

interface IMockApi extends IThemeWebApi {
  retrieveMultipleRecords: jest.Mock;
  createRecord: jest.Mock;
  updateRecord: jest.Mock;
}

/** A webApi whose theme row is `row` (null = none). `write` overrides the create/update result. */
function mockApi(
  row: Row | null,
  opts: { retrieve?: () => Promise<unknown>; write?: () => Promise<unknown> } = {}
): IMockApi {
  return {
    retrieveMultipleRecords: jest.fn(opts.retrieve ?? (async () => ({ entities: row ? [row] : [] }))),
    createRecord: jest.fn(opts.write ?? (async () => ({ id: 'new' }))),
    updateRecord: jest.fn(opts.write ?? (async () => ({ id: row?.sprk_userpreferencesid }))),
  };
}

const darkRow: Row = { sprk_userpreferencesid: 'p1', sprk_preferencevalue: 'dark', modifiedon: ROW_MODIFIED };

/** Let pending promise callbacks run (also under fake timers). */
async function flush(): Promise<void> {
  await act(async () => {
    for (let i = 0; i < 10; i++) await Promise.resolve();
  });
}

function deferred(): { promise: Promise<unknown>; resolve: (v?: unknown) => void } {
  let resolve!: (v?: unknown) => void;
  const promise = new Promise(r => (resolve = r));
  return { promise, resolve };
}

describe('useTheme Dataverse sync (FR-11)', () => {
  const applyMock = applyMdaTheme as jest.Mock;

  beforeEach(() => {
    applyMock.mockClear();
  });

  afterEach(() => {
    jest.useRealTimers();
  });

  it('useTheme() with no argument, or with userId missing, makes zero webApi calls', async () => {
    const api = mockApi(darkRow);
    const plain = renderHook(() => useTheme());
    const partial = renderHook(() => useTheme({ webApi: api }));
    await flush();
    act(() => plain.result.current.setDarkLightMode('dark'));
    act(() => partial.result.current.setDarkLightMode('light'));
    await flush();

    expect(api.retrieveMultipleRecords).not.toHaveBeenCalled();
    expect(api.createRecord).not.toHaveBeenCalled();
    expect(api.updateRecord).not.toHaveBeenCalled();
    // Without a persister the shell switch is immediate, as before
    expect(applyMock).toHaveBeenCalledTimes(2);
  });

  it('no local stamp, local light, Dataverse dark: stores dark, stamp = modifiedon, re-renders dark, applies once', async () => {
    window.localStorage.setItem(THEME_STORAGE_KEY, 'light');
    const api = mockApi(darkRow);
    const { result } = renderHook(() => useTheme({ webApi: api, userId: USER_ID }));
    expect(result.current.theme).toBe(webLightTheme); // first render: stored choice (NFR-01)

    await flush();

    expect(window.localStorage.getItem(THEME_STORAGE_KEY)).toBe('dark');
    expect(window.localStorage.getItem(STAMP_KEY)).toBe(String(ROW_MODIFIED_MS));
    expect(result.current.theme).toBe(webDarkTheme);
    expect(applyMock).toHaveBeenCalledTimes(1);
    expect(applyMock).toHaveBeenCalledWith('dark');
    expect(api.retrieveMultipleRecords).toHaveBeenCalledTimes(1);
    expect(api.retrieveMultipleRecords.mock.calls[0][0]).toBe('sprk_userpreferences');
  });

  it('negative: a local stamp later than modifiedon keeps the local choice', async () => {
    window.localStorage.setItem(THEME_STORAGE_KEY, 'light');
    window.localStorage.setItem(STAMP_KEY, String(ROW_MODIFIED_MS + 60_000));
    const { result } = renderHook(() => useTheme({ webApi: mockApi(darkRow), userId: USER_ID }));

    await flush();

    expect(window.localStorage.getItem(THEME_STORAGE_KEY)).toBe('light');
    expect(result.current.theme).toBe(webLightTheme);
    expect(applyMock).not.toHaveBeenCalled();
  });

  it.each<[string, Row | null, string | null, (() => Promise<unknown>) | undefined]>([
    ['row newer', darkRow, String(ROW_MODIFIED_MS - 1), undefined],
    ['row older', darkRow, String(ROW_MODIFIED_MS + 1), undefined],
    ['row equal', darkRow, String(ROW_MODIFIED_MS), undefined],
    ['no row', null, null, undefined],
    ['row "auto"', { ...darkRow, sprk_preferencevalue: 'auto' }, null, undefined],
    ['query rejects', darkRow, null, () => Promise.reject(new Error('offline'))],
  ])('no echo: %s makes zero createRecord/updateRecord calls', async (_label, row, stamp, retrieve) => {
    window.localStorage.setItem(THEME_STORAGE_KEY, 'dark');
    if (stamp !== null) window.localStorage.setItem(STAMP_KEY, stamp);
    const api = mockApi(row, { retrieve });
    renderHook(() => useTheme({ webApi: api, userId: USER_ID }));

    await flush();

    expect(api.retrieveMultipleRecords).toHaveBeenCalledTimes(1);
    expect(api.createRecord).not.toHaveBeenCalled();
    expect(api.updateRecord).not.toHaveBeenCalled();
  });

  it('a Display-size change, a cross-tab storage event and a theme-change event cause zero Dataverse writes', async () => {
    const api = mockApi(darkRow);
    renderHook(() => useTheme({ webApi: api, userId: USER_ID }));
    await flush();

    act(() => {
      setDisplaySizePreference('large');
      window.dispatchEvent(new StorageEvent('storage', { key: DISPLAY_SIZE_STORAGE_KEY, newValue: 'large' }));
      window.dispatchEvent(new StorageEvent('storage', { key: THEME_STORAGE_KEY, newValue: 'light' }));
      window.dispatchEvent(new CustomEvent(THEME_CHANGE_EVENT));
    });
    await flush();

    expect(api.createRecord).not.toHaveBeenCalled();
    expect(api.updateRecord).not.toHaveBeenCalled();
  });

  it("setDarkLightMode('dark') updates the row once and applies to the shell only after the write settles", async () => {
    window.localStorage.setItem(THEME_STORAGE_KEY, 'light');
    window.localStorage.setItem(STAMP_KEY, String(ROW_MODIFIED_MS + 1)); // local newer: the sync changes nothing
    const write = deferred();
    const api = mockApi({ ...darkRow, sprk_preferencevalue: 'light' }, { write: () => write.promise });
    const { result } = renderHook(() => useTheme({ webApi: api, userId: USER_ID }));
    await flush();

    act(() => result.current.setDarkLightMode('dark'));
    expect(result.current.theme).toBe(webDarkTheme); // re-render does not wait (NFR-02)
    expect(Number(window.localStorage.getItem(STAMP_KEY))).toBeGreaterThan(ROW_MODIFIED_MS + 1);
    await flush();

    expect(api.updateRecord).toHaveBeenCalledTimes(1);
    expect(api.updateRecord).toHaveBeenCalledWith('sprk_userpreferences', 'p1', { sprk_preferencevalue: 'dark' });
    expect(api.createRecord).not.toHaveBeenCalled();
    expect(applyMock).not.toHaveBeenCalled();

    write.resolve({ id: 'p1' });
    await flush();
    expect(applyMock).toHaveBeenCalledTimes(1);
    expect(applyMock).toHaveBeenCalledWith('dark');
  });

  it('with no row it creates one, and a write that never settles still applies at 2000 ms', async () => {
    jest.useFakeTimers();
    const api = mockApi(null, { write: () => new Promise(() => undefined) });
    const { result } = renderHook(() => useTheme({ webApi: api, userId: USER_ID }));
    await flush();

    act(() => result.current.setDarkLightMode('dark'));
    await flush();
    expect(api.createRecord).toHaveBeenCalledTimes(1);
    expect(api.updateRecord).not.toHaveBeenCalled();

    act(() => {
      jest.advanceTimersByTime(1999);
    });
    await flush();
    expect(applyMock).not.toHaveBeenCalled();
    act(() => {
      jest.advanceTimersByTime(1);
    });
    await flush();
    expect(applyMock).toHaveBeenCalledTimes(1);
    expect(applyMock).toHaveBeenCalledWith('dark');
  });

  it('a ThemeToggle click in a page whose sync-configured useTheme is another instance writes once before the reload', async () => {
    const write = deferred();
    const api = mockApi({ ...darkRow, sprk_preferencevalue: 'light' }, { write: () => write.promise });
    window.localStorage.setItem(STAMP_KEY, String(ROW_MODIFIED_MS + 1));
    const Page: React.FC = () => {
      const { theme } = useTheme({ webApi: api, userId: USER_ID });
      return (
        <FluentProvider theme={theme}>
          <ThemeToggle />
        </FluentProvider>
      );
    };
    render(<Page />);
    await flush();

    fireEvent.click(screen.getByRole('button', { name: /Current theme: Light theme\./ }));
    await flush();
    expect(api.updateRecord).toHaveBeenCalledTimes(1);
    expect(api.updateRecord).toHaveBeenCalledWith('sprk_userpreferences', 'p1', { sprk_preferencevalue: 'dark' });
    expect(applyMock).not.toHaveBeenCalled();

    write.resolve({ id: 'p1' });
    await flush();
    expect(applyMock).toHaveBeenCalledTimes(1);
    expect(applyMock).toHaveBeenCalledWith('dark');
    expect(api.updateRecord).toHaveBeenCalledTimes(1);
  });

  it('embedded (no sync config) makes no Dataverse call; a configured instance reads once across re-renders', async () => {
    const embeddedApi = mockApi(darkRow);
    const consoleApi = mockApi(darkRow);
    renderHook(() => useTheme(undefined));
    // A caller that passes a fresh config object on every render (as LegalWorkspace does)
    const { rerender } = renderHook(() => useTheme({ webApi: consoleApi, userId: USER_ID }));
    await flush();
    rerender();
    rerender();
    await flush();

    expect(embeddedApi.retrieveMultipleRecords).not.toHaveBeenCalled();
    expect(consoleApi.retrieveMultipleRecords).toHaveBeenCalledTimes(1);
  });

  it('a rejected write does not throw from setDarkLightMode, keeps the local value and still applies', async () => {
    const api = mockApi(darkRow, { write: () => Promise.reject(new Error('denied')) });
    window.localStorage.setItem(STAMP_KEY, String(ROW_MODIFIED_MS + 1));
    const { result } = renderHook(() => useTheme({ webApi: api, userId: USER_ID }));
    await flush();

    expect(() => act(() => result.current.setDarkLightMode('light'))).not.toThrow();
    await flush();

    expect(window.localStorage.getItem(THEME_STORAGE_KEY)).toBe('light');
    expect(applyMock).toHaveBeenCalledWith('light');
  });
});

describe('ThemeToggle', () => {
  const mount = () =>
    render(
      <FluentProvider theme={webLightTheme}>
        <ThemeToggle />
      </FluentProvider>
    );

  it("negative: a stored 'auto' shows the circle and the 'Light theme' label (the mode in effect)", async () => {
    setStored('auto');
    signalDarkEverywhere();
    mount();

    const button = screen.getByRole('button', { name: /Current theme: Light theme\./ });
    expect(screen.getByTestId('icon-circle')).toBeInTheDocument();
    expect(screen.queryByTestId('icon-sun')).not.toBeInTheDocument();
    expect(screen.queryByTestId('icon-moon')).not.toBeInTheDocument();
    expect(button.getAttribute('aria-label')).not.toMatch(FORBIDDEN_LABEL);

    await userEvent.hover(button);
    const tooltip = await screen.findByText(/^Light theme — click to switch to Dark theme$/);
    expect(tooltip.textContent).not.toMatch(FORBIDDEN_LABEL);
  });

  it("a stored 'dark' shows the same circle and the 'Dark theme' label, with no Auto wording", async () => {
    setStored('dark');
    mount();

    const button = screen.getByRole('button', { name: /Current theme: Dark theme\./ });
    expect(screen.getByTestId('icon-circle')).toBeInTheDocument();
    expect(screen.queryByTestId('icon-moon')).not.toBeInTheDocument();
    expect(button.getAttribute('aria-label')).not.toMatch(FORBIDDEN_LABEL);

    await userEvent.hover(button);
    const tooltip = await screen.findByText(/^Dark theme — click to switch to Light theme$/);
    expect(tooltip.textContent).not.toMatch(FORBIDDEN_LABEL);
  });
});

describe('a theme change outside a model-driven app (FR-12)', () => {
  // The module-level mock stands in for applyMdaTheme everywhere else; here the REAL routine runs, because what
  // matters is whether it navigates. jsdom does not implement navigation: an attempt is reported as
  // "Not implemented: navigation", which is the evidence.
  const applyMock = applyMdaTheme as jest.Mock;
  let errorSpy: jest.SpyInstance;
  const navigations = () => errorSpy.mock.calls.filter(call => String(call[0]).includes('Not implemented: navigation'));

  beforeEach(() => {
    applyMock.mockReset();
    applyMock.mockImplementation(jest.requireActual('../../utils/themeStorage').applyMdaTheme);
    errorSpy = jest.spyOn(console, 'error').mockImplementation(() => undefined);
  });

  afterEach(() => {
    applyMock.mockReset();
    errorSpy.mockRestore();
  });

  const mountToggle = () =>
    render(
      <FluentProvider theme={webLightTheme}>
        <ThemeToggle />
      </FluentProvider>
    );

  it.each([
    ['http://localhost/', '/'],
    ['a standalone code page', '/WebResources/sprk_x?appid=x'],
  ])('a ThemeToggle click on %s changes the theme and does not navigate', (_label, url) => {
    window.history.replaceState({}, '', url);
    mountToggle();

    fireEvent.click(screen.getByRole('button', { name: /Current theme: Light theme\./ }));
    expect(screen.getByRole('button', { name: /Current theme: Dark theme\./ })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /Current theme: Dark theme\./ }));
    expect(screen.getByRole('button', { name: /Current theme: Light theme\./ })).toBeInTheDocument();

    expect(applyMock).toHaveBeenCalledTimes(2); // the real routine ran, and found nothing to switch
    expect(navigations()).toHaveLength(0);
  });

  it('control: the same click on /main.aspx does attempt the shell navigation', () => {
    window.history.replaceState({}, '', '/main.aspx?appid=x');
    mountToggle();

    fireEvent.click(screen.getByRole('button', { name: /Current theme: Light theme\./ }));

    expect(navigations()).toHaveLength(1);
  });

  it('setDarkLightMode from useTheme on a non-MDA page stores the choice and does not navigate', () => {
    window.history.replaceState({}, '', '/');
    const { result } = renderHook(() => useTheme());

    act(() => result.current.setDarkLightMode('dark'));

    expect(result.current.themeMode).toBe('dark');
    expect(window.localStorage.getItem(THEME_STORAGE_KEY)).toBe('dark');
    expect(navigations()).toHaveLength(0);
  });
});

describe('sprk_ThemeMenu.js (injected web resource)', () => {
  type Win = typeof window & { Spaarke?: any };
  const win = window as Win;
  let logSpy: jest.SpyInstance;
  let warnSpy: jest.SpyInstance;

  beforeAll(() => {
    jest.spyOn(console, 'log').mockImplementation(() => undefined);
    const script = document.createElement('script');
    script.textContent = fs.readFileSync(THEME_MENU_SCRIPT, 'utf8');
    document.head.appendChild(script);
    (console.log as jest.Mock).mockRestore();
  });

  beforeEach(() => {
    jest.useFakeTimers(); // init() schedules the logo swap; keep it from running between tests
    logSpy = jest.spyOn(console, 'log').mockImplementation(() => undefined);
    warnSpy = jest.spyOn(console, 'warn').mockImplementation(() => undefined);
  });

  afterEach(() => {
    jest.clearAllTimers();
    jest.useRealTimers();
    logSpy.mockRestore();
    warnSpy.mockRestore();
  });

  it('loads as the global Spaarke.Theme', () => {
    expect(typeof win.Spaarke?.Theme?.setTheme).toBe('function');
  });

  it("setTheme('auto') stores 'light' (one warning), and setTheme('dark') stores 'dark'", () => {
    win.Spaarke.Theme.setTheme('auto');
    expect(window.localStorage.getItem(THEME_STORAGE_KEY)).toBe('light');
    expect(warnSpy).toHaveBeenCalledTimes(1);

    // The URL already carries the flag, so setTheme('dark') stores without navigating (not supported in jsdom).
    window.history.replaceState({}, '', `/?${DARK_FLAG}`);
    win.Spaarke.Theme.setTheme('dark');
    expect(window.localStorage.getItem(THEME_STORAGE_KEY)).toBe('dark');
  });

  describe('persist before reload (FR-11)', () => {
    let errorSpy: jest.SpyInstance;
    const navigations = () => logSpy.mock.calls.filter(call => call[0] === '[Spaarke.Theme] Navigating to:');

    function installXrm(webApi: Partial<IMockApi>): void {
      (window as Win & { Xrm?: unknown }).Xrm = {
        WebApi: webApi,
        Utility: { getGlobalContext: () => ({ userSettings: { userId: `{${USER_ID.toUpperCase()}}` } }) },
      };
    }

    beforeEach(() => {
      window.history.replaceState({}, '', '/?appid=x');
      // jsdom reports the top-window navigation as "not implemented"; the log line is the evidence.
      errorSpy = jest.spyOn(console, 'error').mockImplementation(() => undefined);
    });

    afterEach(() => {
      delete (window as Win & { Xrm?: unknown }).Xrm;
      errorSpy.mockRestore();
    });

    it("setTheme('dark') writes the stamp, issues one write, and navigates only after the write settles", async () => {
      const write = deferred();
      const api = mockApi({ ...darkRow, sprk_preferencevalue: 'light' }, { write: () => write.promise });
      installXrm(api);
      jest.setSystemTime(ROW_MODIFIED_MS + 5000);

      win.Spaarke.Theme.setTheme('dark');
      expect(window.localStorage.getItem(STAMP_KEY)).toBe(String(ROW_MODIFIED_MS + 5000));
      await flush();

      expect(api.retrieveMultipleRecords).toHaveBeenCalledTimes(1);
      const [entity, query] = api.retrieveMultipleRecords.mock.calls[0];
      expect(entity).toBe('sprk_userpreferences');
      expect(query).toContain(`$select=sprk_userpreferencesid&$filter=_sprk_userid_value eq ${USER_ID}`);
      expect(api.updateRecord).toHaveBeenCalledTimes(1);
      expect(api.updateRecord).toHaveBeenCalledWith('sprk_userpreferences', 'p1', { sprk_preferencevalue: 'dark' });
      expect(api.createRecord).not.toHaveBeenCalled();
      expect(navigations()).toHaveLength(0);

      write.resolve({ id: 'p1' });
      await flush();
      expect(navigations()).toEqual([['[Spaarke.Theme] Navigating to:', `http://localhost/?appid=x&${DARK_FLAG}`]]);
    });

    it('creates the row through sprk_UserId when none exists, and navigates at 2000 ms if the write never settles', async () => {
      const api = mockApi(null, { write: () => new Promise(() => undefined) });
      installXrm(api);

      win.Spaarke.Theme.setTheme('dark');
      await flush();
      expect(api.createRecord).toHaveBeenCalledTimes(1);
      expect(api.createRecord).toHaveBeenCalledWith('sprk_userpreferences', {
        sprk_preferencetype: 100000003,
        sprk_preferencevalue: 'dark',
        'sprk_UserId@odata.bind': `/systemusers(${USER_ID})`,
      });

      jest.advanceTimersByTime(1999);
      expect(navigations()).toHaveLength(0);
      jest.advanceTimersByTime(1);
      expect(navigations()).toHaveLength(1);
      jest.advanceTimersByTime(5000);
      expect(navigations()).toHaveLength(1); // exactly once
    });

    it('a rejected query does not throw; the local value stays and the shell still switches', async () => {
      installXrm(mockApi(darkRow, { retrieve: () => Promise.reject(new Error('offline')) }));

      expect(() => win.Spaarke.Theme.setTheme('dark')).not.toThrow();
      await flush();

      expect(window.localStorage.getItem(THEME_STORAGE_KEY)).toBe('dark');
      expect(navigations()).toHaveLength(1);
    });

    it('the SpaarkeMaster mirror equals the source', () => {
      const mirror = path.resolve(CLIENT_ROOT, '../dataverse/solutions/SpaarkeMaster/WebResources/sprk_ThemeMenu.js');
      expect(fs.readFileSync(mirror, 'utf8')).toBe(fs.readFileSync(THEME_MENU_SCRIPT, 'utf8'));
    });
  });

  it("isSelected('light') is true and isSelected('dark') false when nothing is stored", () => {
    expect(win.Spaarke.Theme.isSelected('light')).toBe(true);
    expect(win.Spaarke.Theme.isSelected('dark')).toBe(false);
  });

  it("isSelected treats a stored 'auto' as light", () => {
    setStored('auto');
    expect(win.Spaarke.Theme.isSelected('light')).toBe(true);
    expect(win.Spaarke.Theme.isSelected('auto')).toBe(false);
  });

  it.each([
    ['with the dark flag in the URL', `/?appid=x&${DARK_FLAG}`],
    ['without the dark flag', '/?appid=x'],
  ])("init() with stored 'auto' behaves exactly as with stored 'light' %s", (_label, url) => {
    const runInit = (stored: string): unknown[][] => {
      window.history.replaceState({}, '', url);
      setStored(stored);
      logSpy.mockClear();
      win.Spaarke.Theme.init();
      jest.clearAllTimers();
      return logSpy.mock.calls;
    };

    // jsdom reports the attempted navigation as "not implemented"; the log line carries the target URL.
    const errorSpy = jest.spyOn(console, 'error').mockImplementation(() => undefined);
    try {
      const asLight = runInit('light');
      const asAuto = runInit('auto');
      expect(asAuto).toEqual(asLight);
      if (url.includes(DARK_FLAG)) {
        expect(asAuto).toContainEqual(['[Spaarke.Theme] Auto-redirecting to light mode:', 'http://localhost/?appid=x']);
      } else {
        expect(asAuto.some(call => String(call[0]).includes('redirecting'))).toBe(false);
      }
    } finally {
      errorSpy.mockRestore();
    }
  });
});
