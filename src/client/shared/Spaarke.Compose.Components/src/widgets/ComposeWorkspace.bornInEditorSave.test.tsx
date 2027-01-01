/**
 * ComposeWorkspace.bornInEditorSave.test.tsx — spaarkeai-compose-r4 task 039 (BUG A, born-in-editor 2nd save).
 *
 * THE NO-ERRORS BAR: a BORN-IN-EDITOR document (blank page / AI-draft — `initialDraftRef.html`, NO retained
 * `.docx` bytes) saved fine the FIRST time (create-on-save sends the full `contentModel`), but its SECOND
 * in-session save took the op-log/replace path with NO valid baseline and the server rejected it with a hard
 * 400 ("Provide the retained-original 'content' bytes, or … 'baselineVersionId' …"). Each failed save also
 * risked minting a duplicate record.
 *
 * THE FIX (this test guards it): `triggerSave`'s replace branch now uses the SAME `!state.docxBytes`
 * discriminant as the create path — a born-in-editor doc RE-AUTHORS via `{ contentModel }` on EVERY
 * in-session save, never entering the baseline-less op-log path. So we assert:
 *   1. the FIRST save is create-on-save carrying `contentModel` (no op-log);
 *   2. after the server rebinds the minted SPE id, the SECOND save hits the REPLACE url ({id}/save) and
 *      STILL carries `contentModel` — and carries NO `operationLog` / `baselineVersionId` (the exact
 *      combination that produced the 400).
 *
 * A LOADED doc's op-log/tracked path is unchanged — that REQ-2 invariant is guarded by the sibling
 * `ComposeWorkspace.saveOpLogPreservation.test.tsx` (a loaded doc still POSTs `operationLog`).
 *
 * ADR-038: a client behavior test at the save-orchestration seam; mocks the network at the `@spaarke/auth`
 * boundary + stubs a heavy child — NOT a banned `Mock<HttpMessageHandler>`/DI-registration/ctor test.
 */

import * as React from 'react';
import { render, screen, waitFor, act, fireEvent } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

// Fluent's MessageBar (the saveFailed error banner) uses ResizeObserver, which jsdom lacks.
if (typeof (globalThis as { ResizeObserver?: unknown }).ResizeObserver === 'undefined') {
  (globalThis as { ResizeObserver?: unknown }).ResizeObserver = class {
    observe(): void {}
    unobserve(): void {}
    disconnect(): void {}
  };
}

const CREATED_SPE_ID = 'spe-born-in-editor-1';
const CREATED_DRIVE_ID = 'bu-container-drive-1';
/** The distinctive content model the stubbed editor "builds" — the client sends it verbatim. */
const CONTENT_MODEL = { blocks: [{ kind: 'paragraph', runs: [{ text: 'Second in-session save.' }] }] };

// ── Fetch boundary (ADR-028): create-on-save → 200 (mints the SPE id); replace /save → 200 ──
const saveRequests: Array<{ url: string; body: Record<string, unknown> }> = [];
const authenticatedFetchMock = jest.fn(async (url: string, init?: RequestInit): Promise<Response> => {
  // First Save of a born-in-editor draft: the transient create-on-save route.
  if (url.includes('/api/compose/documents/create-on-save')) {
    saveRequests.push({ url, body: JSON.parse(String(init?.body ?? '{}')) as Record<string, unknown> });
    return {
      ok: true,
      status: 200,
      json: async () => ({
        documentSpeId: CREATED_SPE_ID,
        documentRecordId: 'sprk-doc-born-1',
        driveId: CREATED_DRIVE_ID,
        // create-on-save returns the drive-ITEM id as VersionId (not a real SPE version) — the exact
        // condition that made the op-log/baseline replace path unusable for a born-in-editor 2nd save.
        versionId: CREATED_SPE_ID,
        eTag: 'etag-1',
        size: 500,
        wasPromotedThisSave: true,
      }),
    } as unknown as Response;
  }
  // Second (and later) Save: the replace route, now carrying the minted SPE id in the path.
  if (url.includes('/api/compose/documents/') && url.includes('/save')) {
    saveRequests.push({ url, body: JSON.parse(String(init?.body ?? '{}')) as Record<string, unknown> });
    return {
      ok: true,
      status: 200,
      json: async () => ({
        documentSpeId: CREATED_SPE_ID,
        documentRecordId: 'sprk-doc-born-1',
        driveId: CREATED_DRIVE_ID,
        versionId: 'v-second',
        eTag: 'etag-2',
        size: 520,
        wasPromotedThisSave: false,
      }),
    } as unknown as Response;
  }
  // Session-ledger compose-outputs probe + everything else → benign 404.
  throw httpError(404);
});

