/**
 * WorkspacePane.active-doc-follows-tab.test.tsx — spaarkeai-compose-r2 FIX #6.
 *
 * The manual "Visible to assistant" toggle was REMOVED. The Assistant's active
 * document now FOLLOWS the active workspace tab:
 *
 *   - Activating the Compose tab registers its document as the session's active
 *     document (through the compose visibility conduit).
 *   - Activating any NON-compose tab (Daily Briefing / dashboard / other), or
 *     closing the last Compose tab, withdraws it (the host gets visible=false) — so exactly
 *     one active doc = the selected Compose tab, and none when no document is
 *     in view.
 *   - No "Visible to assistant" switch is rendered anywhere.
 *
 * WorkspacePane registers through the editor's visibility conduit
 * (`useComposeVisibility()`) and withdraws through the bridge
 * (`useWithdrawComposeActiveDocument()`). The bridge is real; the editor is
 * either a mock visibility handler or a stand-in mounted inside the Compose tab,
 * and the requests are read at the host's active-document handler.
 *
 * Test category per ADR-038: Component Test (KEEP — SpaarkeAi presenter render
 * contract observable by the parent + end user).
 */

import '@testing-library/jest-dom';
import * as React from 'react';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

import { PaneEventBus, PaneEventBusProvider } from '@spaarke/ai-widgets';
import {
  ComposeActionBridgeProvider,
  useComposeActiveDocumentRegistration,
  useRegisterComposeActiveDocumentHandler,
  useRegisterComposeVisibilityHandler,
} from '@spaarke/compose-components/context/composeActionBridge';

type StandInProps = { data?: unknown; isActiveTab?: boolean };
/** What the compose tab mounts in place of the editor, when a test sets it. */
const mockStandIn: { Editor: React.FC<StandInProps> | null } = { Editor: null };

/** The tabs the server holds for the session. */
let storedTabs: unknown[] = [];

const authenticatedFetchMock = jest.fn(async (url: string, init?: RequestInit): Promise<Response> => {
  const method = init?.method ?? 'GET';
  if (method === 'GET' && url.includes('/tabs')) {
    return { ok: true, status: 200, json: async () => ({ tabs: storedTabs, activeTabId: null }) } as Partial<Response> as Response;
  }
  return { ok: true, status: 200, json: async () => ({ acknowledged: true }) } as Partial<Response> as Response;
});

