/**
 * ComposeWorkspace.tabScopedActiveDoc.test.tsx — Wave 3 Parts 2 + 3.
 *
 * Part 2 (DEF-11 TEXT-path close): when ComposeWorkspace registers its active document with the host,
 * it threads the tab's `documentSessionId` (state.sessionId) so the server sets
 * ActiveDocument.DocumentSessionId → BindingCapabilityTool routes a typed revise/draft into THIS doc
 * session. Proven for the stored-host-document registration (the loaded sessionId).
 *
 * Part 3 (tab-scoped ActiveDocument): when a Compose tab becomes the ACTIVE workspace tab, the widget
 * re-registers its active document (most-recent-active-wins) via the SAME conduit — reusing the tab's
 * document session id. A non-Compose tab activation does NOT re-register.
 *
 * A tab in view that has no file to share (the empty start state, a load that failed, a document without file
 * bytes) withdraws the file registered before. A Browse pick that finishes after its tab left view registers
 * nothing.
 *
 * The action bridge is real; the spy is the host's active-document handler. A controllable `usePaneEvent`
 * mock lets a tab_change be injected deterministically.
 */

import * as React from 'react';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

if (typeof (globalThis as { ResizeObserver?: unknown }).ResizeObserver === 'undefined') {
  (globalThis as { ResizeObserver?: unknown }).ResizeObserver = class {
    observe(): void {}
    unobserve(): void {}
    disconnect(): void {}
  };
}

// ── Fetch boundary ──────────────────────────────────────────────────────────
const authenticatedFetchMock = jest.fn();
jest.mock('@spaarke/auth', () => ({
  // The REAL error class (pure, no MSAL): ComposeWorkspace branches on `err instanceof ApiError`, so the
  // thrown failures in this suite must be instances of the class the component imports.
  ApiError: jest.requireActual('@spaarke/auth').ApiError,
  authenticatedFetch: (...args: unknown[]) => authenticatedFetchMock(...args),
  useAuth: () => ({
    isAuthenticated: true,
    getAccessToken: async () => 'test-token',
    authenticatedFetch: (...args: unknown[]) => authenticatedFetchMock(...args),
    tenantId: 'test-tenant',
    logout: jest.fn(),
  }),
}));

// ── PaneEventBus — controllable usePaneEvent (every mounted workspace subscriber) ──
type WorkspaceHandler = (event: { type: string; widgetData?: unknown }) => void;
const mockWorkspaceHandlers = new Set<WorkspaceHandler>();
jest.mock('@spaarke/ai-widgets/events', () => ({
  useDispatchPaneEvent: () => jest.fn(),
  usePaneEvent: (channel: string, handler: WorkspaceHandler) => {
    const ReactLib = require('react');
    const latest = ReactLib.useRef(handler);
    latest.current = handler;
    ReactLib.useEffect(() => {
      if (channel !== 'workspace') return undefined;
      const subscriber: WorkspaceHandler = event => latest.current(event);
      mockWorkspaceHandlers.add(subscriber);
      return () => {
        mockWorkspaceHandlers.delete(subscriber);
      };
    }, [channel]);
  },
}));
function fireTabChange(event: { type: string; tabId?: string; widgetType?: string; widgetData?: unknown }): void {
  mockWorkspaceHandlers.forEach(handler => handler(event));
}

// ── The host's active-document handler — SPY ────────────────────────────────
const registerActiveDocumentSpy = jest.fn();

// ── Heavy workspace hooks — inert doubles ───────────────────────────────────
jest.mock('./hooks', () => ({
  useComposeBroadcastChannel: () => ({ postFocusMe: jest.fn(), postForceClosed: jest.fn() }),
  useComposeCheckoutLifecycle: () => ({ forceCloseAndAcquire: jest.fn(), discardAndCancel: jest.fn() }),
  useComposeHeartbeatGate: () => undefined,
}));

jest.mock('./ComposeToolbar', () => ({
  ComposeToolbar: () => <div data-testid="compose-toolbar-stub" />,
}));

