/**
 * The MDA dark-mode URL flag has one original and one hand-synced copy (spec FR-12):
 *   - `buildMdaThemeUrl` in `utils/themeStorage.ts` (the original, used by `applyMdaTheme`), and
 *   - `Spaarke.Theme.buildThemeUrl` in `webresources/js/sprk_ThemeMenu.js` (a classic web resource: plain ES5,
 *     it cannot import the shared module).
 *
 * Enforced by: this test (root CLAUDE.md section 16 enforcement ladder; a type cannot span a classic web
 * resource). One case table runs through both and every case must give the same result, equal to the expected
 * value written in the table. Change either implementation without the other and a case fails.
 *
 * The ribbon script is a classic web resource, so the suite runs the REAL file the way the form does: injected
 * as a <script> into the jsdom window, so the top-level `var Spaarke` becomes a global
 * (pattern: accessRibbon.secureCommands.test.ts).
 *
 * The flag is `flags=themeOption%3Ddarkmode`: `flags` holds a comma-separated list of `key=value` entries
 * and the shell reads `themeOption=darkmode`. It is undocumented and unsupported, so the shell switch is best effort.
 */
import * as fs from 'fs';
import * as path from 'path';
import { buildMdaThemeUrl } from '../utils/themeStorage';
import type { ThemePreference } from '../utils/themeStorage';

const CLIENT_ROOT = path.resolve(__dirname, '../../../..');
const THEME_MENU_SCRIPT = path.join(CLIENT_ROOT, 'webresources/js/sprk_ThemeMenu.js');

type Win = typeof window & { Spaarke?: any };
const win = window as Win;

const MAIN = 'https://org.crm.dynamics.com/main.aspx';
const DARK = 'flags=themeOption%3Ddarkmode';

interface UrlCase {
  name: string;
  url: string;
  theme: ThemePreference;
  /** The URL to navigate to, or null for "no change". */
  expected: string | null;
}

/**
 * The case table. Plain data, written before either implementation (task 022 step 1).
 * `expected` is spelled out, so the table also pins the algorithm and not only the agreement of the copies.
 */
