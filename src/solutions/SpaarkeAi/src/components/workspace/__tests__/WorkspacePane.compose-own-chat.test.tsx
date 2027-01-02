/**
 * The active tab when a Compose open brings its own chat (the wizard's hand-over: `widget_load` with a `composeSessionId` and an
 * `analysisId`), through both panes: the next message names the Compose tab, and no other chat is created.
 */
import '@testing-library/jest-dom';
import React, { act } from 'react';
import { render, screen, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { ComposeActionBridgeProvider } from '@spaarke/compose-components';
import { PaneEventBus, PaneEventBusProvider } from '@spaarke/ai-widgets';
import type { WorkspacePaneEvent } from '@spaarke/ai-widgets';

type Decorate = (body: Record<string, unknown>) => Promise<Record<string, unknown> | null>;
const captured: { decorate?: Decorate } = {};
const requests: string[] = [];

const mockFetch = jest.fn(async (url: string, init?: RequestInit): Promise<Response> => {
  const method = init?.method ?? 'GET';
  requests.push(`${method} ${url}`);
  const json = (body: unknown): Response => ({ ok: true, status: 200, json: async () => body }) as unknown as Response;
  await new Promise(resolve => setTimeout(resolve, 10));
  if (url.includes('/tabs')) {
    return json(
      url.includes('session-A')
        ? {
            tabs: [
              {
                id: 'wstab-1-workspace',
                widgetType: 'workspace',
                widgetData: { layoutId: 'layout-a', layoutName: 'Alpha WS' },
                displayName: 'Alpha WS',
              },
            ],
            activeTabId: 'wstab-1-workspace',
          }
        : { tabs: [], activeTabId: null }
    );
  }
  if (url.includes('/api/ai/capabilities')) return json({ capabilities: [] });
  throw httpError(404);
});

/** The session of both panes: one state, as in the provider. */
const mockSession = { id: 'session-A' as string | null, listeners: new Set<() => void>() };
const mockSetSession = jest.fn((id: string) => {
  mockSession.id = id;
  mockSession.listeners.forEach(l => l());
});

jest.mock('@spaarke/ai-widgets', () => {
  const actual = jest.requireActual('@spaarke/ai-widgets');
  const ReactActual = jest.requireActual('react') as typeof import('react');
  const stable = {
    isAuthenticated: true,
    authenticatedFetch: (url: string, init?: RequestInit) => mockFetch(url, init),
    getAccessToken: async () => 'token',
    bffBaseUrl: 'https://test-bff.example.com',
    tenantId: 'test-tenant',
    setChatSessionId: (id: string) => mockSetSession(id),
    clearChatSession: () => undefined,
    playbookId: undefined,
    setPlaybookId: () => undefined,
    entityContext: null,
    contextMapping: null,
    isLoadingContextMapping: false,
    streaming: { onPaneEvent: null },
    streamingState: { isStreaming: false, tokenCount: 0 },
    turnCount: 0,
    isLoading: false,
  };
  return {
    ...actual,
    useAiSession: () => {
      const chatSessionId = ReactActual.useSyncExternalStore(
        l => {
          mockSession.listeners.add(l);
          return () => mockSession.listeners.delete(l);
        },
        () => mockSession.id
      );
      return { ...stable, chatSessionId };
    },
    resolveWorkspaceWidget: async (widgetType: string) =>
      function StubWidget(): React.JSX.Element {
        return <div data-testid={`widget-stub-${widgetType}`} />;
      },
    getWorkspaceWidgetMetadata: () => ({
      displayName: 'Workspace',
      category: 'workspace',
      defaultOrder: 100,
      allowMultiple: true,
    }),
  };
});

jest.mock('@spaarke/ui-components', () => ({
  ...jest.requireActual('@spaarke/ui-components'),
  SprkChat: (props: { onDecorateOutboundBody?: Decorate }) => {
    captured.decorate = props.onDecorateOutboundBody;
    return <div data-testid="sprkchat-stub" />;
  },
}));

jest.mock('../../shell/ThreePaneShell', () => ({
  useShellStage: () => ({
    stage: 'active-chat' as const,
    toLoading: jest.fn(),
    toActiveChat: jest.fn(),
    toReview: jest.fn(),
    reset: jest.fn(),
  }),
  useRestoreContext: () => null,
  usePaneCollapseContext: () => null,
  useComposeLaunch: () => null,
  useAnalysisLaunch: () => null,
}));

// No default layout + no pins — isolates the assertions to the restored tabs.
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
  prunePinnedToKnown: jest.fn(() => []),
  isPinned: jest.fn(() => false),
  pinWorkspace: jest.fn(),
  unpinWorkspace: jest.fn(),
  setPinnedWorkspacesOrder: jest.fn(),
  moveWorkspaceToTop: jest.fn(),
}));

