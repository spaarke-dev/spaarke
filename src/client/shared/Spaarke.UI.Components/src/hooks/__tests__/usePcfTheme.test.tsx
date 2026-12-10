/**
 * usePcfTheme (spec FR-16, task 032): a PCF host's theme follows the stored choice live.
 *
 * - First render: stored `'dark'` gives `{ webDarkTheme, isDark: true }`; anything else gives light.
 * - A same-tab `spaarke-theme-change` event and a cross-tab `storage` event for `spaarke-theme` each update the result.
 * - A new `context` object on re-render (a PCF `updateView`) re-subscribes without dropping the next change.
 * - Negative: after unmount the listeners are removed, so an event causes no update and no React warning.
 * - Static: the hook imports no React 18+ API and no `ComponentFramework` type, and is exported from `pcf-safe`.
 * - color-scheme (FR-06, task 046 D-046-1): the class sets `color-scheme`, follows the theme, and reaches a Fluent
 *   portal opened inside the host's provider; an inline style on the provider does not (why the hook returns a class).
 */
import * as fs from 'fs';
import * as path from 'path';
import * as React from 'react';
import { act, render, renderHook, screen } from '@testing-library/react';
import { FluentProvider, Portal, webDarkTheme, webLightTheme } from '@fluentui/react-components';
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
    expect(result.current).toEqual(expect.objectContaining({ theme: webDarkTheme, isDark: true }));
  });

  it.each([['light'], ['auto'], ['nonsense'], [null]])('stored %p gives the light theme', value => {
    setStored(value);
    const { result } = renderHook(() => usePcfTheme({}));
    expect(result.current).toEqual(expect.objectContaining({ theme: webLightTheme, isDark: false }));
  });
});

describe('usePcfTheme — live changes', () => {
  it('follows a same-tab spaarke-theme-change event', () => {
    const { result } = renderHook(() => usePcfTheme({}));
    act(() => fireSameTab('dark'));
    expect(result.current).toEqual(expect.objectContaining({ theme: webDarkTheme, isDark: true }));
    act(() => fireSameTab('light'));
    expect(result.current).toEqual(expect.objectContaining({ theme: webLightTheme, isDark: false }));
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

/** All CSS rule text inserted into the test document (the color-scheme class rules live in one injected style element). */
function insertedCss(): string {
  return Array.from(document.styleSheets)
    .flatMap(sheet => Array.from(sheet.cssRules).map(rule => rule.cssText))
    .join('\n');
}

/**
 * A selector for the provider's class list. The color-scheme class is static (`sprk-color-scheme-*`); Fluent's own
 * Griffel classes include a sequence hash (`___…`) that differs on the portal node, so those are skipped.
 */
function selectorFor(classNames: string): string {
  return (
    '.' +
    classNames
      .trim()
      .split(/\s+/)
      .filter(cls => !cls.startsWith('___'))
      .join('.')
  );
}

/** True when one of the classes has an inserted rule that sets `color-scheme: <scheme>`. */
function setsColorScheme(classNames: string, scheme: 'dark' | 'light'): boolean {
  const css = insertedCss();
  return classNames
    .trim()
    .split(/\s+/)
    .some(cls => new RegExp('\\.' + cls + '\\s*\\{(?:[^}]*[;\\s])?color-scheme:\\s*' + scheme).test(css));
}

function PortalHost(): React.ReactElement {
  const { theme, colorSchemeClassName } = usePcfTheme({});
  return (
    <FluentProvider theme={theme} className={colorSchemeClassName} data-testid="provider-root">
      <Portal>
        <span data-testid="in-portal">dialog content</span>
      </Portal>
    </FluentProvider>
  );
}

describe('usePcfTheme — color-scheme class (FR-06)', () => {
  it('returns one class for dark and another for light, each setting color-scheme', () => {
    const { result } = renderHook(() => usePcfTheme({}));
    const lightClass = result.current.colorSchemeClassName;
    act(() => fireSameTab('dark'));
    const darkClass = result.current.colorSchemeClassName;

    expect(lightClass).toBeTruthy();
    expect(darkClass).toBeTruthy();
    expect(darkClass).not.toBe(lightClass);
    expect(setsColorScheme(darkClass, 'dark')).toBe(true);
    expect(setsColorScheme(lightClass, 'light')).toBe(true);
    expect(setsColorScheme(darkClass, 'light')).toBe(false);
  });

  it('puts the class on a portal opened inside the provider, and swaps it on a theme change', () => {
    setStored('dark');
    render(<PortalHost />);
    const { result } = renderHook(() => usePcfTheme({}));
    const darkClass = result.current.colorSchemeClassName;

    const portalItem = screen.getByTestId('in-portal');
    const providerRoot = screen.getByTestId('provider-root');
    expect(providerRoot.contains(portalItem)).toBe(false);
    expect(portalItem.closest(selectorFor(darkClass))).not.toBeNull();

    act(() => fireSameTab('light'));
    const lightClass = result.current.colorSchemeClassName;
    expect(portalItem.closest(selectorFor(darkClass))).toBeNull();
    expect(portalItem.closest(selectorFor(lightClass))).not.toBeNull();
  });

  it('negative: an inline color-scheme style on the provider does not reach the portal', () => {
    render(
      <FluentProvider theme={webDarkTheme} style={{ colorScheme: 'dark' }} data-testid="inline-root">
        <Portal>
          <span data-testid="inline-portal">dialog content</span>
        </Portal>
      </FluentProvider>
    );
    expect(screen.getByTestId('inline-root').style.colorScheme).toBe('dark');
    const portalItem = screen.getByTestId('inline-portal');
    let node: HTMLElement | null = portalItem;
    while (node) {
      expect(node.style.colorScheme).toBe('');
      node = node.parentElement;
    }
  });
});