/** The mounted editor's "Reload from source", for the load that fails after one that worked. */
const mockReload: { current?: () => void } = {};
jest.mock('./ComposeEditor', () => {
  const ReactLib = require('react');
  return {
    ComposeEditor: ReactLib.forwardRef((props: { onReloadFromSource?: () => void }, ref: React.Ref<unknown>) => {
      mockReload.current = props.onReloadFromSource;
      ReactLib.useImperativeHandle(ref, () => ({
        serialize: async () => new ArrayBuffer(0),
        getCounts: () => ({ characters: 0, words: 0 }),
        isDirty: () => false,
        materializeComposeDraft: () => undefined,
        materializePendingRedline: () => 'applied',
      }));
      return <div data-testid="compose-editor-stub" />;
    }),
  };
});

// eslint-disable-next-line import/first
import { ComposeWorkspace } from './ComposeWorkspace';
// eslint-disable-next-line import/first
import { ComposeActionBridgeProvider, useRegisterComposeActiveDocumentHandler } from '../context/composeActionBridge';
import { httpError } from '../__tests__/helpers/httpError';

function Host(): null {
  useRegisterComposeActiveDocumentHandler(registerActiveDocumentSpy);
  return null;
}

function inShell(children: React.ReactNode): React.JSX.Element {
  return (
    <FluentProvider theme={webLightTheme}>
      <ComposeActionBridgeProvider>
        <Host />
        {children}
      </ComposeActionBridgeProvider>
    </FluentProvider>
  );
}

type WorkspaceProps = React.ComponentProps<typeof ComposeWorkspace>;

const storedDoc: Partial<WorkspaceProps> = {
  initialSessionId: 'sess-doc-1',
  initialDocumentRef: { speDriveItemId: 'spe-item-1', sprkDocumentId: 'doc-guid-1', fileName: 'CIPO.docx' },
};

function workspace(props: Partial<WorkspaceProps>): React.JSX.Element {
  return <ComposeWorkspace bffBaseUrl="https://bff.example.test" driveId="drive-1" tenantId="tenant-1" {...props} />;
}

function renderStoredDoc() {
  return render(inShell(workspace(storedDoc)));
}

/** Two kept-mounted Compose tabs: the stored file in `tab-a`, `other` in `tab-b` (opened with the second render). */
function twoTabs(activeTab: 'tab-a' | 'tab-b', other: Partial<WorkspaceProps> | null): React.JSX.Element {
  return inShell(
    <>
      <div key="tab-a">
        {workspace({ ...storedDoc, workspaceTabId: 'tab-a', isActiveTab: activeTab === 'tab-a' })}
      </div>
      {other ? (
        <div key="tab-b">{workspace({ ...other, workspaceTabId: 'tab-b', isActiveTab: activeTab === 'tab-b' })}</div>
      ) : null}
    </>
  );
}

/** What reached the host: a registration by file name, or a withdrawal, which names no file. */
const sent = () =>
  registerActiveDocumentSpy.mock.calls.map(([info]) =>
    info.visible === false ? 'withdraw' : (info.fileName as string)
  );
const withdrawals = () => sent().filter(call => call === 'withdraw');
const settle = () => new Promise(r => setTimeout(r, 0));

function stubStoredDocumentLoad(): void {
  authenticatedFetchMock.mockImplementation((url: string) => {
    if (String(url).includes('/api/compose/documents/') && !String(url).includes('/save')) {
      return Promise.resolve({
        ok: true,
        status: 200,
        json: async () => ({
          documentSpeId: 'spe-item-1',
          driveId: 'drive-1',
          sessionId: 'sess-doc-1',
          documentRecordId: 'doc-guid-1',
          content: 'YWJj',
          eTag: 'etag-1',
          fileName: 'CIPO.docx',
          size: 3,
        }),
      });
    }
    return Promise.reject(httpError(404));
  });
}

beforeEach(() => {
  authenticatedFetchMock.mockReset();
  registerActiveDocumentSpy.mockReset();
  mockWorkspaceHandlers.clear();
});

describe('ComposeWorkspace — Wave 3 Part 2: registration threads the tab document session id', () => {
  it('passes documentSessionId (the loaded session id) to the active-document registrar', async () => {
    stubStoredDocumentLoad();
    renderStoredDoc();

    await waitFor(() => expect(screen.getByTestId('compose-editor-stub')).toBeInTheDocument());
    await waitFor(() => expect(registerActiveDocumentSpy).toHaveBeenCalledTimes(1));

    const arg = registerActiveDocumentSpy.mock.calls[0][0];
    expect(arg.fileName).toBe('CIPO.docx');
    expect(arg.documentSessionId).toBe('sess-doc-1');
  });
});

