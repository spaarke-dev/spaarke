/**
 * sprk_ThemeMenu.js never throws when browser storage is blocked (spec NFR-03).
 *
 * With `localStorage.getItem` / `setItem` throwing (blocked site data, a sandboxed frame), `Spaarke.Theme.init`,
 * `setTheme` and `isSelected` must not throw: a blocked read gives light, a blocked write is skipped.
 *
 * Like themeMenuUrlParity.test.ts, the REAL classic web resource is injected as a <script> into the jsdom window.
 */
import * as fs from 'fs';
import * as path from 'path';

const CLIENT_ROOT = path.resolve(__dirname, '../../../..');
const THEME_MENU_SCRIPT = path.join(CLIENT_ROOT, 'webresources/js/sprk_ThemeMenu.js');

type Win = typeof window & { Spaarke?: any };
const win = window as Win;

function injectThemeMenu(): void {
  const log = jest.spyOn(console, 'log').mockImplementation(() => undefined);
  try {
    const script = document.createElement('script');
    script.textContent = fs.readFileSync(THEME_MENU_SCRIPT, 'utf8');
    document.head.appendChild(script);
  } finally {
    log.mockRestore();
  }
}

describe('sprk_ThemeMenu.js with blocked storage', () => {
  let getSpy: jest.SpyInstance;
  let setSpy: jest.SpyInstance;
  let logSpy: jest.SpyInstance;
  let warnSpy: jest.SpyInstance;
  let errorSpy: jest.SpyInstance;

  beforeAll(() => {
    injectThemeMenu();
  });

  beforeEach(() => {
    jest.useFakeTimers();
    logSpy = jest.spyOn(console, 'log').mockImplementation(() => undefined);
    warnSpy = jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    // jsdom does not implement navigation: an attempt is reported through console.error, which is not a throw.
    errorSpy = jest.spyOn(console, 'error').mockImplementation(() => undefined);
    const blocked = (): never => {
      throw new DOMException('The operation is insecure.', 'SecurityError');
    };
    getSpy = jest.spyOn(Storage.prototype, 'getItem').mockImplementation(blocked);
    setSpy = jest.spyOn(Storage.prototype, 'setItem').mockImplementation(blocked);
  });

  afterEach(() => {
    getSpy.mockRestore();
    setSpy.mockRestore();
    jest.clearAllTimers();
    jest.useRealTimers();
    logSpy.mockRestore();
    warnSpy.mockRestore();
    errorSpy.mockRestore();
    window.history.replaceState({}, '', '/');
  });

  it('exposes the handler', () => {
    expect(typeof win.Spaarke?.Theme?.init).toBe('function');
  });

  it('init does not throw when getItem throws (stored theme reads as light)', () => {
    expect(() => win.Spaarke.Theme.init()).not.toThrow();
    expect(getSpy).toHaveBeenCalled(); // the read really was attempted and blocked
  });

  it('init on an MDA URL that carries the dark flag treats blocked storage as light and does not throw', () => {
    window.history.replaceState({}, '', '/main.aspx?appid=x&flags=themeOption%3Ddarkmode');

    expect(() => win.Spaarke.Theme.init()).not.toThrow();
  });

  it.each(['light', 'dark', 'auto'])('setTheme(%p) does not throw when setItem throws', theme => {
    expect(() => win.Spaarke.Theme.setTheme(theme)).not.toThrow();
    expect(setSpy).toHaveBeenCalled(); // the write really was attempted and blocked
  });

  it('setTheme still dispatches spaarke-theme-change when setItem throws', () => {
    const listener = jest.fn();
    window.addEventListener('spaarke-theme-change', listener);
    try {
      win.Spaarke.Theme.setTheme('dark');
    } finally {
      window.removeEventListener('spaarke-theme-change', listener);
    }

    expect(listener).toHaveBeenCalledTimes(1);
    expect((listener.mock.calls[0][0] as CustomEvent).detail).toEqual({ theme: 'dark' });
  });

  it('isSelected does not throw when getItem throws: light is the selected theme', () => {
    expect(() => win.Spaarke.Theme.isSelected('light')).not.toThrow();
    expect(win.Spaarke.Theme.isSelected('light')).toBe(true);
    expect(win.Spaarke.Theme.isSelected('dark')).toBe(false);
  });
});