// Import AFTER the mocks.
import { ConversationPane } from '../../conversation/ConversationPane';
import { WorkspacePane } from '../WorkspacePane';
import { httpError } from '../../../__tests__/helpers/httpError';

const wait = (ms: number): Promise<void> =>
  act(async () => void (await new Promise(resolve => setTimeout(resolve, ms))));

function composeOpen(session?: string, analysisId?: string): WorkspacePaneEvent {
  return {
    type: 'widget_load',
    widgetType: 'compose',
    widgetData: {
      compose: {
        upload: { sessionFileId: 'file-1', fileName: 'Lease.docx' },
        fileName: 'Lease.docx',
        ...(session ? { composeSessionId: session, analysisId } : {}),
      },
    },
    displayName: 'Lease.docx',
  } as unknown as WorkspacePaneEvent;
}

const namedTab = async (): Promise<{ widgetType?: string; displayName?: string } | undefined> => {
  let body: Record<string, unknown> | null = null;
  await act(async () => {
    body = await captured.decorate!({ message: 'what is this?' });
  });
  return (body as { activeContext?: { widgetType?: string } } | null)?.activeContext;
};

describe.each([
  ['the chat pane first', true],
  ['the workspace first', false],
])('a Compose open that brings its own chat, %s', (_name, isChatFirst) => {
  async function renderPanes(): Promise<PaneEventBus> {
    const bus = new PaneEventBus();
    render(
      <FluentProvider theme={webLightTheme}>
        <PaneEventBusProvider bus={bus}>
          <ComposeActionBridgeProvider>
            {isChatFirst ? <ConversationPane /> : <WorkspacePane />}
            {isChatFirst ? <WorkspacePane /> : <ConversationPane />}
          </ComposeActionBridgeProvider>
        </PaneEventBusProvider>
      </FluentProvider>
    );
    await screen.findByRole('tab', { name: /alpha ws/i }, { timeout: 3000 });
    await wait(50);
    return bus;
  }

  beforeEach(() => {
    localStorage.clear();
    requests.length = 0;
    mockSetSession.mockClear();
    mockSession.id = 'session-A';
    Element.prototype.scrollIntoView ??= () => undefined;
  });

  const expectComposeTabNamed = async (): Promise<void> => {
    await waitFor(() => expect(mockSession.id).toBe('session-compose'));
    await wait(300);
    expect(await namedTab()).toEqual(expect.objectContaining({ widgetType: 'compose' }));
    expect(screen.queryByRole('tab', { name: /alpha ws/i })).not.toBeInTheDocument();
    expect(mockSetSession.mock.calls).toEqual([['session-compose']]);
    expect(requests.filter(r => /^POST .*\/chat\/sessions$/.test(r))).toEqual([]);
  };

  it('names the new Compose tab and creates no other chat', async () => {
    const bus = await renderPanes();

    await act(async () => bus.dispatch('workspace', composeOpen('session-compose', 'analysis-1')));

    await expectComposeTabNamed();
  });

  it('names a Compose tab that was open already', async () => {
    const bus = await renderPanes();
    await act(async () => bus.dispatch('workspace', composeOpen()));
    await wait(50);

    await act(async () => bus.dispatch('workspace', composeOpen('session-compose', 'analysis-1')));

    await expectComposeTabNamed();
  });
});