const CASES: UrlCase[] = [
  // --- dark: adding the flag (spec FR-12 acceptance: one correct flag) ---
  { name: 'dark, no query', url: MAIN, theme: 'dark', expected: `${MAIN}?${DARK}` },
  { name: 'dark, existing query', url: `${MAIN}?appid=x`, theme: 'dark', expected: `${MAIN}?appid=x&${DARK}` },
  {
    name: 'dark, fragment: the flag goes before #view',
    url: `${MAIN}?appid=x#view`,
    theme: 'dark',
    expected: `${MAIN}?appid=x&${DARK}#view`,
  },
  {
    name: 'dark merges into an existing flags value (one flags, both entries)',
    url: `${MAIN}?flags=FCB.A%3Dtrue&appid=x`,
    theme: 'dark',
    expected: `${MAIN}?flags=FCB.A%3Dtrue,themeOption%3Ddarkmode&appid=x`,
  },
  {
    name: 'dark, query and fragment together',
    url: `${MAIN}?appid=x&pagetype=entitylist&etn=sprk_matter#view`,
    theme: 'dark',
    expected: `${MAIN}?appid=x&pagetype=entitylist&etn=sprk_matter&${DARK}#view`,
  },

  // --- dark: nothing to do ---
  { name: 'dark on a URL already dark returns null', url: `${MAIN}?appid=x&${DARK}`, theme: 'dark', expected: null },
  {
    name: 'dark returns null when the dark entry sits among other flag entries',
    url: `${MAIN}?flags=FCB.A%3Dtrue%2CthemeOption%3Ddarkmode`,
    theme: 'dark',
    expected: null,
  },

  // --- light: removing the flag ---
  {
    name: 'light, flags holds only the theme entry: the flags parameter goes (query stays)',
    url: `${MAIN}?appid=x&${DARK}`,
    theme: 'light',
    expected: `${MAIN}?appid=x`,
  },
  {
    name: 'light, flags is the only parameter: no "?" is left',
    url: `${MAIN}?${DARK}`,
    theme: 'light',
    expected: MAIN,
  },
  {
    name: 'light, flags first: the other parameters keep their order',
    url: `${MAIN}?${DARK}&appid=x&etn=sprk_matter`,
    theme: 'light',
    expected: `${MAIN}?appid=x&etn=sprk_matter`,
  },
  {
    name: 'light keeps the fragment',
    url: `${MAIN}?appid=x&${DARK}#view`,
    theme: 'light',
    expected: `${MAIN}?appid=x#view`,
  },
  {
    name: 'light, flags is the only parameter and a fragment follows',
    url: `${MAIN}?${DARK}#view`,
    theme: 'light',
    expected: `${MAIN}#view`,
  },
  {
    name: 'light keeps other flag entries (theme entry last)',
    url: `${MAIN}?flags=FCB.A%3Dtrue%2CthemeOption%3Ddarkmode&appid=x`,
    theme: 'light',
    expected: `${MAIN}?flags=FCB.A%3Dtrue&appid=x`,
  },
  {
    name: 'light keeps other flag entries (theme entry first, in order)',
    url: `${MAIN}?appid=x&flags=themeOption%3Ddarkmode%2CFCB.A%3Dtrue%2CFCB.B%3Dfalse`,
    theme: 'light',
    expected: `${MAIN}?appid=x&flags=FCB.A%3Dtrue,FCB.B%3Dfalse`,
  },
  { name: 'light on a URL without the flag returns null', url: `${MAIN}?appid=x`, theme: 'light', expected: null },
  { name: 'light on a URL with no query returns null', url: MAIN, theme: 'light', expected: null },
  {
    name: 'light on a URL whose flags holds only other entries returns null',
    url: `${MAIN}?flags=FCB.A%3Dtrue`,
    theme: 'light',
    expected: null,
  },

  // --- every parameter other than flags keeps its exact raw text ---
  {
    name: 'dark keeps data=a%20b%2Bc exactly',
    url: `${MAIN}?data=a%20b%2Bc&appid=x`,
    theme: 'dark',
    expected: `${MAIN}?data=a%20b%2Bc&appid=x&${DARK}`,
  },
  {
    name: 'dark merge keeps data=a%20b%2Bc exactly',
    url: `${MAIN}?data=a%20b%2Bc&flags=FCB.A%3Dtrue&appid=x`,
    theme: 'dark',
    expected: `${MAIN}?data=a%20b%2Bc&flags=FCB.A%3Dtrue,themeOption%3Ddarkmode&appid=x`,
  },
  {
    name: 'light keeps data=a%20b%2Bc exactly',
    url: `${MAIN}?data=a%20b%2Bc&${DARK}&appid=x`,
    theme: 'light',
    expected: `${MAIN}?data=a%20b%2Bc&appid=x`,
  },

  // --- edge cases beyond the named acceptance list (justifications: notes/task-022-notes.md section 5) ---
  {
    name: 'dark replaces another themeOption entry in place',
    url: `${MAIN}?flags=themeOption%3Dlightmode%2CFCB.A%3Dtrue`,
    theme: 'dark',
    expected: `${MAIN}?flags=themeOption%3Ddarkmode,FCB.A%3Dtrue`,
  },
  {
    name: 'light drops a themeOption entry whatever its value',
    url: `${MAIN}?appid=x&flags=themeOption%3Dlightmode`,
    theme: 'light',
    expected: `${MAIN}?appid=x`,
  },
  {
    name: 'a "flags=" inside the fragment is not the flags parameter',
    url: `${MAIN}?appid=x#/view?flags=zzz`,
    theme: 'dark',
    expected: `${MAIN}?appid=x&${DARK}#/view?flags=zzz`,
  },
  {
    name: 'a parameter whose value contains the flag text is not the flags parameter',
    url: `${MAIN}?ref=flags=themeOption%3Ddarkmode`,
    theme: 'dark',
    expected: `${MAIN}?ref=flags=themeOption%3Ddarkmode&${DARK}`,
  },
  { name: 'dark, fragment and no query', url: `${MAIN}#view`, theme: 'dark', expected: `${MAIN}?${DARK}#view` },
  {
    name: 'dark, empty query before a fragment',
    url: `${MAIN}?#view`,
    theme: 'dark',
    expected: `${MAIN}?${DARK}#view`,
  },
  { name: 'dark, trailing "&"', url: `${MAIN}?appid=x&`, theme: 'dark', expected: `${MAIN}?appid=x&${DARK}` },
  {
    name: 'dark on a repeated flags parameter merges into the first',
    url: `${MAIN}?flags=FCB.A%3Dtrue&appid=x&flags=FCB.B%3Dtrue`,
    theme: 'dark',
    expected: `${MAIN}?flags=FCB.A%3Dtrue,FCB.B%3Dtrue,themeOption%3Ddarkmode&appid=x`,
  },
  {
    name: 'light removes the theme entry from a repeated flags parameter (the old code appended one)',
    url: `${MAIN}?flags=FCB.A%3Dtrue&appid=x&${DARK}`,
    theme: 'light',
    expected: `${MAIN}?flags=FCB.A%3Dtrue&appid=x`,
  },
  {
    name: 'unencoded "=" and "," in an existing flags value are read the same (dark: already dark)',
    url: `${MAIN}?flags=FCB.A=true,themeOption=darkmode`,
    theme: 'dark',
    expected: null,
  },
  {
    name: 'light keeps the other entries of a flags value joined by literal commas, as Microsoft documents the list',
    url: `${MAIN}?flags=FCB.A%3Dtrue,FCB.B%3Dfalse,themeOption%3Ddarkmode`,
    theme: 'light',
    expected: `${MAIN}?flags=FCB.A%3Dtrue,FCB.B%3Dfalse`,
  },
  {
    name: 'unencoded "=" and "," in an existing flags value are read the same (light)',
    url: `${MAIN}?flags=FCB.A=true,themeOption=darkmode`,
    theme: 'light',
    expected: `${MAIN}?flags=FCB.A%3Dtrue`,
  },
  { name: 'a relative URL returns null', url: '/main.aspx?appid=x', theme: 'dark', expected: null },
];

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

