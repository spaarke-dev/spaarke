/**
 * WorkspacePane — a workspace that opens at the start, as the default or because it is pinned, opens once: with the Compose layout,
 * each reload leaves one empty Compose tab beside the reopened ones (#4864).
 */

import '@testing-library/jest-dom';
import * as React from 'react';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

import { PaneEventBus, PaneEventBusProvider } from '@spaarke/ai-widgets';
import { ComposeUnsavedWorkContext } from '@spaarke/compose-components/context/composeDraftTab';

// ---------------------------------------------------------------------------
// Controllable fetch mock — GET /tabs resolves on a real macrotask delay
// (mirrors the tab-restore-race harness). PATCH bodies are recorded (incl.
// per-tab widgetData) so we can assert the compose tab is created/activated
// with the correct seed.
// ---------------------------------------------------------------------------

interface RecordedPatch {
  tabs: Array<{ id: string; widgetType: string; widgetData: unknown }>;
  activeTabId: string | null;
}

const recordedPatches: RecordedPatch[] = [];
/** How many reads of the stored tabs fail before one succeeds. */
let failingReads = 0;

let restoreSnapshot: {
  tabs: Array<{
    id: string;
    widgetType: string;
    widgetData: unknown;
    displayName: string;
  }>;
  activeTabId: string | null;
} = { tabs: [], activeTabId: null };

const authenticatedFetchMock = jest.fn(
  async (url: string, init?: RequestInit): Promise<Response> => {
    const method = init?.method ?? 'GET';
    if (method === 'GET' && url.includes('/tabs')) {
      await new Promise(resolve => setTimeout(resolve, 25));
      if (failingReads-- > 0) throw httpError(503);
      return {
        ok: true,
        status: 200,
        json: async () => restoreSnapshot,
      } as Partial<Response> as Response;
    }
    if (method === 'PATCH' && url.includes('/tabs')) {
      recordedPatches.push(JSON.parse(String(init?.body)) as RecordedPatch);
      return {
        ok: true,
        status: 204,
        json: async () => ({}),
      } as Partial<Response> as Response;
    }
    throw httpError(404);
  },
);

