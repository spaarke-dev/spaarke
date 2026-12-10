/**
 * color-scheme follows the resolved theme (spec FR-06, finding F5).
 *
 * Asserts the observable style value on the document the page owns
 * (ADR-038: observable behaviour, not implementation calls).
 */
import * as React from 'react';
import { act, render } from '@testing-library/react';
import { renderHook } from '@testing-library/react';
import {
  THEME_STORAGE_KEY,
  THEME_CHANGE_EVENT,
  applyColorScheme,
  resolveCodePageTheme,
  setupCodePageThemeListener,
} from '../themeStorage';

// applyMdaTheme would try to navigate the top window (not supported in jsdom).
jest.mock('../themeStorage', () => ({
  ...jest.requireActual('../themeStorage'),
  applyMdaTheme: jest.fn(),
}));

// useWizardPageBootstrap pulls auth + Xrm adapters; the auth bootstrap is irrelevant here.
jest.mock('@spaarke/auth', () => ({
  resolveRuntimeConfig: jest.fn(() => new Promise(() => undefined)),
  initAuth: jest.fn(),
  authenticatedFetch: jest.fn(),
}));

// DataGridPageShell renders the full grid; only the shell's theme wiring is under test.
jest.mock('../../components/DataGrid/DataGrid', () => ({
  DataGrid: () => null,
}));

import { useTheme } from '../../hooks/useTheme';
import { useWizardPageBootstrap } from '../useWizardPageBootstrap';
import { DataGridPageShell } from '../../components/DataGrid/DataGridPageShell';
import { webDarkTheme, webLightTheme } from '@fluentui/react-components';

const scheme = (): string => document.documentElement.style.colorScheme;

function setStoredTheme(value: 'dark' | 'light' | null): void {
  if (value === null) window.localStorage.removeItem(THEME_STORAGE_KEY);
  else window.localStorage.setItem(THEME_STORAGE_KEY, value);
}

function changeTheme(value: 'dark' | 'light'): void {
  act(() => {
    setStoredTheme(value);
    window.dispatchEvent(new CustomEvent(THEME_CHANGE_EVENT));
  });
}

beforeEach(() => {
  window.localStorage.clear();
  document.documentElement.style.colorScheme = '';
});

describe('applyColorScheme', () => {
  it('sets dark and light on document.documentElement by default', () => {
    applyColorScheme(true);
    expect(scheme()).toBe('dark');
    applyColorScheme(false);
    expect(scheme()).toBe('light');
  });

  it('writes to a passed root and leaves documentElement alone', () => {
    const root = document.createElement('div');
    applyColorScheme(true, root);
    expect(root.style.colorScheme).toBe('dark');
    expect(scheme()).toBe('');
  });

  it('does not throw for a detached root', () => {
    const detached = document.createElement('section');
    expect(() => applyColorScheme(false, detached)).not.toThrow();
    expect(detached.style.colorScheme).toBe('light');
  });

  it('does not throw when writing to the root fails', () => {
    const hostile = {
      style: {
        set colorScheme(_value: string) {
          throw new Error('read-only');
        },
      },
    } as unknown as HTMLElement;
    expect(() => applyColorScheme(true, hostile)).not.toThrow();
  });
});

describe('a code page that calls the shared resolver directly', () => {
  it('gets color-scheme from resolveCodePageTheme on load and from the listener on a change', () => {
    setStoredTheme('dark');
    resolveCodePageTheme();
    expect(scheme()).toBe('dark');
    const cleanup = setupCodePageThemeListener(() => undefined);
    changeTheme('light');
    expect(scheme()).toBe('light');
    cleanup();
  });
});

describe('useTheme', () => {
  it("sets 'dark' on mount when the stored theme is dark", () => {
    setStoredTheme('dark');
    renderHook(() => useTheme());
    expect(scheme()).toBe('dark');
  });

  it("sets 'light' on mount when the stored theme is light", () => {
    setStoredTheme('light');
    renderHook(() => useTheme());
    expect(scheme()).toBe('light');
  });

  it("sets 'light' on mount when nothing is stored", () => {
    renderHook(() => useTheme());
    expect(scheme()).toBe('light');
  });

  it('matches the resolved theme when nothing is stored and the URL flag is dark (light: FR-10 ignores the flag)', () => {
    window.history.replaceState({}, '', '/?flags=themeOption%3Ddarkmode');
    try {
      const { result } = renderHook(() => useTheme());
      expect(result.current.theme).toBe(webLightTheme);
      expect(scheme()).toBe('light');
    } finally {
      window.history.replaceState({}, '', '/');
    }
  });

  it('switches without a remount after setDarkLightMode', () => {
    setStoredTheme('light');
    const { result } = renderHook(() => useTheme());
    expect(scheme()).toBe('light');
    act(() => result.current.setDarkLightMode('dark'));
    expect(scheme()).toBe('dark');
    act(() => result.current.setDarkLightMode('light'));
    expect(scheme()).toBe('light');
  });

  it('switches after a spaarke-theme-change event', () => {
    setStoredTheme('light');
    renderHook(() => useTheme());
    changeTheme('dark');
    expect(scheme()).toBe('dark');
    changeTheme('light');
    expect(scheme()).toBe('light');
  });
});

describe('useWizardPageBootstrap', () => {
  it('sets color-scheme on first render and after a theme change event', () => {
    setStoredTheme('dark');
    jest.spyOn(console, 'error').mockImplementation(() => undefined);
    renderHook(() => useWizardPageBootstrap('ColorSchemeTest'));
    expect(scheme()).toBe('dark');
    changeTheme('light');
    expect(scheme()).toBe('light');
    changeTheme('dark');
    expect(scheme()).toBe('dark');
  });
});

describe('DataGridPageShell', () => {
  const mount = (props: Record<string, unknown> = {}) =>
    render(
      React.createElement(DataGridPageShell as React.ComponentType<Record<string, unknown>>, {
        configId: 'x',
        ...props,
      })
    );

  it('sets color-scheme on first render and after a theme change event when it resolves the theme itself', () => {
    setStoredTheme('dark');
    mount();
    expect(scheme()).toBe('dark');
    changeTheme('light');
    expect(scheme()).toBe('light');
  });

  it('leaves color-scheme alone when an explicit theme prop is passed', () => {
    setStoredTheme('light');
    mount({ theme: webDarkTheme });
    expect(scheme()).toBe('');
  });
});
