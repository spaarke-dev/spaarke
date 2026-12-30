/**
 * WorkspacePane — the tabs of a reopened chat session: when they are loaded and saved, what a tab without content shows, and
 * that the text of an unsaved draft is never lost.
 *
 * The fetch mock is a small tab store: GET answers with `stored`, PATCH replaces nothing and is recorded in `saves`.
 */

import '@testing-library/jest-dom';
import * as React from 'react';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { PaneEventBus, PaneEventBusProvider } from '@spaarke/ai-widgets';
import { ComposeUnsavedWorkContext, useComposeDraftTab } from '@spaarke/compose-components/context/composeDraftTab';
import { saveComposeDraft } from '@spaarke/compose-components/widgets/composeDraftStore';
import {
  composeSeedKey,
  draftsOfTab,
  draftToReopen,
  persistActiveComposeLogicalId,
} from '@spaarke/compose-components/widgets/composeIdentity';
import { installBroadcastChannel } from '../../../__tests__/helpers/broadcastChannel';
import { httpError } from '../../../__tests__/helpers/httpError';
import { announceDeletedChat } from '../../../services/deletedChats';
import type { TabSaveBody } from '../sessionTabSaver';

const DOCUMENT_ID = '11111111-1111-4111-8111-111111111111';
const LAYOUT_ID = '22222222-2222-4222-8222-222222222222';
const ANALYSIS_ID = '33333333-3333-4333-8333-333333333333';
const DRIVE_ITEM = '01ABCDEFGHIJKLMNOPQRSTUVWX';
const DRIVE = 'b!abcdefghijklmnopqrstuvwxyz';
const HTML = '<p>Synthetic draft</p>';
const RECORD = { entityType: 'sprk_matter', entityId: DOCUMENT_ID };
const RECORD_KEY = `sprk_ai2_workspaceTabs__sprk_matter:${DOCUMENT_ID}__u:person-1`;
const HOME_KEY = 'sprk_ai2_composeRunState__u:person-1';
let mockPersonId = 'person-1';

interface Tab {
  id: string;
  widgetType: string;
  widgetData: unknown;
  displayName: string;
  state?: string;
}
const worklist: Tab = { id: 'wstab-1-worklist', widgetType: 'worklist', widgetData: {}, displayName: 'Worklist' };
const storedDocument: Tab = {
  id: 'wstab-2-compose',
  widgetType: 'compose',
  widgetData: { compose: { sprkDocumentId: DOCUMENT_ID, speDriveItemId: DRIVE_ITEM, speDriveId: DRIVE } },
  displayName: 'Compose',
};
const draft: Tab = {
  id: 'wstab-3-compose',
  widgetType: 'compose',
  widgetData: { compose: { draft: { html: HTML } } },
  displayName: 'Compose',
};

let stored: Tab[] | Error;
let saveAnswer: Error | null;
let saves: Array<{ sessionId: string; body: TabSaveBody }>;
let loads: number;
let holdLoad: Promise<void> | null;
let searches: unknown[];
let searchFault: Error | null;
let outputs: unknown[];

const answer = (body: unknown): Response => ({ ok: true, status: 200, json: async () => body }) as unknown as Response;