jest.mock('@spaarke/auth', () => ({
  // The REAL error class (pure, no MSAL): ComposeWorkspace branches on `err instanceof ApiError`, so the
  // thrown failures in this suite must be instances of the class the component imports.
  ApiError: jest.requireActual('@spaarke/auth').ApiError,
  authenticatedFetch: (...args: unknown[]) => authenticatedFetchMock(...(args as [string, RequestInit?])),
  useAuth: () => ({
    isAuthenticated: true,
    getAccessToken: async () => 'test-token',
    authenticatedFetch: (...args: unknown[]) => authenticatedFetchMock(...(args as [string, RequestInit?])),
    tenantId: 'test-tenant',
    logout: jest.fn(),
  }),
}));

jest.mock('@spaarke/ui-components', () => ({
  // No signed-in person: the editor keeps no copy in the browser.
  personalStorage: () => null,
  useDocumentActions: () => ({ openInWeb: jest.fn(), openInDesktop: jest.fn(), isActing: false }),
  // r8 task 052 (FR-C05) — ComposeWorkspace also mounts <ConfirmModal/> unconditionally for the
  // stale-target "apply anyway?" question (controlled via its own `open` prop, same pattern as
  // SprkModal/SendEmailDialog above). A no-op stub keeps this mock complete.
  ConfirmModal: () => null,
  createXrmNavigationService: () => ({ openLookup: jest.fn() }),
  createXrmDataService: () => ({ retrieveRecord: jest.fn() }),
  // FR-14 (task 051) — ComposeWorkspace mounts <SendEmailDialog/> unconditionally (controlled via its
  // own `open` prop, mirroring ComposeConflictDialog); a no-op stub keeps this mock complete.
  SendEmailDialog: () => null,
  // Task 188: ComposeWorkspace builds the memo-email composer handlers from this factory.
  createXrmEmailComposeHandlers: () => ({}),
  // spaarke-modal-system task 040 — ComposeConflictDialog is re-based onto the shared
  // `SprkModal` shell (imported from `@spaarke/ui-components`) instead of a raw Fluent
  // `Dialog`, and is ALSO mounted unconditionally (controlled via its own `open` prop,
  // same pattern as SendEmailDialog above). A no-op stub keeps this mock complete —
  // without it, `SprkModal` resolves to `undefined` under this mock and React throws
  // "Element type is invalid" the moment `ComposeConflictDialog` renders.
  SprkModal: () => null,
  // Task 075 (FR-13) flake/breakage fix — ComposeWorkspace also mounts
  // <RichFilePreviewDialog/> once a document is promoted (`canPreviewDocument`), same
  // unconditional-mount-under-its-own-`open`-prop pattern as SendEmailDialog/SprkModal
  // above. A missing stub here resolved to `undefined` and threw the identical "Element
  // type is invalid" error the moment a promoted-document scenario rendered it.
  RichFilePreviewDialog: () => null,
  // UAT-03 (commit cdb1dbcb4) — ComposeWorkspace mounts <ComposeSaveNameDialog/> (a FormModal preset)
  // for the FIRST create-on-save of any never-persisted document, which is exactly what this suite
  // drives. Behavioral stub (open gate + children + submit) rather than a no-op: the test has to be
  // able to confirm the name, because nothing is POSTed until it does. Without the stub `FormModal`
  // resolves to `undefined` and React throws the same "Element type is invalid" as the three above.
  FormModal: (props: {
    open: boolean;
    onClose: () => void;
    onSubmit: () => void;
    title?: string;
    submitLabel?: string;
    submitDisabled?: boolean;
    busy?: boolean;
    children?: React.ReactNode;
  }) =>
    props.open ? (
      <div role="dialog" aria-label={props.title} data-testid="mock-form-modal">
        {props.children}
        <button
          onClick={props.onSubmit}
          disabled={props.busy || props.submitDisabled}
          data-testid="mock-form-modal-submit"
        >
          {props.submitLabel ?? 'Save'}
        </button>
      </div>
    ) : null,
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
jest.mock('./useComposeWordShuttle', () => ({
  useComposePullAnnotations: () => ({ pull: jest.fn() }),
  useComposeCheckChanges: () => ({ checkChanges: jest.fn() }),
  anchoredAnnotationsToPriorAnchors: () => [],
}));
jest.mock('./useComposeReanchor', () => ({
  useComposeReanchor: () => ({ summary: null, reanchor: jest.fn(), reset: jest.fn() }),
}));
jest.mock('./ComposeToolbar', () => ({
  ComposeToolbar: () => <div data-testid="compose-toolbar-stub" />,
}));

// ── ComposeEditor stub — a born-in-editor handle: dirty, no retained bytes, buildContentModel returns the
//    distinctive CONTENT_MODEL the client forwards on both saves. ──
const editorProps: { current: { onSave?: () => void; canSave?: boolean } } = { current: {} };
jest.mock('./ComposeEditor', () => {
  const ReactLib = require('react');
  return {
    ComposeEditor: ReactLib.forwardRef(
      (
        props: { onSave?: () => void; canSave?: boolean; onDirtyChange?: (d: boolean) => void },
        ref: React.Ref<unknown>
      ) => {
        editorProps.current = props;
        ReactLib.useEffect(() => {
          props.onDirtyChange?.(true);
        }, []);
        ReactLib.useImperativeHandle(ref, () => ({
          isDirty: () => true,
          serializeOperationLog: () => ({ orderedOps: [], baseVersion: null }),
          commitSaved: jest.fn(),
          getBaselineParaIdMap: () => [],
          getAnchoredComments: () => [],
          getRedlineAnnotations: () => [],
          hasPendingRedlines: () => false,
          buildContentModel: () => CONTENT_MODEL,
          getCounts: () => ({ characters: 0, words: 0 }),
        }));
        return <div data-testid="compose-editor-stub" />;
      }
    ),
  };
});

// Import AFTER mocks.
// eslint-disable-next-line import/first
import { ComposeWorkspace } from './ComposeWorkspace';
import { httpError } from '../__tests__/helpers/httpError';
import { ComposeActionBridgeProvider, useRegisterComposeSaveCompletedHandler } from '../context/composeActionBridge';

function renderWorkspace(props: Partial<React.ComponentProps<typeof ComposeWorkspace>> = {}) {
  return render(
    <FluentProvider theme={webLightTheme}>
      <ComposeWorkspace
        // Born-in-editor: inline draft html, NO stored-doc / upload ref → mountDraftHtml (no docxBytes).
        initialDraftRef={{ html: '<p>Born-in-editor draft.</p>', fileName: 'draft.docx' }}
        bffBaseUrl="https://bff.example.test"
        driveId=""
        tenantId="tenant-1"
        containerId="bu-container-1"
        {...props}
      />
    </FluentProvider>
  );
}

beforeEach(() => {
  authenticatedFetchMock.mockClear();
  saveRequests.length = 0;
  editorProps.current = {};
});

async function clickSave(): Promise<void> {
  await act(async () => {
    editorProps.current.onSave?.();
    await Promise.resolve();
    await Promise.resolve();
    await Promise.resolve();
  });
}

/**
 * UAT-03: the FIRST create-on-save of a never-persisted document is gated by the name modal —
 * `requestSave` opens it and posts nothing until it is confirmed. The modal seeds from the draft's
 * file name, so submit is already enabled.
 */
async function confirmSaveName(): Promise<void> {
  const submit = await screen.findByTestId('mock-form-modal-submit');
  await act(async () => {
    fireEvent.click(submit);
    await Promise.resolve();
    await Promise.resolve();
    await Promise.resolve();
  });
}

describe('ComposeWorkspace — born-in-editor 2nd save re-authors via contentModel (task 039 BUG A)', () => {
  it('first save is create-on-save with contentModel; second save hits replace and STILL sends contentModel (no op-log/baseline)', async () => {
    renderWorkspace();

    await waitFor(() => expect(screen.getByTestId('compose-editor-stub')).toBeInTheDocument());
    await waitFor(() => expect(editorProps.current.canSave).toBe(true));

    // ---- First save → create-on-save (name-gated, UAT-03) ----
    await clickSave();
    expect(saveRequests).toHaveLength(0);
    await confirmSaveName();
    await waitFor(() => expect(saveRequests).toHaveLength(1));

    expect(saveRequests[0].url).toContain('/api/compose/documents/create-on-save');
    expect(saveRequests[0].body.contentModel).toEqual(CONTENT_MODEL);
    expect(saveRequests[0].body.operationLog).toBeUndefined();

    // ---- Second save → replace path (the minted SPE id is now in the url). The first save cleared the
    //      dirty flag; invoking onSave() directly re-runs triggerSave (the editor handle still reports
    //      dirty) so we exercise the born-in-editor REPLACE branch. ----
    await clickSave();
    await waitFor(() => expect(saveRequests).toHaveLength(2));

    // It UPDATES the same item (replace url carries the minted SPE id — never a second create-on-save).
    expect(saveRequests[1].url).toContain(`/api/compose/documents/${CREATED_SPE_ID}/save`);
    expect(saveRequests[1].url).not.toContain('/create-on-save');
    // It re-authors via contentModel — NOT the baseline-less op-log path that produced the 400.
    expect(saveRequests[1].body.contentModel).toEqual(CONTENT_MODEL);
    expect(saveRequests[1].body.operationLog).toBeUndefined();
    expect(saveRequests[1].body.baselineVersionId).toBeUndefined();
  });

  it('tells the host once which document the draft was saved as', async () => {
    const onDraftSaved = jest.fn();
    renderWorkspace({ onDraftSaved });
    await waitFor(() => expect(editorProps.current.canSave).toBe(true));
    await clickSave();
    await confirmSaveName();
    await waitFor(() => expect(onDraftSaved).toHaveBeenCalledTimes(1));
    expect(onDraftSaved).toHaveBeenCalledWith(
      expect.objectContaining({
        sprkDocumentId: 'sprk-doc-born-1',
        speDriveItemId: CREATED_SPE_ID,
        speDriveId: CREATED_DRIVE_ID,
      })
    );

    await clickSave();
    await waitFor(() => expect(saveRequests).toHaveLength(2));
    expect(onDraftSaved).toHaveBeenCalledTimes(1);
  });

  it('reports a save to the host handler that was registered when it started', async () => {
    const atStart = jest.fn();
    const later = jest.fn();
    let registerLater: () => void = () => undefined;
    const Host = (): null => {
      const [handler, setHandler] = React.useState(() => atStart);
      registerLater = () => setHandler(() => later);
      useRegisterComposeSaveCompletedHandler(handler);
      return null;
    };
    const answer = authenticatedFetchMock.getMockImplementation()!;
    let release: (() => void) | undefined;
    authenticatedFetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      if (url.includes('create-on-save')) await new Promise<void>(resolve => (release = resolve));
      return answer(url, init);
    });
    try {
      render(
        <FluentProvider theme={webLightTheme}>
          <ComposeActionBridgeProvider>
            <Host />
            <ComposeWorkspace
              initialDraftRef={{ html: '<p>x</p>', fileName: 'draft.docx' }}
              bffBaseUrl="https://bff.example.test"
              driveId=""
              tenantId="tenant-1"
              containerId="bu-container-1"
            />
          </ComposeActionBridgeProvider>
        </FluentProvider>
      );
      await waitFor(() => expect(editorProps.current.canSave).toBe(true));
      await clickSave();
      await confirmSaveName();
      await waitFor(() => expect(release).toBeDefined());

      act(() => registerLater());
      await act(async () => release!());

      await waitFor(() => expect(atStart).toHaveBeenCalledTimes(1));
      expect(later).not.toHaveBeenCalled();
    } finally {
      authenticatedFetchMock.mockImplementation(answer);
    }
  });

  it.each([
    ['a name', 'Synthetic memo', 'Synthetic memo.docx'],
    ['a name with the extension', 'Synthetic memo.docx', 'Synthetic memo.docx'],
  ])('uses %s from the dialog everywhere right after the save', async (_, entered, fileName) => {
    const onDraftSaved = jest.fn();
    const onSaveCompleted = jest.fn();
    const Host = (): null => {
      useRegisterComposeSaveCompletedHandler(onSaveCompleted);
      return null;
    };
    render(
      <FluentProvider theme={webLightTheme}>
        <ComposeActionBridgeProvider>
          <Host />
          <ComposeWorkspace
            initialDraftRef={{ html: '<p>x</p>', fileName: 'Untitled document.docx' }}
            bffBaseUrl="https://bff.example.test"
            driveId=""
            tenantId="tenant-1"
            onDraftSaved={onDraftSaved}
          />
        </ComposeActionBridgeProvider>
      </FluentProvider>
    );
    await waitFor(() => expect(editorProps.current.canSave).toBe(true));
    await clickSave();
    fireEvent.change(await screen.findByTestId('compose-save-name-input'), { target: { value: entered } });
    await confirmSaveName();
    await waitFor(() => expect(onDraftSaved).toHaveBeenCalledWith(expect.objectContaining({ fileName })));
    expect(onSaveCompleted).toHaveBeenCalledWith({ documentRecordId: 'sprk-doc-born-1', fileName });

    await clickSave();
    await waitFor(() => expect(saveRequests).toHaveLength(2));
    expect(saveRequests[1].body.displayName).toBe(fileName);
  });
});
