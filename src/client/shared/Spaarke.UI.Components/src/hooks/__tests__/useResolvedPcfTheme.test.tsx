/**
 * useResolvedPcfTheme (#2866): a PCF host that resolves its own theme (RecordHeader, RecordSection) follows it live.
 *
 * - First render: the host's resolver decides the theme.
 * - A same-tab `spaarke-theme-change` event, a cross-tab `storage` event and a `(forced-colors: active)` change each
 *   re-run the resolver.
 * - Negative: after unmount the listeners are removed, so neither a theme event nor a forced-colors change re-runs it.
 * - Negative: without `window.matchMedia` the hook still renders and follows theme events.
 * - Static: the hook imports no React 18+ API and no `ComponentFramework` type, and is exported from `pcf-safe`.
 */
import * as fs from 'fs';
import * as path from 'path';
import { act, renderHook } from '@testing-library/react';
import { teamsHighContrastTheme, webDarkTheme, webLightTheme, type Theme } from '@fluentui/react-components';
import { THEME_CHANGE_EVENT, THEME_STORAGE_KEY } from '../../utils/themeStorage';
import { FORCED_COLORS_QUERY, useResolvedPcfTheme } from '../useResolvedPcfTheme';
import * as pcfSafe from '../../pcf-safe';

let forcedColors = false;
let mqlListeners: Array<() => void> = [];
const originalMatchMedia = window.matchMedia;

function installMatchMedia(): jest.Mock {
  const mock = jest.fn((query: string) => ({
    matches: query === FORCED_COLORS_QUERY ? forcedColors : false,
    media: query,
    addEventListener: (_: string, cb: () => void) => mqlListeners.push(cb),
    removeEventListener: (_: string, cb: () => void) => {
      mqlListeners = mqlListeners.filter(l => l !== cb);
    },
  }));
  (window as unknown as { matchMedia: unknown }).matchMedia = mock;
  return mock;
}

function fireForcedColors(on: boolean): void {
  forcedColors = on;
  mqlListeners.forEach(l => l());
}

function fireSameTab(value: string): void {
  window.localStorage.setItem(THEME_STORAGE_KEY, value);
  window.dispatchEvent(new CustomEvent(THEME_CHANGE_EVENT));
}

function fireCrossTab(value: string): void {
  window.localStorage.setItem(THEME_STORAGE_KEY, value);
  window.dispatchEvent(new StorageEvent('storage', { key: THEME_STORAGE_KEY, newValue: value }));
}

/** A host resolver like RecordHeader's: high contrast wins, else the stored choice. */
const resolve = jest.fn((): Theme => {
  if (window.matchMedia(FORCED_COLORS_QUERY).matches) return teamsHighContrastTheme;
  return window.localStorage.getItem(THEME_STORAGE_KEY) === 'dark' ? webDarkTheme : webLightTheme;
});

beforeEach(() => {
  window.localStorage.clear();
  forcedColors = false;
  mqlListeners = [];
  resolve.mockClear();
  installMatchMedia();
});

afterAll(() => {
  (window as unknown as { matchMedia: unknown }).matchMedia = originalMatchMedia;
});

describe('useResolvedPcfTheme — first render', () => {
  it('uses the resolver, with the context it was given', () => {
    window.localStorage.setItem(THEME_STORAGE_KEY, 'dark');
    const ctx = { fluentDesignLanguage: {} };
    const { result } = renderHook(() => useResolvedPcfTheme(resolve, ctx));
    expect(result.current).toBe(webDarkTheme);
    expect(resolve).toHaveBeenCalledWith(ctx);
  });

  it('gives high contrast when forced colors are on', () => {
    forcedColors = true;
    const { result } = renderHook(() => useResolvedPcfTheme(resolve, {}));
    expect(result.current).toBe(teamsHighContrastTheme);
  });
});

describe('useResolvedPcfTheme — live changes', () => {
  it('follows a same-tab theme change', () => {
    const { result } = renderHook(() => useResolvedPcfTheme(resolve, {}));
    expect(result.current).toBe(webLightTheme);
    act(() => fireSameTab('dark'));
    expect(result.current).toBe(webDarkTheme);
  });

  it('follows a cross-tab theme change', () => {
    const { result } = renderHook(() => useResolvedPcfTheme(resolve, {}));
    act(() => fireCrossTab('dark'));
    expect(result.current).toBe(webDarkTheme);
  });

  it('follows forced colors turning on and off', () => {
    const { result } = renderHook(() => useResolvedPcfTheme(resolve, {}));
    act(() => fireForcedColors(true));
    expect(result.current).toBe(teamsHighContrastTheme);
    act(() => fireForcedColors(false));
    expect(result.current).toBe(webLightTheme);
  });

  it('re-subscribes on a new context without leaving the old forced-colors listener behind', () => {
    const { rerender } = renderHook(({ ctx }) => useResolvedPcfTheme(resolve, ctx), {
      initialProps: { ctx: {} as unknown },
    });
    expect(mqlListeners).toHaveLength(1);
    rerender({ ctx: {} });
    expect(mqlListeners).toHaveLength(1);
  });
});

describe('useResolvedPcfTheme — cleanup and missing matchMedia (negative)', () => {
  it('stops listening after unmount', () => {
    const { unmount } = renderHook(() => useResolvedPcfTheme(resolve, {}));
    unmount();
    expect(mqlListeners).toHaveLength(0);
    resolve.mockClear();
    fireSameTab('dark');
    fireForcedColors(true);
    expect(resolve).not.toHaveBeenCalled();
  });

  it('renders and follows theme events when matchMedia is missing', () => {
    (window as unknown as { matchMedia: unknown }).matchMedia = undefined;
    const storedOnly = (): Theme =>
      window.localStorage.getItem(THEME_STORAGE_KEY) === 'dark' ? webDarkTheme : webLightTheme;
    const { result } = renderHook(() => useResolvedPcfTheme(storedOnly, {}));
    expect(result.current).toBe(webLightTheme);
    act(() => fireSameTab('dark'));
    expect(result.current).toBe(webDarkTheme);
  });
});

describe('useResolvedPcfTheme — PCF safety (ADR-022, ADR-012)', () => {
  const source = fs.readFileSync(path.join(__dirname, '..', 'useResolvedPcfTheme.ts'), 'utf-8');
  const code = source.replace(/\/\*[\s\S]*?\*\//g, '').replace(/\/\/.*$/gm, '');

  it('imports no React 18+ API', () => {
    expect(code).not.toMatch(
      /\b(useId|useSyncExternalStore|useTransition|useDeferredValue|useInsertionEffect|useActionState|useOptimistic|useFormStatus|createRoot|hydrateRoot)\b/
    );
    expect(code).not.toMatch(/\buse\(/);
  });

  it('names no ComponentFramework type', () => {
    expect(code).not.toMatch(/ComponentFramework/);
  });

  it('is exported from pcf-safe', () => {
    expect(pcfSafe.useResolvedPcfTheme).toBe(useResolvedPcfTheme);
  });
});
