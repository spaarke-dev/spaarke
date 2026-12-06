/**
 * @jest-environment node
 */
/**
 * `applyMdaTheme` and the top window (spec FR-12): the MDA shell switch acts only when the top window is a
 * model-driven app, and never throws.
 *
 * Runs under node with a stand-in `window`, because jsdom's `window.top` and `window.location` are
 * non-configurable: a jsdom test cannot give `top` another path, a cross-origin `top` whose `location` throws,
 * or a `location.href` setter to observe. themeStorage.test.ts covers the same guard against the real jsdom
 * location (a navigation attempt shows as "Not implemented: navigation"). The URL itself is pinned by the case
 * table in `src/__tests__/themeMenuUrlParity.test.ts`; here only that `applyMdaTheme` passes the top window's
 * href through it and assigns the result.
 */
import { applyMdaTheme } from '../themeStorage';

const MDA = 'https://org.crm.dynamics.com/main.aspx?appid=x';
const DARK = 'flags=themeOption%3Ddarkmode';

/** A top window at `url` whose `location.href` setter records the assignment instead of navigating. */
function topAt(url: string): { location: { pathname: string; href: string }; assigned: string[] } {
  const assigned: string[] = [];
  const location = {
    pathname: new URL(url).pathname,
    get href(): string {
      return url;
    },
    set href(value: string) {
      assigned.push(value);
    },
  };
  return { location, assigned };
}

function installWindow(shape: Record<string, unknown>): void {
  (globalThis as any).window = shape;
}

afterEach(() => {
  delete (globalThis as any).window;
});

describe('applyMdaTheme: the top window must be a model-driven app', () => {
  it('on /main.aspx it navigates the top window to the URL with the flag', () => {
    const top = topAt(MDA);
    installWindow({ top });

    applyMdaTheme('dark');

    expect(top.assigned).toEqual([`${MDA}&${DARK}`]);
  });

  it('on /main.aspx in any case it removes the flag for light', () => {
    const top = topAt(`https://org.crm.dynamics.com/MAIN.ASPX?appid=x&${DARK}#view`);
    installWindow({ top });

    applyMdaTheme('light');

    expect(top.assigned).toEqual(['https://org.crm.dynamics.com/MAIN.ASPX?appid=x#view']);
  });

  it('on /main.aspx it does not navigate when the flag already matches', () => {
    const dark = topAt(`${MDA}&${DARK}`);
    installWindow({ top: dark });
    applyMdaTheme('dark');
    const light = topAt(MDA);
    installWindow({ top: light });
    applyMdaTheme('light');

    expect(dark.assigned).toEqual([]);
    expect(light.assigned).toEqual([]);
  });

  it.each([
    ['http://localhost/', 'http://localhost/'],
    ['/WebResources/sprk_x', 'https://org.crm.dynamics.com/WebResources/sprk_x?appid=x'],
    ['the external SPA', 'https://external.example.test/cases?id=1#top'],
    ['a path that only ends in main.aspx', 'https://org.crm.dynamics.com/apps/main.aspx?appid=x'],
    ['a path that extends main.aspx', 'https://org.crm.dynamics.com/main.aspx/extra?appid=x'],
  ])('negative: top at %s is not a model-driven app, so neither theme navigates it', (_label, url) => {
    const top = topAt(url);
    installWindow({ top });

    expect(() => applyMdaTheme('dark')).not.toThrow();
    expect(() => applyMdaTheme('light')).not.toThrow();

    expect(top.assigned).toEqual([]);
  });

  it('negative: a cross-origin top whose location access throws does not navigate and does not throw', () => {
    const blocked = {
      get location(): never {
        throw new Error('SecurityError: Blocked a frame from accessing a cross-origin frame.');
      },
    };
    installWindow({ top: blocked });

    expect(() => applyMdaTheme('dark')).not.toThrow();
    expect(() => applyMdaTheme('light')).not.toThrow();
  });

  it('negative: a cross-origin top whose pathname read throws does not navigate and does not throw', () => {
    const assigned: string[] = [];
    const location = {
      get pathname(): never {
        throw new Error('SecurityError');
      },
      get href(): string {
        return MDA;
      },
      set href(value: string) {
        assigned.push(value);
      },
    };
    installWindow({ top: { location } });

    expect(() => applyMdaTheme('dark')).not.toThrow();

    expect(assigned).toEqual([]);
  });

  it('with no top window it falls back to the window itself', () => {
    const own = topAt(MDA);
    installWindow({ top: null, location: own.location });

    applyMdaTheme('dark');

    expect(own.assigned).toEqual([`${MDA}&${DARK}`]);
  });
});
