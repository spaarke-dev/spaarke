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
import { act, render, renderHook, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, webDarkTheme, webLightTheme } from '@fluentui/react-components';
import { THEME_CHANGE_EVENT, THEME_STORAGE_KEY } from '../../utils/themeStorage';

// applyMdaTheme would navigate the top window (not supported in jsdom).
jest.mock('../../utils/themeStorage', () => ({
  ...jest.requireActual('../../utils/themeStorage'),
  applyMdaTheme: jest.fn(),
}));

// Named stand-ins so the test can tell which icon the toggle renders.
jest.mock('@fluentui/react-icons', () => ({
  ...jest.requireActual('@fluentui/react-icons'),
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

describe('ThemeToggle', () => {
  const mount = () =>
    render(
      <FluentProvider theme={webLightTheme}>
        <ThemeToggle />
      </FluentProvider>
    );

  it("negative: a stored 'auto' shows the sun and the 'Light theme' label (the mode in effect)", async () => {
    setStored('auto');
    signalDarkEverywhere();
    mount();

    const button = screen.getByRole('button', { name: /Current theme: Light theme\./ });
    expect(screen.getByTestId('icon-sun')).toBeInTheDocument();
    expect(screen.queryByTestId('icon-moon')).not.toBeInTheDocument();
    expect(button.getAttribute('aria-label')).not.toMatch(FORBIDDEN_LABEL);

    await userEvent.hover(button);
    const tooltip = await screen.findByText(/^Light theme — click to switch to Dark theme$/);
    expect(tooltip.textContent).not.toMatch(FORBIDDEN_LABEL);
  });

  it("a stored 'dark' shows the moon and the 'Dark theme' label, with no Auto wording", async () => {
    setStored('dark');
    mount();

    const button = screen.getByRole('button', { name: /Current theme: Dark theme\./ });
    expect(screen.getByTestId('icon-moon')).toBeInTheDocument();
    expect(button.getAttribute('aria-label')).not.toMatch(FORBIDDEN_LABEL);

    await userEvent.hover(button);
    const tooltip = await screen.findByText(/^Dark theme — click to switch to Light theme$/);
    expect(tooltip.textContent).not.toMatch(FORBIDDEN_LABEL);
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
