/**
 * A theme change from a record shown in a dialog reopens that record's dialog after the reload (owner, 2026-12-06).
 *
 * The Dark Mode button on a record form reloads the top page into the new theme, which drops a dialog. sprk_ThemeMenu.js
 * notes the dialog's record in sessionStorage before the reload (it is handed the form as the ribbon's PrimaryControl);
 * the reloaded page reopens it: a table page from the ribbon script's init, the Console from resumeThemeDialogRecord.
 *
 * Like themeMenuUrlParity.test.ts, the REAL classic web resource is injected as a <script> into the jsdom window, so the
 * script's writer and both readers run against one storage key and value shape.
 */
import * as fs from 'fs';
import * as path from 'path';
import {
  resumeThemeDialogRecord,
  RESUME_DIALOG_RECORD_KEY,
  RESUME_DIALOG_RECORD_MAX_AGE_MS,
} from '../utils/themeStorage';

const CLIENT_ROOT = path.resolve(__dirname, '../../../..');
const THEME_MENU_SCRIPT = path.join(CLIENT_ROOT, 'webresources/js/sprk_ThemeMenu.js');

// eslint-disable-next-line @typescript-eslint/no-explicit-any
type Win = typeof window & { Spaarke?: any; Xrm?: any };
const win = window as Win;

const RECORD_ID = '6f9619ff-8b86-d011-b42d-00c04fc964ff';
const OTHER_ID = '0a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d';
const LIST_LIGHT = '/main.aspx?appid=app&pagetype=entitylist&etn=sprk_matter';
const LIST_DARK = LIST_LIGHT + '&flags=themeOption%3Ddarkmode';
const RECORD_DIALOG = {
  target: 2,
  position: 1,
  width: { value: 85, unit: '%' },
  height: { value: 85, unit: '%' },
};

function injectThemeMenu(): void {
  const script = document.createElement('script');
  script.textContent = fs.readFileSync(THEME_MENU_SCRIPT, 'utf8');
  document.head.appendChild(script);
}

/** A form context as the ribbon's PrimaryControl hands it over. */
function formOf(entityName: string, id: string) {
  return { data: { entity: { getEntityName: () => entityName, getId: () => id } } };
}

function noted(): unknown {
  const raw = window.sessionStorage.getItem(RESUME_DIALOG_RECORD_KEY);
  return raw === null ? null : JSON.parse(raw);
}

function note(value: Record<string, unknown>): void {
  window.sessionStorage.setItem(RESUME_DIALOG_RECORD_KEY, JSON.stringify(value));
}

