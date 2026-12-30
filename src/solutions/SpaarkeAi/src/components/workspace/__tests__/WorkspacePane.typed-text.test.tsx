/**
 * WorkspacePane with the real Compose workspace and draft store: when text the person typed in a tab comes back, and where. Text in a
 * tab with a drafted answer of a chat is shown only after the server has returned that answer.
 *
 * Only the text editor itself is a stand-in: a text box that holds the HTML. The fetch mock is a small server with chats, their tabs
 * and their drafted answers. A save that leaves a tab out takes it off that server, unless it has unsaved text of the tab.
 */

import '@testing-library/jest-dom';
import * as React from 'react';
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { PaneEventBus, PaneEventBusProvider } from '@spaarke/ai-widgets';
import { MAX_RETAINED_DRAFTS, clearComposeDraft, saveComposeDraft } from '@spaarke/compose-components/widgets/composeDraftStore';
import { composeSeedKey, draftsOfTab, persistActiveComposeLogicalId } from '@spaarke/compose-components/widgets/composeIdentity';
import { installBroadcastChannel } from '../../../__tests__/helpers/broadcastChannel';
import { httpError } from '../../../__tests__/helpers/httpError';
import { installWebLocks } from '../../../__tests__/helpers/webLocks';
import { announceDeletedChat } from '../../../services/deletedChats';
import { unsavedDraftHtmlOf } from '../sessionTabContentRules';
import type { TabSaveBody } from '../sessionTabSaver';

// Each test loads the page up to four times.
jest.setTimeout(30_000);
configure({ asyncUtilTimeout: 5_000 });

const CHAT = '11111111-1111-4111-8111-111111111111';
const OTHER_CHAT = '22222222-2222-4222-8222-222222222222';
const THIRD_CHAT = '33333333-3333-4333-8333-333333333333';
const FILE = '44444444-4444-4444-8444-444444444444';
const ITEM = '01ABCDEFGHIJKLMNOPQRSTUVWX';
const RECORD = { entityType: 'sprk_matter', entityId: '55555555-5555-4555-8555-555555555555' };
const OTHER_RECORD = { entityType: 'sprk_matter', entityId: '66666666-6666-4666-8666-666666666666' };
const ANSWER = '<p>Synthetic answer</p>';
const EDITS = '<p>Synthetic answer with edits</p>';
const UNAVAILABLE = 'This content is no longer available to you';
const TRY_AGAIN = 'Try again';
/** The message for a drafted answer whose chat is deleted. */
const NO_LONGER_THERE = /The drafted document is no longer available/;

interface Row {
  key: string;
  bindingId: string;
  turn: number;
  disposition: string;
  payload: { body_html: string; title: string } | null;
  state?: string;
}

let tabsOf: Map<string, TabSaveBody['tabs']>;
let deleted: Set<string>;
/** How the server answers for a deleted chat, and until when it takes. */
let goneCode: string | undefined;
let holdGone: Promise<void> | null;
let rowState: 'unavailable' | 'try-again' | null;
let rowFault: Error | null;
let holdRows: Promise<void> | null;
let saveFault: Error | null;
let holdSave: Promise<void> | null;

const answer = (body: unknown): Response => ({ ok: true, status: 200, json: async () => body }) as unknown as Response;
const rowsOf = (): Row[] =>
  [1, 2].map(turn => ({
    key: `loop@t${turn}`,
    bindingId: 'loop',
    turn,
    disposition: 'compose',
    ...(rowState
      ? { payload: null, state: rowState }
      : { payload: { body_html: turn === 1 ? ANSWER : '<p>Second answer</p>', title: 'Synthetic title' } }),
  }));

const mockFetch = jest.fn(async (url: string, init?: RequestInit): Promise<Response> => {
  const [, chat, route] = /\/sessions\/([^/]+)\/([^/?]+)/.exec(url) ?? [];
  if (chat && deleted.has(chat)) {
    if (holdGone) await holdGone;
    throw httpError(404, { title: 'x', errorCode: goneCode });
  }
  if (route === 'tabs' && init?.method === 'PATCH') {
    if (holdSave) await holdSave;
    if (saveFault) throw saveFault;
    // The server's merge: a stored tab that is left out stays when it holds a draft, or the window does not know it.
    const { tabs, closedTabIds = [], discardedDraftTabIds = [], knownTabIds } = JSON.parse(String(init.body)) as TabSaveBody;
    const left = [...tabs.map(tab => tab.id), ...closedTabIds, ...discardedDraftTabIds];
    const kept = (tabsOf.get(chat) ?? []).filter(
      tab =>
        !left.includes(tab.id) &&
        (unsavedDraftHtmlOf(tab.widgetType, tab.widgetData) !== null || knownTabIds?.includes(tab.id) === false)
    );
    tabsOf.set(chat, [...tabs, ...kept]);
    return answer({});
  }
  if (route === 'tabs') return answer({ tabs: tabsOf.get(chat) ?? [], activeTabId: tabsOf.get(chat)?.[0]?.id ?? null });
  if (route === 'compose-outputs') {
    if (holdRows) await holdRows;
    if (rowFault) throw rowFault;
    return answer(rowsOf());
  }
  if (url.includes(`/compose/documents/${ITEM}`)) return answer({ content: '', fileName: 'Synthetic.docx', size: 0 });
  if (url.endsWith('/compose/upload')) return answer({ content: '', fileName: 'Synthetic.docx' });
  throw httpError(404);
});

/** The real editor gives ids to the paragraphs of a text after it has loaded it, and is dirty from then on. */
const mockIsDirtyAfterLoad = { current: false };
const mockSession: Record<string, unknown> = {};
/** The session of the window a component is in. */
const mockSessionOfWindow = React.createContext(mockSession);

jest.mock('@spaarke/auth', () => ({
  ...jest.requireActual('@spaarke/auth'),
  authenticatedFetch: (url: string, init?: RequestInit) => mockFetch(url, init),
  resolveTenantIdSync: () => 'tenant-1',
}));

jest.mock('@spaarke/ai-widgets', () => {
  const actual = jest.requireActual('@spaarke/ai-widgets');
  const resolve = async (widgetType: string): Promise<unknown> => {
    if (widgetType === 'compose') return jest.requireActual('../ComposeDirectWidget').ComposeDirectWidget;
    return () => <div data-testid={`stub-${widgetType}`} />;
  };
  return {
    ...actual,
    useAiSession: () => jest.requireActual<typeof React>('react').useContext(mockSessionOfWindow),
    resolveWorkspaceWidget: jest.fn(resolve),
    resolveRestorableWorkspaceWidget: jest.fn(resolve),
    getWorkspaceWidgetMetadata: jest.fn((widgetType: string) => ({ displayName: widgetType, allowMultiple: true })),
  };
});

jest.mock('@spaarke/compose-components/widgets/ComposeEditor', () => ({
  ComposeEditor: React.forwardRef(function TextBox(
    props: { initialHtml?: string | null; onDirtyChange?: (isDirty: boolean) => void },
    ref: React.Ref<unknown>
  ) {
    const [html, setHtml] = React.useState(props.initialHtml ?? '');
    const [loadedHtml] = React.useState(html);
    const htmlRef = React.useRef(html);
    const isDirtyRef = React.useRef(mockIsDirtyAfterLoad.current && !!props.initialHtml);
    React.useImperativeHandle(ref, () => ({
      isDirty: () => isDirtyRef.current,
      getDraftHtml: () => htmlRef.current,
      getLoadedHtml: () => loadedHtml,
      serializeOperationLog: () => ({ orderedOps: [], baseVersion: null }),
      commitSaved: jest.fn(),
      getBaselineParaIdMap: () => [],
      getAnchoredComments: () => [],
      getRedlineAnnotations: () => [],
      hasPendingRedlines: () => false,
      buildContentModel: () => ({ blocks: [], comments: [] }),
      getCounts: () => ({ characters: 0, words: 0 }),
      materializeComposeDraft: () => undefined,
    }));
    return (
      <textarea
        aria-label="editor"
        value={html}
        onChange={event => {
          setHtml(event.target.value);
          htmlRef.current = event.target.value;
          isDirtyRef.current = true;
          props.onDirtyChange?.(true);
        }}
      />
    );
  }),
}));
jest.mock('@spaarke/compose-components/widgets/hooks', () => ({
  useComposeBroadcastChannel: () => ({ postFocusMe: jest.fn(), postForceClosed: jest.fn() }),
  useComposeCheckoutLifecycle: () => ({ forceCloseAndAcquire: jest.fn(), discardAndCancel: jest.fn() }),
  useComposeHeartbeatGate: () => undefined,
}));

jest.mock('../../shell/ThreePaneShell', () => ({
  useAnalysisLaunch: () => null,
  usePaneCollapseContext: () => null,
  useComposeLaunch: () => null,
}));
/** The person's default workspace, which a page opens by itself. */
const mockLayout: { current: { id: string; name: string } | null } = { current: null };
const mockLayouts: object[] = [];
jest.mock('../../../hooks/useWorkspaceLayouts', () => ({
  useWorkspaceLayouts: () => ({
    layouts: mockLayouts,
    activeLayout: mockLayout.current,
    isLoading: false,
    refetch: jest.fn(),
    setActiveLayoutById: jest.fn(),
  }),
}));
jest.mock('../../../services/pinnedWorkspaces', () => ({
  getPinnedWorkspaces: jest.fn(() => []),
  prunePinnedToKnown: jest.fn(() => []),
}));
jest.mock('@spaarke/ui-components/utils/xrmContext', () => ({
  ...jest.requireActual('@spaarke/ui-components/utils/xrmContext'),
  getCurrentUserId: () => 'person-1',
}));
jest.mock('@spaarke/ui-components', () => ({
  ...jest.requireActual('@spaarke/ui-components'),
  PaneHeader: () => <div data-testid="pane-header" />,
  createXrmDataService: jest.fn(() => ({})),
  createXrmNavigationService: jest.fn(() => ({})),
}));

