/**
 * WorkspacePane — the tabs of a reopened chat session: when they are loaded and saved, what a tab without content shows, and
 * that the text of an unsaved draft is never lost.
 *
 * The fetch mock is a small tab store: GET answers with `stored`, PATCH replaces nothing and is recorded in `saves`.
 */

import '@testing-library/jest-dom';
import * as React from 'react';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { PaneEventBus, PaneEventBusProvider } from '@spaarke/ai-widgets';
import { ComposeUnsavedWorkContext } from '@spaarke/compose-components/context/composeDraftTab';
import { saveComposeDraft } from '@spaarke/compose-components/widgets/composeDraftStore';
import { persistActiveComposeLogicalId } from '@spaarke/compose-components/widgets/composeIdentity';
import { httpError } from '../../../__tests__/helpers/httpError';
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
      return (
        <div data-testid={`stub-${widgetType}`}>
          <button onClick={() => reportUnsavedWork?.(true)}>type text</button>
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
    await waitFor(() => expect(saves).toHaveLength(1));
    expect(lastSave().closedTabIds).toEqual([tab().id]);
    expect(lastSave().tabs).toEqual([]);

    await openDraft();
    await waitFor(() => expect(saves).toHaveLength(2));
    expect(lastSave().closedTabIds).toBeUndefined();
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

  it.each([
    ['session.tab-draft-too-large', 413, /An unsaved draft is too large/],
    ['session.tabs-too-large', 413, /Together they are too large/],
    ['session.too-many-tabs', 400, /There are too many of them/],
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

  it('on the home surface leave the store when the person closes the tab', async () => {
    saveAnswer = httpError(503);
    renderPane();
    await openDraft();
    await waitFor(() => expect(localStorage.getItem(HOME_KEY)).toContain('Synthetic draft'));
    fireEvent.click(await screen.findByRole('button', { name: /^close/i }));
    expect(localStorage.getItem(HOME_KEY)).toBeNull();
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
