/**
 * Task 148 (spaarkeai-word-add-in-r1, owner 2026-12-02): the Quick Save dialog is compact and follows the host's
 * light/dark theme. "if i select 'Quick Save' a very large outlook window opens; instead it should be a more compact
 * dialog (also it doesn't seem to have theme light/dark matching the system setting--for me should be dark mode)".
 *
 * A dialog page cannot read `Office.context.officeTheme` (it may call only `messageParent` and `isSetSupported`), so
 * the opener passes the theme in the URL and the page applies it before first paint; with no theme the page follows
 * `prefers-color-scheme`. The page tests run the page's own head script against its own markup (no copy of the logic).
 */

import * as fs from 'fs';
import * as path from 'path';

import { openQuickSaveDialog, DIALOG_SIZE } from '@shared/commands/quickSaveDialog';
import { hostThemeKindOf, readHostThemeKind } from '@shared/taskpane/services/hostThemeKind';

const ORG = 'https://spaarkedev1.crm.dynamics.com';
const HTML = fs.readFileSync(path.join(__dirname, '..', '..', '..', 'shared', 'commands', 'notify.html'), 'utf8');

type OfficeContextWithTheme = { officeTheme?: { bodyBackgroundColor?: string; controlBackgroundColor?: string } };

function setHostTheme(theme: OfficeContextWithTheme['officeTheme']): void {
  const context = global.Office.context as unknown as OfficeContextWithTheme;
  if (theme === undefined) {
    delete context.officeTheme;
  } else {
    context.officeTheme = theme;
  }
}

describe('Quick Save dialog opener: compact size and the host theme (task 148)', () => {
  let displayDialogAsync: jest.Mock;
  let dialogApi12: boolean;

  const urlOf = (index: number): URL => new URL(displayDialogAsync.mock.calls[index]![0] as string);

  beforeEach(() => {
    jest.useFakeTimers();
    dialogApi12 = true;
    displayDialogAsync = jest.fn((_url: string, _options: unknown, callback: (result: unknown) => void) => {
      callback({
        status: 'succeeded',
        value: { close: jest.fn(), addEventHandler: jest.fn(), messageChild: jest.fn() },
      });
    });
    const ui = global.Office.context.ui as unknown as Record<string, unknown>;
    ui.displayDialogAsync = displayDialogAsync;
    (global.Office.context as unknown as { requirements: unknown }).requirements = {
      isSetSupported: jest.fn((name: string, version: string) =>
        name === 'DialogApi' && version === '1.2' ? dialogApi12 : false
      ),
    };
  });

  afterEach(() => {
    setHostTheme(undefined);
    jest.useRealTimers();
  });

  const open = () =>
    openQuickSaveDialog({ onComplete: jest.fn(), orgUrl: ORG, pagePath: '/word/commands-notify.html' });

  it('openQuickSaveDialog_AnyHost_OpensAtTheCompactSize', async () => {
    await open();
    expect(DIALOG_SIZE).toEqual({ height: 25, width: 30 });
    expect(displayDialogAsync.mock.calls[0]![1]).toMatchObject({ height: 25, width: 30, promptBeforeOpen: false });
  });

  it('openQuickSaveDialog_WebBasedHost_AsksForAnInWindowOverlay (owner live check 2026-12-02)', async () => {
    await open();
    expect(displayDialogAsync.mock.calls[0]![1]).toMatchObject({ displayInIframe: true });
  });

  it('openQuickSaveDialog_DarkHost_PassesThemeDark', async () => {
    setHostTheme({ bodyBackgroundColor: '#292929', controlBackgroundColor: '#3d3d3d' });
    await open();
    expect(urlOf(0).searchParams.get('theme')).toBe('dark');
  });

  it('openQuickSaveDialog_LightHost_PassesThemeLight', async () => {
    setHostTheme({ bodyBackgroundColor: '#FFFFFF', controlBackgroundColor: '#FFFFFF' });
    await open();
    expect(urlOf(0).searchParams.get('theme')).toBe('light');
  });

  it('openQuickSaveDialog_HostWithoutTheme_SendsNoThemeParameter', async () => {
    setHostTheme(undefined);
    await open();
    expect(urlOf(0).searchParams.has('theme')).toBe(false);
  });

  it('openQuickSaveDialog_ReopenPath_KeepsTheTheme', async () => {
    dialogApi12 = false; // older host: the result is shown by closing and reopening the page
    setHostTheme({ bodyBackgroundColor: '#1f1f1f' });
    const dialog = await open();
    await dialog.show({ message: 'Spaarke did not save this document.', status: 'error' });
    expect(displayDialogAsync).toHaveBeenCalledTimes(2);
    expect(urlOf(1).searchParams.get('status')).toBe('error');
    expect(urlOf(1).searchParams.get('theme')).toBe('dark');
  });
});

