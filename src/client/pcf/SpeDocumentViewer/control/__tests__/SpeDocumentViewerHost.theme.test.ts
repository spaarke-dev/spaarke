/**
 * SpeDocumentViewerHost theme wiring — task 031 (spaarke-mda-darkmode-theme-r3, FR-15).
 *
 * The host resolves its theme only through the shared `themeStorage` module
 * (`@spaarke/ui-components/dist/utils/themeStorage`): the stored `spaarke-theme`
 * choice, `'dark'` = dark and anything else light. The OS `prefers-color-scheme`
 * is not an input, and a theme change re-renders the viewer without a reload.
 *
 * The shared module is exercised for real (its TypeScript source stands in for the
 * built `dist/` file, which is ESM and not transformed by this config), so these
 * tests pin the host's use of it rather than a stub's answers. Fluent is stubbed:
 * this package's installed tree has no `scheduler`, so the real library cannot load
 * under Jest, and the host only needs `FluentProvider` to receive the chosen theme.
 */

import * as React from 'react';
import { act } from 'react';
import { createRoot, Root } from 'react-dom/client';

jest.mock('@spaarke/ui-components/dist/utils/themeStorage', () =>
  jest.requireActual('../../../../shared/Spaarke.UI.Components/src/utils/themeStorage')
);

jest.mock('@fluentui/react-components', () => {
  const R = jest.requireActual('react');
  return {
    webLightTheme: { name: 'light' },
    webDarkTheme: { name: 'dark' },
    tokens: new Proxy({}, { get: () => '' }),
    FluentProvider: ({ theme, children }: { theme: { name: string }; children?: unknown }) => {
      mockProviderThemes.push(theme.name);
      return R.createElement('div', { 'data-theme-name': theme.name }, children);
    },
    Spinner: () => null,
    MessageBar: () => null,
    MessageBarBody: () => null,
    MessageBarTitle: () => null,
  };
});

jest.mock('../authInit', () => ({
  resolveViewerAuth: jest.fn().mockResolvedValue({}),
  initializeAuth: jest.fn().mockResolvedValue(undefined),
}));

jest.mock('../../../shared/utils/environmentVariables', () => ({
  getApiBaseUrl: jest.fn().mockResolvedValue('https://bff.example.test'),
}));

const mockProviderThemes: string[] = [];
const mockViewerRenders: boolean[] = [];
jest.mock('../SpeDocumentViewer', () => ({
  DocumentViewerApp: (props: { isDarkTheme: boolean }) => {
    mockViewerRenders.push(props.isDarkTheme);
    return null;
  },
}));

import { SpeDocumentViewerHost } from '../SpeDocumentViewerHost';

const STORAGE_KEY = 'spaarke-theme';
const CHANGE_EVENT = 'spaarke-theme-change';
const context = { parameters: {}, mode: { contextInfo: {} } } as unknown as ComponentFramework.Context<unknown>;

let container: HTMLDivElement;
let root: Root | null;
let osQueries: string[];

/** The OS reports dark for every `prefers-color-scheme` query; the host must never ask. */
function installDarkOsMatchMedia(): void {
  osQueries = [];
  Object.defineProperty(window, 'matchMedia', {
    configurable: true,
    writable: true,
    value: (query: string) => {
      osQueries.push(query);
      return {
        matches: query.includes('prefers-color-scheme: dark'),
        media: query,
        addEventListener: jest.fn(),
        removeEventListener: jest.fn(),
        addListener: jest.fn(),
        removeListener: jest.fn(),
        dispatchEvent: jest.fn(),
        onchange: null,
      };
    },
  });
}

async function mountHost(): Promise<void> {
  root = createRoot(container);
  await act(async () => {
    root!.render(React.createElement(SpeDocumentViewerHost, { context, correlationId: 'test-correlation' }));
  });
  // Let the async auth bootstrap settle so the viewer itself renders.
  await act(async () => {
    await Promise.resolve();
  });
}

const lastRender = (): boolean | undefined => mockViewerRenders[mockViewerRenders.length - 1];
const lastTheme = (): string | undefined => mockProviderThemes[mockProviderThemes.length - 1];

beforeAll(() => {
  (globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;
});

beforeEach(() => {
  mockViewerRenders.length = 0;
  mockProviderThemes.length = 0;
  localStorage.clear();
  installDarkOsMatchMedia();
  container = document.createElement('div');
  document.body.appendChild(container);
  root = null;
  jest.spyOn(console, 'info').mockImplementation(() => undefined);
});

afterEach(async () => {
  if (root) {
    await act(async () => {
      root!.unmount();
    });
  }
  container.remove();
  jest.restoreAllMocks();
});

describe('SpeDocumentViewerHost theme', () => {
  it('initialises dark when the stored choice is dark', async () => {
    localStorage.setItem(STORAGE_KEY, 'dark');
    await mountHost();
    expect(lastRender()).toBe(true);
    expect(lastTheme()).toBe('dark');
  });

  it.each([['light'], ['auto'], [null]])(
    'initialises light for stored %s even when the OS reports dark',
    async stored => {
      if (stored !== null) localStorage.setItem(STORAGE_KEY, stored);
      await mountHost();
      expect(window.matchMedia('(prefers-color-scheme: dark)').matches).toBe(true); // the OS really is dark
      expect(lastRender()).toBe(false);
      expect(lastTheme()).toBe('light');
    }
  );

  it('never asks the OS for its colour scheme', async () => {
    localStorage.setItem(STORAGE_KEY, 'light');
    await mountHost();
    expect(osQueries.filter(q => q.includes('prefers-color-scheme'))).toEqual([]);
  });

  it('re-renders on the spaarke-theme-change event', async () => {
    localStorage.setItem(STORAGE_KEY, 'light');
    await mountHost();
    expect(lastRender()).toBe(false);

    await act(async () => {
      localStorage.setItem(STORAGE_KEY, 'dark');
      window.dispatchEvent(new Event(CHANGE_EVENT));
    });
    expect(lastRender()).toBe(true);
  });

  it('re-renders on a cross-tab storage change to the theme key', async () => {
    localStorage.setItem(STORAGE_KEY, 'dark');
    await mountHost();
    expect(lastRender()).toBe(true);

    await act(async () => {
      localStorage.setItem(STORAGE_KEY, 'light');
      window.dispatchEvent(new StorageEvent('storage', { key: STORAGE_KEY }));
    });
    expect(lastRender()).toBe(false);
  });

  it('removes its listeners on unmount', async () => {
    const removeSpy = jest.spyOn(window, 'removeEventListener');
    localStorage.setItem(STORAGE_KEY, 'light');
    await mountHost();

    await act(async () => {
      root!.unmount();
    });
    root = null;

    const removed = removeSpy.mock.calls.map(c => c[0]);
    expect(removed).toEqual(expect.arrayContaining([CHANGE_EVENT, 'storage']));

    // A later change reaches nothing: the viewer is gone and no further render happens.
    const rendersAtUnmount = mockViewerRenders.length;
    localStorage.setItem(STORAGE_KEY, 'dark');
    window.dispatchEvent(new Event(CHANGE_EVENT));
    expect(mockViewerRenders.length).toBe(rendersAtUnmount);
  });
});