// eslint-disable-next-line import/first
import { WorkspacePane } from '../WorkspacePane';

interface Window {
  open: (event: object) => Promise<void>;
  unmount: () => void;
  /** The conversation pane goes to another chat, or with null to a new one that has no session yet. */
  goTo: (chat: string | null) => Promise<void>;
  view: ReturnType<typeof within>;
}

const wait = (ms: number): Promise<void> => act(async () => void (await new Promise(r => setTimeout(r, ms))));

async function openWindow(session = mockSession): Promise<Window> {
  const bus = new PaneEventBus();
  const pane = (): React.JSX.Element => (
    <FluentProvider theme={webLightTheme}>
      <PaneEventBusProvider bus={bus}>
        <mockSessionOfWindow.Provider value={{ ...session }}>
          <WorkspacePane />
        </mockSessionOfWindow.Provider>
      </PaneEventBusProvider>
    </FluentProvider>
  );
  const { unmount, rerender, container } = render(pane());
  await wait(50);
  return {
    open: event =>
      act(async () => bus.dispatch('workspace', { type: 'widget_load', widgetType: 'compose', ...event } as never)),
    unmount,
    goTo: async chat => {
      session.chatSessionId = chat;
      rerender(pane());
      await wait(300);
    },
    view: within(container),
  };
}

const openAnswer = async (page: Window, chat = CHAT, turn = 1): Promise<void> => {
  await page.open({
    widgetData: { compose: { draft: { ledgerRef: `loop@t${turn}`, sessionId: chat } } },
    displayName: 'Drafted',
  });
  await waitFor(() =>
    expect(page.view.getByLabelText('editor')).toHaveValue(turn === 1 ? ANSWER : '<p>Second answer</p>')
  );
};
const openBlankPage = async (page: Window): Promise<void> => {
  await page.open({ widgetData: null, displayName: 'Blank' });
  fireEvent.click(await page.view.findByTestId('compose-empty-state-blank'));
  await page.view.findByLabelText('editor');
};
/** Type in the open editor. The editor writes its text when the page is left, and every 15 s. */
const type = async (page: Window, html: string): Promise<void> => {
  fireEvent.change(page.view.getByLabelText('editor'), { target: { value: html } });
  await act(async () => void window.dispatchEvent(new Event('beforeunload', { cancelable: true })));
};
/** The window comes to the front: it looks for newer text. */
const come = (): void => act(() => void window.dispatchEvent(new Event('focus')));
/** Close the tab `id`, which asks about the text that is not shown. */
const askToClose = async (page: Window, id: string): Promise<void> => {
  fireEvent.click(page.view.getByTestId(`workspace-tab-close-${id}`));
  expect(await screen.findByRole('alertdialog')).toHaveTextContent(
    'This tab has more unsaved text than the one shown. You may not be able to open it again after you close the tab.'
  );
};
const textsOf = (id: string): string[] => draftsOfTab(id).map(({ html }) => html).sort();
const reload = async (page: Window): Promise<Window> => {
  await wait(300);
  page.unmount();
  return openWindow();
};
const composeTabs = (page: Window): HTMLElement[] => page.view.queryAllByRole('tab');
const tabId = (page: Window): string => page.view.getAllByTestId('workspace-compose-keepalive')[0].dataset.tabId!;
/** What the browser holds, apart from the draft store of the editor. */
const copies = (): string =>
  Object.entries({ ...localStorage })
    .filter(([key]) => !key.startsWith('spaarke.compose.'))
    .map(([, value]) => value)
    .join();
const expectNoHint = (page: Window): void => {
  expect(page.view.queryByLabelText('editor')).toBeNull();
  expect(page.view.queryByTestId('compose-tab-draft-notice')).toBeNull();
  expect(page.view.queryByText(/draft is kept|drafts is kept|unsaved text|another text/i)).toBeNull();
  expect(document.body.innerHTML).not.toMatch(/with edits|Synthetic title/);
};

beforeEach(() => {
  localStorage.clear();
  sessionStorage.clear();
  tabsOf = new Map();
  deleted = new Set();
  goneCode = 'session.deleted';
  holdGone = null;
  rowState = null;
  rowFault = null;
  holdRows = null;
  saveFault = null;
  holdSave = null;
  mockLayout.current = null;
  mockIsDirtyAfterLoad.current = false;
  Object.assign(mockSession, {
    isAuthenticated: true,
    authenticatedFetch: mockFetch,
    bffBaseUrl: 'https://test-bff.example.com',
    chatSessionId: CHAT,
    entityContext: null,
    streaming: { onPaneEvent: null },
  });
  Element.prototype.scrollIntoView ??= function (): void {};
  window.ResizeObserver ??= class {
    observe(): void {}
    unobserve(): void {}
    disconnect(): void {}
  };
});

const surfaces: Array<[string, object | null]> = [
  ['the home surface', null],
  ['a record', RECORD],
];
const saveAnswers: Array<[string, () => Error | null]> = [
  ['are stored', () => null],
  ['are refused', () => httpError(400, { title: 'x', errorCode: 'session.tab-reference-invalid' })],
  ['find the store down', () => httpError(503)],
  ['do not reach the server', () => new TypeError('Failed to fetch')],
];

