/**
 * WorkspacePane — the Assistant's document search opens ONE search results tab (#4237).
 *
 * The BFF's DocumentSearchHandler sends each search as an `output_pane` SearchResults frame. This suite drives the real
 * chain from the SSE line to the screen: `parsePaneEvent` (SprkChat's stream parser) → the real AiSessionProvider's
 * `streaming.onPaneEvent` (routes to the 'workspace' bus channel as `widget_load`) → WorkspacePane → the REAL
 * registered SearchResults widget (only the lazy-loader is wrapped, to record the data the widget received).
 *
 *   1. A search turn opens exactly one "Search Results" tab listing the turn's hits (ids match the frame).
 *   2. A second search refreshes that tab — still one tab, now showing the new hits.
 *   3. A turn without a search frame opens nothing.
 *   4. An empty result list shows the widget's empty state, not an error.
 *   5. A hit's title opens the document RECORD in the Layout 1 modal (Xrm.Navigation.navigateTo); with no Xrm it is plain text.
 *
 * Test category per ADR-038: unit (front-end wiring; no I/O). Titles are synthetic.
 */

import '@testing-library/jest-dom';
import * as React from 'react';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

import { PaneEventBus, PaneEventBusProvider } from '@spaarke/ai-widgets';
import { parsePaneEvent } from '@spaarke/ui-components';

// What the mounted SearchResults widget received, per render (the widget does not print ids).
const receivedWidgetData: Array<{ query: string; results: Array<{ id: string }> }> = [];

jest.mock('@spaarke/ai-widgets', () => {
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const actual = jest.requireActual('@spaarke/ai-widgets') as any;
  return {
    ...actual,
    // WorkspacePane reads the session through this hook; the real provider (below) is used only for its pane routing.
    useAiSession: () => ({
      isAuthenticated: true,
      authenticatedFetch: jest.fn().mockRejectedValue(httpError(404)),
      getAccessToken: jest.fn().mockResolvedValue('test-token'),
      bffBaseUrl: 'https://test-bff.example.com',
      tenantId: 'test-tenant',
      chatSessionId: 'session-aaa',
      setChatSessionId: jest.fn(),
      playbookId: undefined,
      setPlaybookId: jest.fn(),
      entityContext: null,
      contextMapping: null,
      isLoadingContextMapping: false,
      streaming: { onPaneEvent: null },
      streamingState: { isStreaming: false, tokenCount: 0 },
      turnCount: 0,
      isLoading: false,
    }),
    // Real registry entry for SearchResults (real widget + real metadata, incl. allowMultiple); a spy around it.
    resolveWorkspaceWidget: jest.fn(async (widgetType: string) => {
      const Real = (await actual.resolveWorkspaceWidget(widgetType)) as React.ComponentType<Record<string, unknown>>;
      return function SpyWidget(props: { data: { query: string; results: Array<{ id: string }> } }): React.JSX.Element {
        receivedWidgetData.push(props.data);
        return <Real {...(props as unknown as Record<string, unknown>)} />;
      };
    }),
  };
});

jest.mock('../../../hooks/useWorkspaceLayouts', () => ({
  useWorkspaceLayouts: () => ({
    layouts: [],
    activeLayout: null,
    isLoading: false,
    refetch: jest.fn(),
    setActiveLayoutById: jest.fn(),
  }),
}));

jest.mock('../../../services/pinnedWorkspaces', () => ({
  getPinnedWorkspaces: jest.fn(() => []),
  pinWorkspace: jest.fn(),
  unpinWorkspace: jest.fn(),
}));

jest.mock('@spaarke/ui-components', () => {
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const actual = jest.requireActual('@spaarke/ui-components') as any;
  return {
    ...actual,
    PaneHeader: ({ title, rightSlot }: { title: string; rightSlot?: React.ReactNode }) => (
      <div data-testid="pane-header">
        <span>{title}</span>
        {rightSlot}
      </div>
    ),
  };
});

// Import AFTER mocks so module resolution picks them up.
import { WorkspacePane } from '../WorkspacePane';
import { httpError } from '../../../__tests__/helpers/httpError';
// eslint-disable-next-line @typescript-eslint/no-explicit-any
const { AiSessionProvider, useAiSession: useRealAiSession } = jest.requireActual('@spaarke/ai-widgets') as any;

// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------

type PaneEventHandler = ((event: unknown) => void) | null | undefined;
let feedPaneEvent: PaneEventHandler = null;

/** Captures the real provider's `streaming.onPaneEvent` — the callback SprkChat's stream loop calls. */
function StreamingProbe(): null {
  feedPaneEvent = useRealAiSession().streaming.onPaneEvent;
  return null;
}

function searchFrame(query: string, ids: string[]): string {
  const results = ids.map((id, i) => ({
    id,
    title: `Synthetic document ${id}`,
    excerpt: `Synthetic excerpt ${id}`,
    score: 0.9 - i * 0.1,
    documentId: id,
    parentEntityType: 'sprk_matter',
    parentEntityName: 'Synthetic matter',
    citationMarker: `[${i + 1}]`,
  }));
  return `data: ${JSON.stringify({
    type: 'output_pane',
    content: null,
    data: { widgetType: 'SearchResults', widgetData: { query, results, isDiscovery: true } },
  })}`;
}

/** What SprkChat's stream loop does with one SSE line: a pane event goes to `streaming.onPaneEvent`. */
function deliverLine(line: string): void {
  const paneEvent = parsePaneEvent(line);
  if (paneEvent && feedPaneEvent) feedPaneEvent(paneEvent);
}