describe('ComposeWorkspace — Wave 3 Part 3: tab-scoped re-registration on tab_change', () => {
  it('re-registers this document when its Compose tab becomes active (most-recent-active-wins)', async () => {
    stubStoredDocumentLoad();
    renderStoredDoc();

    await waitFor(() => expect(registerActiveDocumentSpy).toHaveBeenCalledTimes(1));

    // A Compose tab becomes active → re-register with the same document session id.
    fireTabChange({ type: 'tab_change', widgetData: { layoutName: 'Compose', compose: { upload: {} } } });

    await waitFor(() => expect(registerActiveDocumentSpy).toHaveBeenCalledTimes(2));
    expect(registerActiveDocumentSpy.mock.calls[1][0].documentSessionId).toBe('sess-doc-1');
    expect(registerActiveDocumentSpy.mock.calls[1][0].sourceDocumentId).toBe('spe-item-1');
  });

  it('re-registers when the DIRECT "compose" widget tab becomes active by widgetType alone (spaarkeai-compose-r2)', async () => {
    stubStoredDocumentLoad();
    renderStoredDoc();

    await waitFor(() => expect(registerActiveDocumentSpy).toHaveBeenCalledTimes(1));

    // The first-class DIRECT Compose tab is recognized by widgetType — even when
    // the re-activation carries no compose seed / layoutName in widgetData.
    fireTabChange({ type: 'tab_change', widgetType: 'compose', widgetData: { source: 'compose-add-to-dms' } });

    await waitFor(() => expect(registerActiveDocumentSpy).toHaveBeenCalledTimes(2));
    expect(registerActiveDocumentSpy.mock.calls[1][0].documentSessionId).toBe('sess-doc-1');
  });

  it('does NOT re-register when a NON-Compose tab becomes active', async () => {
    stubStoredDocumentLoad();
    renderStoredDoc();

    await waitFor(() => expect(registerActiveDocumentSpy).toHaveBeenCalledTimes(1));

    fireTabChange({ type: 'tab_change', widgetData: { layoutName: 'Daily Briefing' } });

    // Give any effects a chance to (not) fire.
    await new Promise(r => setTimeout(r, 0));
    expect(registerActiveDocumentSpy).toHaveBeenCalledTimes(1);
  });
});

describe('ComposeWorkspace — a tab in view with no file to share withdraws the registered file', () => {
  const nothingToShare: [string, Partial<WorkspaceProps>][] = [
    ['the empty start state', {}],
    ['a blank or drafted page', { initialDraftRef: { html: '<p></p>', fileName: 'Untitled.docx' } }],
    [
      'a document that is not fully provisioned',
      { driveId: undefined, initialDocumentRef: { speDriveItemId: 'spe-item-2', fileName: 'Half.docx' } },
    ],
  ];

  it.each(nothingToShare)('withdraws the file once when %s comes into view', async (_case, other) => {
    stubStoredDocumentLoad();
    const { rerender } = render(twoTabs('tab-a', null));
    await waitFor(() => expect(sent()).toEqual(['CIPO.docx']));

    rerender(twoTabs('tab-b', other));

    await waitFor(() => expect(withdrawals()).toHaveLength(1));
    await settle();
    expect(sent()).toEqual(['CIPO.docx', 'withdraw']);
  });

  it('registers the file again when its tab comes back into view', async () => {
    stubStoredDocumentLoad();
    const { rerender } = render(twoTabs('tab-a', null));
    await waitFor(() => expect(sent()).toHaveLength(1));
    rerender(twoTabs('tab-b', {}));
    await waitFor(() => expect(withdrawals()).toHaveLength(1));

    fireTabChange({ type: 'tab_change', tabId: 'tab-a', widgetType: 'compose' });
    rerender(twoTabs('tab-a', {}));
    await settle();

    expect(sent()).toEqual(['CIPO.docx', 'withdraw', 'CIPO.docx']);
  });

  it('withdraws nothing when the tab coming into view loads a file of its own', async () => {
    stubStoredDocumentLoad();
    const { rerender } = render(twoTabs('tab-a', null));
    await waitFor(() => expect(sent()).toHaveLength(1));

    rerender(
      twoTabs('tab-b', {
        initialDocumentRef: { speDriveItemId: 'spe-item-1', sprkDocumentId: 'doc-guid-1', fileName: 'CIPO.docx' },
      })
    );

    await waitFor(() => expect(sent()).toHaveLength(2));
    await settle();
    expect(withdrawals()).toEqual([]);
  });

  it('sends nothing from a mount that is not told it is the active tab', async () => {
    stubStoredDocumentLoad();
    const pages = (withEmptyPage: boolean) =>
      inShell(
        <>
          <div key="file">{workspace(storedDoc)}</div>
          {withEmptyPage ? <div key="empty">{workspace({})}</div> : null}
        </>
      );
    const { rerender } = render(pages(false));
    await waitFor(() => expect(sent()).toHaveLength(1));

    rerender(pages(true));
    await settle();

    expect(withdrawals()).toEqual([]);
  });
});