describe.each(surfaces)('on %s', (_surface, entityContext) => {
  beforeEach(() => {
    mockSession.entityContext = entityContext;
  });

  describe.each(saveAnswers)('while the saves of the tabs %s, text typed in a drafted answer', (_saves, fault) => {
    /** A page with one edited answer, beside a tab the server has. */
    const edit = async (): Promise<Window> => {
      tabsOf.set(CHAT, [{ id: 'wstab-1-worklist', widgetType: 'worklist', widgetData: {}, displayName: 'Worklist' }]);
      saveFault = fault();
      const page = await openWindow();
      await openAnswer(page);
      await wait(300);
      await type(page, EDITS);
      return page;
    };

    it('is there after a reload, in the one tab it was typed in', async () => {
      const page = await edit();
      const id = tabId(page);
      const again = await reload(page);
      await waitFor(() => expect(again.view.getByLabelText('editor')).toHaveValue(EDITS));
      expect(composeTabs(again)).toHaveLength(2);
      expect(tabId(again)).toBe(id);
      expect(again.view.queryByTestId('compose-tab-draft-notice')).toBeNull();
      expect(copies()).not.toContain('with edits');
    });

    it('is not shown, and not mentioned, while the answer is not available, and is there once it is again', async () => {
      const page = await edit();
      rowState = 'unavailable';
      const held = await reload(page);
      expect(await held.view.findByText(UNAVAILABLE)).toBeInTheDocument();
      expectNoHint(held);
      expect(copies()).not.toContain('with edits');
      expect(composeTabs(held)).toHaveLength(2);

      rowState = null;
      const again = await reload(held);
      await waitFor(() => expect(again.view.getByLabelText('editor')).toHaveValue(EDITS));
      expect(composeTabs(again)).toHaveLength(2);
    });

    it('is there when the chat is opened again from History', async () => {
      const page = await edit();
      const id = tabId(page);
      await page.goTo(OTHER_CHAT);
      expect(page.view.queryByLabelText('editor')).toBeNull();
      await page.goTo(CHAT);
      await waitFor(() => expect(page.view.getByLabelText('editor')).toHaveValue(EDITS));
      expect(composeTabs(page)).toHaveLength(2);
      expect(tabId(page)).toBe(id);

      await page.goTo(OTHER_CHAT);
      rowState = 'unavailable';
      await page.goTo(CHAT);
      expect(await page.view.findByText(UNAVAILABLE)).toBeInTheDocument();
      expectNoHint(page);
    });
  });

  it.each([
    ['the store is down', () => httpError(503)],
    ['the server is not reached', () => new TypeError('Failed to fetch')],
    ['the row cannot be loaded just now', null],
  ])('a drafted answer offers to try again when %s, and shows the typed text only after that', async (_name, fault) => {
    const page = await openWindow();
    await openAnswer(page);
    await type(page, EDITS);
    if (fault) rowFault = fault();
    else rowState = 'try-again';
    const held = await reload(page);
    const button = await held.view.findByRole('button', { name: TRY_AGAIN });
    expectNoHint(held);
    rowFault = null;
    rowState = null;
    fireEvent.click(button);
    await waitFor(() => expect(held.view.getByLabelText('editor')).toHaveValue(EDITS));
  });

  it('shows nothing of a drafted answer before the server has answered', async () => {
    const page = await openWindow();
    await openAnswer(page);
    await type(page, EDITS);
    let finish = (): void => undefined;
    holdRows = new Promise(resolve => (finish = resolve));
    const again = await reload(page);
    expectNoHint(again);
    await act(async () => finish());
    await waitFor(() => expect(again.view.getByLabelText('editor')).toHaveValue(EDITS));
  });

  it('a drafted answer whose content is not shown is closed only after a question, the same with and without typed text', async () => {
    const page = await openWindow();
    await openAnswer(page);
    await type(page, EDITS);
    rowState = 'unavailable';
    const held = await reload(page);
    await held.view.findByText(UNAVAILABLE);
    fireEvent.click(held.view.getByRole('button', { name: /^close/i }));
    expect(await screen.findByRole('alertdialog')).toHaveTextContent('The content of this tab is not shown.');
    fireEvent.click(await screen.findByRole('button', { name: 'Keep tab' }));
    // The tabs are hidden from roles until the dialog has closed.
    await waitFor(() => expect(composeTabs(held)).toHaveLength(1));
  });

  it('a drafted answer that is shown is closed without a question', async () => {
    const page = await openWindow();
    await openAnswer(page);
    fireEvent.click(page.view.getByRole('button', { name: /^close/i }));
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(composeTabs(page)).toHaveLength(0);
  });

  it.each<[string, (page: Window) => Promise<void>, string[]]>([
    [
      'a second draft',
      async page => {
        await openAnswer(page);
        await type(page, EDITS);
        await openAnswer(page, CHAT, 2);
        await type(page, '<p>Second answer with edits</p>');
      },
      ['<p>Second answer with edits</p>', EDITS],
    ],
    [
      'a newer text of the draft that is shown',
      async page => {
        await openBlankPage(page);
        await type(page, EDITS);
        saveComposeDraft(draftsOfTab(tabId(page))[0].logicalId, '<p>Newer</p>');
        come();
        expect(page.view.getByLabelText('editor')).toHaveValue(EDITS);
      },
      ['<p>Newer</p>'],
    ],
    [
      'a stored document and an unsaved text',
      async page => {
        const document = { sprkDocumentId: FILE, speDriveItemId: ITEM, speDriveId: 'b!drive' };
        await page.open({ widgetData: { compose: document }, displayName: 'Letter' });
        await page.view.findByLabelText('editor');
        persistActiveComposeLogicalId('text-of-the-tab', tabId(page));
        saveComposeDraft('text-of-the-tab', EDITS);
        come();
      },
      [EDITS],
    ],
  ])('a tab with %s is closed only after a question, and every text stays in the browser', async (_name, openTab, texts) => {
    const page = await openWindow();
    await openTab(page);
    const id = tabId(page);
    const openTabs = (): HTMLElement[] => page.view.queryAllByTestId('workspace-compose-keepalive');
    expect(await page.view.findByRole('button', { name: 'Open it' })).toBeInTheDocument();
    const shown = page.view.getByLabelText('editor');
    const shownText = (shown as HTMLTextAreaElement).value;
    await askToClose(page, id);
    fireEvent.click(await screen.findByRole('button', { name: 'Keep tab' }));
    await wait(50);
    expect(openTabs()).toHaveLength(1);
    expect(page.view.getByLabelText('editor')).toBe(shown);
    expect(shown).toHaveValue(shownText);
    expect(textsOf(id)).toEqual(texts);

    await askToClose(page, id);
    fireEvent.click(await screen.findByRole('button', { name: 'Close tab' }));
    await wait(50);
    expect(openTabs()).toHaveLength(0);
    expect(textsOf(id)).toEqual(texts);
  });

  it('a tab that shows another of its texts is closed only after a question about its own one', async () => {
    const page = await openWindow();
    await openAnswer(page);
    await type(page, EDITS);
    await openAnswer(page, CHAT, 2);
    await type(page, '<p>Second answer with edits</p>');
    fireEvent.click(await page.view.findByRole('button', { name: 'Open it' }));
    expect(await page.view.findByRole('button', { name: 'Go back' })).toBeInTheDocument();
    expect(page.view.queryByRole('button', { name: 'Open it' })).toBeNull();
    const id = tabId(page);
    await askToClose(page, id);
    fireEvent.click(await screen.findByRole('button', { name: 'Close tab' }));
    await wait(50);
    expect(textsOf(id)).toEqual(['<p>Second answer with edits</p>', EDITS]);
  });

  it('a tab with a text that the notice does not mention is closed without a question', async () => {
    deleted.add(OTHER_CHAT);
    const page = await openWindow();
    await openBlankPage(page);
    await type(page, EDITS);
    const id = tabId(page);
    const seed = composeSeedKey({ draft: { ledgerRef: 'loop@t1', sessionId: OTHER_CHAT } });
    persistActiveComposeLogicalId('text-of-the-answer', id, seed);
    saveComposeDraft('text-of-the-answer', '<p>Not available</p>');
    come();
    await wait(50);
    expect(textsOf(id)).toHaveLength(2);
    expect(page.view.queryByTestId('compose-tab-draft-notice')).toBeNull();
    fireEvent.click(page.view.getByTestId(`workspace-tab-close-${id}`));
    await wait(50);
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(page.view.queryAllByTestId('workspace-compose-keepalive')).toHaveLength(0);
  });

  it.each<[string, (page: Window) => Promise<void>]>([
    ['a blank page', openBlankPage],
    ['a drafted answer', page => openAnswer(page)],
    [
      'an upload',
      async page => {
        await page.open({
          widgetData: { compose: { upload: { sessionId: CHAT, sessionFileId: FILE } } },
          displayName: 'Letter',
        });
        await page.view.findByLabelText('editor');
      },
    ],
  ])('%s that shows the only unsaved text of its tab is closed without a question', async (_name, openTab) => {
    const page = await openWindow();
    await openTab(page);
    await type(page, EDITS);
    expect(draftsOfTab(tabId(page))).toHaveLength(1);
    fireEvent.click(page.view.getByRole('button', { name: /^close/i }));
    await wait(50);
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(composeTabs(page)).toHaveLength(0);
  });

  it('a newer answer in the same tab leaves the text typed in the one before within reach, while that one is available', async () => {
    saveFault = httpError(503);
    const page = await openWindow();
    await openAnswer(page);
    await type(page, EDITS);
    await openAnswer(page, CHAT, 2);
    const again = await reload(page);
    await waitFor(() => expect(again.view.getByLabelText('editor')).toHaveValue('<p>Second answer</p>'));
    fireEvent.click(composeTabs(again)[0]);
    fireEvent.click(await again.view.findByRole('button', { name: 'Open it' }));
    await waitFor(() => expect(again.view.getByLabelText('editor')).toHaveValue(EDITS));

    rowState = 'unavailable';
    const held = await reload(again);
    await held.view.findByText(UNAVAILABLE);
    expectNoHint(held);
  });

  it('text typed in an upload is offered in that tab after a reload while the saves fail', async () => {
    saveFault = httpError(503);
    const page = await openWindow();
    await page.open({
      widgetData: { compose: { upload: { sessionId: CHAT, sessionFileId: FILE } } },
      displayName: 'Letter',
    });
    await page.view.findByLabelText('editor');
    await type(page, '<p>Typed in the file</p>');
    const again = await reload(page);
    expect(composeTabs(again)).toHaveLength(1);
    expect(copies()).not.toContain('Typed in the file');
    fireEvent.click(composeTabs(again)[0]);
    fireEvent.click(await again.view.findByRole('button', { name: 'Open it' }));
    await waitFor(() => expect(again.view.getByLabelText('editor')).toHaveValue('<p>Typed in the file</p>'));
  });

  describe('when the person starts a new chat while the saves fail', () => {
    it.each([
      ['a blank page', openBlankPage],
      ['a drafted answer', openAnswer],
    ])('text typed in %s goes with the tab, and is there after a reload without a chat', async (_name, openTab) => {
      saveFault = httpError(400, { title: 'x', errorCode: 'session.tab-reference-invalid' });
      const page = await openWindow();
      await openTab(page);
      await type(page, EDITS);
      await page.goTo(null);
      expect(page.view.getByLabelText('editor')).toHaveValue(EDITS);

      const again = await reload(page);
      await waitFor(() => expect(again.view.getByLabelText('editor')).toHaveValue(EDITS));
      expect(composeTabs(again)).toHaveLength(1);

      // The new chat gets its session, and has the tab from then on. The one before does not open it as well.
      saveFault = null;
      await again.goTo(OTHER_CHAT);
      expect(tabsOf.get(OTHER_CHAT)).toHaveLength(1);
      await again.goTo(CHAT);
      expect(composeTabs(again)).toHaveLength(0);
    });
  });

  describe('when the chat is deleted', () => {
    const removeChat = async (page: Window): Promise<void> => {
      deleted.add(CHAT);
      await page.open({ widgetType: 'document-viewer', widgetData: { documentId: FILE }, displayName: 'Viewer' });
      await wait(300);
    };

    it.each([
      ['a blank page', openBlankPage],
      ['a drafted answer', openAnswer],
    ])('text that is open in %s stays, and opens in one other chat only', async (_name, openTab) => {
      const page = await openWindow();
      await openTab(page);
      await type(page, EDITS);
      await removeChat(page);
      expect(page.view.getByText('The conversation was deleted')).toBeInTheDocument();
      expect(page.view.getByLabelText('editor')).toHaveValue(EDITS);
      await type(page, '<p>Synthetic answer with more edits</p>');

      const again = await reload(page);
      await waitFor(() =>
        expect(again.view.getByLabelText('editor')).toHaveValue('<p>Synthetic answer with more edits</p>')
      );
      const count = again.view.getAllByLabelText('editor').length;
      expect(count).toBe(1);

      // A new chat takes the text over; another one from History does not get it.
      await again.goTo(OTHER_CHAT);
      expect(again.view.getAllByLabelText('editor')).toHaveLength(1);
      await again.goTo(THIRD_CHAT);
      expect(again.view.queryByLabelText('editor')).toBeNull();
      expect(JSON.stringify(tabsOf.get(THIRD_CHAT) ?? [])).not.toContain('compose');
    });

    it('the tab that stays open goes to the new chat only, without a reload between', async () => {
      const page = await openWindow();
      await openBlankPage(page);
      await type(page, EDITS);
      await removeChat(page);
      await page.goTo(null);
      await page.goTo(OTHER_CHAT);
      expect(page.view.getByLabelText('editor')).toHaveValue(EDITS);
      await page.goTo(THIRD_CHAT);
      expect(page.view.queryByLabelText('editor')).toBeNull();
      const again = await reload(page);
      expect(again.view.queryByLabelText('editor')).toBeNull();
    });

    it('nothing is kept, or said, of a drafted answer that is not shown', async () => {
      const page = await openWindow();
      await openAnswer(page);
      await type(page, EDITS);
      rowState = 'unavailable';
      const held = await reload(page);
      await held.view.findByText(UNAVAILABLE);
      await removeChat(held);
      expect(held.view.queryByText('The conversation was deleted')).toBeNull();
      expect(copies()).not.toContain('with edits');
      const again = await reload(held);
      expectNoHint(again);
    });

    it('the text that the copies of the other surfaces keep for it opens there in another chat', async () => {
      saveFault = httpError(400, { title: 'x', errorCode: 'session.tab-reference-invalid' });
      const others = [null, RECORD, OTHER_RECORD].filter(other => other !== entityContext);
      const textOn = (index: number): string => `<p>Text of surface ${index}</p>`;
      /** Each surface has its own text in the chat, and its window is closed. */
      for (const [index, other] of others.entries()) {
        mockSession.entityContext = other;
        const page = await openWindow();
        await openBlankPage(page);
        await type(page, textOn(index));
        await wait(300);
        page.unmount();
      }
      mockSession.entityContext = entityContext;
      const current = await openWindow();
      await openBlankPage(current);
      await type(current, EDITS);
      await removeChat(current);
      expect(current.view.getByText('The conversation was deleted')).toBeInTheDocument();
      current.unmount();

      mockSession.chatSessionId = OTHER_CHAT;
      for (const [index, other] of [...others, entityContext].entries()) {
        mockSession.entityContext = other;
        const page = await openWindow();
        await waitFor(() =>
          expect(page.view.getByLabelText('editor')).toHaveValue(index < others.length ? textOn(index) : EDITS)
        );
        page.unmount();
      }
    });

    it('from another chat, text that is open in a drafted answer of it stays', async () => {
      const restore = installBroadcastChannel();
      try {
        const page = await openWindow();
        await openAnswer(page);
        await type(page, EDITS);
        await page.goTo(null);
        await page.goTo(OTHER_CHAT);
        deleted.add(CHAT);
        await act(async () => announceDeletedChat(CHAT));
        await wait(300);
        const again = await reload(page);
        await waitFor(() => expect(again.view.getByLabelText('editor')).toHaveValue(EDITS));
        expect(composeTabs(again)).toHaveLength(1);
      } finally {
        restore();
      }
    });
  });

  describe('when a chat that is not open is deleted', () => {
    const TYPED_IN_FILE = '<p>Typed in the file</p>';
    let restore: () => void;
    beforeEach(() => {
      restore = installBroadcastChannel();
      saveFault = httpError(400, { title: 'x', errorCode: 'session.tab-reference-invalid' });
    });
    afterEach(() => restore());
    const openUpload = async (page: Window): Promise<void> => {
      await page.open({
        widgetData: { compose: { upload: { sessionId: CHAT, sessionFileId: FILE } } },
        displayName: 'Letter',
      });
      await page.view.findByLabelText('editor');
    };
    /** The text is typed in the chat, the person goes to another one, and deletes the first. */
    const typeAndDelete = async (openTab: (page: Window) => Promise<void>, html: string): Promise<Window> => {
      const page = await openWindow();
      await openTab(page);
      await type(page, html);
      await page.goTo(OTHER_CHAT);
      deleted.add(CHAT);
      await act(async () => announceDeletedChat(CHAT));
      await wait(300);
      return page;
    };

    it.each([
      ['a blank page', openBlankPage, EDITS],
      ['an upload', openUpload, TYPED_IN_FILE],
    ])('text that was typed in %s of it opens in another chat', async (_name, openTab, html) => {
      const page = await typeAndDelete(openTab, html);
      expect(page.view.queryByDisplayValue(html)).toBeNull();
      const again = await reload(page);
      await waitFor(() => expect(again.view.getByLabelText('editor')).toHaveValue(html));
      expect(composeTabs(again)).toHaveLength(1);
    });

    it('text that was typed in a drafted answer of it goes with the answer', async () => {
      const page = await typeAndDelete(openAnswer, EDITS);
      expect(copies()).not.toContain('with edits');
      expect(copies()).not.toContain('"isTextHere":true');
      expect(copies()).not.toContain('draft-tab:');
      const again = await reload(page);
      expectNoHint(again);
      expect(composeTabs(again)).toHaveLength(0);
    });

    it('its text is kept also where the window that hears of it does not show that copy', async () => {
      const page = await openWindow();
      await openBlankPage(page);
      await type(page, EDITS);
      await wait(300);
      page.unmount();
      mockSession.chatSessionId = OTHER_CHAT;
      mockSession.entityContext = entityContext ? null : RECORD;
      const elsewhere = await openWindow();
      deleted.add(CHAT);
      await act(async () => announceDeletedChat(CHAT));
      elsewhere.unmount();
      mockSession.entityContext = entityContext;
      const again = await openWindow();
      await waitFor(() => expect(again.view.getByLabelText('editor')).toHaveValue(EDITS));
    });
  });

  it('a tab that is closed while its save is under way stays closed when that save is refused', async () => {
    const page = await openWindow();
    await openBlankPage(page);
    await type(page, EDITS);
    await wait(300);
    let finish = (): void => undefined;
    holdSave = new Promise(resolve => (finish = resolve));
    await page.open({ widgetType: 'document-viewer', widgetData: { documentId: FILE }, displayName: 'Viewer' });
    await wait(300);
    const id = tabId(page);
    fireEvent.click(page.view.getByTestId(`workspace-tab-${id}`));
    fireEvent.click(await page.view.findByTestId(`workspace-tab-close-${id}`));
    const confirm = screen.queryByRole('button', { name: 'Close tab' });
    if (confirm) fireEvent.click(confirm);
    saveFault = httpError(400, { title: 'x', errorCode: 'session.tab-reference-invalid' });
    tabsOf.clear();
    holdSave = null;
    await act(async () => finish());
    await wait(300);
    expect(copies()).not.toContain(id);
    const again = await reload(page);
    expect(again.view.queryByLabelText('editor')).toBeNull();
  });

  describe('when another chat is deleted, with a drafted answer of it open', () => {
    const VIEWER = { widgetType: 'document-viewer', widgetData: { documentId: FILE }, displayName: 'Viewer' };
    let restore: () => void;
    beforeEach(() => (restore = installBroadcastChannel()));
    afterEach(() => restore());
    const deleteChat = async (chat = CHAT): Promise<void> => {
      deleted.add(chat);
      await act(async () => announceDeletedChat(chat));
      await wait(300);
    };
    /** The answer is open in a new chat, and that chat has the tab. */
    const openInNewChat = async (): Promise<Window> => {
      const page = await openWindow();
      await openAnswer(page);
      await page.goTo(null);
      await page.goTo(OTHER_CHAT);
      expect(tabsOf.get(OTHER_CHAT)).toHaveLength(1);
      return page;
    };
    const openOther = async (page: Window): Promise<void> =>
      void fireEvent.click(await page.view.findByRole('button', { name: 'Open it' }));

    it.each(saveAnswers)('text typed after that is there after a reload while the saves %s', async (_saves, fault) => {
      const page = await openInNewChat();
      const id = tabId(page);
      await deleteChat();
      saveFault = fault();
      await type(page, EDITS);
      await type(page, '<p>Synthetic answer with edits, and more</p>');

      const again = await reload(page);
      await waitFor(() =>
        expect(again.view.getByLabelText('editor')).toHaveValue('<p>Synthetic answer with edits, and more</p>')
      );
      expect(composeTabs(again)).toHaveLength(1);
      expect(tabId(again)).toBe(id);

      // The next save that succeeds stores the text, and the browser does not name it any more.
      saveFault = null;
      await again.open(VIEWER);
      await wait(300);
      expect(JSON.stringify(tabsOf.get(OTHER_CHAT))).toContain('with edits');
      expect(copies()).not.toContain('with edits');
      const last = await reload(again);
      await waitFor(() =>
        expect(last.view.getByLabelText('editor')).toHaveValue('<p>Synthetic answer with edits, and more</p>')
      );
    });

    it('text typed after that is saved once the page is loaded again', async () => {
      const page = await openInNewChat();
      await deleteChat();
      saveFault = httpError(503);
      await type(page, EDITS);
      await wait(300);
      page.unmount();
      saveFault = null;
      await openWindow();
      await wait(300);
      expect(JSON.stringify(tabsOf.get(OTHER_CHAT))).toContain('with edits');
    });

    it.each([
      ['is stored', () => null],
      ['is refused', () => httpError(400, { title: 'x', errorCode: 'session.tab-reference-invalid' })],
    ])('text typed after that stays when a save from before it %s after it', async (_name, fault) => {
      const page = await openInNewChat();
      await deleteChat();
      let finish = (): void => undefined;
      holdSave = new Promise(resolve => (finish = resolve));
      await page.open(VIEWER);
      await wait(300);
      await type(page, EDITS);
      saveFault = fault();
      holdSave = null;
      await act(async () => finish());
      saveFault = httpError(503);
      const again = await reload(page);
      await waitFor(() => expect(again.view.getByLabelText('editor')).toHaveValue(EDITS));
    });

    it('text typed right before the person goes to another chat is within reach in the one before', async () => {
      const page = await openInNewChat();
      await deleteChat();
      fireEvent.change(page.view.getByLabelText('editor'), { target: { value: EDITS } });
      await page.goTo(THIRD_CHAT);
      await page.goTo(OTHER_CHAT);
      await openOther(page);
      await waitFor(() => expect(page.view.getByLabelText('editor')).toHaveValue(EDITS));
    });

    const SECOND_EDITS = '<p>Second answer, changed</p>';
    /** The tab has text typed in two answers of the chat, and shows that of the first. */
    const openFirstOfTwo = async (page: Window, secondChat = CHAT): Promise<void> => {
      await openAnswer(page);
      await type(page, EDITS);
      await openAnswer(page, secondChat, 2);
      await type(page, SECOND_EDITS);
      await openOther(page);
      await waitFor(() => expect(page.view.getByLabelText('editor')).toHaveValue(EDITS));
    };

    it.each([
      ['another chat', true],
      ['the open chat', false],
    ])('the text the editor shows stays, and no other one of the tab (%s is deleted)', async (_name, isOther) => {
      const page = await openWindow();
      await openFirstOfTwo(page);
      if (isOther) {
        await page.goTo(null);
        await page.goTo(OTHER_CHAT);
      }
      await deleteChat();
      if (!isOther) expect(page.view.getByText('The conversation was deleted')).toBeInTheDocument();
      expect(page.view.getByLabelText('editor')).toHaveValue(EDITS);

      const again = await reload(page);
      await waitFor(() => expect(again.view.getByLabelText('editor')).toHaveValue(EDITS));
      expect(composeTabs(again)).toHaveLength(1);
      expect(again.view.queryByTestId('compose-tab-draft-notice')).toBeNull();
      expect(copies() + JSON.stringify([...tabsOf])).not.toContain('Second answer');
      const seeds = draftsOfTab(tabId(again)).map(({ html, seed }) => [html, seed.split(':')[0]]);
      expect(seeds.sort()).toEqual(
        [
          [SECOND_EDITS, 'ledger'],
          [EDITS, 'html'],
        ].sort()
      );
    });

    it('an answer of a chat that is still there stays the content of its tab, and the text shown there is offered', async () => {
      const page = await openWindow();
      await openFirstOfTwo(page, THIRD_CHAT);
      await page.goTo(null);
      await page.goTo(OTHER_CHAT);
      await deleteChat();
      const again = await reload(page);
      await waitFor(() => expect(again.view.getByLabelText('editor')).toHaveValue(SECOND_EDITS));
      await openOther(again);
      await waitFor(() => expect(again.view.getByLabelText('editor')).toHaveValue(EDITS));
    });

    it('a shown text of a chat that is still there stays with its answer', async () => {
      const page = await openWindow();
      await openFirstOfTwo(page, THIRD_CHAT);
      await page.goTo(null);
      await page.goTo(OTHER_CHAT);
      await deleteChat(THIRD_CHAT);
      const again = await reload(page);
      await openOther(again);
      await waitFor(() => expect(again.view.getByLabelText('editor')).toHaveValue(EDITS));
      expect(copies() + JSON.stringify([...tabsOf])).not.toContain('with edits');
    });

    it('a shown text of a chat that is still there is offered after a reload while the saves are refused', async () => {
      const page = await openWindow();
      await openFirstOfTwo(page, THIRD_CHAT);
      tabsOf.set(OTHER_CHAT, [
        { id: 'wstab-1-worklist', widgetType: 'worklist', widgetData: {}, displayName: 'Worklist' },
      ]);
      saveFault = httpError(400, { title: 'x', errorCode: 'session.tab-reference-invalid' });
      await page.goTo(null);
      await page.goTo(OTHER_CHAT);
      const id = tabId(page);
      await deleteChat(THIRD_CHAT);
      await page.open(VIEWER);
      await wait(300);
      const isNamed = entityContext ? copies().includes('"isTextHere":true') : copies().includes(`draft-tab:${id}`);
      expect(isNamed).toBe(true);

      let finish = (): void => undefined;
      holdRows = new Promise(resolve => (finish = resolve));
      const again = await reload(page);
      expect(tabId(again)).toBe(id);
      fireEvent.click(again.view.getByTestId(`workspace-tab-${id}`));
      expectNoHint(again);
      await act(async () => finish());
      expect(await again.view.findByText(NO_LONGER_THERE)).toBeInTheDocument();
      await openOther(again);
      await waitFor(() => expect(again.view.getByLabelText('editor')).toHaveValue(EDITS));
      expect(copies()).not.toContain('with edits');
    });

    it('an upload of the chat opens as itself, and the text typed last is offered', async () => {
      const page = await openWindow();
      await page.open({
        widgetData: { compose: { upload: { sessionId: CHAT, sessionFileId: FILE } } },
        displayName: 'Letter',
      });
      await page.view.findByLabelText('editor');
      await page.goTo(null);
      saveFault = httpError(503);
      await page.goTo(OTHER_CHAT);
      await deleteChat();
      await type(page, '<p>First text</p>');
      await wait(300);
      saveFault = null;
      await page.open(VIEWER);
      await wait(300);
      await type(page, '<p>Second text</p>');

      const again = await reload(page);
      expect(JSON.stringify(tabsOf.get(OTHER_CHAT))).toContain(FILE);
      fireEvent.click(composeTabs(again)[0]);
      expect(again.view.queryByDisplayValue(/text/)).toBeNull();
      await openOther(again);
      await waitFor(() => expect(again.view.getByLabelText('editor')).toHaveValue('<p>Second text</p>'));
      expect(copies() + JSON.stringify([...tabsOf])).not.toContain('First text');
    });

    it('a tab whose text became its own stays closed after a reload', async () => {
      const page = await openInNewChat();
      await deleteChat();
      await type(page, EDITS);
      await wait(300);
      fireEvent.click(page.view.getByRole('button', { name: /^close/i }));
      expect(composeTabs(page)).toHaveLength(0);
      const again = await reload(page);
      await wait(300);
      expect(composeTabs(again)).toHaveLength(0);
    });
  });

  describe('with two windows and no chat', () => {
    let locks: ReturnType<typeof installWebLocks>;
    beforeEach(() => {
      locks = installWebLocks();
      mockSession.chatSessionId = null;
    });
    afterEach(() => {
      cleanup();
      locks.restore();
    });

    it('the second one does not open a tab that has text and is open in the first, and each keeps its own text', async () => {
      const first = await openWindow();
      await openBlankPage(first);
      await type(first, '<p>First</p>');
      const id = tabId(first);

      const second = await openWindow();
      await wait(600);
      expect(composeTabs(second)).toHaveLength(0);
      await openBlankPage(second);
      await type(second, '<p>Second</p>');
      await type(first, '<p>First, and more</p>');
      expect(draftsOfTab(id).map(draft => draft.html)).toEqual(['<p>First, and more</p>']);

      // The first one is loaded again: the same tab, once.
      const again = await reload(first);
      await wait(600);
      expect(composeTabs(again)).toHaveLength(1);
      expect(again.view.getByLabelText('editor')).toHaveValue('<p>First, and more</p>');
      expect(tabId(again)).toBe(id);
    });

    it('the second one does not open text typed in a drafted answer that is open in the first, while the default workspace opens', async () => {
      mockLayout.current = { id: FILE, name: 'Daily Briefing' };
      const first = await openWindow();
      await first.view.findByRole('tab', { name: /daily briefing/i });
      await openAnswer(first);
      await type(first, EDITS);
      const id = tabId(first);

      const second = await openWindow();
      await second.view.findByRole('tab', { name: /daily briefing|workspace/i });
      await wait(1_500);
      const idsThere = second.view
        .queryAllByTestId('workspace-compose-keepalive')
        .map((tab: HTMLElement) => tab.dataset.tabId);
      expect(idsThere).not.toContain(id);
      expect(second.view.queryByDisplayValue(EDITS)).toBeNull();

      const again = await reload(first);
      await wait(1_500);
      await waitFor(() => expect(again.view.getByLabelText('editor')).toHaveValue(EDITS));
      expect(tabId(again)).toBe(id);
      expect(composeTabs(again)).toHaveLength(2);
    });

    it('text of a window that is closed opens in the next one', async () => {
      const first = await openWindow();
      await openBlankPage(first);
      await type(first, '<p>First</p>');
      first.unmount();
      await wait(0);
      expect(locks.heldNames()).toEqual([]);
      const second = await openWindow();
      await waitFor(() => expect(second.view.getByLabelText('editor')).toHaveValue('<p>First</p>'));
    });
  });
});