function renderPane(): void {
  const bus = new PaneEventBus();
  render(
    <FluentProvider theme={webLightTheme}>
      <PaneEventBusProvider bus={bus}>
        <AiSessionProvider bffBaseUrl="https://test-bff.example.com" entityContext={null}>
          <StreamingProbe />
          <WorkspacePane />
        </AiSessionProvider>
      </PaneEventBusProvider>
    </FluentProvider>
  );
}

async function flushAsyncWork(): Promise<void> {
  await act(async () => {
    for (let i = 0; i < 4; i++) {
      await Promise.resolve();
    }
    await new Promise(resolve => setTimeout(resolve, 0));
    for (let i = 0; i < 4; i++) {
      await Promise.resolve();
    }
  });
}

const searchTabs = (): HTMLElement[] => screen.queryAllByRole('tab', { name: /search results/i });

beforeEach(() => {
  receivedWidgetData.length = 0;
  feedPaneEvent = null;
  if (!Element.prototype.scrollIntoView) {
    // eslint-disable-next-line @typescript-eslint/no-empty-function
    Element.prototype.scrollIntoView = function (): void {};
  }
});

// ---------------------------------------------------------------------------

describe('WorkspacePane — document search opens a Search Results tab (#4237)', () => {
  it('opens exactly one tab listing the turn’s hits (ids match the frame)', async () => {
    renderPane();
    await flushAsyncWork();
    expect(searchTabs()).toHaveLength(0);

    act(() => deliverLine(searchFrame('indemnity', ['doc-a', 'doc-b', 'doc-c'])));
    await flushAsyncWork();

    expect(searchTabs()).toHaveLength(1);
    await waitFor(() => expect(screen.getByText('Synthetic document doc-a')).toBeInTheDocument());
    expect(screen.getByText('Synthetic document doc-b')).toBeInTheDocument();
    expect(screen.getByText('Synthetic document doc-c')).toBeInTheDocument();
    const last = receivedWidgetData[receivedWidgetData.length - 1];
    expect(last.query).toBe('indemnity');
    expect(last.results.map(r => r.id)).toEqual(['doc-a', 'doc-b', 'doc-c']);
  });

  it('a second search refreshes the same tab — still one tab, now showing the new hits', async () => {
    renderPane();
    await flushAsyncWork();

    act(() => deliverLine(searchFrame('indemnity', ['doc-a', 'doc-b'])));
    await flushAsyncWork();
    expect(searchTabs()).toHaveLength(1);

    act(() => deliverLine(searchFrame('termination', ['doc-x'])));
    await flushAsyncWork();

    expect(searchTabs()).toHaveLength(1);
    await waitFor(() => expect(screen.getByText('Synthetic document doc-x')).toBeInTheDocument());
    expect(screen.queryByText('Synthetic document doc-a')).not.toBeInTheDocument();
    expect(screen.getByText('termination')).toBeInTheDocument();
    expect(searchTabs()[0].getAttribute('aria-selected')).toBe('true');
  });

  it('negative: a turn with no search frame opens no tab', async () => {
    renderPane();
    await flushAsyncWork();

    act(() => {
      deliverLine('data: {"type":"token","content":"Hello."}');
      deliverLine('data: {"type":"done","content":null}');
    });
    await flushAsyncWork();

    expect(searchTabs()).toHaveLength(0);
    expect(receivedWidgetData).toHaveLength(0);
  });

  it('an empty result list shows the widget’s empty state, not an error', async () => {
    renderPane();
    await flushAsyncWork();

    act(() => deliverLine(searchFrame('nothing matches', [])));
    await flushAsyncWork();

    expect(searchTabs()).toHaveLength(1);
    await waitFor(() => expect(screen.getByText('No results found.')).toBeInTheDocument());
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  describe('a hit’s title opens the document record (owner decision 2026-12-13)', () => {
    afterEach(() => {
      delete (window as unknown as { Xrm?: unknown }).Xrm;
    });

    it('clicking the title calls Xrm.Navigation.navigateTo with the Layout 1 shape and the hit’s documentId', async () => {
      const navigateTo = jest.fn().mockResolvedValue(undefined);
      (window as unknown as { Xrm?: unknown }).Xrm = {
        WebApi: {},
        Navigation: { navigateTo, openForm: jest.fn(), openUrl: jest.fn() },
      };
      renderPane();
      await flushAsyncWork();

      act(() => deliverLine(searchFrame('indemnity', ['doc-a', 'doc-b'])));
      await flushAsyncWork();
      fireEvent.click(await screen.findByRole('button', { name: 'Synthetic document doc-b' }));

      expect(navigateTo).toHaveBeenCalledTimes(1);
      expect(navigateTo).toHaveBeenCalledWith(
        { pageType: 'entityrecord', entityName: 'sprk_document', entityId: 'doc-b' },
        { target: 2, position: 1, width: { value: 85, unit: '%' }, height: { value: 85, unit: '%' } }
      );
    });

    it('with no Xrm the titles are plain text (no dead link)', async () => {
      renderPane();
      await flushAsyncWork();

      act(() => deliverLine(searchFrame('indemnity', ['doc-a'])));
      await flushAsyncWork();

      await waitFor(() => expect(screen.getByText('Synthetic document doc-a')).toBeInTheDocument());
      expect(screen.queryByRole('button', { name: 'Synthetic document doc-a' })).not.toBeInTheDocument();
      expect(screen.queryByRole('link', { name: 'Synthetic document doc-a' })).not.toBeInTheDocument();
    });
  });
});
