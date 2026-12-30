/**
 * A theme switch that reloads the page is refused while a record form has unsaved edits (owner, 2026-12-11).
 *
 * The command-bar Dark Mode switch reloads the top page into the new theme, which would drop a form's unsaved edits.
 * sprk_ThemeMenu.js never saves the record (ADR-006 rule 1a, Path C): it tells the user to save first and changes
 * nothing (no stored theme, no reload). The command's own form and the page's form both count. A clean form, a grid,
 * or a switch that needs no reload goes ahead.
 *
 * Like themeMenuDialogResume.test.ts, the REAL classic web resource is injected as a <script> into the jsdom window.
 */
import * as fs from 'fs';
import * as path from 'path';

const CLIENT_ROOT = path.resolve(__dirname, '../../../..');
const THEME_MENU_SCRIPT = path.join(CLIENT_ROOT, 'webresources/js/sprk_ThemeMenu.js');

// eslint-disable-next-line @typescript-eslint/no-explicit-any
type Win = typeof window & { Spaarke?: any; Xrm?: any };
const win = window as Win;

const RECORD_LIGHT =
  '/main.aspx?appid=app&pagetype=entityrecord&etn=sprk_matter&id=6f9619ff-8b86-d011-b42d-00c04fc964ff';
const RECORD_DARK = RECORD_LIGHT + '&flags=themeOption%3Ddarkmode';

function injectThemeMenu(): void {
  const script = document.createElement('script');
  script.textContent = fs.readFileSync(THEME_MENU_SCRIPT, 'utf8');
  document.head.appendChild(script);
}

/** A record form context with the given dirty state; save is a spy that must never be called. */
function formOf(dirty: boolean) {
  return {
    data: {
      getIsDirty: jest.fn(() => dirty),
      save: jest.fn(() => Promise.resolve()),
      entity: { getEntityName: () => 'sprk_matter', getId: () => '{6F9619FF-8B86-D011-B42D-00C04FC964FF}' },
    },
  };
}

/** Let any promise chains settle. */
async function settle(): Promise<void> {
  for (let i = 0; i < 5; i++) await Promise.resolve();
}

describe('sprk_ThemeMenu.js: a theme switch is refused while a form has unsaved edits', () => {
  let openAlertDialog: jest.Mock;

  beforeAll(() => {
    jest.spyOn(console, 'log').mockImplementation(() => undefined);
    injectThemeMenu();
  });

  beforeEach(() => {
    jest.spyOn(console, 'log').mockImplementation(() => undefined);
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    // jsdom does not implement navigation: the reload attempt is reported through console.error.
    jest.spyOn(console, 'error').mockImplementation(() => undefined);
    jest.useFakeTimers();
    window.localStorage.clear();
    window.sessionStorage.clear();
    openAlertDialog = jest.fn(() => Promise.resolve());
    win.Xrm = { Navigation: { openAlertDialog, navigateTo: jest.fn(() => Promise.resolve()) } };
    window.history.replaceState({}, '', RECORD_LIGHT);
  });

  afterEach(() => {
    jest.clearAllTimers();
    jest.useRealTimers();
    jest.restoreAllMocks();
    delete win.Xrm;
    window.history.replaceState({}, '', '/');
  });

  it('a dirty form: tells the user to save first, never saves, and stores no theme', async () => {
    const form = formOf(true);

    win.Spaarke.Theme.setTheme('dark', form);
    await settle();

    expect(openAlertDialog).toHaveBeenCalledTimes(1);
    expect(openAlertDialog.mock.calls[0][0].text).toMatch(/Save your changes first/);
    expect(form.data.save).not.toHaveBeenCalled();
    expect(window.localStorage.getItem('spaarke-theme')).toBeNull();
  });

  it('the page form is dirty (the command runs from a clean dialog form): refused too', () => {
    win.Xrm.Page = { data: { getIsDirty: () => true } };

    win.Spaarke.Theme.setTheme('dark', formOf(false));

    expect(openAlertDialog).toHaveBeenCalledTimes(1);
    expect(window.localStorage.getItem('spaarke-theme')).toBeNull();
  });

  it('no alert API: still refused (a reload would drop the edits)', () => {
    win.Xrm = {};

    win.Spaarke.Theme.setTheme('dark', formOf(true));

    expect(window.localStorage.getItem('spaarke-theme')).toBeNull();
  });

  it('a clean form: switches without asking', () => {
    win.Spaarke.Theme.setTheme('dark', formOf(false));

    expect(openAlertDialog).not.toHaveBeenCalled();
    expect(window.localStorage.getItem('spaarke-theme')).toBe('dark');
  });

  it('a grid (no form data): switches without asking', () => {
    win.Spaarke.Theme.setTheme('dark', { getGrid: () => ({}) });

    expect(openAlertDialog).not.toHaveBeenCalled();
    expect(window.localStorage.getItem('spaarke-theme')).toBe('dark');
  });

  it('no reload needed (already in the chosen theme): goes ahead', () => {
    window.history.replaceState({}, '', RECORD_DARK);

    win.Spaarke.Theme.setTheme('dark', formOf(true));

    expect(openAlertDialog).not.toHaveBeenCalled();
    expect(window.localStorage.getItem('spaarke-theme')).toBe('dark');
  });
});

describe('sprk_ThemeMenu.js init: a theme changed elsewhere never reloads over unsaved edits', () => {
  let log: jest.SpyInstance;

  beforeAll(() => {
    jest.spyOn(console, 'log').mockImplementation(() => undefined);
    injectThemeMenu();
  });

  beforeEach(() => {
    log = jest.spyOn(console, 'log').mockImplementation(() => undefined);
    jest.spyOn(console, 'error').mockImplementation(() => undefined); // jsdom reports the navigation attempt here
    window.localStorage.clear();
    window.localStorage.setItem('spaarke-theme', 'dark'); // another tab switched to Dark
    window.history.replaceState({}, '', RECORD_LIGHT);
  });

  afterEach(() => {
    jest.restoreAllMocks();
    delete win.Xrm;
    window.localStorage.clear();
    window.history.replaceState({}, '', '/');
  });

  const logged = (text: string) => log.mock.calls.some(c => String(c[0]).includes(text));

  it('a dirty form: the reload is deferred (no redirect)', () => {
    win.Xrm = { Page: { data: { getIsDirty: () => true } } };

    win.Spaarke.Theme.init();

    expect(logged('Theme reload deferred')).toBe(true);
    expect(logged('Auto-redirecting')).toBe(false);
  });

  it('a clean form: reloads into the stored theme', () => {
    win.Xrm = { Page: { data: { getIsDirty: () => false } } };

    win.Spaarke.Theme.init();

    expect(logged('Auto-redirecting to dark mode')).toBe(true);
  });

  it('no form on the page (a grid): reloads, and a throwing getIsDirty does not block it', () => {
    win.Xrm = {
      Page: {
        data: {
          getIsDirty: () => {
            throw new Error('no form');
          },
        },
      },
    };

    win.Spaarke.Theme.init();

    expect(logged('Auto-redirecting to dark mode')).toBe(true);
  });
});
