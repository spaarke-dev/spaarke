/**
 * pcfThemeHost (#3095): the theme wiring RelatedDocumentCount and SemanticSearchControl shared as two copies of a
 * `ThemeService` wrapper plus the same init/updateView/destroy code.
 *
 * - `resolvePcfHostTheme`: the stored choice (light unless `'dark'`); a high-contrast `tokenTheme` on the PCF context wins;
 *   a missing or partial context never throws (negative cases).
 * - `PcfThemeHost`: resolves on construction; a same-tab or cross-tab change updates the theme and calls `onChange`;
 *   `refresh` re-applies high contrast that a live change dropped; `dispose` removes both listeners (negative case).
 */
import { teamsHighContrastTheme, webDarkTheme, webLightTheme } from '@fluentui/react-components';
import { THEME_CHANGE_EVENT, THEME_STORAGE_KEY } from '../themeStorage';
import { PCF_HOST_PROVIDER_STYLE, PcfThemeHost, resolvePcfHostTheme } from '../pcfThemeHost';

function setStored(value: string | null): void {
  if (value === null) window.localStorage.removeItem(THEME_STORAGE_KEY);
  else window.localStorage.setItem(THEME_STORAGE_KEY, value);
}

function ctx(tokenTheme: unknown): unknown {
  return { fluentDesignLanguage: { tokenTheme } };
}

beforeEach(() => setStored(null));
afterEach(() => setStored(null));

describe('resolvePcfHostTheme', () => {
  it('is light with nothing stored and dark when dark is stored', () => {
    expect(resolvePcfHostTheme(ctx('Teams'))).toBe(webLightTheme);
    setStored('dark');
    expect(resolvePcfHostTheme(ctx('Teams'))).toBe(webDarkTheme);
  });

  it.each(['TeamsHighContrast', 'HighContrastWhite', 'HighContrastBlack'])(
    'returns the high-contrast theme for tokenTheme %s, over a stored dark choice',
    tokenTheme => {
      setStored('dark');
      expect(resolvePcfHostTheme(ctx(tokenTheme))).toBe(teamsHighContrastTheme);
    }
  );

  it.each([
    ['no context', undefined],
    ['a context without fluentDesignLanguage', {}],
    ['an empty tokenTheme', ctx('')],
    ['a tokenTheme that merely contains a high-contrast name', ctx('NotTeamsHighContrastAtAll')],
  ])('falls back to the stored choice for %s', (_name, context) => {
    setStored('dark');
    expect(resolvePcfHostTheme(context)).toBe(webDarkTheme);
  });
});

describe('PcfThemeHost', () => {
  it('resolves the initial theme (high contrast included) and reports dark', () => {
    setStored('dark');
    const dark = new PcfThemeHost(ctx('Teams'), jest.fn());
    expect(dark.theme).toBe(webDarkTheme);
    expect(dark.isDark).toBe(true);
    dark.dispose();

    const highContrast = new PcfThemeHost(ctx('TeamsHighContrast'), jest.fn());
    expect(highContrast.theme).toBe(teamsHighContrastTheme);
    expect(highContrast.isDark).toBe(false);
    highContrast.dispose();
  });

  it('follows a same-tab change and a cross-tab change, calling onChange each time', () => {
    const onChange = jest.fn();
    const host = new PcfThemeHost(ctx('Teams'), onChange);
    expect(host.theme).toBe(webLightTheme);

    setStored('dark');
    window.dispatchEvent(new CustomEvent(THEME_CHANGE_EVENT));
    expect(host.theme).toBe(webDarkTheme);
    expect(onChange).toHaveBeenCalledTimes(1);

    setStored('light');
    window.dispatchEvent(new StorageEvent('storage', { key: THEME_STORAGE_KEY, newValue: 'light' }));
    expect(host.theme).toBe(webLightTheme);
    expect(onChange).toHaveBeenCalledTimes(2);

    window.dispatchEvent(new StorageEvent('storage', { key: 'some-other-key', newValue: 'dark' }));
    expect(onChange).toHaveBeenCalledTimes(2);
    host.dispose();
  });

  it('reports light or dark on a live change, and refresh re-applies high contrast (as the hosts always did)', () => {
    const host = new PcfThemeHost(ctx('TeamsHighContrast'), jest.fn());
    window.dispatchEvent(new CustomEvent(THEME_CHANGE_EVENT));
    expect(host.theme).toBe(webLightTheme);

    expect(host.refresh(ctx('TeamsHighContrast'))).toBe(teamsHighContrastTheme);
    expect(host.theme).toBe(teamsHighContrastTheme);
    host.dispose();
  });

  it('removes both listeners on dispose', () => {
    const onChange = jest.fn();
    const host = new PcfThemeHost(ctx('Teams'), onChange);
    host.dispose();

    setStored('dark');
    window.dispatchEvent(new CustomEvent(THEME_CHANGE_EVENT));
    window.dispatchEvent(new StorageEvent('storage', { key: THEME_STORAGE_KEY, newValue: 'dark' }));
    expect(onChange).not.toHaveBeenCalled();
    expect(host.theme).toBe(webLightTheme);
  });
});

describe('PCF_HOST_PROVIDER_STYLE', () => {
  it('fills the PCF-allocated container as a flex column', () => {
    expect(PCF_HOST_PROVIDER_STYLE).toEqual({
      width: '100%',
      height: '100%',
      display: 'flex',
      flexDirection: 'column',
    });
  });
});