describe('hostThemeKind: the one rule the pane and the dialog share (task 148)', () => {
  it('hostThemeKindOf_BlackBackground_IsHighContrast', () => {
    expect(hostThemeKindOf({ bodyBackgroundColor: '#000000' })).toBe('high-contrast');
    expect(hostThemeKindOf({ controlBackgroundColor: '#000000', bodyBackgroundColor: '#ffffff' })).toBe(
      'high-contrast'
    );
  });

  it('hostThemeKindOf_DarkBackground_IsDark', () => {
    expect(hostThemeKindOf({ bodyBackgroundColor: '#292929' })).toBe('dark');
    expect(hostThemeKindOf({ bodyBackgroundColor: '#1F1F1F' })).toBe('dark');
  });

  it('hostThemeKindOf_LightOrMissingBackground_IsLight', () => {
    expect(hostThemeKindOf({ bodyBackgroundColor: '#ffffff' })).toBe('light');
    expect(hostThemeKindOf({})).toBe('light');
  });

  it('readHostThemeKind_NoOfficeTheme_ReturnsNull', () => {
    setHostTheme(undefined);
    expect(readHostThemeKind()).toBeNull();
  });
});

describe('notify.html: applies the theme it is given and stays compact (task 148)', () => {
  /** Runs the page's head theme script exactly as shipped. */
  function runThemeInit(search: string): void {
    const script = /<script id="theme-init">([\s\S]*?)<\/script>/.exec(HTML)![1]!;
    document.documentElement.removeAttribute('data-theme');
    (window.location as unknown as { search: string }).search = search;
    // eslint-disable-next-line @typescript-eslint/no-implied-eval
    new Function(script)();
  }

  afterEach(() => {
    (window.location as unknown as { search: string }).search = '';
    document.documentElement.removeAttribute('data-theme');
  });

  it('notifyPage_ThemeDark_MarksTheDocumentDark', () => {
    runThemeInit('?message=x&status=progress&theme=dark');
    expect(document.documentElement.getAttribute('data-theme')).toBe('dark');
  });

  it('notifyPage_ThemeHighContrast_UsesTheDarkSet', () => {
    runThemeInit('?status=progress&theme=high-contrast');
    expect(document.documentElement.getAttribute('data-theme')).toBe('dark');
  });

  it('notifyPage_ThemeLight_MarksTheDocumentLight', () => {
    runThemeInit('?status=progress&theme=light');
    expect(document.documentElement.getAttribute('data-theme')).toBe('light');
  });

  it('notifyPage_NoOrUnknownTheme_LeavesItToPrefersColorScheme', () => {
    runThemeInit('?status=progress');
    expect(document.documentElement.hasAttribute('data-theme')).toBe(false);
    runThemeInit('?status=progress&theme=%22%3E%3Cb%3E');
    expect(document.documentElement.hasAttribute('data-theme')).toBe(false);
  });

  it('notifyPage_Stylesheet_HasADarkSetForTheParameterAndTheMediaQuery', () => {
    const css = /<style>([\s\S]*?)<\/style>/.exec(HTML)![1]!;
    expect(css).toMatch(/:root\[data-theme='dark'\]\s*\{[^}]*--bg:\s*#292929/);
    expect(css).toMatch(/@media \(prefers-color-scheme: dark\)\s*\{\s*:root:not\(\[data-theme='light'\]\)/);
    // No colour is hard-coded outside the token blocks: every rule after them reads a token.
    const afterTokens = css.slice(css.indexOf('html,'));
    expect(afterTokens).not.toMatch(/#[0-9a-fA-F]{3,6}\b/);
  });

  it('notifyPage_Markup_KeepsItsContentInOneCompactBlock', () => {
    const css = /<style>([\s\S]*?)<\/style>/.exec(HTML)![1]!;
    expect(css).toMatch(/\.card\s*\{[^}]*max-width:\s*420px/);
    const body = /<body>([\s\S]*?)<script>/.exec(HTML)![1]!;
    document.body.innerHTML = body;
    const card = document.querySelector('main.card')!;
    expect(card).not.toBeNull();
    for (const id of ['spinner', 'message', 'link', 'dismiss']) {
      expect(card.querySelector(`#${id}`)).not.toBeNull();
    }
  });
});