it('a drafted answer that the home surface opens again by itself, in another chat, is the tab the text was typed in', async () => {
  const page = await openWindow();
  await openAnswer(page);
  await type(page, EDITS);
  await page.goTo(OTHER_CHAT);
  const again = await reload(page);
  await waitFor(() => expect(again.view.getByLabelText('editor')).toHaveValue(EDITS));
  expect(composeTabs(again)).toHaveLength(1);
});

describe('with a window without a chat, and another one in the chat that still stores its tab, on the home surface', () => {
  let locks: ReturnType<typeof installWebLocks>;
  let restore: () => void;
  beforeEach(() => {
    locks = installWebLocks();
    restore = installBroadcastChannel();
  });
  afterEach(() => {
    cleanup();
    locks.restore();
    restore();
  });
  const deleteChat = async (): Promise<void> => {
    deleted.add(CHAT);
    await act(async () => announceDeletedChat(CHAT));
    await wait(300);
  };
  /** The tab with the drafted answer is stored in the other chat. */
  const openInOtherChat = async (): Promise<Window> => {
    const page = await openWindow();
    await openAnswer(page);
    await page.goTo(null);
    await page.goTo(OTHER_CHAT);
    expect(tabsOf.get(OTHER_CHAT)).toHaveLength(1);
    return page;
  };
  const otherSession = (): Record<string, unknown> => ({ ...mockSession, chatSessionId: OTHER_CHAT });

  it('the second one opens the tab as the server returned it while the first one has its text open', async () => {
    const first = await openInOtherChat();
    await first.goTo(null);
    await deleteChat();
    await type(first, EDITS);
    const id = tabId(first);

    const second = await openWindow(otherSession());
    await wait(1_000);
    expect(tabId(second)).toBe(id);
    expect(second.view.queryByLabelText('editor')).toBeNull();
    expect(await second.view.findByText(NO_LONGER_THERE)).toBeInTheDocument();
    expect(JSON.stringify(tabsOf.get(OTHER_CHAT))).not.toContain('with edits');
    second.unmount();

    const again = await reload(first);
    await waitFor(() => expect(again.view.getByLabelText('editor')).toHaveValue(EDITS));
    expect(tabId(again)).toBe(id);
    again.unmount();
    await wait(0);

    // No window has the tab any more, so the chat opens it with the text.
    const last = await openWindow(otherSession());
    await waitFor(() => expect(last.view.getByLabelText('editor')).toHaveValue(EDITS));
    expect(tabId(last)).toBe(id);
  });

  it('a save of the second one leaves the text of the first one in the browser', async () => {
    const first = await openInOtherChat();
    await deleteChat();
    await type(first, EDITS);
    await wait(500);
    expect(JSON.stringify(tabsOf.get(OTHER_CHAT))).toContain('with edits');
    await first.goTo(null);

    const second = await openWindow(otherSession());
    await wait(1_000);
    await second.open({ widgetType: 'document-viewer', widgetData: { documentId: FILE }, displayName: 'Viewer' });
    await wait(500);
    expect(tabsOf.get(OTHER_CHAT)).toHaveLength(2);
    second.unmount();

    const again = await reload(first);
    await waitFor(() => expect(again.view.getByLabelText('editor')).toHaveValue(EDITS));
  });
});