jest.mock('@spaarke/ai-widgets', () => {
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const actual = jest.requireActual('@spaarke/ai-widgets') as any;

  // Stub renders the widgetType so the test can tell WHICH tab's widget is
  // currently rendered (the compose keep-alive keeps the compose stub mounted).
  const makeStub = (widgetType: string): React.FC<{ data?: unknown }> => {
    return function StubWidget(): React.JSX.Element {
      const reportUnsavedWork = React.useContext(ComposeUnsavedWorkContext);
      return (
        <div data-testid={`active-widget-${widgetType}`}>
          {widgetType}
          {widgetType === 'compose' && <button onClick={() => reportUnsavedWork?.(true, undefined)}>type</button>}
        </div>
      );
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
      chatSessionId: 'session-compose-unify',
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
    getWorkspaceWidgetMetadata: jest.fn(() => ({
      displayName: 'Workspace',
      category: 'workspace',
      defaultOrder: 100,
      allowMultiple: true,
    })),
  };
});

jest.mock('../../shell/ThreePaneShell', () => ({
  useAnalysisLaunch: () => null,
  usePaneCollapseContext: () => null,
  useComposeLaunch: () => null,
}));

const COMPOSE = { id: 'layout-compose', name: 'Compose', isSystem: true };
let mockDefault: typeof COMPOSE | null = null;
let mockPins: Array<{ layoutId: string; layoutName: string }> = [];

jest.mock('../../../hooks/useWorkspaceLayouts', () => ({
  useWorkspaceLayouts: () => ({
    layouts: [{ id: 'layout-compose', name: 'Compose', isSystem: true }],
    activeLayout: mockDefault,
    isLoading: false,
    refetch: jest.fn(),
    setActiveLayoutById: jest.fn(),
  }),
}));

jest.mock('../../../services/pinnedWorkspaces', () => ({
  getPinnedWorkspaces: jest.fn(() => mockPins),
  prunePinnedToKnown: jest.fn(() => mockPins),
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
import { isLayoutOpen, WorkspacePane } from '../WorkspacePane';
import { httpError } from '../../../__tests__/helpers/httpError';

// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------

/** Open the pane with what the last one stored, and give the Compose tabs it has when everything has opened. */
async function openPane(): Promise<RecordedPatch['tabs']> {
  recordedPatches.length = 0;
  const pane = render(
    <FluentProvider theme={webLightTheme}>
      <PaneEventBusProvider bus={new PaneEventBus()}>
        <WorkspacePane />
      </PaneEventBusProvider>
    </FluentProvider>
  );
  await screen.findAllByRole('tab', {}, { timeout: 3000 });
  // The start-up tabs open in a timer after the stored ones; a tab too many is stored within this time.
  await act(async () => {
    await new Promise(resolve => setTimeout(resolve, 1500));
  });
  pane.unmount();
  const last = recordedPatches[recordedPatches.length - 1];
  if (last) {
    restoreSnapshot = { tabs: last.tabs.map(tab => ({ displayName: 'Compose', ...tab })), activeTabId: last.activeTabId };
  }
  return restoreSnapshot.tabs.filter(tab => tab.widgetType === 'compose');
}

beforeEach(() => {
  restoreSnapshot = { tabs: [], activeTabId: null };
  failingReads = 0;
  recordedPatches.length = 0;
  mockDefault = null;
  mockPins = [];
  localStorage.clear();
  if (!Element.prototype.scrollIntoView) {
    // eslint-disable-next-line @typescript-eslint/no-empty-function
    Element.prototype.scrollIntoView = function (): void {};
  }
});

const documentTab = {
  id: 'wstab-1-compose',
  widgetType: 'compose',
  widgetData: { compose: { sprkDocumentId: 'doc-1', speDriveItemId: 'item-1', fileName: 'Brief.docx' } },
  displayName: 'Brief',
};

it.each([
  ['the default workspace', () => (mockDefault = COMPOSE)],
  ['a pinned workspace', () => (mockPins = [{ layoutId: COMPOSE.id, layoutName: COMPOSE.name }])],
])('three reloads with Compose as %s leave one empty Compose tab', async (_, choose) => {
  choose();
  expect(await openPane()).toHaveLength(1);
  for (let reload = 0; reload < 3; reload++) expect(await openPane()).toHaveLength(1);
}, 30000);

describe('when the stored tabs come only at the second try', () => {
  const emptyTab = { id: 'wstab-77-compose', widgetType: 'compose', widgetData: null, displayName: 'Stored page' };
  const openTabs = (): string[] => screen.getAllByRole('tab').map(tab => tab.textContent ?? '');
  const openWithFailure = async (): Promise<void> => {
    failingReads = 1;
    render(
      <FluentProvider theme={webLightTheme}>
        <PaneEventBusProvider bus={new PaneEventBus()}>
          <WorkspacePane />
        </PaneEventBusProvider>
      </FluentProvider>
    );
    await screen.findByRole('button', { name: 'type' }, { timeout: 3000 });
    expect(openTabs()).toHaveLength(1);
  };

  it.each([
    ['its own id', emptyTab.id],
    ['the id of the tab opened at the start', 'wstab-1-compose'],
  ])('the stored empty Compose tab with %s takes the place of the empty one', async (_, id) => {
    mockDefault = COMPOSE;
    restoreSnapshot = { tabs: [{ ...emptyTab, id }], activeTabId: id };
    await openWithFailure();
    await waitFor(() => expect(openTabs()).toEqual([expect.stringContaining('Stored page')]), { timeout: 15000 });
    expect(screen.getByRole('tab')).toHaveAttribute('aria-selected', 'true');
  }, 30000);

  it('the tab that was active before is active again', async () => {
    mockDefault = COMPOSE;
    restoreSnapshot = { tabs: [emptyTab, documentTab], activeTabId: documentTab.id };
    await openWithFailure();
    await waitFor(() => expect(openTabs()).toHaveLength(2), { timeout: 15000 });
    expect(screen.getByRole('tab', { selected: true })).toHaveTextContent('Brief');
  }, 30000);

  it.each([
    ['text was typed in it', [emptyTab], true],
    ['no empty Compose tab was stored', [documentTab], false],
  ])('the tab opened at the start stays when %s', async (_, tabs, isTyped) => {
    mockDefault = COMPOSE;
    restoreSnapshot = { tabs, activeTabId: tabs[0].id };
    await openWithFailure();
    if (isTyped) fireEvent.click(screen.getByRole('button', { name: 'type' }));
    await waitFor(() => expect(openTabs()).toHaveLength(2), { timeout: 15000 });
    await act(async () => void (await new Promise(resolve => setTimeout(resolve, 300))));
    expect(openTabs()).toHaveLength(2);
  }, 30000);
});

it('a Compose tab with a document stays as it is, beside one empty tab', async () => {
  mockDefault = COMPOSE;
  restoreSnapshot = { tabs: [documentTab], activeTabId: documentTab.id };
  for (let reload = 0; reload < 2; reload++) {
    const tabs = await openPane();
    expect(tabs).toHaveLength(2);
    expect(tabs.find(tab => tab.id === documentTab.id)?.widgetData).toMatchObject({
      compose: { sprkDocumentId: 'doc-1' },
    });
  }
}, 30000);

it.each([
  ['an empty Compose tab', { widgetType: 'compose', widgetData: { layoutId: COMPOSE.id, layoutName: 'Compose' } }, true],
  ['a Compose tab without data', { widgetType: 'compose', widgetData: null }, true],
  ['a Compose tab that came back without content', { widgetType: 'compose', widgetData: null, state: 'try-again' as const }, false],
  ['a Compose tab with a document', documentTab, false],
  ['a Compose tab with typed text', { widgetType: 'compose', widgetData: { compose: { draft: { html: '<p>x</p>' } } } }, false],
  ['a layout tab with the same layout', { widgetType: 'workspace', widgetData: { layoutId: COMPOSE.id } }, true],
  ['a layout tab with another layout', { widgetType: 'workspace', widgetData: { layoutId: 'other' } }, false],
])('with %s the Compose layout counts as open: %#', (_, tab, isOpen) => {
  expect(isLayoutOpen([tab], COMPOSE)).toBe(isOpen);
});

it('an empty Compose tab does not stand for another layout', () => {
  expect(isLayoutOpen([{ widgetType: 'compose', widgetData: null }], { id: 'x', name: 'Daily Briefing' })).toBe(false);
});
