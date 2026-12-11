/**
 * A theme switch that reloads the page asks first when the record form has unsaved edits (owner, 2026-12-11).
 *
 * The command-bar Dark Mode switch reloads the top page into the new theme, which would drop a form's unsaved edits.
 * sprk_ThemeMenu.js asks "Save and switch" / "Cancel": Save saves, then switches only if the save succeeded; Cancel and a
 * failed save change nothing (no stored theme, no reload). A clean form, a grid, or a switch that needs no reload does
 * not ask.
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

/** A record form context with the given dirty state and save outcome. */
function formOf(dirty: boolean, save: () => Promise<void> = () => Promise.resolve()) {
  return {
    data: {
      getIsDirty: jest.fn(() => dirty),
      save: jest.fn(save),
      entity: { getEntityName: () => 'sprk_matter', getId: () => '{6F9619FF-8B86-D011-B42D-00C04FC964FF}' },
    },
  };
}

/** Let the confirm dialog's and the save's promise chains settle. */
async function settle(): Promise<void> {
  for (let i = 0; i < 5; i++) await Promise.resolve();
}

describe('sprk_ThemeMenu.js: a theme switch asks before it reloads a form with unsaved edits', () => {
  let openConfirmDialog: jest.Mock;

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
    openConfirmDialog = jest.fn(() => Promise.resolve({ confirmed: true }));
    win.Xrm = { Navigation: { openConfirmDialog, navigateTo: jest.fn(() => Promise.resolve()) } };
    window.history.replaceState({}, '', RECORD_LIGHT);
  });

  afterEach(() => {
    jest.clearAllTimers();
    jest.useRealTimers();
    jest.restoreAllMocks();
    delete win.Xrm;
    window.history.replaceState({}, '', '/');
  });

  it('a dirty form: asks with "Save and switch" / "Cancel" before storing anything', () => {
    const form = formOf(true);

    win.Spaarke.Theme.setTheme('dark', form);

    expect(openConfirmDialog).toHaveBeenCalledTimes(1);
    expect(openConfirmDialog.mock.calls[0][0]).toMatchObject({
      confirmButtonLabel: 'Save and switch',
      cancelButtonLabel: 'Cancel',
    });
    expect(window.localStorage.getItem('spaarke-theme')).toBeNull();
  });

  it('"Save and switch": saves the record, then stores the new theme', async () => {
    const form = formOf(true);

    win.Spaarke.Theme.setTheme('dark', form);
    await settle();

    expect(form.data.save).toHaveBeenCalledTimes(1);
    expect(window.localStorage.getItem('spaarke-theme')).toBe('dark');
  });

  it('Cancel: no save, no stored theme', async () => {
    openConfirmDialog.mockImplementation(() => Promise.resolve({ confirmed: false }));
    const form = formOf(true);

    win.Spaarke.Theme.setTheme('dark', form);
    await settle();

    expect(form.data.save).not.toHaveBeenCalled();
    expect(window.localStorage.getItem('spaarke-theme')).toBeNull();
  });

  it('a failed save: the theme is not changed', async () => {
    const form = formOf(true, () => Promise.reject(new Error('required field missing')));

    win.Spaarke.Theme.setTheme('dark', form);
    await settle();

    expect(form.data.save).toHaveBeenCalledTimes(1);
    expect(window.localStorage.getItem('spaarke-theme')).toBeNull();
  });

  it('a clean form: switches without asking', () => {
    win.Spaarke.Theme.setTheme('dark', formOf(false));

    expect(openConfirmDialog).not.toHaveBeenCalled();
    expect(window.localStorage.getItem('spaarke-theme')).toBe('dark');
  });

  it('a grid (no form data): switches without asking', () => {
    win.Spaarke.Theme.setTheme('dark', { getGrid: () => ({}) });

    expect(openConfirmDialog).not.toHaveBeenCalled();
    expect(window.localStorage.getItem('spaarke-theme')).toBe('dark');
  });

  it('no reload needed (already in the chosen theme): does not ask', () => {
    window.history.replaceState({}, '', RECORD_DARK);

    win.Spaarke.Theme.setTheme('dark', formOf(true));

    expect(openConfirmDialog).not.toHaveBeenCalled();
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