const mockFetch = jest.fn(async (url: string, init?: RequestInit): Promise<Response> => {
  const body = init?.body ? JSON.parse(String(init.body)) : undefined;
  if (url.includes('/tabs')) {
    if (init?.method === 'PATCH') {
      saves.push({ sessionId: /sessions\/([^/]+)\//.exec(url)![1], body });
      if (saveAnswer) throw saveAnswer;
      return answer({});
    }
    loads += 1;
    if (holdLoad) await holdLoad;
    if (stored instanceof Error) throw stored;
    return answer({ tabs: stored, activeTabId: stored[0]?.id ?? null });
  }
  if (url.includes('/compose-outputs')) return answer(outputs);
  if (url.includes('/by-analysis/')) return answer({ sessionId: 'session-1' });
  if (url.includes('/ai/search')) {
    searches.push(body);
    if (searchFault) throw searchFault;
    return answer({
      results: [{ documentId: DOCUMENT_ID, name: 'Synthetic lease', combinedScore: 0.5, highlights: ['a <em>term</em>'] }],
    });
  }
  throw httpError(404);
});

const mockSession: Record<string, unknown> = {};
let mockAnalysisLaunch: unknown = null;

jest.mock('@spaarke/ai-widgets', () => {
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const actual = jest.requireActual('@spaarke/ai-widgets') as any;
  const stub = (widgetType: string) =>
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    function Stub({ data, onDataChange, onTitleChange }: any): React.JSX.Element {
      if (data?.isBroken) throw new Error('broken widget');
      const reportUnsavedWork = React.useContext(ComposeUnsavedWorkContext);
      const draftTab = useComposeDraftTab();
      // As the editor does: it reports when it has written its text, and it writes the text when it leaves the page.
      const hasTextRef = React.useRef(false);
      const reportRef = React.useRef(reportUnsavedWork);
      reportRef.current = reportUnsavedWork;
      React.useLayoutEffect(
        () => () => {
          if (!hasTextRef.current) return;
          reportRef.current?.(true);
          reportRef.current?.(false);
        },
        []
      );
      const type = (): void => {
        hasTextRef.current = true;
        reportUnsavedWork?.(true);
      };
      return (
        <div data-testid={`stub-${widgetType}`} data-draft-tab={draftTab}>
          <button onClick={type}>type text</button>
          <span>{JSON.stringify(data)}</span>
          <button onClick={() => onTitleChange?.('Synthetic letter.docx')}>report title</button>
          <button
            onClick={() =>
              onDataChange?.({
                compose: {
                  sprkDocumentId: '11111111-1111-4111-8111-111111111111',
                  speDriveItemId: '01ABCDEFGHIJKLMNOPQRSTUVWX',
                  speDriveId: 'b!abcdefghijklmnopqrstuvwxyz',
                },
              })
            }
          >
            save draft
          </button>
          <button
            onClick={() =>
              onDataChange?.({
                compose: {
                  sprkDocumentId: '11111111-1111-4111-8111-111111111111',
                  speDriveItemId: '01ABCDEFGHIJKLMNOPQRSTUVWX',
                  speDriveId: 'b!abcdefghijklmnopqrstuvwxyz',
                  fileName: 'Memo.docx',
                },
              })
            }
          >
            save as Memo
          </button>
        </div>
      );
    };
  const stubs = new Map<string, unknown>();
  const resolve = async (widgetType: string): Promise<unknown> => {
    // The registry answers for a type it does not know, and Search Results is the real widget.
    if (['not-registered', 'SearchResults'].includes(widgetType)) return actual.resolveRestorableWorkspaceWidget(widgetType);
    if (!stubs.has(widgetType)) stubs.set(widgetType, stub(widgetType));
    return stubs.get(widgetType);
  };
  return {
    ...actual,
    useAiSession: () => mockSession,
    resolveWorkspaceWidget: jest.fn(resolve),
    resolveRestorableWorkspaceWidget: jest.fn(resolve),
    getWorkspaceWidgetMetadata: jest.fn((widgetType: string) => ({
      displayName: widgetType,
      category: 'workspace',
      defaultOrder: 100,
      allowMultiple: ['workspace', 'SearchResults', 'document-viewer'].includes(widgetType),
    })),
  };
});

jest.mock('../../shell/ThreePaneShell', () => ({
  useAnalysisLaunch: () => mockAnalysisLaunch,
  usePaneCollapseContext: () => null,
  useComposeLaunch: () => null,
}));

const mockLayouts = [{ id: '22222222-2222-4222-8222-222222222222', name: 'Daily Briefing', isSystem: true }];
jest.mock('../../../hooks/useWorkspaceLayouts', () => ({
  useWorkspaceLayouts: () => ({
    layouts: mockLayouts,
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

jest.mock('@spaarke/ui-components/utils/xrmContext', () => ({
  ...jest.requireActual('@spaarke/ui-components/utils/xrmContext'),
  getCurrentUserId: () => mockPersonId,
}));
jest.mock('@spaarke/ui-components', () => {
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const actual = jest.requireActual('@spaarke/ui-components') as any;
  return {
    ...actual,
    PaneHeader: () => <div data-testid="pane-header" />,
    createXrmDataService: jest.fn(() => ({
      retrieveRecord: async () => ({
        sprk_name: 'Synthetic analysis',
        _sprk_documentid_value: '44444444-4444-4444-8444-444444444444',
        sprk_documentid: {
          sprk_filename: 'Analysed.docx',
          sprk_graphitemid: '01ZZZZZZZZZZZZZZZZZZZZZZZZ',
          sprk_graphdriveid: 'b!zzzzzzzzzzzzzzzzzzzzzzzzzz',
        },
      }),
    })),
    createXrmNavigationService: jest.fn(() => ({})),
  };
});

// eslint-disable-next-line import/first
import { isSameTab, WorkspacePane } from '../WorkspacePane';

let bus: PaneEventBus;
const pane = (): React.JSX.Element => (
  <FluentProvider theme={webLightTheme}>
    <PaneEventBusProvider bus={bus}>
      <WorkspacePane />
    </PaneEventBusProvider>
  </FluentProvider>
);
const renderPane = (): ReturnType<typeof render> => render(pane());

const wait = (ms: number): Promise<void> =>
  act(async () => {
    await new Promise(r => setTimeout(r, ms));
  });

const open = (event: object): Promise<void> =>
  act(async () => {
    bus.dispatch('workspace', { type: 'widget_load', ...event } as never);
  });
const openDraft = (): Promise<void> =>
  open({
    widgetType: 'compose',
    widgetData: { compose: { draft: { html: HTML, fileName: 'Synthetic' } } },
    displayName: 'Synthetic',
  });

const tabNames = (): string[] => 
  screen.getAllByRole('tab').map(t => t.querySelector('[title]')?.getAttribute('title') ?? '');
const lastSave = (): TabSaveBody => saves[saves.length - 1].body;
const savedTypes = (): string[] => lastSave().tabs.map(t => t.widgetType);

beforeEach(() => {
  localStorage.clear();
  bus = new PaneEventBus();
  stored = [];
  saveAnswer = null;
  saves = [];
  loads = 0;
  holdLoad = null;
  searches = [];
  searchFault = null;
  outputs = [];
  mockAnalysisLaunch = null;
  mockPersonId = 'person-1';
  Object.assign(mockSession, {
    isAuthenticated: true,
    authenticatedFetch: mockFetch,
    bffBaseUrl: 'https://test-bff.example.com',
    chatSessionId: 'session-1',
    entityContext: null,
    streaming: { onPaneEvent: null },
  });
  Element.prototype.scrollIntoView ??= function (): void {};
});

describe('loading and saving', () => {
  it('adds the stored tabs beside a tab opened meanwhile, with a new id where ids collide, and saves all of them', async () => {
    let finish!: () => void;
    holdLoad = new Promise(resolve => (finish = resolve));
    renderPane();
    await openDraft();
    await screen.findByTestId('stub-compose');
    await wait(300);
    expect(saves).toHaveLength(0);

    stored = [worklist, storedDocument];
    await act(async () => finish());
    await waitFor(() => expect(saves).toHaveLength(1));
    expect(savedTypes().sort()).toEqual(['compose', 'compose', 'worklist']);
    expect(new Set(lastSave().tabs.map(t => t.id)).size).toBe(3);
    expect(JSON.stringify(lastSave())).toContain('Synthetic draft');
  });

  it('does not open a stored document a second time when it is open already', async () => {
    let finish!: () => void;
    holdLoad = new Promise(resolve => (finish = resolve));
    renderPane();
    await open({ widgetType: 'compose', widgetData: storedDocument.widgetData, displayName: 'Letter' });
    await screen.findByTestId('stub-compose');
    stored = [storedDocument];
    await act(async () => finish());
    await wait(50);
    expect(screen.getAllByRole('tab')).toHaveLength(1);
  });

  it('after a failed load saves nothing, leaves the local copy closed, says so, and loads again', async () => {
    mockSession.entityContext = RECORD;
    localStorage.setItem(RECORD_KEY, JSON.stringify({ tabs: [draft], activeTabId: null }));
    stored = httpError(503, { title: 'x', errorCode: 'session.tabs-not-recorded' });
    renderPane();
    expect(await screen.findByText('The saved tabs of this chat could not be loaded just now')).toBeInTheDocument();
    await open({ widgetType: 'analysis-hub', widgetData: null, displayName: 'Analysis' });
    await wait(400);
    expect(saves).toHaveLength(0);
    expect(tabNames()).toHaveLength(1);

    stored = [worklist];
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    await waitFor(() => expect(saves).toHaveLength(1));
    expect(savedTypes().sort()).toEqual(['analysis-hub', 'compose', 'worklist']);
    expect(screen.queryByTestId('workspace-notices')).toBeNull();
  });

  it('does not open or save the tabs of the prior session in one that has none', async () => {
    mockSession.entityContext = RECORD;
    stored = [worklist];
    const { rerender } = renderPane();
    await screen.findByTestId('stub-worklist');
    await open({ widgetType: 'analysis-hub', widgetData: null, displayName: 'Analysis' });
    await waitFor(() => expect(saves).toHaveLength(1));

    stored = [];
    mockSession.chatSessionId = 'session-2';
    rerender(pane());
    await wait(400);
    expect(screen.queryAllByRole('tab')).toHaveLength(0);
    expect(saves.filter(s => s.sessionId === 'session-2')).toEqual([]);
  });

  it('loads again by itself after a store fault, and not after a refusal', async () => {
    jest.useFakeTimers();
    try {
      stored = httpError(503);
      const { unmount } = renderPane();
      await act(() => jest.advanceTimersByTimeAsync(2_100));
      expect(loads).toBe(2);
      unmount();

      loads = 0;
      stored = httpError(403);
      renderPane();
      await act(() => jest.advanceTimersByTimeAsync(120_000));
      expect(loads).toBe(1);
    } finally {
      jest.useRealTimers();
    }
  });

  it('restores the other tabs when a type has no registered widget', async () => {
    stored = [{ id: 'wstab-1-other', widgetType: 'not-registered', widgetData: {}, displayName: 'Other' }, worklist];
    renderPane();
    fireEvent.click(await screen.findByRole('tab', { name: /worklist/i }));
    expect(await screen.findByTestId('stub-worklist')).toBeInTheDocument();
    expect(tabNames()).toEqual(['Other', 'Worklist']);
  });

  it('shows a tab after another one whose widget failed', async () => {
    const quiet = jest.spyOn(console, 'error').mockImplementation(() => undefined);
    try {
      stored = [{ ...worklist, id: 'wstab-9-worklist', widgetData: { isBroken: true }, displayName: 'Broken' }, worklist];
      renderPane();
      const tab = await screen.findByRole('tab', { name: /worklist/i });
      expect(screen.queryByTestId('stub-worklist')).toBeNull();
      fireEvent.click(tab);
      expect(await screen.findByTestId('stub-worklist')).toBeInTheDocument();
    } finally {
      quiet.mockRestore();
    }
  });

});

describe('an existing Analysis, or a session that a Compose document brings', () => {
  const ANALYSED = '44444444-4444-4444-8444-444444444444';
  const analysed: Tab = {
    ...storedDocument,
    id: 'wstab-4-compose',
    widgetData: {
      compose: { sprkDocumentId: ANALYSED, speDriveItemId: '01ZZZZZZZZZZZZZZZZZZZZZZZZ', speDriveId: 'b!zzzzzzzzzzzzzzzzzzzzzzzzzz' },
    },
  };
  let rerender: ReturnType<typeof render>['rerender'];
  const switchTo = async (sessionId: string): Promise<void> => {
    mockSession.chatSessionId = sessionId;
    rerender(pane());
    await wait(300);
  };
  const openAnalysis = async (): Promise<void> => {
    mockAnalysisLaunch = { mode: 'existing', analysisId: ANALYSIS_ID };
    mockSession.chatSessionId = null;
    ({ rerender } = renderPane());
    await screen.findByTestId('stub-compose');
    expect(loads).toBe(0);
    // The conversation pane makes the Analysis's session the current one.
    await switchTo('session-1');
    expect(loads).toBe(1);
  };
  const adoptDocument = async (): Promise<void> => {
    const tabsOfSession2 = stored;
    stored = [];
    ({ rerender } = renderPane());
    await openDraft();
    await wait(300);
    saves = [];
    stored = tabsOfSession2;
    await open({ widgetType: 'compose', widgetData: { compose: { ...(analysed.widgetData as { compose: object }).compose, composeSessionId: 'session-2' } } });
    await switchTo('session-2');
  };

  it.each([
    ['opening an existing Analysis', openAnalysis],
    ['a document that brings its session', adoptDocument],
  ])('%s shows only the document, and every save carries the stored tabs', async (_name, start) => {
    stored = [worklist, storedDocument];
    await start();
    expect(screen.getAllByRole('tab')).toHaveLength(1);
    expect(screen.getByTestId('stub-compose')).toHaveTextContent(ANALYSED);
    expect(screen.queryByTestId('workspace-notices')).toBeNull();
    expect(savedTypes()).toEqual(['compose', 'worklist', 'compose']);
    expect(lastSave().tabs.slice(1)).toEqual([worklist, storedDocument]);
    expect(lastSave().closedTabIds).toBeUndefined();
  });

  it('closing the document leaves the stored tabs, and History shows them', async () => {
    stored = [worklist, storedDocument];
    await openAnalysis();
    const documentId = lastSave().tabs[0].id;
    fireEvent.click(screen.getByRole('button', { name: /^close/i }));
    await wait(300);
    expect(lastSave().tabs).toEqual([worklist, storedDocument]);
    expect(lastSave().closedTabIds).toEqual([documentId]);
    expect(lastSave().discardedDraftTabIds).toBeUndefined();

    const all = stored;
    stored = [];
    await switchTo('session-2');
    stored = all;
    await switchTo('session-1');
    expect(tabNames()).toEqual(['Worklist', 'Compose']);
  });

  it('takes the place of the same stored document, and keeps an unsaved draft beside it', async () => {
    stored = [analysed, draft];
    await openAnalysis();
    expect(screen.getAllByRole('tab')).toHaveLength(1);
    expect(lastSave().tabs).toHaveLength(2);
    expect(lastSave().tabs[0].id).not.toBe(analysed.id);
    expect(lastSave().tabs[1]).toEqual(draft);
    expect(lastSave().discardedDraftTabIds).toBeUndefined();
  });

  it('after a failed load saves nothing and says so; loaded again, the stored tabs stay out of view', async () => {
    stored = httpError(503);
    await openAnalysis();
    expect(screen.getByText('The saved tabs of this chat could not be loaded just now')).toBeInTheDocument();
    expect(saves).toHaveLength(0);

    stored = [worklist];
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    await waitFor(() => expect(saves).toHaveLength(1));
    expect(savedTypes()).toEqual(['compose', 'worklist']);
    expect(screen.getAllByRole('tab')).toHaveLength(1);
  });

  it('leaves the draft of the prior session to that session', async () => {
    stored = [];
    await adoptDocument();
    expect(JSON.stringify(saves.filter(s => s.sessionId === 'session-2'))).not.toContain('Synthetic draft');
  });

  it('loads a session again when the person comes back before the next one was there', async () => {
    stored = [worklist];
    ({ rerender } = renderPane());
    await screen.findByTestId('stub-worklist');
    let finish!: () => void;
    holdLoad = new Promise(resolve => (finish = resolve));
    await switchTo('session-2');
    holdLoad = null;
    await switchTo('session-1');
    finish();
    await wait(50);
    expect(tabNames()).toEqual(['Worklist']);
  });
});

describe('closing, discarding and size limits', () => {
  it.each([
    ['a stored tab', () => worklist],
    ['a stored draft', () => draft],
    ['a tab without content', () => ({ ...draft, widgetData: null, state: 'unavailable' })],
  ])('names %s that the person closes in the next saves until one succeeds', async (_name, tab) => {
    stored = [tab()];
    renderPane();
    fireEvent.click(await screen.findByRole('button', { name: /^close/i }));
    if ('state' in tab()) fireEvent.click(await screen.findByRole('button', { name: 'Close tab' }));
    await waitFor(() => expect(saves).toHaveLength(1));
    expect(lastSave().closedTabIds).toEqual([tab().id]);
    expect(lastSave().tabs).toEqual([]);

    await openDraft();
    await waitFor(() => expect(saves).toHaveLength(2));
    expect(lastSave().closedTabIds).toBeUndefined();
  });

  const CLOSE_MESSAGE =
    'The content of this tab is not shown. If it has an unsaved draft, the draft may be lost when you close the tab.';
  it.each([
    ['a Compose tab that is unavailable', { ...draft, widgetData: null, state: 'unavailable' }],
    ['a Compose tab that can be tried again', { ...draft, widgetData: null, state: 'try-again' }],
    ['another tab that is unavailable', { ...worklist, widgetData: null, state: 'unavailable' }],
  ])('asks before closing %s, always with the same text', async (_name, tab) => {
    stored = [tab];
    renderPane();
    const close = await screen.findByRole('button', { name: /^close/i });
    fireEvent.click(close);
    const dialog = await screen.findByRole('alertdialog');
    expect(dialog).toHaveTextContent('Close this tab?');
    expect(dialog).toHaveTextContent(CLOSE_MESSAGE);

    fireEvent.click(screen.getByRole('button', { name: 'Keep tab' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    await wait(300);
    expect(screen.getAllByRole('tab')).toHaveLength(1);
    expect(saves).toHaveLength(0);

    fireEvent.click(close);
    fireEvent.click(await screen.findByRole('button', { name: 'Close tab' }));
    await waitFor(() => expect(lastSave().closedTabIds).toEqual([tab.id]));
    expect(screen.queryAllByRole('tab')).toHaveLength(0);
  });

  it('closes a tab that shows its content without asking', async () => {
    stored = [draft];
    renderPane();
    fireEvent.click(await screen.findByRole('button', { name: /^close/i }));
    expect(screen.queryAllByRole('tab')).toHaveLength(0);
    expect(screen.queryByRole('alertdialog')).toBeNull();
  });

  it('names a draft that was saved as a document, and keeps the ids of the document', async () => {
    stored = [draft];
    renderPane();
    fireEvent.click(await screen.findByRole('button', { name: 'save draft' }));
    await waitFor(() => expect(saves).toHaveLength(1));
    expect(lastSave().discardedDraftTabIds).toEqual([draft.id]);
    expect(lastSave().tabs).toEqual([
      expect.objectContaining({ id: draft.id, widgetData: storedDocument.widgetData }),
    ]);
  });

  it('shows the name a draft was saved under, right after the save', async () => {
    stored = [draft];
    renderPane();
    fireEvent.click(await screen.findByRole('button', { name: 'save as Memo' }));
    await waitFor(() => expect(tabNames()).toEqual(['Memo.docx']));
  });

  it.each([
    ['session.tab-draft-too-large', 413, /An unsaved draft is too large/],
    ['session.tabs-too-large', 413, /Together they are too large/],
    ['session.too-many-tabs', 400, /There are too many of them/],
    [
      'session.tab-reference-invalid',
      400,
      /They could not be saved as they are\. Everything is still open here\. Save drafts as documents to keep them\./,
    ],
    ['a refusal without a code', 403, /They could not be saved as they are/],
    ['auth.tid-missing', 401, /Your sign-in has expired\. Refresh the page and sign in again\./],
  ])('shows %s, keeps the draft open, and takes the message back after a save', async (errorCode, status, message) => {
    saveAnswer = httpError(status, { title: 'x', errorCode });
    renderPane();
    await openDraft();
    expect(await screen.findByText(message)).toBeInTheDocument();
    expect(screen.getByTestId('stub-compose')).toHaveTextContent('Synthetic draft');

    saveAnswer = null;
    await open({ widgetType: 'worklist', widgetData: {}, displayName: 'Worklist' });
    await waitFor(() => expect(screen.queryByText(message)).toBeNull());
  });
});

describe('one tab more than there is room for', () => {
  const openViewers = async (from: number, to: number): Promise<void> => {
    for (let n = from; n <= to; n += 1) {
      await open({ widgetType: 'document-viewer', widgetData: { documentId: `d-${n}` }, displayName: `Viewer ${n}` });
    }
  };

  it('takes the place of the oldest tab without unsaved work, which is closed everywhere', async () => {
    mockSession.entityContext = RECORD;
    renderPane();
    await open({ widgetType: 'compose', widgetData: null, displayName: 'Blank' });
    fireEvent.click(await screen.findByRole('button', { name: 'type text' }));
    await openViewers(1, 7);
    await waitFor(() => expect(lastSave().tabs).toHaveLength(8));
    const evictedId = lastSave().tabs[1].id;
    await openViewers(8, 8);
    expect(tabNames()).toEqual(['Blank', ...[2, 3, 4, 5, 6, 7, 8].map(n => `Viewer ${n}`)]);
    await waitFor(() => expect(lastSave().closedTabIds).toEqual([evictedId]));
    await waitFor(() => expect(localStorage.getItem(RECORD_KEY)).not.toContain(evictedId));
    expect(screen.queryByTestId('workspace-notices')).toBeNull();
  });

  it.each([
    ['a Compose tab returned without content', { ...draft, widgetData: null, state: 'try-again' }],
    ['an unsaved draft', draft],
    ['edits of an analysis', { ...worklist, widgetData: { draftSections: [] } }],
    ['text that is only in the browser', worklist],
  ])('does not take the place of %s', async (name, tab) => {
    if (name === 'text that is only in the browser') {
      persistActiveComposeLogicalId('text-1', `session-1:${tab.id}`);
      saveComposeDraft('text-1', HTML);
    }
    stored = [tab];
    renderPane();
    await screen.findByRole('tab');
    await waitFor(() => expect(tabNames()).toHaveLength(1));
    const [oldest] = tabNames();
    await openViewers(1, 8);
    expect(tabNames()).toEqual([oldest, ...[2, 3, 4, 5, 6, 7, 8].map(n => `Viewer ${n}`)]);
  });

  it('is not opened when every tab has unsaved work, and that is said', async () => {
    stored = Array.from({ length: 8 }, (_, n) => ({
      ...draft,
      id: `wstab-${n + 1}-compose`,
      widgetData: { compose: { draft: { html: `<p>Draft ${n}</p>` } } },
    }));
    renderPane();
    await waitFor(() => expect(screen.getAllByRole('tab')).toHaveLength(8));
    const message = 'The new tab was not opened';
    for (const event of [
      { widgetType: 'worklist', widgetData: {}, displayName: 'Worklist', frameId: 'frame-1' },
      { widgetType: 'compose', widgetData: null, displayName: 'Compose', frameId: 'frame-2' },
    ]) {
      await open(event);
      expect(screen.getByText(message)).toBeInTheDocument();
      expect(screen.getAllByRole('tab')).toHaveLength(8);
      fireEvent.click(screen.getByRole('button', { name: 'Dismiss' }));
      expect(screen.queryByText(message)).toBeNull();
    }
    await wait(300);
    expect(saves.flatMap(({ body }) => body.closedTabIds ?? [])).toEqual([]);
    expect(mockFetch.mock.calls.filter(([url]) => url.includes('ack'))).toEqual([]);
  });
});

describe('unsaved drafts in the browser', () => {
  const surfaces: Array<[string, () => void, string]> = [
    ['a record', () => (mockSession.entityContext = RECORD), RECORD_KEY],
    ['the home surface', () => undefined, HOME_KEY],
    ['a page opened for an Analysis', () => (mockAnalysisLaunch = { mode: 'new' }), HOME_KEY],
  ];
  describe.each(surfaces)('on %s', (_surface, begin, key) => {
    it.each([['analysisId'], ['sprkDocumentId']])(
      'are kept there when a save is refused because of the %s of a draft, and nothing is sent until the tabs change',
      async member => {
        begin();
        saveAnswer = httpError(400, { title: 'x', errorCode: 'session.tab-reference-invalid' });
        const { unmount } = renderPane();
        await open({
          widgetType: 'compose',
          widgetData: { compose: { [member]: 'not-an-id', draft: { html: HTML } } },
          displayName: 'Synthetic',
        });
        await waitFor(() => expect(JSON.stringify(saves)).toContain('Synthetic draft'));
        expect(await screen.findByText(/They could not be saved as they are/)).toBeInTheDocument();
        const sentSaves = saves.length;
        await wait(300);
        expect(saves).toHaveLength(sentSaves);
        expect(localStorage.getItem(key)).toContain('Synthetic draft');
        expect(localStorage.getItem(key)).not.toContain('not-an-id');

        // The same conversation, opened again where the copy is read.
        unmount();
        mockAnalysisLaunch = null;
        bus = new PaneEventBus();
        saves = [];
        saveAnswer = null;
        renderPane();
        expect(await screen.findByTestId('stub-compose')).toHaveTextContent('Synthetic draft');
        await waitFor(() => expect(JSON.stringify(saves)).toContain('Synthetic draft'));
        await waitFor(() => expect(localStorage.getItem(key) ?? '').not.toContain('Synthetic draft'));
      }
    );
  });

  it('stay in the copy of a record until the server holds them', async () => {
    mockSession.entityContext = RECORD;
    saveAnswer = httpError(413, { title: 'x', errorCode: 'session.tabs-too-large' });
    renderPane();
    await openDraft();
    await waitFor(() => expect(saves).toHaveLength(1));
    await wait(50);
    expect(localStorage.getItem(RECORD_KEY)).toContain('Synthetic draft');

    saveAnswer = null;
    await open({ widgetType: 'worklist', widgetData: {}, displayName: 'Worklist' });
    await waitFor(() => expect(saves).toHaveLength(2));
    await waitFor(() => expect(localStorage.getItem(RECORD_KEY)).not.toContain('Synthetic draft'));
  });

  it('are opened beside the stored tabs when only the browser holds them, and saved', async () => {
    mockSession.entityContext = RECORD;
    localStorage.setItem(RECORD_KEY, JSON.stringify({ tabs: [draft], activeTabId: null }));
    stored = [worklist];
    renderPane();
    await waitFor(() => expect(saves).toHaveLength(1));
    expect(lastSave().tabs.map(t => t.id).sort()).toEqual([worklist.id, draft.id]);
  });

  it('stay in the copy, unopened, while the server returns their tab without content', async () => {
    mockSession.entityContext = RECORD;
    localStorage.setItem(RECORD_KEY, JSON.stringify({ tabs: [draft], activeTabId: null }));
    stored = [{ ...draft, widgetData: null, state: 'unavailable' }];
    renderPane();
    expect(await screen.findByText('This content is no longer available to you')).toBeInTheDocument();
    await open({ widgetType: 'worklist', widgetData: {}, displayName: 'Worklist' });
    await waitFor(() => expect(saves).toHaveLength(1));
    expect(lastSave().tabs.map(t => t.id)).not.toContain(draft.id);
    expect(lastSave().closedTabIds).toBeUndefined();
    expect(localStorage.getItem(RECORD_KEY)).toContain('Synthetic draft');
    expect(screen.queryByTestId('stub-compose')).toBeNull();
  });

  it('on the home surface are stored under their tab, reopened, and removed once the server holds them', async () => {
    saveAnswer = httpError(503);
    const { unmount } = renderPane();
    await openDraft();
    await waitFor(() => expect(saves).toHaveLength(1));
    expect(localStorage.getItem(HOME_KEY)).toContain('Synthetic draft');
    unmount();

    const draftId = saves[0].body.tabs[0].id;
    saves = [];
    saveAnswer = null;
    renderPane();
    expect(await screen.findByTestId('stub-compose')).toHaveTextContent('Synthetic draft');
    await waitFor(() => expect(saves).toHaveLength(1));
    expect(lastSave().tabs.map(t => t.id)).toEqual([draftId]);
    await waitFor(() => expect(localStorage.getItem(HOME_KEY) ?? '').not.toContain('Synthetic draft'));
  });

  it('on the home surface open only in their own session, also after a switch', async () => {
    saveAnswer = httpError(503);
    const { unmount } = renderPane();
    await openDraft();
    await waitFor(() => expect(localStorage.getItem(HOME_KEY)).toContain('Synthetic draft'));
    unmount();
    saves = [];
    saveAnswer = null;

    mockSession.chatSessionId = 'session-2';
    const { rerender } = renderPane();
    await wait(300);
    expect(screen.queryByTestId('stub-compose')).toBeNull();
    expect(saves).toHaveLength(0);

    mockSession.chatSessionId = 'session-1';
    rerender(pane());
    expect(await screen.findByTestId('stub-compose')).toHaveTextContent('Synthetic draft');
    await waitFor(() => expect(saves.map(s => s.sessionId)).toEqual(['session-1']));
  });

  it('on the home surface keep their session when the person goes to another one', async () => {
    saveAnswer = httpError(503);
    const { rerender } = renderPane();
    await openDraft();
    await waitFor(() => expect(localStorage.getItem(HOME_KEY)).toContain('Synthetic draft'));
    mockSession.chatSessionId = 'session-2';
    rerender(pane());
    await wait(300);
    expect(JSON.parse(localStorage.getItem(HOME_KEY)!).tabs[0].sessionId).toBe('session-1');
  });

  it('are not opened or saved for another person who uses the same browser', async () => {
    saveAnswer = httpError(503);
    const { unmount } = renderPane();
    await openDraft();
    await waitFor(() => expect(localStorage.getItem(HOME_KEY)).toContain('Synthetic draft'));
    unmount();
    saves = [];

    mockPersonId = 'person-2';
    renderPane();
    await wait(300);
    expect(screen.queryByTestId('stub-compose')).toBeNull();
    expect(saves).toHaveLength(0);
    expect(localStorage.getItem(HOME_KEY)).toContain('Synthetic draft');
  });

  /** The editor of the tab writes its text and says so. No tab changes. */
  const autosave = (tabId: string, html: string): void => {
    if (draftsOfTab(tabId).length === 0) persistActiveComposeLogicalId('typed-1', tabId);
    saveComposeDraft('typed-1', html);
    fireEvent.click(screen.getByText('type text'));
  };
  const openBlankPage = async (): Promise<string> => {
    await open({ widgetType: 'compose', widgetData: null, displayName: 'Blank' });
    return (await screen.findByTestId('stub-compose')).getAttribute('data-draft-tab')!;
  };
  /** The page is loaded again: the text the one Compose tab opens with. */
  const reloadPage = async (unmount: () => void, tabId: string): Promise<string | undefined> => {
    unmount();
    bus = new PaneEventBus();
    saves = [];
    renderPane();
    const tabs = await screen.findAllByRole('tab', { name: /compose/i });
    expect(tabs).toHaveLength(1);
    fireEvent.click(tabs[0]);
    const data = JSON.parse((await screen.findByTestId('stub-compose')).querySelector('span')!.textContent!);
    return draftToReopen(tabId, composeSeedKey(data?.compose ?? {}))?.html;
  };

  const faults: Array<[string, () => Error]> = [
    ['are refused', () => httpError(400, { title: 'x', errorCode: 'session.tab-reference-invalid' })],
    ['find the store down', () => httpError(503)],
    ['do not reach the server', () => new TypeError('Failed to fetch')],
  ];
  const blankPageSurfaces: Array<[string, object | null, string]> = [
    ['the home surface', null, HOME_KEY],
    ['a record', RECORD, RECORD_KEY],
  ];
  describe.each(blankPageSurfaces)('typed on a blank page that stays in front, on %s', (_name, entityContext, key) => {
    const copy = (): string => localStorage.getItem(key) ?? '';
    const isSaved = (tabId: string): boolean => saves.some(save => save.body.tabs.some(tab => tab.id === tabId));
    beforeEach(() => {
      mockSession.entityContext = entityContext;
    });

    it.each(faults)('is there again after a reload while the saves %s, as it was typed last', async (_name, fault) => {
      stored = [worklist];
      saveAnswer = fault();
      const { unmount } = renderPane();
      await screen.findByTestId('stub-worklist');
      const tabId = await openBlankPage();
      await waitFor(() => expect(isSaved(tabId)).toBe(true));
      await wait(50);
      autosave(tabId, '<p>Typed</p>');
      autosave(tabId, '<p>Typed, and more</p>');
      expect(await reloadPage(unmount, tabId)).toBe('<p>Typed, and more</p>');
      autosave(tabId, '<p>Typed, and more, and the end</p>');
      cleanup();
      expect(await reloadPage(() => undefined, tabId)).toBe('<p>Typed, and more, and the end</p>');
    });

    it('stays in the copy, as it was typed last, when the server has the tab without the text', async () => {
      saveAnswer = httpError(503);
      const { unmount } = renderPane();
      const tabId = await openBlankPage();
      await waitFor(() => expect(isSaved(tabId)).toBe(true));
      autosave(tabId, '<p>Typed</p>');
      expect(copy()).toContain('<p>Typed</p>');

      saveAnswer = null;
      await open({ widgetType: 'document-viewer', widgetData: { documentId: 'd-1' }, displayName: 'Viewer' });
      await wait(300);
      expect(copy()).toContain('<p>Typed</p>');
      fireEvent.click(screen.getByRole('tab', { name: /blank/i }));
      autosave(tabId, '<p>Typed, and more</p>');
      expect(copy()).toContain('<p>Typed, and more</p>');

      stored = [{ id: tabId, widgetType: 'compose', widgetData: null, displayName: 'Compose' }];
      expect(await reloadPage(unmount, tabId)).toBe('<p>Typed, and more</p>');
    });

    it('opens in one tab when the server has the tab and the copy still names it', async () => {
      saveAnswer = httpError(503);
      const { unmount } = renderPane();
      const tabId = await openBlankPage();
      autosave(tabId, '<p>Typed</p>');
      expect(copy()).toContain('<p>Typed</p>');
      stored = [{ id: tabId, widgetType: 'compose', widgetData: null, displayName: 'Compose' }];
      expect(await reloadPage(unmount, tabId)).toBe('<p>Typed</p>');
    });

    it('does not come back when the person closed the tab', async () => {
      saveAnswer = httpError(503);
      const { unmount } = renderPane();
      const tabId = await openBlankPage();
      autosave(tabId, '<p>Typed</p>');
      expect(copy()).toContain('<p>Typed</p>');
      fireEvent.click(await screen.findByRole('button', { name: /^close blank/i }));
      await wait(300);
      expect(copy()).not.toContain('<p>Typed</p>');
      unmount();
      renderPane();
      await wait(300);
      expect(screen.queryByTestId('stub-compose')).toBeNull();
    });

    it.each([
      ['has the tab', null],
      ['does not have the tab', httpError(503)],
    ])('does not come back when it was saved as a document, and the server %s', async (_name, fault) => {
      saveAnswer = fault;
      renderPane();
      const tabId = await openBlankPage();
      autosave(tabId, '<p>Typed</p>');
      expect(copy()).toContain('<p>Typed</p>');
      fireEvent.click(screen.getByText('save draft'));
      await waitFor(() => expect(copy()).toContain(DOCUMENT_ID));
      expect(copy()).not.toContain('<p>Typed</p>');
    });

    it('is not there for another person who uses the same browser', async () => {
      saveAnswer = httpError(503);
      const { unmount } = renderPane();
      const tabId = await openBlankPage();
      autosave(tabId, '<p>Typed</p>');
      expect(copy()).toContain('<p>Typed</p>');
      unmount();
      mockPersonId = 'person-2';
      saves = [];
      renderPane();
      await wait(300);
      expect(screen.queryByTestId('stub-compose')).toBeNull();
      expect(JSON.stringify(saves)).not.toContain('Typed');
    });

    it('is kept before there is a session, and stays in the copy when a session has the tab', async () => {
      mockSession.chatSessionId = null;
      const { rerender, unmount } = renderPane();
      const tabId = await openBlankPage();
      autosave(tabId, '<p>Typed</p>');
      expect(copy()).toContain('<p>Typed</p>');
      mockSession.chatSessionId = 'session-1';
      rerender(pane());
      await waitFor(() => expect(isSaved(tabId)).toBe(true));
      await wait(300);
      expect(copy()).toContain('<p>Typed</p>');
      expect(screen.getAllByRole('tab')).toHaveLength(1);
      unmount();
    });

    it('comes back in each of two tabs that held the same text for a while', async () => {
      stored = [worklist];
      saveAnswer = httpError(503);
      const { unmount } = renderPane();
      await screen.findByTestId('stub-worklist');
      const editor = (tabId: string): HTMLElement =>
        screen.getAllByTestId('stub-compose').find(stub => stub.dataset.draftTab === tabId)!;
      const typeInto = (tabId: string, html: string): void => {
        if (draftsOfTab(tabId).length === 0) persistActiveComposeLogicalId(`typed-${tabId}`, tabId);
        saveComposeDraft(`typed-${tabId}`, html);
        fireEvent.click(within(editor(tabId)).getByText('type text'));
      };
      for (const name of ['First', 'Second']) {
        await open({ widgetType: 'compose', widgetData: { compose: {} }, displayName: name });
        await wait(50);
      }
      const ids = screen.getAllByTestId('stub-compose').map(stub => stub.dataset.draftTab!);
      expect(ids).toHaveLength(2);
      ids.forEach(id => typeInto(id, '<p></p>'));
      ids.forEach((id, index) => typeInto(id, `<p>Page ${index}</p>`));
      unmount();
      bus = new PaneEventBus();
      renderPane();
      await waitFor(() => expect(screen.getAllByRole('tab', { name: /compose/i })).toHaveLength(2));
      expect(ids.map(id => draftsOfTab(id)[0].html)).toEqual(['<p>Page 0</p>', '<p>Page 1</p>']);
      expect(copy()).toContain('<p>Page 0</p>');
      expect(copy()).toContain('<p>Page 1</p>');
    });

    it('comes back after a reload without a session', async () => {
      mockSession.chatSessionId = null;
      const { unmount } = renderPane();
      const tabId = await openBlankPage();
      autosave(tabId, '<p>Typed</p>');
      expect(await reloadPage(unmount, tabId)).toBe('<p>Typed</p>');
    });
  });

  describe('typed in a blank tab of the home surface', () => {
    const refused = (): Error => httpError(413, { title: 'x', errorCode: 'session.tabs-too-large' });
    const change = (n: number): Promise<void> =>
      open({ widgetType: 'document-viewer', widgetData: { documentId: `d-${n}` }, displayName: `Viewer ${n}` });
    const typeIn = (tabId: string, html: string): void => {
      if (draftsOfTab(tabId).length === 0) persistActiveComposeLogicalId('typed-1', tabId);
      saveComposeDraft('typed-1', html);
    };
    const openBlank = async (): Promise<string> => {
      await open({ widgetType: 'compose', widgetData: null, displayName: 'Blank' });
      await waitFor(() => expect(saves).toHaveLength(1));
      return lastSave().tabs[0].id;
    };

    it('is there again after a reload when the saves were refused, as it was typed last', async () => {
      saveAnswer = refused();
      const { unmount } = renderPane();
      const tabId = await openBlank();
      typeIn(tabId, '<p>Typed</p>');
      await change(1);
      await waitFor(() => expect(localStorage.getItem(HOME_KEY)).toContain('<p>Typed</p>'));
      typeIn(tabId, '<p>Typed, and more</p>');
      await change(2);
      await waitFor(() => expect(localStorage.getItem(HOME_KEY)).toContain('<p>Typed, and more</p>'));
      typeIn(tabId, '<p>Typed, and more, and the end</p>');

      saveAnswer = null;
      expect(await reloadPage(unmount, tabId)).toBe('<p>Typed, and more, and the end</p>');
    });

    it('opens in one tab when the server has the blank tab', async () => {
      const { unmount } = renderPane();
      const tabId = await openBlank();
      typeIn(tabId, '<p>Typed</p>');
      saveAnswer = refused();
      await change(1);
      await waitFor(() => expect(localStorage.getItem(HOME_KEY)).toContain('<p>Typed</p>'));

      stored = [{ id: tabId, widgetType: 'compose', widgetData: null, displayName: 'Compose' }];
      saveAnswer = null;
      expect(await reloadPage(unmount, tabId)).toBe('<p>Typed</p>');
    });

    it('stays in the store of the home surface when the server has the tab without the text', async () => {
      saveAnswer = refused();
      renderPane();
      const tabId = await openBlank();
      typeIn(tabId, '<p>Typed</p>');
      await change(1);
      await waitFor(() => expect(saves).toHaveLength(2));
      await waitFor(() => expect(localStorage.getItem(HOME_KEY)).toContain('<p>Typed</p>'));
      saveAnswer = null;
      await change(2);
      await waitFor(() => expect(saves).toHaveLength(3));
      await wait(300);
      expect(localStorage.getItem(HOME_KEY)).toContain('<p>Typed</p>');
      expect(draftsOfTab(tabId)).toHaveLength(1);
    });
  });

  it('on the home surface leave the store when the person closes the tab', async () => {
    saveAnswer = httpError(503);
    renderPane();
    await openDraft();
    await waitFor(() => expect(localStorage.getItem(HOME_KEY)).toContain('Synthetic draft'));
    fireEvent.click(await screen.findByRole('button', { name: /^close/i }));
    expect(localStorage.getItem(HOME_KEY)).toBeNull();
  });
});

describe('the unsaved drafts of a conversation that was deleted', () => {
  const TITLE = 'The conversation was deleted';
  const KEPT = /The text of your unsaved drafts is kept in this browser\. Save a draft as a document to keep it for good\./;
  const NOT_KEPT = /could not be kept in this browser\. Save the drafts that are open here as documents\./;
  const gone = (errorCode = 'session.not-found-or-not-owned'): Error => httpError(404, { title: 'x', errorCode });
  const change = (n = 1): Promise<void> =>
    open({ widgetType: 'document-viewer', widgetData: { documentId: `d-${n}` }, displayName: `Viewer ${n}` });
  /** The server has the draft, so the browser's own copy does not hold its text. */
  const saveDraft = async (key: string): Promise<void> => {
    await openDraft();
    await waitFor(() => expect(saves).toHaveLength(1));
    await wait(50);
    expect(localStorage.getItem(key) ?? '').not.toContain('Synthetic draft');
  };
  /** The page is loaded again, in `sessionId`, for which the server answers with `answered`. */
  const reload = async (
    unmount: () => void,
    sessionId: string | null = 'session-1',
    answered: Tab[] | Error = gone()
  ): Promise<void> => {
    unmount();
    bus = new PaneEventBus();
    saves = [];
    stored = answered;
    mockSession.chatSessionId = sessionId;
    renderPane();
    await wait(300);
  };

  const surfaces: Array<[string, object | null, string]> = [
    ['the home surface', null, HOME_KEY],
    ['a record', RECORD, RECORD_KEY],
  ];

  describe.each(surfaces)('on %s', (_surface, entityContext, key) => {
    beforeEach(() => {
      mockSession.entityContext = entityContext;
    });

    it.each(['session.deleted', 'session.not-found-or-not-owned'])(
      'are kept in the browser when a save answers %s, which is said once, and nothing more is sent',
      async (errorCode) => {
        const { unmount } = renderPane();
        await saveDraft(key);
        saveAnswer = gone(errorCode);
        await change();
        expect(await screen.findByText(TITLE)).toBeInTheDocument();
        expect(screen.getByText(KEPT)).toBeInTheDocument();
        expect(localStorage.getItem(key)).toContain('Synthetic draft');
        expect(localStorage.getItem(key)).not.toContain('session-1');

        fireEvent.click(screen.getByRole('button', { name: 'Dismiss' }));
        await change(2);
        await wait(300);
        expect(saves).toHaveLength(2);
        expect(screen.queryByText(TITLE)).toBeNull();
        expect(localStorage.getItem(key)).toContain('Synthetic draft');
        expect(localStorage.getItem(key)).not.toContain('session-1');

        saveAnswer = null;
        // The other chat is there, and has no tabs yet.
        await reload(unmount, 'session-2', []);
        await waitFor(() => expect(JSON.stringify(saves)).toContain('Synthetic draft'));
        expect(lastSave().tabs.filter((t) => t.widgetType === 'compose')).toHaveLength(1);
      }
    );

    it.each([
      ['the same page', 'session-1'],
      ['a page without a conversation', null],
    ])('come back after a reload of %s', async (_name, sessionId) => {
      const { unmount } = renderPane();
      await saveDraft(key);
      saveAnswer = gone();
      await change();
      await screen.findByText(TITLE);
      await reload(unmount, sessionId);
      fireEvent.click(screen.getByRole('tab', { name: /compose/i }));
      expect(await screen.findByTestId('stub-compose')).toHaveTextContent('Synthetic draft');
      expect(screen.getAllByRole('tab', { name: /compose/i })).toHaveLength(1);
    });

    it('come back when the conversation is deleted in any window and no tab has changed since the save', async () => {
      const restore = installBroadcastChannel();
      try {
        const { unmount } = renderPane();
        await saveDraft(key);
        saveAnswer = gone();
        act(() => announceDeletedChat('session-9'));
        await wait(300);
        expect(saves).toHaveLength(1);
        act(() => announceDeletedChat('session-1'));
        expect(await screen.findByText(TITLE)).toBeInTheDocument();
        await reload(unmount);
        expect(await screen.findByTestId('stub-compose')).toHaveTextContent('Synthetic draft');
      } finally {
        restore();
      }
    });

    it('are not there for another person who uses the same browser', async () => {
      const { unmount } = renderPane();
      await saveDraft(key);
      saveAnswer = gone();
      await change();
      await screen.findByText(TITLE);
      mockPersonId = 'person-2';
      await reload(unmount);
      expect(screen.queryByTestId('stub-compose')).toBeNull();
      expect(screen.queryByText(TITLE)).toBeNull();
      expect(JSON.stringify(saves)).not.toContain('Synthetic draft');
    });

    it('with text typed in a tab without a document come back with that text, in one tab', async () => {
      const { unmount, rerender } = renderPane();
      await open({ widgetType: 'compose', widgetData: null, displayName: 'Blank' });
      await waitFor(() => expect(saves).toHaveLength(1));
      const tabId = lastSave().tabs[0].id;
      persistActiveComposeLogicalId('typed-1', tabId);
      saveComposeDraft('typed-1', '<p>Typed text</p>');
      saveAnswer = gone();
      await change();
      expect(await screen.findByText(KEPT)).toBeInTheDocument();
      saveComposeDraft('typed-1', '<p>Typed text, and more</p>');

      // The conversation pane starts another conversation: the tab is still the same one.
      stored = [];
      saveAnswer = null;
      mockSession.chatSessionId = null;
      rerender(pane());
      await wait(100);
      mockSession.chatSessionId = 'session-2';
      rerender(pane());
      await wait(300);
      expect(screen.getAllByRole('tab', { name: /blank|compose/i })).toHaveLength(1);

      // That conversation has the tab now, and returns it.
      stored = lastSave().tabs as Tab[];
      unmount();
      bus = new PaneEventBus();
      renderPane();
      await wait(300);
      fireEvent.click(screen.getByRole('tab', { name: /blank/i }));
      await screen.findByTestId('stub-compose');
      expect(draftsOfTab(tabId).map((d) => d.html)).toEqual(['<p>Typed text, and more</p>']);
      const data = JSON.parse(screen.getByTestId('stub-compose').querySelector('span')!.textContent!);
      expect(draftToReopen(tabId, composeSeedKey(data?.compose ?? {}))?.html).toBe('<p>Typed text, and more</p>');
    });

    it('leave the browser when the person closes the tab', async () => {
      const { unmount } = renderPane();
      await saveDraft(key);
      saveAnswer = gone();
      await change();
      await screen.findByText(TITLE);
      fireEvent.click(screen.getByRole('tab', { name: /syntheti/i }));
      fireEvent.click(await screen.findByRole('button', { name: /^close syntheti/i }));
      await wait(300);
      expect(localStorage.getItem(key) ?? '').not.toContain('Synthetic draft');
      unmount();
    });
  });

  it('are said to be not kept when the browser cannot take them', async () => {
    renderPane();
    await saveDraft(HOME_KEY);
    saveAnswer = gone();
    const full = jest.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('full');
    });
    try {
      await change();
      expect(await screen.findByText(NOT_KEPT)).toBeInTheDocument();
      expect(screen.getByRole('tab', { name: /syntheti/i })).toBeInTheDocument();
    } finally {
      full.mockRestore();
    }
  });

  it('are not mentioned when there are none', async () => {
    saveAnswer = gone();
    renderPane();
    await change();
    await waitFor(() => expect(saves).toHaveLength(1));
    await wait(50);
    expect(screen.queryByTestId('workspace-notices')).toBeNull();
  });
});

describe('an upload that was saved as a document', () => {
  const upload = { sessionId: DOCUMENT_ID, sessionFileId: LAYOUT_ID };
  const openUpload = (): Promise<void> => open({ widgetType: 'compose', widgetData: { compose: { upload } }, displayName: 'Letter' });

  it('is stored as that document, on the server and in the browser, and is shown when the upload is opened again', async () => {
    renderPane();
    await openUpload();
    fireEvent.click(await screen.findByRole('button', { name: 'save draft' }));
    await waitFor(() => expect(lastSave().tabs[0].widgetData).toEqual(storedDocument.widgetData));
    const entries = JSON.parse(localStorage.getItem(HOME_KEY)!).tabs;
    expect(entries.map((t: { instanceKey: string }) => t.instanceKey)).toEqual([`stored:${DRIVE_ITEM}`]);

    await openUpload();
    await wait(300);
    expect(screen.getAllByRole('tab')).toHaveLength(1);
    expect(lastSave().tabs[0].widgetData).toEqual(storedDocument.widgetData);
  });
});

describe('what a returned tab shows', () => {
  it('shows no name or content for a tab that is no longer available', async () => {
    stored = [{ ...storedDocument, widgetData: null, state: 'unavailable' }];
    renderPane();
    expect(await screen.findByText('This content is no longer available to you')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Try again' })).toBeNull();
    expect(tabNames()).toEqual(['Compose']);
    expect(screen.queryByTestId('stub-compose')).toBeNull();
  });

  it('loads a tab again on "Try again"', async () => {
    stored = [{ ...storedDocument, widgetData: null, state: 'try-again' }];
    renderPane();
    const button = await screen.findByRole('button', { name: 'Try again' });
    stored = [storedDocument];
    fireEvent.click(button);
    expect(await screen.findByTestId('stub-compose')).toHaveTextContent(DRIVE_ITEM);
  });

  it('leaves the tabs of another session as they are when the answer comes after the person went there', async () => {
    stored = [{ ...storedDocument, widgetData: null, state: 'try-again' }];
    const { rerender } = renderPane();
    const button = await screen.findByRole('button', { name: 'Try again' });
    let finish = (): void => undefined;
    holdLoad = new Promise(resolve => (finish = resolve));
    fireEvent.click(button);
    holdLoad = null;

    stored = [{ ...storedDocument, widgetData: null, state: 'unavailable' }];
    mockSession.chatSessionId = 'session-2';
    rerender(pane());
    expect(await screen.findByText('This content is no longer available to you')).toBeInTheDocument();
    stored = [storedDocument];
    finish();
    await wait(300);
    expect(screen.getByText('This content is no longer available to you')).toBeInTheDocument();
    expect(screen.queryByTestId('stub-compose')).toBeNull();
  });

  it('runs a restored search again and shows its results', async () => {
    stored = [
      { id: 'wstab-1-SearchResults', widgetType: 'SearchResults', widgetData: { query: 'lease' }, displayName: 'Search Results' },
    ];
    renderPane();
    expect(await screen.findByText('Synthetic lease')).toBeInTheDocument();
    expect(screen.getByText('a term')).toBeInTheDocument();
    expect(searches).toEqual([{ query: 'lease', scope: 'all', options: { limit: 10 } }]);
  });

  it('offers the restored search again when it could not be run', async () => {
    searchFault = httpError(503);
    stored = [
      { id: 'wstab-1-SearchResults', widgetType: 'SearchResults', widgetData: { query: 'lease' }, displayName: 'Search Results' },
    ];
    renderPane();
    const button = await screen.findByRole('button', { name: 'Try again' });
    searchFault = null;
    fireEvent.click(button);
    expect(await screen.findByText('Synthetic lease')).toBeInTheDocument();
  });

  it('says that a generated result is not kept', async () => {
    stored = [{ id: 'wstab-1-StatusSummary', widgetType: 'StatusSummary', widgetData: null, displayName: 'Status Summary' }];
    renderPane();
    expect(await screen.findByText('This result is not kept')).toBeInTheDocument();
    expect(screen.queryByTestId('stub-StatusSummary')).toBeNull();
  });

  it('titles a tab with the name its widget reports, and a layout tab with the name of the layout', async () => {
    stored = [
      storedDocument,
      { id: 'wstab-5-workspace', widgetType: 'workspace', widgetData: { layoutId: LAYOUT_ID }, displayName: 'Workspace' },
    ];
    renderPane();
    await waitFor(() => expect(tabNames()).toEqual(['Compose', 'Daily Briefing']));
    fireEvent.click(screen.getByRole('button', { name: 'report title' }));
    await waitFor(() => expect(tabNames()[0]).toMatch(/^Syntheti/));
  });
});

describe('waiting for a review', () => {
  const waitingReview = (): void =>
    localStorage.setItem(
      HOME_KEY,
      JSON.stringify({
        version: 1,
        tabs: [
          {
            instanceKey: `doc:${DOCUMENT_ID}`,
            widgetType: 'compose',
            widgetData: storedDocument.widgetData,
            displayName: 'Compose',
            savedAt: Date.now(),
            sessionId: 'session-1',
            run: { inFlight: true, dispatchedAt: Date.now() },
          },
        ],
      })
    );
  const output = (state: string): object => ({ key: 'b@t1', bindingId: 'b', turn: 1, disposition: 'compose', payload: null, state });

  it('ends when the outputs are not available to the person', async () => {
    waitingReview();
    outputs = [output('unavailable')];
    renderPane();
    await screen.findByTestId('stub-compose');
    await wait(100);
    expect(JSON.parse(localStorage.getItem(HOME_KEY)!).tabs[0].run.inFlight).toBe(false);
  });

  it('goes on while the outputs cannot be loaded', async () => {
    waitingReview();
    outputs = [output('try-again')];
    renderPane();
    await screen.findByTestId('stub-compose');
    await wait(100);
    expect(screen.getByRole('status', { name: /review running/i })).toBeInTheDocument();
  });
});

describe('A document viewer tab', () => {
  const viewer = (id: string, widgetData: object | null) => ({ id, widgetType: 'document-viewer', widgetData, displayName: 'Document Viewer' });
  const OTHER_ID = '99999999-9999-4999-8999-999999999999';

  it('is the same tab when it shows the same document, whatever its id', () => {
    expect(isSameTab(viewer('a', { documentId: DOCUMENT_ID }), viewer('b', { documentId: DOCUMENT_ID }))).toBe(true);
    expect(isSameTab(viewer('a', { documentId: DOCUMENT_ID }), viewer('a', { documentId: OTHER_ID }))).toBe(false);
    expect(isSameTab(viewer('a', null), viewer('b', null))).toBe(false);
  });

  it('is not opened again beside the open tab of that document', async () => {
    stored = [viewer('stored-viewer', { documentId: DOCUMENT_ID })];
    renderPane();
    await open({ widgetType: 'document-viewer', widgetData: { documentId: DOCUMENT_ID, filename: 'Synthetic.pdf' }, displayName: 'Synthetic.pdf' });
    await wait(300);
    expect(screen.getAllByTestId('stub-document-viewer')).toHaveLength(1);
    expect(screen.getAllByRole('tab')).toHaveLength(1);
  });
});