describe('ComposeWorkspace — a load that failed', () => {
  const tab = (driveId: string) =>
    inShell(workspace({ ...storedDoc, driveId, workspaceTabId: 'tab-a', isActiveTab: true }));

  it('withdraws the file, and registers it again when a later load succeeds', async () => {
    stubStoredDocumentLoad();
    const { rerender } = render(tab('drive-1'));
    await waitFor(() => expect(sent()).toEqual(['CIPO.docx']));

    authenticatedFetchMock.mockImplementation(() => Promise.reject(httpError(500)));
    act(() => mockReload.current!());
    await screen.findByTestId('compose-workspace-error-empty');
    await waitFor(() => expect(sent()).toEqual(['CIPO.docx', 'withdraw']));

    stubStoredDocumentLoad();
    rerender(tab('drive-2'));

    await waitFor(() => expect(sent()).toEqual(['CIPO.docx', 'withdraw', 'CIPO.docx']));
  });
});

describe('ComposeWorkspace — a reload', () => {
  it('registers the file again when its tab left view and came back while it was loading', async () => {
    stubStoredDocumentLoad();
    const { rerender } = render(twoTabs('tab-a', null));
    await waitFor(() => expect(sent()).toEqual(['CIPO.docx']));
    const answerLoad = authenticatedFetchMock.getMockImplementation()!;
    let finishLoad: () => void = () => undefined;
    authenticatedFetchMock.mockImplementation((url: string) =>
      String(url).includes('/api/compose/documents/')
        ? new Promise(resolve => {
            finishLoad = () => resolve(answerLoad(url));
          })
        : answerLoad(url)
    );
    act(() => mockReload.current!());

    rerender(twoTabs('tab-b', {}));
    await waitFor(() => expect(sent()).toEqual(['CIPO.docx', 'withdraw']));
    fireTabChange({ type: 'tab_change', tabId: 'tab-a', widgetType: 'compose' });
    rerender(twoTabs('tab-a', {}));
    await act(async () => {
      finishLoad();
      await settle();
    });

    await waitFor(() => expect(sent()).toEqual(['CIPO.docx', 'withdraw', 'CIPO.docx']));
  });
});

describe('ComposeWorkspace — a Browse pick that finishes after its tab left view', () => {
  it('registers nothing, and registers the file when the tab comes back', async () => {
    let answerProjection: () => void = () => undefined;
    authenticatedFetchMock.mockImplementation((url: string) =>
      String(url).includes('/api/compose/project')
        ? new Promise(resolve => {
            answerProjection = () => resolve({ ok: true, status: 200, json: async () => ({}) });
          })
        : Promise.reject(httpError(404))
    );
    const tab = (isActiveTab: boolean) => inShell(workspace({ workspaceTabId: 'tab-a', isActiveTab }));
    const { rerender } = render(tab(true));
    await settle();
    registerActiveDocumentSpy.mockClear();

    fireEvent.change(screen.getByTestId('compose-workspace-browse-file-input'), {
      target: { files: [new File(['bytes'], 'picked.docx')] },
    });
    await waitFor(() =>
      expect(authenticatedFetchMock.mock.calls.some(([url]) => String(url).includes('/api/compose/project'))).toBe(true)
    );
    rerender(tab(false));
    await act(async () => {
      answerProjection();
      await settle();
    });

    await waitFor(() => expect(screen.getByTestId('compose-editor-stub')).toBeInTheDocument());
    expect(sent()).toEqual([]);

    rerender(tab(true));
    act(() => fireTabChange({ type: 'tab_change', tabId: 'tab-a', widgetType: 'compose' }));

    expect(sent()).toEqual(['picked.docx']);
  });
});