describe('sprk_ThemeMenu.js and resumeThemeDialogRecord: a record dialog survives a theme change', () => {
  let navigateTo: jest.Mock;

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
    navigateTo = jest.fn(() => Promise.resolve());
    win.Xrm = { Navigation: { navigateTo } };
  });

  afterEach(() => {
    jest.clearAllTimers();
    jest.useRealTimers();
    jest.restoreAllMocks();
    delete win.Xrm;
    window.history.replaceState({}, '', '/');
  });

  describe('setTheme notes the record only for a saved record shown over another page', () => {
    it('a record form in a dialog over a list: notes its table, bare id and the new theme', () => {
      window.history.replaceState({}, '', LIST_LIGHT);
      const before = Date.now();

      win.Spaarke.Theme.setTheme('dark', formOf('sprk_Matter', `{${RECORD_ID.toUpperCase()}}`));

      expect(noted()).toEqual({
        entityName: 'sprk_matter',
        entityId: RECORD_ID,
        theme: 'dark',
        at: expect.any(Number),
      });
      expect((noted() as { at: number }).at).toBeGreaterThanOrEqual(before);
    });

    it('a record form over a different record: notes the dialog record', () => {
      window.history.replaceState({}, '', `/main.aspx?pagetype=entityrecord&etn=sprk_matter&id=${OTHER_ID}`);

      win.Spaarke.Theme.setTheme('dark', formOf('sprk_matter', RECORD_ID));

      expect(noted()).toMatchObject({ entityName: 'sprk_matter', entityId: RECORD_ID });
    });

    it.each([
      [
        'the record open full page',
        `/main.aspx?pagetype=entityrecord&etn=sprk_matter&id=%7B${RECORD_ID}%7D`,
        formOf('sprk_matter', RECORD_ID),
      ],
      ['a list (the grid has no record)', LIST_LIGHT, { getGrid: () => ({}) }],
      ['a new record with no id yet', LIST_LIGHT, formOf('sprk_matter', '')],
      ['no PrimaryControl (an older ribbon)', LIST_LIGHT, undefined],
      [
        'a form whose entity throws',
        LIST_LIGHT,
        {
          data: {
            entity: {
              getEntityName: () => {
                throw new Error('x');
              },
              getId: () => RECORD_ID,
            },
          },
        },
      ],
    ])('negative: %s notes nothing', (_name, url, control) => {
      window.history.replaceState({}, '', url);

      expect(() => win.Spaarke.Theme.setTheme('dark', control)).not.toThrow();

      expect(noted()).toBeNull();
    });

    it('negative: no reload (the page is already in that theme) notes nothing', () => {
      window.history.replaceState({}, '', LIST_DARK);

      win.Spaarke.Theme.setTheme('dark', formOf('sprk_matter', RECORD_ID));

      expect(noted()).toBeNull();
    });

    it('negative: blocked sessionStorage does not stop the theme change', () => {
      window.history.replaceState({}, '', LIST_LIGHT);
      jest.spyOn(Storage.prototype, 'setItem').mockImplementation(function (this: Storage, key: string) {
        if (this === window.sessionStorage) throw new DOMException('blocked', 'SecurityError');
        void key;
      });

      expect(() => win.Spaarke.Theme.setTheme('dark', formOf('sprk_matter', RECORD_ID))).not.toThrow();
    });
  });

  describe('the reloaded table page reopens it from init, once', () => {
    it('opens the noted record in the standard record dialog and removes the note', () => {
      window.localStorage.setItem('spaarke-theme', 'dark');
      window.history.replaceState({}, '', LIST_LIGHT);
      win.Spaarke.Theme.setTheme('dark', formOf('sprk_matter', RECORD_ID));
      window.history.replaceState({}, '', LIST_DARK); // the reload

      win.Spaarke.Theme.init();
      win.Spaarke.Theme.init(); // the enable rule runs again on every command-bar refresh

      expect(navigateTo).toHaveBeenCalledTimes(1);
      expect(navigateTo).toHaveBeenCalledWith(
        { pageType: 'entityrecord', entityName: 'sprk_matter', entityId: RECORD_ID },
        RECORD_DIALOG
      );
      expect(noted()).toBeNull();
    });

    it.each([
      ['older than the age limit', { at: Date.now() - RESUME_DIALOG_RECORD_MAX_AGE_MS - 1 }],
      ['from the future', { at: Date.now() + 60000 }],
      ['for the other theme (the reload was cancelled)', { theme: 'light' }],
      ['with a malformed id', { entityId: 'not-a-guid' }],
      ['with a malformed table name', { entityName: 'sprk matter' }],
    ])('negative: a note %s is dropped, not opened', (_name, override) => {
      window.localStorage.setItem('spaarke-theme', 'dark');
      window.history.replaceState({}, '', LIST_DARK);
      note({ entityName: 'sprk_matter', entityId: RECORD_ID, theme: 'dark', at: Date.now(), ...override });

      win.Spaarke.Theme.init();

      expect(navigateTo).not.toHaveBeenCalled();
      expect(noted()).toBeNull();
    });

    it('negative: unparseable note text is dropped without throwing', () => {
      window.localStorage.setItem('spaarke-theme', 'dark');
      window.history.replaceState({}, '', LIST_DARK);
      window.sessionStorage.setItem(RESUME_DIALOG_RECORD_KEY, '{not json');

      expect(() => win.Spaarke.Theme.init()).not.toThrow();

      expect(navigateTo).not.toHaveBeenCalled();
      expect(noted()).toBeNull();
    });

    it('negative: init that still has to redirect keeps the note for the page it redirects to', () => {
      window.localStorage.setItem('spaarke-theme', 'dark');
      window.history.replaceState({}, '', LIST_LIGHT); // not yet in the stored theme
      note({ entityName: 'sprk_matter', entityId: RECORD_ID, theme: 'dark', at: Date.now() });

      win.Spaarke.Theme.init();

      expect(navigateTo).not.toHaveBeenCalled();
      expect(noted()).not.toBeNull();
    });
  });

  describe('the Console reopens it with resumeThemeDialogRecord', () => {
    it('opens the record the ribbon script noted, with the same page input and dialog options, once', () => {
      window.history.replaceState({}, '', '/main.aspx?appid=app&pagetype=webresource&webresourceName=sprk_spaarkeai');
      win.Spaarke.Theme.setTheme('dark', formOf('sprk_project', RECORD_ID));
      window.history.replaceState(
        {},
        '',
        '/main.aspx?appid=app&pagetype=webresource&webresourceName=sprk_spaarkeai&flags=themeOption%3Ddarkmode'
      );

      expect(resumeThemeDialogRecord()).toBe(true);
      expect(resumeThemeDialogRecord()).toBe(false);

      expect(navigateTo).toHaveBeenCalledTimes(1);
      expect(navigateTo).toHaveBeenCalledWith(
        { pageType: 'entityrecord', entityName: 'sprk_project', entityId: RECORD_ID },
        RECORD_DIALOG
      );
    });

    it.each([
      ['no note', null],
      [
        'a stale note',
        {
          entityName: 'sprk_matter',
          entityId: RECORD_ID,
          theme: 'dark',
          at: Date.now() - RESUME_DIALOG_RECORD_MAX_AGE_MS - 1,
        },
      ],
      [
        'a note for the other theme',
        { entityName: 'sprk_matter', entityId: RECORD_ID, theme: 'light', at: Date.now() },
      ],
      ['a note with no id', { entityName: 'sprk_matter', theme: 'dark', at: Date.now() }],
    ])('negative: %s opens nothing', (_name, value) => {
      window.history.replaceState({}, '', LIST_DARK);
      if (value) note(value);

      expect(resumeThemeDialogRecord()).toBe(false);

      expect(navigateTo).not.toHaveBeenCalled();
      expect(noted()).toBeNull();
    });

    it('negative: no Xrm host (outside a model-driven app) opens nothing and does not throw', () => {
      delete win.Xrm;
      window.history.replaceState({}, '', LIST_DARK);
      note({ entityName: 'sprk_matter', entityId: RECORD_ID, theme: 'dark', at: Date.now() });

      expect(resumeThemeDialogRecord()).toBe(false);
      expect(noted()).toBeNull();
    });

    it('negative: a failed navigateTo is swallowed', async () => {
      navigateTo.mockImplementation(() => Promise.reject(new Error('closed')));
      window.history.replaceState({}, '', LIST_DARK);
      note({ entityName: 'sprk_matter', entityId: RECORD_ID, theme: 'dark', at: Date.now() });

      expect(resumeThemeDialogRecord()).toBe(true);
      await Promise.resolve();
    });
  });
});