beforeAll(() => {
  injectThemeMenu();
});

describe('sprk_ThemeMenu.js URL routine is held to buildMdaThemeUrl', () => {
  it('exposes Spaarke.Theme.buildThemeUrl', () => {
    expect(typeof win.Spaarke?.Theme?.buildThemeUrl).toBe('function');
  });

  it.each(CASES)('$name', ({ url, theme, expected }) => {
    const original = buildMdaThemeUrl(url, theme);
    const ribbon = win.Spaarke.Theme.buildThemeUrl(url, theme);

    expect(ribbon).toEqual(original); // parity: the two copies agree
    expect(original).toBe(expected); // and both give the specified result
  });

  it('every changed URL is stable: asking again for the same theme returns null in both copies (no reload loop)', () => {
    const changed = CASES.filter(c => c.expected !== null);
    expect(changed.length).toBeGreaterThan(10);
    for (const { expected, theme } of changed) {
      expect(buildMdaThemeUrl(expected as string, theme)).toBeNull();
      expect(win.Spaarke.Theme.buildThemeUrl(expected as string, theme)).toBeNull();
    }
  });
});

describe('sprk_ThemeMenu.js routes setTheme and init through buildThemeUrl', () => {
  const source = fs.readFileSync(THEME_MENU_SCRIPT, 'utf8').replace(/\r\n/g, '\n');
  const between = (from: string, to: string): string => {
    const start = source.indexOf(from);
    const end = source.indexOf(to, start);
    if (start === -1 || end === -1) throw new Error(`sprk_ThemeMenu.js no longer contains "${from}" ... "${to}"`);
    return source.slice(start, end);
  };

  it.each([
    ['setTheme', between('Spaarke.Theme.setTheme = function', 'function navigateAfterPersist')],
    ['init', between('Spaarke.Theme.init = function', 'Spaarke.Theme.updateLogo = function')],
  ])('%s calls Spaarke.Theme.buildThemeUrl and builds no URL itself', (_name, body) => {
    expect(body).toContain('Spaarke.Theme.buildThemeUrl(');
    expect(body).not.toMatch(/\.replace\(/);
    expect(body).not.toMatch(/themeOption|flags=|separator|DARK_MODE_FLAG/);
  });
});

describe('sprk_ThemeMenu.js updateLogo reads the parsed themeOption entry and swaps only the src (FR-26)', () => {
  const BLACK_LOGO = 'sprk_SpaarkeBlackFullLogoSVG';
  const WHITE_LOGO = 'sprk_spaarkelogoallwhite';
  const GREY_LOGO = 'sprk_spaarkefulllogoSVG';
  const logoSrc = (): string => (document.getElementById('logo') as HTMLImageElement).src;
  const showLogo = (name: string): void => {
    document.body.innerHTML = `<img id="logo" src="/WebResources/${name}">`;
  };
  let logSpy: jest.SpyInstance;

  beforeEach(() => {
    logSpy = jest.spyOn(console, 'log').mockImplementation(() => undefined);
    showLogo(GREY_LOGO);
  });

  afterEach(() => {
    logSpy.mockRestore();
    jest.useRealTimers();
    window.history.replaceState({}, '', '/');
    document.body.innerHTML = '';
  });

  it('never replaces a header image that is not a Spaarke logo (ADR-006 revision 2.2 (d))', () => {
    document.body.innerHTML =
      '<div data-id="navbar-container"><img id="org" class="navBarArea" alt="logo" src="/WebResources/contoso_logo.png"></div>';
    window.history.replaceState({}, '', `/main.aspx?appid=x&${DARK}`);
    const org = document.getElementById('org') as HTMLImageElement;
    const before = org.src;

    expect(win.Spaarke.Theme.updateLogo()).toBe(false);
    expect(org.src).toBe(before);
  });

  it.each([
    ['the theme entry is the only flag', `/main.aspx?appid=x&${DARK}`, WHITE_LOGO],
    [
      'the theme entry sits among other flag entries',
      '/main.aspx?flags=FCB.A%3Dtrue%2CthemeOption%3Ddarkmode',
      WHITE_LOGO,
    ],
    ['there is no flag', '/main.aspx?appid=x', BLACK_LOGO],
    ['another parameter merely contains the flag text', `/main.aspx?ref=${DARK}`, BLACK_LOGO],
  ])('swaps to the logo that matches the URL when %s', (_label, url, expectedLogo) => {
    window.history.replaceState({}, '', url);

    expect(win.Spaarke.Theme.updateLogo()).toBe(true);

    expect(logoSrc()).toContain(expectedLogo);
  });

  it.each([
    ['black', BLACK_LOGO, true, WHITE_LOGO],
    ['black', BLACK_LOGO, false, BLACK_LOGO],
    ['white', WHITE_LOGO, true, WHITE_LOGO],
    ['white', WHITE_LOGO, false, BLACK_LOGO],
    ['old grey', GREY_LOGO, true, WHITE_LOGO],
    ['old grey', GREY_LOGO, false, BLACK_LOGO],
  ])('a header showing the %s logo ends on the right logo (dark flag: %s)', (_label, from, dark, expectedLogo) => {
    window.history.replaceState({}, '', dark ? `/main.aspx?appid=x&${DARK}` : '/main.aspx?appid=x');
    showLogo(from);

    expect(win.Spaarke.Theme.updateLogo()).toBe(true);

    expect(logoSrc()).toContain(expectedLogo);
  });

  // Justification (beyond the step-5 list): the old selectors and the name match were case-sensitive, which is
  // why the black logo (capital S, B, F, L, SVG) was missed; this pins the case-insensitive matching.
  it('recognises a Spaarke logo name whatever its letter case', () => {
    window.history.replaceState({}, '', `/main.aspx?${DARK}`);
    showLogo('SPRK_SPAARKEBLACKFULLLOGOSVG');

    expect(win.Spaarke.Theme.updateLogo()).toBe(true);

    expect(logoSrc()).toContain(WHITE_LOGO);
  });

  it('changes only the src: other attributes, style and the header children are unchanged', () => {
    document.body.innerHTML =
      `<header id="hdr"><img id="logo" class="brand" alt="Spaarke" width="120" data-x="1" ` +
      `style="margin-left: 4px; filter: none" src="/WebResources/${BLACK_LOGO}"></header>`;
    const img = document.getElementById('logo') as HTMLImageElement;
    const attrsExceptSrc = (): Record<string, string> => {
      const out: Record<string, string> = {};
      Array.from(img.attributes).forEach(a => {
        if (a.name !== 'src') out[a.name] = a.value;
      });
      return out;
    };
    const before = attrsExceptSrc();
    const styleBefore = img.getAttribute('style');
    const elementsBefore = document.body.querySelectorAll('*').length;
    window.history.replaceState({}, '', `/main.aspx?${DARK}`);

    expect(win.Spaarke.Theme.updateLogo()).toBe(true);

    expect(img.src).toContain(WHITE_LOGO);
    expect(attrsExceptSrc()).toEqual(before);
    expect(img.getAttribute('style')).toBe(styleBefore);
    expect(document.body.querySelectorAll('*').length).toBe(elementsBefore);
    expect(document.getElementById('hdr')?.children.length).toBe(1);
  });

  it('with no logo image, initLogo does not throw and logs once after its retries', () => {
    jest.useFakeTimers();
    document.body.innerHTML = '<div id="hdr"></div>';
    logSpy.mockClear();

    expect(() => {
      win.Spaarke.Theme.initLogo();
      jest.runAllTimers();
    }).not.toThrow();

    expect(logSpy).toHaveBeenCalledTimes(1);
    expect(String(logSpy.mock.calls[0][0])).toContain('Logo update failed');
    expect(document.body.querySelectorAll('*').length).toBe(1);
  });

  // Justification (beyond the step-5 list): the "never throws" constraint covers a DOM that rejects a read.
  it('updateLogo returns false and does not throw when the document throws on a read', () => {
    const query = jest.spyOn(document, 'querySelector').mockImplementation(() => {
      throw new Error('blocked');
    });
    try {
      expect(win.Spaarke.Theme.updateLogo()).toBe(false);
    } finally {
      query.mockRestore();
    }
  });
});