describe.each(surfaces)('with two windows of one browser, on %s', (surface, entityContext) => {
  const isHome = surface === 'the home surface';
  const WORKLIST = { id: 'wstab-1-worklist', widgetType: 'worklist', widgetData: {}, displayName: 'Worklist' };
  const refused = (): Error => httpError(400, { title: 'x', errorCode: 'session.tab-reference-invalid' });
  let locks: ReturnType<typeof installWebLocks>;
  beforeEach(() => {
    locks = installWebLocks();
    mockSession.entityContext = entityContext;
    mockLayout.current = { id: FILE, name: 'Daily Briefing' };
  });
  afterEach(() => {
    cleanup();
    locks.restore();
  });
  const windowIn = (chat: string | null): Promise<Window> => openWindow({ ...mockSession, chatSessionId: chat });
  /** The page has asked for its tabs and opened them. What an `act` changes is rendered when it ends, so there are several. */
  const settle = async (): Promise<void> => {
    for (let i = 0; i < 3; i += 1) await wait(600);
  };
  /** The first window goes away and is loaded again, in `chat`. */
  const reloadIn = async (page: Window, chat: string | null): Promise<Window> => {
    mockSession.chatSessionId = chat;
    const again = await reload(page);
    await settle();
    return again;
  };
  const idsIn = (page: Window): string[] =>
    page.view.queryAllByTestId('workspace-compose-keepalive').map((tab: HTMLElement) => tab.dataset.tabId!);
  /** The browser's own copy names the tab because of its text. */
  const isTextNamed = (id: string): boolean =>
    isHome
      ? copies().includes(`draft-tab:${id}`)
      : (JSON.parse(copies()) as { tabs: Array<{ id: string; isTextHere?: boolean }> }).tabs.some(
          tab => tab.id === id && tab.isTextHere === true
        );
  const textOf = async (page: Window, id: string): Promise<string | undefined> => {
    fireEvent.click(page.view.getByTestId(`workspace-tab-${id}`));
    const shown = page.view.getAllByTestId('workspace-compose-keepalive').find((t: HTMLElement) => t.dataset.tabId === id);
    return ((await within(shown!).findByLabelText('editor')) as HTMLTextAreaElement).value;
  };
  const close = async (page: Window, id: string): Promise<void> => {
    fireEvent.click(page.view.getByTestId(`workspace-tab-${id}`));
    fireEvent.click(await page.view.findByTestId(`workspace-tab-close-${id}`));
    const confirm = screen.queryByRole('button', { name: 'Close tab' });
    if (confirm) fireEvent.click(confirm);
    await wait(300);
    expect(idsIn(page)).not.toContain(id);
  };

  describe.each([
    ['are stored', () => null],
    ['are refused', refused],
  ])('while the saves %s', (_saves, fault) => {
    /** The first window: an edited answer. */
    const edit = async (): Promise<{ first: Window; id: string }> => {
      saveFault = fault();
      const first = await openWindow();
      await openAnswer(first);
      await wait(300);
      await type(first, EDITS);
      await wait(300);
      return { first, id: tabId(first) };
    };

    it.each([
      ['the chat of the answer', CHAT],
      ['no chat', null],
    ])('the text of a tab that was taken out of its chat is there after a reload in %s', async (_name, chat) => {
      const { first, id } = await edit();
      await first.goTo(null);

      const second = await windowIn(null);
      await settle();
      expect(idsIn(second)).toHaveLength(isHome ? 1 : 0); // the home surface opens the answer again, in a tab of its own
      expect(idsIn(second)).not.toContain(id);
      expect(second.view.queryByDisplayValue(EDITS)).toBeNull();
      // The conversation pane of the second window goes to the chat of the answer that opened there.
      await second.goTo(CHAT);
      await second.open({ widgetType: 'document-viewer', widgetData: { documentId: FILE }, displayName: 'Viewer' });
      await wait(500);

      expect(isTextNamed(id)).toBe(true);
      // A window without the chat gets a tab that the second one shows as well when that one is closed.
      if (!chat) second.unmount();
      const again = await reloadIn(first, chat);
      expect(await textOf(again, id)).toBe(EDITS);
    });

    it('a tab that is closed in the second window leaves its text to the first', async () => {
      tabsOf.set(CHAT, [WORKLIST]);
      const { first, id } = await edit();
      const second = await windowIn(CHAT);
      await settle();
      for (const opened of idsIn(second)) await close(second, opened);
      await wait(500);
      expect(isTextNamed(id)).toBe(true);

      const again = await reloadIn(first, CHAT);
      expect(await textOf(again, id)).toBe(EDITS);
    });

    it.each([
      ['as it was opened', false],
      ['after a reload', true],
    ])('a tab closed in the only window, %s, stays closed', async (_name, isReloaded) => {
      tabsOf.set(CHAT, [WORKLIST]);
      const { first, id } = await edit();
      const page = isReloaded ? await reloadIn(first, CHAT) : first;
      expect(idsIn(page)).toEqual([id]);
      await close(page, id);
      expect(copies()).not.toContain(id);
      expect(idsIn(await reloadIn(page, CHAT))).toEqual([]);
      expect(copies()).not.toContain(id);
    });

    it('text typed in a blank page is there after a reload, also when the second window is in the same chat', async () => {
      saveFault = fault();
      mockSession.chatSessionId = null;
      const first = await openWindow();
      await openBlankPage(first);
      await type(first, EDITS);
      const id = tabId(first);
      const second = await windowIn(CHAT);
      await openBlankPage(second);
      await type(second, '<p>Second</p>');
      await settle();
      expect(idsIn(second)).not.toContain(id);
      const again = await reloadIn(first, null);
      expect(await textOf(again, id)).toBe(EDITS);
    });
  });

  it('a second window that shows the stored tab leaves the entry of the first, for whatever chat that is in', async () => {
    const first = await openWindow();
    await openAnswer(first);
    await wait(300);
    await type(first, EDITS);
    const id = tabId(first);
    await first.goTo(null);

    const second = await windowIn(CHAT);
    await settle();
    expect(idsIn(second)).toContain(id);
    saveFault = refused();
    await second.open({ widgetType: 'document-viewer', widgetData: { documentId: FILE }, displayName: 'Viewer' });
    await wait(500);
    expect(isTextNamed(id)).toBe(true);
    second.unmount();
    saveFault = null;
    tabsOf.set(OTHER_CHAT, [WORKLIST]);
    const again = await reloadIn(first, OTHER_CHAT);
    expect(await textOf(again, id)).toBe(EDITS);
  });

  const OTHER_TEXT = '<p>Typed in the other window</p>';
  const textsIn = async (page: Window): Promise<Array<string | undefined>> => {
    const texts: Array<string | undefined> = [];
    for (const id of idsIn(page)) texts.push(await textOf(page, id));
    return texts.sort();
  };
  const loadAgain = async (): Promise<Window> => {
    const page = await windowIn(CHAT);
    await settle();
    return page;
  };

  describe.each([
    ['a blank page', openBlankPage],
    ['a drafted answer', (page: Window) => openAnswer(page)],
  ])('both in one chat, the first with text in %s and the second with text in a blank page', (_name, openFirst) => {
    /** Both pages were loaded before either had a tab, and the server has only the tabs of the one that saved last. */
    const editBoth = async (isFirstLast: boolean): Promise<{ first: Window; second: Window }> => {
      const first = await windowIn(CHAT);
      const second = await windowIn(CHAT);
      await settle();
      const edits = [
        async () => {
          await openFirst(first);
          await type(first, EDITS);
        },
        async () => {
          await openBlankPage(second);
          await type(second, OTHER_TEXT);
        },
      ];
      for (const edit of isFirstLast ? edits.reverse() : edits) {
        await edit();
        await settle();
      }
      return { first, second };
    };

    describe.each([
      ['second', false],
      ['first', true],
    ])('when the %s window saves last', (_window, isFirstLast) => {
      it.each([
        ['first', EDITS],
        ['second', OTHER_TEXT],
      ])('the %s window has its text after a reload, in one tab', async (name, text) => {
        const { first, second } = await editBoth(isFirstLast);
        (name === 'first' ? first : second).unmount();
        const texts = await textsIn(await loadAgain());
        expect(texts.filter(shown => shown === text)).toHaveLength(1);
        expect(new Set(texts).size).toBe(texts.length);
      });

      it('both texts are there once both windows were closed, each in one tab, and stay after another load', async () => {
        const { first, second } = await editBoth(isFirstLast);
        first.unmount();
        second.unmount();
        const page = await loadAgain();
        expect(await textsIn(page)).toEqual([OTHER_TEXT, EDITS].sort());
        page.unmount();
        expect(await textsIn(await loadAgain())).toEqual([OTHER_TEXT, EDITS].sort());
      });
    });
  });

  it('a tab that the server let go opens with the newest text that was typed in it', async () => {
    const first = await windowIn(CHAT);
    await settle();
    await openBlankPage(first);
    await type(first, EDITS);
    await settle();
    const id = tabId(first);
    first.unmount();
    tabsOf.set(CHAT, [WORKLIST]);
    saveComposeDraft(draftsOfTab(id)[0].logicalId, OTHER_TEXT);
    const again = await loadAgain();
    expect(idsIn(again)).toEqual([id]);
    expect(await textOf(again, id)).toBe(OTHER_TEXT);
  });

  it('a stored blank page whose draft is gone from the draft store opens once, with the text of the copy', async () => {
    const first = await windowIn(CHAT);
    await settle();
    await openBlankPage(first);
    await type(first, EDITS);
    await settle();
    const id = tabId(first);
    expect(tabsOf.get(CHAT)?.map(tab => tab.id)).toContain(id);
    const [{ logicalId }] = draftsOfTab(id);
    first.unmount();
    clearComposeDraft(logicalId);
    const again = await loadAgain();
    expect(idsIn(again)).toEqual([id]);
    expect(await textOf(again, id)).toBe(EDITS);
  });

  describe.each([
    ['a blank page', openBlankPage],
    ['a drafted answer', (page: Window) => openAnswer(page)],
  ])('both with the same tab, %s', (_name, openTab) => {
    beforeEach(() => void (mockIsDirtyAfterLoad.current = true));
    /** The page that was loaded last shows the text as it was then, and hears of an unload last. */
    const showInBoth = async (): Promise<{ editing: Window; untouched: Window; id: string }> => {
      const editing = await windowIn(CHAT);
      await settle();
      await openTab(editing);
      await type(editing, EDITS);
      await settle();
      const untouched = await loadAgain();
      const id = tabId(editing);
      expect(idsIn(untouched)).toEqual([id]);
      expect(await textOf(untouched, id)).toBe(EDITS);
      return { editing, untouched, id };
    };

    it('the text typed in one stays when the other, in which nobody typed, is unloaded', async () => {
      const { editing, untouched, id } = await showInBoth();
      await type(editing, OTHER_TEXT);
      editing.unmount();
      const again = await loadAgain();
      expect(await textOf(again, id)).toBe(OTHER_TEXT);
      again.unmount();
      untouched.unmount();
      expect(await textsIn(await loadAgain())).toEqual([OTHER_TEXT]);
    });

    it('text typed in the other after that is written', async () => {
      const { editing, untouched, id } = await showInBoth();
      await type(editing, OTHER_TEXT);
      editing.unmount();
      await type(untouched, '<p>Typed last</p>');
      untouched.unmount();
      expect(await textOf(await loadAgain(), id)).toBe('<p>Typed last</p>');
    });

    it('texts typed in both are there after a reload: the one written last opens, and the other one is offered', async () => {
      const { editing, untouched, id } = await showInBoth();
      await type(editing, OTHER_TEXT);
      await type(untouched, '<p>Typed last</p>');
      editing.unmount();
      untouched.unmount();
      const again = await loadAgain();
      expect(await textOf(again, id)).toBe('<p>Typed last</p>');
      fireEvent.click(again.view.getByRole('button', { name: 'Open it' }));
      await settle();
      expect(await textOf(again, id)).toBe(OTHER_TEXT);
    });

    it.each([
      ['opened the tab first', 'editing'],
      ['opened the tab last', 'untouched'],
    ] as const)('the window that %s closes it after a question, and both texts stay', async (_which, name) => {
      const windows = await showInBoth();
      const { editing, untouched, id } = windows;
      await type(editing, OTHER_TEXT);
      await type(untouched, '<p>Typed last</p>');
      come();
      const texts = [OTHER_TEXT, '<p>Typed last</p>'].sort();
      expect(textsOf(id)).toEqual(texts);
      fireEvent.click(windows[name].view.getByTestId(`workspace-tab-${id}`));
      await askToClose(windows[name], id);
      fireEvent.click(await screen.findByRole('button', { name: 'Close tab' }));
      await wait(300);
      expect(idsIn(windows[name])).not.toContain(id);
      expect(textsOf(id)).toEqual(texts);
    });
  });

  it('a workspace that both windows stored opens once, and the next save leaves the other one out', async () => {
    const stored = (n: number, widgetType: string, widgetData: object) => ({
      id: `wstab-${1_700_000_000_000_000 + n}-${widgetType}`,
      widgetType,
      widgetData,
      displayName: widgetType,
    });
    const text = (n: number): TabSaveBody['tabs'][number] => stored(n, 'compose', { compose: { draft: { html: EDITS } } });
    const [kept, left] = [1, 2].map(n => stored(n, 'workspace', { layoutId: FILE }));
    tabsOf.set(CHAT, [kept, left, text(3), text(4)]);
    const page = await windowIn(CHAT);
    await settle();
    expect(page.view.getByTestId(`workspace-tab-${kept.id}`)).toBeInTheDocument();
    expect(page.view.queryByTestId(`workspace-tab-${left.id}`)).toBeNull();
    // Each of the pages with text stays, also with the same text.
    expect(idsIn(page)).toEqual([text(3).id, text(4).id]);

    mockFetch.mockClear();
    await page.open({ widgetType: 'document-viewer', widgetData: { documentId: FILE }, displayName: 'Viewer' });
    await wait(500);
    const [, init] = mockFetch.mock.calls.find(([, request]) => request?.method === 'PATCH')!;
    const body = JSON.parse(String(init!.body)) as TabSaveBody;
    expect(body.tabs.map(tab => tab.id)).toEqual(expect.arrayContaining([kept.id, text(3).id, text(4).id]));
    expect(body.tabs.map(tab => tab.id)).not.toContain(left.id);
    expect(body.knownTabIds).toContain(left.id);
  });

  it('a tab that one window opened is there after a save of the other and a reload', async () => {
    const first = await windowIn(CHAT);
    await settle();
    const second = await windowIn(CHAT);
    await settle();
    await second.open({ widgetType: 'document-viewer', widgetData: { documentId: FILE }, displayName: 'Viewer' });
    await wait(500);
    const { id } = tabsOf.get(CHAT)!.find(tab => tab.widgetType === 'document-viewer')!;

    await first.open({ widgetType: 'worklist', widgetData: {}, displayName: 'Worklist' });
    await wait(500);
    expect(tabsOf.get(CHAT)!.map(tab => tab.widgetType)).toEqual(expect.arrayContaining(['worklist', 'document-viewer']));

    second.unmount();
    const again = await reloadIn(first, CHAT);
    expect(again.view.getByTestId(`workspace-tab-${id}`)).toBeInTheDocument();
  });

  if (isHome) {
    it('another answer in a second window takes the entry of the document, and the text stays with its tab', async () => {
      const first = await openWindow();
      await openAnswer(first);
      await wait(300);
      await type(first, EDITS);
      const id = tabId(first);
      const second = await windowIn(OTHER_CHAT);
      await openAnswer(second, OTHER_CHAT, 2);
      await wait(500);
      tabsOf.set(CHAT, [WORKLIST]); // another window has saved its own tabs for the chat
      const again = await reloadIn(first, CHAT);
      expect(await textOf(again, id)).toBe(EDITS);
    });
  }
});

