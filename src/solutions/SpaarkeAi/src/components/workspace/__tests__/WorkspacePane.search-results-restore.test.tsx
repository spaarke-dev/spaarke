/**
 * WorkspacePane — a RESTORED Search Results tab still opens a hit's document record (#4237).
 *
 * `openDocument` is a function, so persistence (JSON) drops it. The Console adds it where every tab is rendered
 * (WorkspaceTabManagerComponent), so a tab restored from the saved snapshot has a clickable title too.
 *
 * This suite restores from a snapshot that went through JSON.stringify/parse (no `openDocument`), with the real SearchResults
 * widget, and clicks a title: Xrm.Navigation.navigateTo must get the sprk_document record shape (Layout 1 modal).
 *
 * Test category per ADR-038: unit (front-end wiring; no I/O). Titles are synthetic.
 */

import '@testing-library/jest-dom';
import * as React from 'react';
import { act, fireEvent, render, screen } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

import { PaneEventBus, PaneEventBusProvider } from '@spaarke/ai-widgets';

const savedSnapshot = JSON.parse(
  JSON.stringify({
    tabs: [
      {
        id: 'wstab-2-SearchResults',
        widgetType: 'SearchResults',
        displayName: 'Search Results',
        widgetData: {
          query: 'indemnity',
          // A live tab held a function here; JSON drops it, exactly as the persisted snapshot does.
          openDocument: () => undefined,
          results: [
            { id: 'doc-a', title: 'Synthetic document doc-a', excerpt: 'x', score: 0.9, documentId: 'doc-a' },
            { id: 'doc-b', title: 'Synthetic document doc-b', excerpt: 'y', score: 0.8, documentId: 'doc-b' },
          ],
        },
      },
    ],
    activeTabId: 'wstab-2-SearchResults',
  })
);

const authenticatedFetchMock = jest.fn(async (url: string, init?: RequestInit): Promise<Response> => {
  const method = init?.method ?? 'GET';
  if (method === 'GET' && url.includes('/tabs')) {
    return { ok: true, status: 200, json: async () => savedSnapshot } as Partial<Response> as Response;
  }
  if (method === 'PATCH' && url.includes('/tabs')) {
    return { ok: true, status: 204, json: async () => ({}) } as Partial<Response> as Response;
  }
  throw httpError(404);
});

jest.mock('@spaarke/ai-widgets', () => {
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const actual = jest.requireActual('@spaarke/ai-widgets') as any;
  return {
    ...actual,
    useAiSession: () => ({
      isAuthenticated: true,
      authenticatedFetch: authenticatedFetchMock,
      getAccessToken: jest.fn().mockResolvedValue('test-token'),
      bffBaseUrl: 'https://test-bff.example.com',
      tenantId: 'test-tenant',
      chatSessionId: 'session-search-restore',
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

async function flushAsyncWork(): Promise<void> {
  await act(async () => {
    for (let i = 0; i < 4; i++) await Promise.resolve();
    await new Promise(resolve => setTimeout(resolve, 0));
    for (let i = 0; i < 4; i++) await Promise.resolve();
  });
}

function renderPane(): void {
  const bus = new PaneEventBus();
  render(
    <FluentProvider theme={webLightTheme}>
      <PaneEventBusProvider bus={bus}>
        <WorkspacePane />
      </PaneEventBusProvider>
    </FluentProvider>
  );
}

beforeEach(() => {
  if (!Element.prototype.scrollIntoView) {
    // eslint-disable-next-line @typescript-eslint/no-empty-function
    Element.prototype.scrollIntoView = function (): void {};
  }
});

afterEach(() => {
  delete (window as unknown as { Xrm?: unknown }).Xrm;
});

describe('WorkspacePane — a restored Search Results tab (#4237)', () => {
  it('the persisted snapshot carries no openDocument (the premise of the test)', () => {
    expect(savedSnapshot.tabs[0].widgetData.openDocument).toBeUndefined();
  });

  it('a tab restored from persisted JSON renders a clickable title that opens the sprk_document record', async () => {
    const navigateTo = jest.fn().mockResolvedValue(undefined);
    (window as unknown as { Xrm?: unknown }).Xrm = {
      WebApi: {},
      Navigation: { navigateTo, openForm: jest.fn(), openUrl: jest.fn() },
    };
    renderPane();
    await flushAsyncWork();

    fireEvent.click(await screen.findByRole('button', { name: 'Synthetic document doc-b' }));

    expect(navigateTo).toHaveBeenCalledTimes(1);
    expect(navigateTo).toHaveBeenCalledWith(
      { pageType: 'entityrecord', entityName: 'sprk_document', entityId: 'doc-b' },
      { target: 2, position: 1, width: { value: 85, unit: '%' }, height: { value: 85, unit: '%' } }
    );
  });

  it('negative: with no Xrm a restored tab shows plain titles (no dead link)', async () => {
    renderPane();
    await flushAsyncWork();

    expect(await screen.findByText('Synthetic document doc-a')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Synthetic document doc-a' })).not.toBeInTheDocument();
  });
});