jest.mock('@spaarke/ai-widgets', () => {
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const actual = jest.requireActual('@spaarke/ai-widgets') as any;
  const makeStub = (widgetType: string): React.FC<{ data?: unknown }> => {
    return function StubWidget(props: StandInProps): React.JSX.Element {
      const Editor = widgetType === 'compose' ? mockStandIn.Editor : null;
      if (Editor) return <Editor {...props} />;
      return <div data-testid={`widget-stub-${widgetType}`}>{widgetType}</div>;
    };
  };
  return {
    ...actual,
    useAiSession: () => ({
      isAuthenticated: true,
      authenticatedFetch: authenticatedFetchMock,
      getAccessToken: jest.fn().mockResolvedValue('test-token'),
      bffBaseUrl: 'https://test-bff.example.com',
      tenantId: 'test-tenant',
      chatSessionId: 'session-follows-tab',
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
    resolveWorkspaceWidget: jest.fn(async (widgetType: string) => makeStub(widgetType)),
    getWorkspaceWidgetMetadata: jest.fn((widgetType: string) => ({
      displayName: widgetType === 'compose' ? 'Compose' : 'Workspace',
      category: 'workspace',
      defaultOrder: 100,
      allowMultiple: widgetType !== 'compose',
    })),
  };
});

// No default layout — keeps the test scoped to the explicit dispatches below.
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

const visibilityMock = jest.fn();

/** Registers a mock compose visibility handler on the bridge (stands in for the live editor). */
function RegisterVisibility(): null {
  useRegisterComposeVisibilityHandler(visibilityMock);
  return null;
}

const hostHandlerMock = jest.fn();

function RegisterHost(): null {
  useRegisterComposeActiveDocumentHandler(hostHandlerMock);
  return null;
}

/**
 * The editor of one Compose tab, as far as the bridge sees it: it registers its file when its tab comes
 * into view and on the visibility conduit, and its handler goes away when the tab is closed.
 */
function EditorStandIn({ data, isActiveTab }: StandInProps): React.JSX.Element {
  const fileName = (data as { compose: { upload: { sessionFileId: string } } }).compose.upload.sessionFileId;
  const bytes = React.useMemo(() => new ArrayBuffer(1), []);
  const register = useComposeActiveDocumentRegistration();
  useRegisterComposeVisibilityHandler(
    React.useCallback(
      () => {
        if (!isActiveTab) return;
        void register?.({ docxBytes: bytes, fileName });
      },
      [register, bytes, fileName, isActiveTab],
    ),
  );
  React.useEffect(() => {
    if (isActiveTab) void register?.({ docxBytes: bytes, fileName });
  }, [isActiveTab, register, bytes, fileName]);
  return <div data-testid={`editor-${fileName}`} />;
}

/** What reached the host: a registration by file name, or a withdrawal, which names no file. */
const sent = () =>
  hostHandlerMock.mock.calls.map(([info]) => (info.visible === false ? 'withdraw' : (info.fileName as string)));
const lastSent = () => sent().slice(-1)[0];
const withdrawals = () => sent().filter(call => call === 'withdraw');
/** The host is asked to withdraw and nothing is registered. How many requests that makes is the host's to decide. */
const expectOnlyWithdrawals = () => expect(new Set(sent())).toEqual(new Set(['withdraw']));

function renderPane(): { bus: PaneEventBus } {
  const bus = new PaneEventBus();
  render(
    <FluentProvider theme={webLightTheme}>
      <PaneEventBusProvider bus={bus}>
        <ComposeActionBridgeProvider>
          {mockStandIn.Editor ? <RegisterHost /> : <RegisterVisibility />}
          <WorkspacePane />
        </ComposeActionBridgeProvider>
      </PaneEventBusProvider>
    </FluentProvider>,
  );
  return { bus };
}

function composeOpen(sessionFileId = 'file-1') {
  return {
    type: 'widget_load' as const,
    widgetType: 'compose',
    widgetData: { compose: { upload: { sessionId: 'session-follows-tab', sessionFileId } } },
    displayName: 'Compose',
  };
}

function briefingOpen() {
  return {
    type: 'widget_load' as const,
    widgetType: 'workspace',
    widgetData: { layoutId: 'lay-1', layoutName: 'Daily Briefing' },
    displayName: 'Daily Briefing',
  };
}

beforeEach(() => {
  visibilityMock.mockClear();
  hostHandlerMock.mockClear();
  mockStandIn.Editor = null;
  storedTabs = [];
  authenticatedFetchMock.mockClear();
  if (!Element.prototype.scrollIntoView) {
    // eslint-disable-next-line @typescript-eslint/no-empty-function
    Element.prototype.scrollIntoView = function (): void {};
  }
});

describe('WorkspacePane — active document follows the active tab (FIX #6)', () => {
  it('registers the compose doc when the Compose tab is active', async () => {
    const { bus } = renderPane();

    bus.dispatch('workspace', composeOpen());
    await screen.findByRole('tab', { name: /compose/i });

    await waitFor(() => expect(visibilityMock).toHaveBeenCalled());
  });

  it('renders no "Visible to assistant" toggle', async () => {
    const { bus } = renderPane();

    bus.dispatch('workspace', composeOpen());
    await screen.findByRole('tab', { name: /compose/i });

    expect(screen.queryByRole('switch')).toBeNull();
  });
});

describe('WorkspacePane — what the Assistant is told when the file leaves view', () => {
  beforeEach(() => {
    mockStandIn.Editor = EditorStandIn;
  });

  type TabOpen = ReturnType<typeof composeOpen | typeof briefingOpen>;
  /** Opens a tab and waits until it is the selected one. */
  async function open(bus: PaneEventBus, event: TabOpen, tabCount: number) {
    bus.dispatch('workspace', event);
    await waitFor(() => expect(screen.getAllByRole('tab')).toHaveLength(tabCount));
  }
  const openFile = async (bus: PaneEventBus, fileName: string, tabCount: number) => {
    await open(bus, composeOpen(fileName), tabCount);
    await screen.findByTestId(`editor-${fileName}`);
    await waitFor(() => expect(lastSent()).toBe(fileName));
  };
  // Only the selected tab has a close button.
  const closeSelected = () => fireEvent.click(screen.getByRole('button', { name: /^close /i }));
  const settle = () => act(() => new Promise<void>(r => setTimeout(r, 0)));

  it.each([
    ['no other tab is left', false],
    ['a non-document tab takes over', true],
  ])('asks the host to withdraw when the last Compose tab is closed and %s', async (_case, withBriefing) => {
    const { bus } = renderPane();
    if (withBriefing) await open(bus, briefingOpen(), 1);
    await openFile(bus, 'A.docx', withBriefing ? 2 : 1);
    hostHandlerMock.mockClear();

    closeSelected();
    await waitFor(() => expect(screen.queryByTestId('editor-A.docx')).toBeNull());
    await settle();

    expectOnlyWithdrawals();
  });

  it('withdraws when a non-document tab becomes active, and registers again on the way back', async () => {
    const { bus } = renderPane();
    await openFile(bus, 'A.docx', 1);
    hostHandlerMock.mockClear();

    await open(bus, briefingOpen(), 2);
    await settle();
    expectOnlyWithdrawals();
    const asked = withdrawals().length;

    fireEvent.click(screen.getAllByRole('tab')[0]);
    await waitFor(() => expect(lastSent()).toBe('A.docx'));
    expect(withdrawals()).toHaveLength(asked);
  });

  it('withdraws when a Compose tab that shows a message in place of its content becomes active', async () => {
    storedTabs = [
      { id: 'wstab-9-compose', widgetType: 'compose', widgetData: null, displayName: 'Letter', state: 'unavailable' },
    ];
    const { bus } = renderPane();
    await screen.findByRole('tab', { name: /letter/i });
    await openFile(bus, 'A.docx', 2);
    hostHandlerMock.mockClear();

    fireEvent.click(screen.getByRole('tab', { name: /letter/i }));
    await settle();

    expectOnlyWithdrawals();
  });

  it.each([
    ['switching to the other', () => void fireEvent.click(screen.getAllByRole('tab')[0])],
    ['closing the one in view', () => closeSelected()],
  ])('registers the file in view and sends no visible:false when %s of two files', async (_case, leave) => {
    const { bus } = renderPane();
    await openFile(bus, 'A.docx', 1);
    await openFile(bus, 'B.docx', 2);
    hostHandlerMock.mockClear();

    leave();
    await waitFor(() => expect(lastSent()).toBe('A.docx'));
    await settle();

    expect(withdrawals()).toEqual([]);
    expect(lastSent()).toBe('A.docx');
  });
});