describe.each(surfaces)('a page that is opened again when its chat is not returned, on %s', (_surface, entityContext) => {
  const TYPED = '<p>Typed by the person</p>';
  beforeEach(() => {
    mockSession.entityContext = entityContext;
  });

  /** A page that is closed before a save of its tabs was answered. Then its chat is deleted, or no longer the person's. */
  const leaveAndLose = async (fill: (page: Window) => Promise<void>): Promise<void> => {
    holdSave = new Promise(() => undefined);
    const page = await openWindow();
    await fill(page);
    await wait(300);
    page.unmount();
    holdSave = null;
    deleted.add(CHAT);
    mockFetch.mockClear();
  };
  /** The chat pane goes to another chat, before the answer about the tabs is there or after it. */
  const openAgain = async (chat: string | null, isSlow: boolean): Promise<Window> => {
    let answerNow = (): void => undefined;
    if (isSlow) holdGone = new Promise<void>(resolve => (answerNow = resolve));
    const page = await openWindow();
    await page.goTo(chat);
    await act(async () => answerNow());
    await wait(1_000);
    return page;
  };
  const savesForTheChat = (): unknown[] =>
    mockFetch.mock.calls.filter(([url, init]) => url.includes(CHAT) && init?.method === 'PATCH');
  const typeInto = async (editor: HTMLElement, html: string): Promise<void> => {
    fireEvent.change(editor, { target: { value: html } });
    await act(async () => void window.dispatchEvent(new Event('beforeunload', { cancelable: true })));
  };

  it.each([
    ['session.deleted', 'another chat', OTHER_CHAT, false],
    ['session.deleted', 'a new chat', null, true],
    ['session.not-found-or-not-owned', 'another chat', OTHER_CHAT, true],
    ['session.not-found-or-not-owned', 'a new chat', null, false],
  ])('on %s, the typed text of a blank page opens in %s', async (code, _name, chat, isSlow) => {
    await leaveAndLose(async page => {
      await openBlankPage(page);
      await type(page, TYPED);
    });
    goneCode = code;
    const again = await openAgain(chat, isSlow);
    await waitFor(() => expect(again.view.getByLabelText('editor')).toHaveValue(TYPED));
    expect(again.view.queryByText('No active tab')).toBeNull();
    expect(JSON.stringify({ ...localStorage })).not.toContain(CHAT);
    expect(savesForTheChat()).toEqual([]);
  });

  it.each(['session.deleted', 'session.not-found-or-not-owned'])(
    'on %s, no tab opens for what the server returned for the chat, and no copy of the tabs has it',
    async code => {
      // The text typed in the answer is still in the draft store of the editor, which `copies` leaves out. No tab leads to it.
      await leaveAndLose(async page => {
        await openBlankPage(page);
        await type(page, TYPED);
        await page.open({ widgetType: 'document-viewer', widgetData: { documentId: FILE }, displayName: 'Viewer' });
        await page.open({
          widgetData: { compose: { draft: { ledgerRef: 'loop@t1', sessionId: CHAT } } },
          displayName: 'Drafted',
        });
        await typeInto(await page.view.findByDisplayValue(ANSWER), EDITS);
      });
      goneCode = code;
      const again = await openAgain(OTHER_CHAT, false);
      await waitFor(() => expect(again.view.getByLabelText('editor')).toHaveValue(TYPED));
      expect(composeTabs(again)).toHaveLength(1);
      expect(again.view.queryByText(NO_LONGER_THERE)).toBeNull();
      expect(copies()).not.toContain(CHAT);
      expect(copies()).not.toContain(FILE);
      expect(savesForTheChat()).toEqual([]);
      expect(JSON.stringify(tabsOf.get(OTHER_CHAT) ?? [])).not.toMatch(new RegExp(`${CHAT}|${FILE}|with edits`));
    }
  );

  it('what was typed into an upload of the chat does not open', async () => {
    await leaveAndLose(async page => {
      await page.open({
        widgetData: { compose: { upload: { sessionId: CHAT, sessionFileId: FILE } } },
        displayName: 'Letter',
      });
      await typeInto(await page.view.findByLabelText('editor'), '<p>Typed in the file</p>');
    });
    const again = await openAgain(OTHER_CHAT, false);
    expect(again.view.queryByLabelText('editor')).toBeNull();
    expect(copies()).not.toContain(CHAT);
    expect(copies()).not.toContain('Typed in the file');
  });

  it('text typed in a drafted answer of a chat that is still there opens with that answer', async () => {
    const page = await openWindow();
    await openAnswer(page);
    await type(page, EDITS);
    await page.goTo(null);
    await page.goTo(OTHER_CHAT);
    page.unmount();
    deleted.add(OTHER_CHAT);
    const again = await openAgain(THIRD_CHAT, false);
    await waitFor(() => expect(again.view.getByLabelText('editor')).toHaveValue(EDITS));
    expect(composeTabs(again)).toHaveLength(1);
    expect(tabsOf.get(THIRD_CHAT)).toMatchObject([
      { widgetData: { compose: { draft: { ledgerRef: 'loop@t1', sessionId: CHAT } } } },
    ]);
    expect(copies()).not.toContain(OTHER_CHAT);
  });

  /** A text that the Assistant drafted, in a page without a reference to a chat. */
  const openDraftedText = async (page: Window): Promise<void> => {
    await page.open({ widgetData: { compose: { draft: { html: ANSWER, fileName: 'Draft response' } } }, displayName: 'Compose' });
    await waitFor(() => expect(page.view.getByLabelText('editor')).toHaveValue(ANSWER));
  };

  it('a drafted text without a reference opens only when the person typed in it', async () => {
    await leaveAndLose(openDraftedText);
    expect(copies()).toContain('Synthetic answer');
    const untouched = await openAgain(OTHER_CHAT, false);
    expect(composeTabs(untouched)).toHaveLength(0);
    expect(copies()).not.toContain('Synthetic answer');
    untouched.unmount();

    deleted.clear();
    mockSession.chatSessionId = CHAT;
    await leaveAndLose(async page => {
      await openDraftedText(page);
      await type(page, EDITS);
    });
    const typed = await openAgain(OTHER_CHAT, false);
    await waitFor(() => expect(typed.view.getByLabelText('editor')).toHaveValue(EDITS));
    expect(composeTabs(typed)).toHaveLength(1);
  });

  it('a text without a mark stays when the draft store can have let it go', async () => {
    await leaveAndLose(openDraftedText);
    for (let n = 0; n < MAX_RETAINED_DRAFTS; n += 1) saveComposeDraft(`other-${n}`, '<p>Other</p>');
    const again = await openAgain(OTHER_CHAT, false);
    await waitFor(() => expect(again.view.getByLabelText('editor')).toHaveValue(ANSWER));
  });

  if (entityContext) {
    it('text typed in a blank page after the server had confirmed a text of it opens with that text', async () => {
      await leaveAndLose(async page => {
        await openBlankPage(page);
        await type(page, TYPED);
      });
      // The chat is still there: the page that is loaded again stores the text.
      deleted.clear();
      const loaded = await openWindow();
      await waitFor(() => expect(loaded.view.getByLabelText('editor')).toHaveValue(TYPED));
      await wait(500);
      expect(JSON.stringify(tabsOf.get(CHAT))).toContain('Typed by the person');
      expect(copies()).not.toContain('Typed by the person');
      const more = `${TYPED}<p>And more</p>`;
      await type(loaded, more);
      loaded.unmount();
      deleted.add(CHAT);

      const again = await openAgain(OTHER_CHAT, false);
      await waitFor(() => expect(again.view.getByLabelText('editor')).toHaveValue(more));
      expect(composeTabs(again)).toHaveLength(1);
      expect(copies()).not.toContain(CHAT);
    });
  }

  it('"Try again" on a tab of it says so once, and leaves no copy with the chat', async () => {
    const page = await openWindow();
    await openBlankPage(page);
    await type(page, TYPED);
    tabsOf.set(CHAT, [
      { id: 'wstab-1-document-viewer', widgetType: 'document-viewer', widgetData: null, displayName: 'Viewer', state: 'try-again' },
    ]);
    const held = await reload(page);
    fireEvent.click(held.view.getByTestId('workspace-tab-wstab-1-document-viewer'));
    const button = await held.view.findByRole('button', { name: TRY_AGAIN });
    await wait(500);
    deleted.add(CHAT);
    mockFetch.mockClear();
    fireEvent.click(button);
    expect(await held.view.findByText('The conversation was deleted')).toBeInTheDocument();
    expect(copies()).toContain('Typed by the person');
    expect(copies()).not.toContain(CHAT);
    expect(savesForTheChat()).toHaveLength(1);
    await held.open({ widgetType: 'document-viewer', widgetData: { documentId: FILE }, displayName: 'Viewer' });
    await wait(500);
    expect(savesForTheChat()).toHaveLength(1);
  });

  it('a chat that is returned again gets the changes of its tabs', async () => {
    deleted.add(CHAT);
    const page = await openAgain(OTHER_CHAT, false);
    deleted.clear();
    await page.goTo(CHAT);
    await page.open({ widgetType: 'document-viewer', widgetData: { documentId: FILE }, displayName: 'Viewer' });
    await waitFor(() => expect(JSON.stringify(tabsOf.get(CHAT) ?? [])).toContain(FILE));
  });

  it('a chat that is not answered about does not hold the next one back', async () => {
    await leaveAndLose(async page => {
      await openBlankPage(page);
      await type(page, TYPED);
    });
    holdGone = new Promise<void>(() => undefined);
    const page = await openWindow();
    await page.goTo(OTHER_CHAT);
    await page.open({ widgetType: 'document-viewer', widgetData: { documentId: FILE }, displayName: 'Viewer' });
    await waitFor(() => expect(JSON.stringify(tabsOf.get(OTHER_CHAT) ?? [])).toContain(FILE), { timeout: 10_000 });
  });

  it('a 404 that does not say that the chat is gone leaves the text with its chat', async () => {
    await leaveAndLose(async page => {
      await openBlankPage(page);
      await type(page, TYPED);
    });
    goneCode = undefined;
    const again = await openAgain(OTHER_CHAT, false);
    expect(again.view.queryByLabelText('editor')).toBeNull();
    expect(copies()).toContain(CHAT);
  });
});
