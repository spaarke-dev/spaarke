/**
 * ComposeWorkspace.draftAutosave.test.tsx — FR-03 (spaarkeai-compose-r7 task 040)
 *
 * Verifies the CLIENT-ONLY draft-safe autosave seam end-to-end at the workspace level:
 *   1. A dirty born-in-editor doc auto-drafts to localStorage on the ~15s tick — keyed by the
 *      task-010 logical id — and does NOT hit the BFF (NFR-03: no create-on-save / save / persist).
 *   2. On reopen with NO real mount door, a persisted draft is recovered into the editor (populated,
 *      not the blank empty-state), reusing the recovered logical id.
 *   3. A real mount door (stored-document) WINS — recovery never clobbers a loaded server doc.
 *
 * CI-only, same seam-isolation as ComposeWorkspace.draftSeed.test.tsx (`@spaarke/auth` is
 * workspace-resolved). Pure store mechanics (save/get/clear/match-gating/corruption) are covered
 * standalone by composeDraftStore.test.ts.
 */

import * as React from 'react';
import { cleanup, fireEvent, render, screen, act, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { composeDraftKey, saveComposeDraft, getComposeDraft } from './composeDraftStore';
import { draftsOfTab, persistActiveComposeLogicalId } from './composeIdentity';
import { ComposeDraftTabContext, ComposeUnsavedWorkContext } from '../context/composeDraftTab';
import { signInAs } from '../__tests__/helpers/signedInPerson';

if (typeof (globalThis as { ResizeObserver?: unknown }).ResizeObserver === 'undefined') {
  (globalThis as { ResizeObserver?: unknown }).ResizeObserver = class {
    observe(): void {}
    unobserve(): void {}
    disconnect(): void {}
  };
}

const authenticatedFetchMock = jest.fn();
jest.mock('@spaarke/auth', () => ({
  authenticatedFetch: (...args: unknown[]) => authenticatedFetchMock(...args),
  ApiError: jest.requireActual('@spaarke/auth').ApiError,
  useAuth: () => ({
    isAuthenticated: true,
    getAccessToken: async () => 'test-token',
    authenticatedFetch: (...args: unknown[]) => authenticatedFetchMock(...args),
    tenantId: 'test-tenant',
    logout: jest.fn(),
  }),
}));

jest.mock('@spaarke/ai-widgets/events', () => ({
  useDispatchPaneEvent: () => jest.fn(),
  usePaneEvent: () => undefined,
}));

jest.mock('./hooks', () => ({
  useComposeBroadcastChannel: () => ({ postFocusMe: jest.fn(), postForceClosed: jest.fn() }),
  useComposeCheckoutLifecycle: () => ({ forceCloseAndAcquire: jest.fn(), discardAndCancel: jest.fn() }),
  useComposeHeartbeatGate: () => undefined,
}));

jest.mock('./ComposeToolbar', () => ({
  ComposeToolbar: () => <div data-testid="compose-toolbar-stub" />,
}));
jest.mock('./ComposeSaveNameDialog', () => ({
  ...jest.requireActual('./ComposeSaveNameDialog'),
  ComposeSaveNameDialog: ({ open, onSubmit }: { open: boolean; onSubmit: (name: string) => void }) =>
    open ? <button onClick={() => onSubmit('Synthetic.docx')}>confirm name</button> : null,
}));

// ComposeEditor stub: dirty + a distinctive getDraftHtml() the autosave tick snapshots; captures the
// initialHtml it is handed (the recovery-populated signal).
const editorProps: { initialHtml: string | null | undefined; hasUnsavedEdits?: boolean } = { initialHtml: undefined };
const DRAFT_HTML = '<p>autosaved working draft body</p>';
/** What the person has typed so far. */
const typed: { html: string; isDirty: boolean; loaded?: string } = { html: DRAFT_HTML, isDirty: true };
let editorMounts = 0;
jest.mock('./ComposeEditor', () => {
  const ReactLib = require('react');
  return {
    ComposeEditor: ReactLib.forwardRef(
      (
        props: {
          initialHtml?: string | null;
          onDirtyChange?: (d: boolean) => void;
          onSave?: () => void;
          hasUnsavedEdits?: boolean;
        },
        ref: React.Ref<unknown>
      ) => {
        editorProps.initialHtml = props.initialHtml;
        editorProps.hasUnsavedEdits = props.hasUnsavedEdits;
        ReactLib.useEffect(() => {
          editorMounts += 1;
          props.onDirtyChange?.(true);
        }, []);
        ReactLib.useImperativeHandle(ref, () => ({
          isDirty: () => typed.isDirty,
          getDraftHtml: () => typed.html,
          getLoadedHtml: () => typed.loaded,
          replaceDraftHtml: (html: string) => {
            typed.html = html;
            return true;
          },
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
          <>
            <button onClick={props.onSave}>save</button>
            <div data-testid="compose-editor-stub" dangerouslySetInnerHTML={{ __html: props.initialHtml ?? '' }} />
          </>
        );
      }
    ),
  };
});

// eslint-disable-next-line import/first
import { ComposeWorkspace } from './ComposeWorkspace';
import { httpError } from '../__tests__/helpers/httpError';

type Props = Partial<React.ComponentProps<typeof ComposeWorkspace>>;

const unsavedWork: boolean[] = [];
/** The logical id of the draft in the editor, as the host was told last. */
let shownDraftId: string | undefined;
const reportUnsavedWork = (hasUnsavedWork: boolean, id?: string): void => {
  unsavedWork.push(hasUnsavedWork);
  shownDraftId = id;
};

const workspace = (props: Props = {}, tab: string | null = 'tab-1', report = reportUnsavedWork) => (
  <FluentProvider theme={webLightTheme}>
    <ComposeUnsavedWorkContext.Provider value={report}>
      <ComposeDraftTabContext.Provider value={tab}>
        <ComposeWorkspace bffBaseUrl="https://bff.example.test" driveId="" tenantId="tenant-1" {...props} />
      </ComposeDraftTabContext.Provider>
    </ComposeUnsavedWorkContext.Provider>
  </FluentProvider>
);

function renderWorkspace(props: Props = {}, tab: string | null = 'tab-1') {
  return render(workspace(props, tab));
}

/** BFF calls that would mean the draft touched the server (NFR-03 forbids this on autosave). */
const persistenceCalls = () =>
  authenticatedFetchMock.mock.calls.filter(([u]) =>
    ['create-on-save', '/save', '/upload', '/persist'].some(frag => String(u).includes(frag))
  );

beforeEach(() => {
  window.localStorage.clear();
  window.sessionStorage.clear();
  signInAs('person-1');
  authenticatedFetchMock.mockReset();
  // Born-in-editor mounts arm a harmless read-only compose-outputs GET probe — resolve it benignly.
  authenticatedFetchMock.mockRejectedValue(httpError(404));
  editorProps.initialHtml = undefined;
  Object.assign(typed, { html: DRAFT_HTML, isDirty: true, loaded: undefined });
  editorMounts = 0;
  unsavedWork.length = 0;
});

afterEach(() => {
  jest.useRealTimers();
});

describe('ComposeWorkspace — FR-03 draft-safe autosave (client-only)', () => {
  it('auto-drafts a dirty doc to localStorage on the ~15s tick and NEVER writes to the BFF', () => {
    jest.useFakeTimers();
    act(() => {
      renderWorkspace({ initialDraftRef: { html: '<p>seed</p>' } });
    });
    // Born-in-editor inline mount is synchronous → editor is present.
    expect(screen.getByTestId('compose-editor-stub')).toBeInTheDocument();
    // Nothing persisted before the first tick.
    expect(draftsOfTab('tab-1')).toEqual([]);

    act(() => {
      jest.advanceTimersByTime(15000);
    });

    // A draft was written, keyed by the logical id that is noted for the tab.
    const [draft] = draftsOfTab('tab-1');
    expect(draft.html).toBe(DRAFT_HTML);
    expect(getComposeDraft(draft.logicalId)?.html).toBe(DRAFT_HTML);

    // NFR-03: the autosave tick never created an SPE version / hit a persistence endpoint.
    expect(persistenceCalls()).toHaveLength(0);
  });

  it('tells its host each time the text of the tab was written, when the text is there to be read', async () => {
    jest.useFakeTimers();
    const written: Array<string | undefined> = [];
    const report = (hasUnsavedWork: boolean): void => {
      if (hasUnsavedWork) written.push(draftsOfTab('tab-1')[0]?.html);
    };
    render(workspace({ initialDraftRef: { html: '<p>seed</p>' } }, 'tab-1', report));
    await act(() => jest.advanceTimersByTimeAsync(0));
    written.length = 0;
    await act(() => jest.advanceTimersByTimeAsync(15000));
    expect(written).toEqual([DRAFT_HTML]);
    typed.html = '<p>typed on</p>';
    window.dispatchEvent(new Event('beforeunload', { cancelable: true }));
    expect(written).toEqual([DRAFT_HTML, '<p>typed on</p>']);
    typed.isDirty = false;
    await act(() => jest.advanceTimersByTimeAsync(15000));
    expect(written).toHaveLength(2);
  });

  const NOTES_KEY = 'spaarke.compose.activeDraftId';
  it.each([
    [
      'the person is known only after the editor has opened',
      () => {
        signInAs(null);
        return () => signInAs('person-1');
      },
    ],
    [
      'the storage takes no note when the editor opens',
      () => {
        const write = Storage.prototype.setItem;
        const full = jest.spyOn(Storage.prototype, 'setItem').mockImplementation(function (this: Storage, key, value) {
          if (key.startsWith(NOTES_KEY)) throw new Error('full');
          write.call(this, key, value);
        });
        return () => full.mockRestore();
      },
    ],
  ])('ties the autosaved text to its tab when %s', (_name, begin) => {
    jest.useFakeTimers();
    const end = begin();
    let unmount!: () => void;
    act(() => {
      ({ unmount } = renderWorkspace({ initialDraftRef: { html: '<p>seed</p>' } }));
    });
    end();
    expect(draftsOfTab('tab-1')).toEqual([]);
    act(() => {
      jest.advanceTimersByTime(15000);
    });
    expect(draftsOfTab('tab-1').map(draft => draft.html)).toEqual([DRAFT_HTML]);
    typed.isDirty = false;
    unmount();
    act(() => {
      renderWorkspace({ initialDraftRef: { html: '<p>seed</p>' } });
    });
    expect(editorProps.initialHtml).toBe(DRAFT_HTML);
  });

  it('recovers a persisted draft into the editor on reopen with no real mount door', () => {
    // Simulate a prior session's crash: an active draft id + its content are in storage.
    persistActiveComposeLogicalId('lid-recover-1', 'tab-1');
    saveComposeDraft('lid-recover-1', '<p>recovered from a prior crash</p>', 'My Draft.docx');

    act(() => {
      renderWorkspace(); // NO initial doc/upload/draft ref → recovery owns the mount
    });

    // Editor mounts POPULATED with the recovered draft body (not the blank empty-state).
    expect(screen.getByTestId('compose-editor-stub')).toBeInTheDocument();
    expect(editorProps.initialHtml).toBe('<p>recovered from a prior crash</p>');
  });

  const SEED: Props = { initialDraftRef: { html: '<p>seed</p>' } };
  const OTHER_SEED: Props = { initialDraftRef: { html: '<p>another seed</p>' } };
  const LEDGER_SEED: Props = { initialDraftRef: { ledgerRef: 'b1@t1', sessionId: 'session-1' } };
  const UPLOAD: Props = { initialUploadRef: { sessionId: 'session-1', sessionFileId: 'file-1', fileName: 'x.docx' } };

  const SAVED = {
    documentRecordId: 'doc-1',
    documentSpeId: 'item-1',
    driveId: 'drive-1',
    versionId: 'v1',
    eTag: 'e1',
    size: 1,
  };
  let canSave = false;
  let holdSave: Promise<void> | null = null;
  beforeEach(() => {
    canSave = false;
    holdSave = null;
  });

  async function click(name: string): Promise<void> {
    fireEvent.click(screen.getByRole('button', { name }));
    await act(() => jest.advanceTimersByTimeAsync(0));
  }
  async function save(): Promise<void> {
    canSave = true;
    await click('save');
    await click('confirm name');
  }

  /** The server has the drafted text and the uploaded file, and saves documents. */
  function answerSeeds(): void {
    authenticatedFetchMock.mockImplementation(async (url: string) => {
      if (url.endsWith('/compose-outputs'))
        return { ok: true, json: async () => [{ key: 'b1@t1', payload: { body_html: '<p>drafted by AI</p>' } }] };
      if (url.endsWith('/compose/upload')) return { ok: true, json: async () => ({ content: '', fileName: 'x.docx' }) };
      if (canSave && url.endsWith('/create-on-save')) {
        if (holdSave) await holdSave;
        return { ok: true, json: async () => SAVED };
      }
      throw httpError(404);
    });
  }

  /** Work in an editor until the draft is written, then leave the page. */
  async function writeDraftIn(tab: string | null, props: Props = SEED): Promise<void> {
    jest.useFakeTimers();
    const { unmount } = renderWorkspace(props, tab);
    await act(() => jest.advanceTimersByTimeAsync(0));
    await act(() => jest.advanceTimersByTimeAsync(15000));
    unmount();
    editorProps.initialHtml = undefined;
  }

  it.each([
    ['an inline draft', SEED],
    ['a draft of the session', LEDGER_SEED],
    ['nothing', {}],
  ])('gives a tab that is opened with %s again the text written in it', async (_name, props) => {
    answerSeeds();
    if (Object.keys(props).length === 0) {
      persistActiveComposeLogicalId('lid-blank', 'tab-1');
      saveComposeDraft('lid-blank', '<p>first</p>');
    }
    await writeDraftIn('tab-1', props);
    renderWorkspace(props, 'tab-1');
    await act(() => jest.advanceTimersByTimeAsync(0));
    expect(editorProps.initialHtml).toBe(DRAFT_HTML);
    expect(screen.queryByTestId('compose-tab-draft-notice')).toBeNull();
  });

  describe('text that was written in a drafted answer of a session', () => {
    let row: { payload: { body_html: string } | null; state?: string } | Error;
    const DRAFTED = { payload: { body_html: '<p>drafted by AI</p>' } };
    const UNAVAILABLE = 'This content is no longer available to you';
    const TRY_AGAIN = 'This content could not be loaded just now';
    beforeEach(() => {
      answerSeeds();
      const answer = authenticatedFetchMock.getMockImplementation()!;
      row = DRAFTED;
      authenticatedFetchMock.mockImplementation(async (url: string) => {
        if (!url.endsWith('/compose-outputs')) return answer(url);
        if (row instanceof Error) throw row;
        return { ok: true, json: async () => [{ key: 'b1@t1', ...row }] };
      });
    });
    const openTab = async (props: Props): Promise<void> => {
      renderWorkspace(props, 'tab-1');
      await act(() => jest.advanceTimersByTimeAsync(0));
    };

    it.each([
      ['is not available', { payload: null, state: 'unavailable' }, UNAVAILABLE],
      ['cannot be loaded just now', { payload: null, state: 'try-again' }, TRY_AGAIN],
      ['is not answered for', httpError(503), TRY_AGAIN],
      ['is not reached', new TypeError('Failed to fetch'), TRY_AGAIN],
    ])('is not shown or mentioned while the answer %s, and stays', async (_name, held, message) => {
      await writeDraftIn('tab-1', LEDGER_SEED);
      row = held;
      await openTab(LEDGER_SEED);
      expect(editorProps.initialHtml).toBeUndefined();
      expect(screen.getByText(new RegExp(message))).toBeInTheDocument();
      expect(screen.queryByTestId('compose-tab-draft-notice')).toBeNull();
      expect(draftsOfTab('tab-1')).toHaveLength(1);
      if (message === TRY_AGAIN) {
        row = DRAFTED;
        await click('Try again');
        expect(editorProps.initialHtml).toBe(DRAFT_HTML);
      }
    });

    it.each([
      ['another text', OTHER_SEED],
      ['nothing', {}],
    ])('is offered in a tab that is opened with %s only while the answer is available', async (_name, props) => {
      const WRITTEN = '<p>written in the answer</p>';
      typed.html = WRITTEN;
      await writeDraftIn('tab-1', LEDGER_SEED);
      typed.html = DRAFT_HTML;
      row = { payload: null, state: 'unavailable' };
      await openTab(props);
      expect(screen.queryByTestId('compose-tab-draft-notice')).toBeNull();
      expect(editorProps.initialHtml).not.toBe(WRITTEN);
      cleanup();

      row = DRAFTED;
      await openTab(props);
      expect(editorProps.initialHtml).not.toBe(WRITTEN);
      // The answer is asked for once more before the text is shown.
      row = { payload: null, state: 'unavailable' };
      await click('Open it');
      expect(editorProps.initialHtml).not.toBe(WRITTEN);
      expect(screen.getByTestId('compose-tab-draft-notice')).toHaveTextContent(UNAVAILABLE);
      expect(screen.queryByRole('button', { name: 'Open it' })).toBeNull();
      cleanup();

      row = DRAFTED;
      await openTab(props);
      await click('Open it');
      expect(editorProps.initialHtml).toBe(WRITTEN);
    });

    it('is asked for once at a time, and is not offered any more when the session is gone', async () => {
      await writeDraftIn('tab-1', LEDGER_SEED);
      await openTab(OTHER_SEED);
      let refuse = (): void => undefined;
      authenticatedFetchMock.mockClear();
      authenticatedFetchMock.mockImplementation(
        () => new Promise((_, reject) => (refuse = () => reject(httpError(404))))
      );
      await click('Open it');
      await click('Open it');
      expect(authenticatedFetchMock).toHaveBeenCalledTimes(1);
      await act(async () => refuse());
      expect(screen.getByTestId('compose-tab-draft-notice')).toHaveTextContent(UNAVAILABLE);
      expect(screen.queryByRole('button', { name: 'Open it' })).toBeNull();
      expect(editorProps.initialHtml).toBe('<p>another seed</p>');
    });
  });

  it('mounts an uploaded file itself, and offers the text written in it as one without its formatting', async () => {
    answerSeeds();
    await writeDraftIn('tab-1', UPLOAD);
    const uploads = () => authenticatedFetchMock.mock.calls.filter(([url]) => String(url).endsWith('/compose/upload'));
    renderWorkspace(UPLOAD, 'tab-1');
    await act(() => jest.advanceTimersByTimeAsync(0));
    expect(uploads()).toHaveLength(2);
    expect(editorProps.initialHtml).toBeNull();
    expect(screen.getByText(/does not keep the file's original formatting/)).toBeInTheDocument();

    typed.isDirty = false;
    await click('Open it');
    expect(editorProps.initialHtml).toBe(DRAFT_HTML);
    expect(
      screen.getByText(/Save it as a document to keep it. It does not keep the file's original formatting/)
    ).toBeInTheDocument();

    await click('Go back');
    expect(uploads()).toHaveLength(3);
    expect(editorProps.initialHtml).toBeNull();
    expect(screen.getByRole('button', { name: 'Open it' })).toBeInTheDocument();
  });

  it('keeps what is typed in an uploaded file when an earlier text is opened, and offers every one', async () => {
    answerSeeds();
    await writeDraftIn('tab-1', UPLOAD);
    renderWorkspace(UPLOAD, 'tab-1');
    await act(() => jest.advanceTimersByTimeAsync(0));
    typed.html = '<p>typed again in the file</p>';
    await click('Open it');
    typed.isDirty = false;
    await click('Open it'); // the other one, from the notice of the opened text
    expect(editorProps.initialHtml).toBe('<p>typed again in the file</p>');
    await click('Go back');
    expect(screen.getAllByRole('button', { name: 'Open it' })).toHaveLength(2);
  });

  it('makes the tab the document when the text of its uploaded file is saved', async () => {
    answerSeeds();
    await writeDraftIn('tab-1', UPLOAD);
    const onDraftSaved = jest.fn();
    renderWorkspace({ ...UPLOAD, onDraftSaved }, 'tab-1');
    await act(() => jest.advanceTimersByTimeAsync(0));
    typed.isDirty = false;
    await click('Open it');
    onDraftSaved.mockClear();
    await save();
    expect(onDraftSaved).toHaveBeenCalledTimes(1);
    expect(screen.queryByTestId('compose-tab-draft-notice')).toBeNull();
  });

  it('keeps the drafted text the tab was opened with, not edited, when an earlier text is opened and saved', async () => {
    answerSeeds();
    await writeDraftIn('tab-1');
    const onDraftSaved = jest.fn();
    renderWorkspace({ ...OTHER_SEED, onDraftSaved }, 'tab-1');
    Object.assign(typed, { html: '<p>another seed</p>', isDirty: false });
    await click('Open it');
    expect(draftsOfTab('tab-1').map(draft => draft.html)).toContain('<p>another seed</p>');

    authenticatedFetchMock.mockClear();
    typed.html = DRAFT_HTML;
    await save();
    expect(persistenceCalls()).toHaveLength(1);
    expect(onDraftSaved).not.toHaveBeenCalled(); // the tab still holds its own text
    expect(draftsOfTab('tab-1').map(draft => draft.html)).toEqual(['<p>another seed</p>']);
    expect(screen.getByText('It is saved as a document.')).toBeInTheDocument();
    await click('Go back');
    expect(editorProps.initialHtml).toBe('<p>another seed</p>');
  });

  it('keeps drafted text that is not edited when the open tab gets another one', () => {
    const { rerender } = renderWorkspace(SEED, 'tab-1');
    Object.assign(typed, { html: '<p>seed</p>', isDirty: false });
    rerender(workspace(OTHER_SEED, 'tab-1'));
    expect(draftsOfTab('tab-1').map(draft => draft.html)).toEqual(['<p>seed</p>']);
  });

  it('does not name the document of an earlier text for what the tab was given during the save', async () => {
    jest.useFakeTimers();
    answerSeeds();
    let finish = (): void => undefined;
    holdSave = new Promise(resolve => (finish = resolve));
    const onDraftSaved = jest.fn();
    const { rerender } = renderWorkspace({ ...SEED, onDraftSaved }, 'tab-1');
    await save();
    rerender(workspace({ ...OTHER_SEED, onDraftSaved }, 'tab-1'));
    finish();
    await act(() => jest.advanceTimersByTimeAsync(0));
    expect(onDraftSaved).not.toHaveBeenCalled();
    expect(editorProps.initialHtml).toBe('<p>another seed</p>');
  });

  it('says of the text of a file from the computer that its formatting is not in it, and that the file can be opened again', async () => {
    const { unmount } = renderWorkspace({}, 'tab-1');
    const file = new File(['x'], 'Synthetic.docx');
    fireEvent.change(screen.getByTestId('compose-workspace-browse-file-input'), { target: { files: [file] } });
    await screen.findByTestId('compose-editor-stub');
    expect(screen.queryByTestId('compose-tab-draft-notice')).toBeNull();
    act(() => void window.dispatchEvent(new Event('beforeunload', { cancelable: true })));
    unmount();

    renderWorkspace({}, 'tab-1');
    expect(editorProps.initialHtml).toBe(DRAFT_HTML);
    expect(
      screen.getByText(/does not keep the file's original formatting. You can open the file again/)
    ).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Go back' })).toBeNull();
  });

  it('keeps the written text and shows the new one as unsaved while the browser has no room', async () => {
    jest.useFakeTimers();
    renderWorkspace(SEED, 'tab-1');
    await act(() => jest.advanceTimersByTimeAsync(15000));
    typed.html = '<p>typed later</p>';
    const full = jest.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('full');
    });
    try {
      await act(() => jest.advanceTimersByTimeAsync(15000));
    } finally {
      full.mockRestore();
    }
    expect(draftsOfTab('tab-1').map(draft => draft.html)).toEqual([DRAFT_HTML]);
    expect(editorProps.hasUnsavedEdits).toBe(true);
    expect(unsavedWork[unsavedWork.length - 1]).toBe(true);
  });

  it('leaves a newer draft of the same tab on the tick, at an unload and at an unmount while nobody typed here', async () => {
    jest.useFakeTimers();
    persistActiveComposeLogicalId('lid-1', 'tab-1');
    saveComposeDraft('lid-1', DRAFT_HTML);
    typed.loaded = DRAFT_HTML;
    const { unmount } = renderWorkspace({}, 'tab-1');
    await act(() => jest.advanceTimersByTimeAsync(0));
    saveComposeDraft('lid-1', '<p>newer</p>');
    unsavedWork.length = 0;
    await act(() => jest.advanceTimersByTimeAsync(15000));
    expect(getComposeDraft('lid-1')?.html).toBe('<p>newer</p>');
    expect(unsavedWork).toEqual([true]);
    act(() => void window.dispatchEvent(new Event('beforeunload', { cancelable: true })));
    expect(getComposeDraft('lid-1')?.html).toBe('<p>newer</p>');
    unmount();
    expect(getComposeDraft('lid-1')?.html).toBe('<p>newer</p>');
    expect(persistenceCalls()).toHaveLength(0);
  });

  it('writes an edit beside a newer draft of the same tab', async () => {
    jest.useFakeTimers();
    persistActiveComposeLogicalId('lid-1', 'tab-1');
    saveComposeDraft('lid-1', DRAFT_HTML);
    typed.loaded = DRAFT_HTML;
    renderWorkspace({}, 'tab-1');
    await act(() => jest.advanceTimersByTimeAsync(0));
    saveComposeDraft('lid-1', '<p>newer</p>');
    typed.html = '<p>typed here</p>';
    await act(() => jest.advanceTimersByTimeAsync(15000));
    expect(getComposeDraft('lid-1')?.html).toBe('<p>newer</p>');
    expect(draftsOfTab('tab-1').map(draft => draft.html)).toEqual(
      expect.arrayContaining(['<p>typed here</p>', '<p>newer</p>'])
    );
    expect(draftsOfTab('tab-1').find(({ logicalId }) => logicalId === shownDraftId)?.html).toBe('<p>typed here</p>');
    expect(screen.getAllByRole('button', { name: 'Open it' })).toHaveLength(1);

    // It goes on under that id.
    typed.html = '<p>typed on</p>';
    await act(() => jest.advanceTimersByTimeAsync(15000));
    expect(draftsOfTab('tab-1').map(draft => draft.html)).toEqual(
      expect.arrayContaining(['<p>typed on</p>', '<p>newer</p>'])
    );
    expect(draftsOfTab('tab-1')).toHaveLength(2);
  });

  it('offers the newer text of an uploaded file that another window wrote, and leaves the file in the editor', async () => {
    answerSeeds();
    jest.useFakeTimers();
    renderWorkspace(UPLOAD, 'tab-1');
    await act(() => jest.advanceTimersByTimeAsync(0));
    await act(() => jest.advanceTimersByTimeAsync(15000));
    const [{ logicalId }] = draftsOfTab('tab-1');
    expect(screen.queryByTestId('compose-tab-draft-notice')).toBeNull();
    saveComposeDraft(logicalId, '<p>newer</p>');
    act(() => void window.dispatchEvent(new StorageEvent('storage', { key: composeDraftKey(logicalId) })));
    expect(editorProps.initialHtml).toBeNull();
    expect(typed.html).toBe(DRAFT_HTML);
    await click('Open it');
    expect(editorProps.initialHtml).toBe('<p>newer</p>');
    expect(draftsOfTab('tab-1').map(draft => draft.html)).toEqual(['<p>newer</p>']);
  });

  it('writes what was typed when the page is left', () => {
    renderWorkspace(SEED, 'tab-1');
    act(() => void window.dispatchEvent(new Event('beforeunload', { cancelable: true })));
    expect(draftsOfTab('tab-1').map(draft => draft.html)).toEqual([DRAFT_HTML]);
  });

  it('opens a tab with its upload or draft when nothing was written in it', async () => {
    typed.isDirty = false;
    await writeDraftIn('tab-1');
    renderWorkspace(SEED, 'tab-1');
    expect(editorProps.initialHtml).toBe('<p>seed</p>');
  });

  it('gives a tab the text written in that tab, and not the text of another tab', async () => {
    await writeDraftIn('tab-1');
    const { unmount } = renderWorkspace(SEED, 'tab-2');
    expect(editorProps.initialHtml).toBe('<p>seed</p>');
    typed.isDirty = false;
    unmount();

    renderWorkspace({}, 'tab-1');
    expect(editorProps.initialHtml).toBe(DRAFT_HTML);
  });

  it('gives a tab nothing of another person', async () => {
    await writeDraftIn('tab-1');
    signInAs('person-2');
    const { unmount } = renderWorkspace(SEED, 'tab-1');
    expect(editorProps.initialHtml).toBe('<p>seed</p>');
    typed.isDirty = false;
    unmount();
    renderWorkspace({}, 'tab-1');
    expect(screen.queryByTestId('compose-editor-stub')).toBeNull();
  });

  it('keeps no text while the person is not known', async () => {
    signInAs(null);
    await writeDraftIn('tab-1');
    expect(JSON.stringify({ ...window.localStorage, ...window.sessionStorage })).not.toContain('autosaved');
    renderWorkspace({}, 'tab-1');
    expect(screen.queryByTestId('compose-editor-stub')).toBeNull();
  });

  it('shows a tab that is opened with something else that, and opens the earlier text on request', async () => {
    await writeDraftIn('tab-1');
    renderWorkspace(OTHER_SEED, 'tab-1');
    expect(editorProps.initialHtml).toBe('<p>another seed</p>');
    expect(screen.getByText('This tab has more unsaved text')).toBeInTheDocument();

    // What is typed in the new document stays as well, and neither is saved as a document.
    typed.html = '<p>typed in the other one</p>';
    fireEvent.click(screen.getByRole('button', { name: 'Open it' }));
    expect(editorProps.initialHtml).toBe(DRAFT_HTML);

    typed.html = '<p>more of the earlier text</p>';
    fireEvent.click(screen.getByRole('button', { name: 'Go back' }));
    expect(editorProps.initialHtml).toBe('<p>typed in the other one</p>');
    expect(draftsOfTab('tab-1').map(draft => draft.html)).toContain('<p>more of the earlier text</p>');
    expect(persistenceCalls()).toHaveLength(1); // the page that writeDraftIn left
  });

  it('shows an open tab that gets another draft that, and keeps the text of the earlier one', () => {
    const { rerender } = renderWorkspace(SEED, 'tab-1');
    rerender(workspace(OTHER_SEED, 'tab-1'));
    expect(editorProps.initialHtml).toBe('<p>another seed</p>');
    expect(screen.getByText('This tab has more unsaved text')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Open it' }));
    expect(editorProps.initialHtml).toBe(DRAFT_HTML);
    expect(persistenceCalls()).toHaveLength(0);
  });

  it('keeps the editor when its draft has become a document', () => {
    const { rerender } = renderWorkspace(SEED, 'tab-1');
    rerender(
      workspace({ initialDocumentRef: { speDriveItemId: 'spe-1', fileName: 'x.docx' }, driveId: 'd-1' }, 'tab-1')
    );
    expect(editorMounts).toBe(1);
  });

  it('does not leave text that the browser cannot keep, and says so', async () => {
    await writeDraftIn('tab-1');
    renderWorkspace(OTHER_SEED, 'tab-1');
    typed.html = '<p>typed in the other one</p>';
    const full = jest.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('full');
    });
    try {
      fireEvent.click(screen.getByRole('button', { name: 'Open it' }));
    } finally {
      full.mockRestore();
    }
    expect(editorProps.initialHtml).toBe('<p>another seed</p>');
    expect(screen.getByText(/cannot be kept in this browser/)).toBeInTheDocument();
  });

  it('tells the host whether the editor holds work that is not saved', () => {
    const { unmount } = renderWorkspace({}, 'tab-1');
    expect(unsavedWork).toEqual([false]);
    unmount();
    unsavedWork.length = 0;
    const seeded = renderWorkspace(SEED, 'tab-1');
    expect(unsavedWork[unsavedWork.length - 1]).toBe(true);
    seeded.unmount();
    expect(unsavedWork[unsavedWork.length - 1]).toBe(false);
  });

  it('tells the host whether the tab has text that the editor does not show, and no longer once it is removed', async () => {
    await writeDraftIn('tab-1');
    const hasMoreText: (boolean | undefined)[] = [];
    const report = (_hasUnsavedWork: boolean, _id?: string, hasMore?: boolean): void => void hasMoreText.push(hasMore);
    const { unmount } = render(workspace(OTHER_SEED, 'tab-1', report));
    expect(hasMoreText[hasMoreText.length - 1]).toBe(true);
    unmount();
    expect(hasMoreText[hasMoreText.length - 1]).toBe(false);
  });

  it('tells the host which draft of the tab the editor shows, and none for a document', async () => {
    answerSeeds();
    await writeDraftIn('tab-1');
    const [{ logicalId: earlier }] = draftsOfTab('tab-1');
    renderWorkspace(OTHER_SEED, 'tab-1');
    await act(() => jest.advanceTimersByTimeAsync(15000));
    const own = draftsOfTab('tab-1').find(({ logicalId }) => logicalId !== earlier)!.logicalId;
    expect(shownDraftId).toBe(own);
    await click('Open it');
    expect(shownDraftId).toBe(earlier);
    await act(() => jest.advanceTimersByTimeAsync(15000));
    expect(shownDraftId).toBe(earlier);
    await save();
    expect(shownDraftId).toBeUndefined();
  });

  it('gives a host without tabs its text back in the same browser tab only', async () => {
    await writeDraftIn(null);
    const { unmount } = renderWorkspace(SEED, null);
    expect(editorProps.initialHtml).toBe(DRAFT_HTML);
    typed.isDirty = false;
    unmount();

    window.sessionStorage.clear();
    renderWorkspace({}, null);
    expect(screen.queryByTestId('compose-editor-stub')).toBeNull();
  });

  it('warns via beforeunload when there is unsaved work (FR-03 task 041 guard)', () => {
    act(() => {
      renderWorkspace({ initialDraftRef: { html: '<p>seed</p>' } }); // born-in-editor → unsaved (transient)
    });
    expect(screen.getByTestId('compose-editor-stub')).toBeInTheDocument();

    // A real browser unload with unsaved work must be canceled (native "leave?" prompt).
    const evt = new Event('beforeunload', { cancelable: true });
    act(() => {
      window.dispatchEvent(evt);
    });
    expect(evt.defaultPrevented).toBe(true);
  });

  it('does NOT recover when a real mount door (stored document) is present', async () => {
    persistActiveComposeLogicalId('lid-recover-2', 'tab-1');
    saveComposeDraft('lid-recover-2', '<p>should be ignored</p>');

    act(() => {
      renderWorkspace({ initialDocumentRef: { speDriveItemId: 'spe-1', fileName: 'stored.docx' }, driveId: 'drive-1' });
    });

    // The stored-document Load door owns the mount — it fetches; recovery deferred (non-destructive).
    await waitFor(() => expect(authenticatedFetchMock).toHaveBeenCalled());
    expect(editorProps.initialHtml).not.toBe('<p>should be ignored</p>');
  });
});
