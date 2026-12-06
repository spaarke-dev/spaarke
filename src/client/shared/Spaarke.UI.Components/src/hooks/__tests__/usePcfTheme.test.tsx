/**
 * usePcfTheme (spec FR-16, task 032): a PCF host's theme follows the stored choice live.
 *
 * - First render: stored `'dark'` gives `{ webDarkTheme, isDark: true }`; anything else gives light.
 * - A same-tab `spaarke-theme-change` event and a cross-tab `storage` event for `spaarke-theme` each update the result.
 * - A new `context` object on re-render (a PCF `updateView`) re-subscribes without dropping the next change.
 * - Negative: after unmount the listeners are removed, so an event causes no update and no React warning.
 * - Static: the hook imports no React 18+ API and no `ComponentFramework` type, and is exported from `pcf-safe`.
 */
import * as fs from 'fs';
import * as path from 'path';
import { act, renderHook } from '@testing-library/react';
import { webDarkTheme, webLightTheme } from '@fluentui/react-components';
import { THEME_CHANGE_EVENT, THEME_STORAGE_KEY } from '../../utils/themeStorage';
import { usePcfTheme } from '../usePcfTheme';
import * as pcfSafe from '../../pcf-safe';

function setStored(value: string | null): void {
  if (value === null) window.localStorage.removeItem(THEME_STORAGE_KEY);
  else window.localStorage.setItem(THEME_STORAGE_KEY, value);
}

function fireSameTab(value: string): void {
  setStored(value);
  window.dispatchEvent(new CustomEvent(THEME_CHANGE_EVENT));
}

function fireCrossTab(value: string): void {
  setStored(value);
  window.dispatchEvent(new StorageEvent('storage', { key: THEME_STORAGE_KEY, newValue: value }));
}

beforeEach(() => {
  window.localStorage.clear();
});

describe('usePcfTheme — first render', () => {
  it('stored dark gives the dark theme', () => {
    setStored('dark');
    const { result } = renderHook(() => usePcfTheme({}));
    expect(result.current).toEqual({ theme: webDarkTheme, isDark: true });
  });

  it.each([['light'], ['auto'], ['nonsense'], [null]])('stored %p gives the light theme', value => {
    setStored(value);
    const { result } = renderHook(() => usePcfTheme({}));
    expect(result.current).toEqual({ theme: webLightTheme, isDark: false });
  });
});

describe('usePcfTheme — live changes', () => {
  it('follows a same-tab spaarke-theme-change event', () => {
    const { result } = renderHook(() => usePcfTheme({}));
    act(() => fireSameTab('dark'));
    expect(result.current).toEqual({ theme: webDarkTheme, isDark: true });
    act(() => fireSameTab('light'));
    expect(result.current).toEqual({ theme: webLightTheme, isDark: false });
  });

  it('follows a cross-tab storage event for spaarke-theme', () => {
    const { result } = renderHook(() => usePcfTheme({}));
    act(() => fireCrossTab('dark'));
    expect(result.current.isDark).toBe(true);
    expect(result.current.theme).toBe(webDarkTheme);
  });

  it('ignores a storage event for another key', () => {
    const { result } = renderHook(() => usePcfTheme({}));
    act(() => {
      setStored('dark');
      window.dispatchEvent(new StorageEvent('storage', { key: 'some-other-key', newValue: 'x' }));
    });
    expect(result.current.isDark).toBe(false);
  });

  it('keeps following changes when each re-render passes a new context object (PCF updateView)', () => {
    const { result, rerender } = renderHook(({ ctx }) => usePcfTheme(ctx), { initialProps: { ctx: {} as unknown } });
    rerender({ ctx: {} });
    act(() => fireSameTab('dark'));
    expect(result.current.isDark).toBe(true);
    rerender({ ctx: {} });
    act(() => fireCrossTab('light'));
    expect(result.current.isDark).toBe(false);
  });
});

describe('usePcfTheme — cleanup (negative)', () => {
  it('after unmount a theme event causes no update and no React warning', () => {
    const removeSpy = jest.spyOn(window, 'removeEventListener');
    const errorSpy = jest.spyOn(console, 'error').mockImplementation(() => undefined);
    try {
      const { result, unmount } = renderHook(() => usePcfTheme({}));
      unmount();
      expect(removeSpy).toHaveBeenCalledWith('storage', expect.any(Function));
      expect(removeSpy).toHaveBeenCalledWith(THEME_CHANGE_EVENT, expect.any(Function));

      act(() => {
        fireSameTab('dark');
        fireCrossTab('dark');
      });
      expect(result.current.isDark).toBe(false);
      expect(errorSpy).not.toHaveBeenCalled();
    } finally {
      removeSpy.mockRestore();
      errorSpy.mockRestore();
    }
  });
});

describe('usePcfTheme — PCF safety (ADR-022, ADR-012)', () => {
  const source = fs.readFileSync(path.join(__dirname, '..', 'usePcfTheme.ts'), 'utf-8');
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

  it('is exported from the pcf-safe barrel', () => {
    expect(pcfSafe.usePcfTheme).toBe(usePcfTheme);
  });
});
