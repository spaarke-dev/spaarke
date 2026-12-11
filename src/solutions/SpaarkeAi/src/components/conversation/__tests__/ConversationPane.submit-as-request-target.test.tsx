/**
 * ConversationPane.submit-as-request-target.test.tsx — spaarke-intake-pipeline-r1 task 022 (FR-14), review fixes.
 *
 * "Submit as a request" copies a document into a (non-secure) request, so it must be offered ONLY for a file
 * the user uploaded into the CURRENT chat session, never for a document opened in Compose (which may belong to
 * a secure matter). Proves, over the real ConversationPane (SprkChat stubbed; network at the wire boundary):
 *   1. a Compose-opened document does NOT show the action;
 *   2. a chat upload shows it, and Submit posts THAT file's session-file id;
 *   3. a Compose-opened document after a chat upload does not change which file is submitted;
 *   4. the action is re-mounted per file: the success bar of file A does not survive a newer upload B.
 */
import '@testing-library/jest-dom';
import { TextEncoder as NodeTextEncoder, TextDecoder as NodeTextDecoder } from 'util';
// eslint-disable-next-line @typescript-eslint/no-explicit-any
if (typeof (global as any).TextEncoder === 'undefined') (global as any).TextEncoder = NodeTextEncoder;
// eslint-disable-next-line @typescript-eslint/no-explicit-any
if (typeof (global as any).TextDecoder === 'undefined') (global as any).TextDecoder = NodeTextDecoder;
import React, { act } from 'react';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

import { PaneEventBus, PaneEventBusProvider } from '@spaarke/ai-widgets';
import type { ISprkChatProps } from '@spaarke/ui-components';
import {
  ComposeActionBridgeProvider,
  useComposeActionBridge,
  type ComposeActionBridgeValue,
} from '@spaarke/compose-components/context/composeActionBridge';

const CHAT_SESSION = '00000000-0000-0000-0000-0000000022a1';
const DOC_SESSION = '00000000-0000-0000-0000-0000000d0c22';
const BFF = 'https://test-bff.example.com';
const DOCX_MIME = 'application/vnd.openxmlformats-officedocument.wordprocessingml.document';
const REQUEST_ID = '7a1c0000-0000-4000-8000-0000000000c1';

/** The id the next `/documents` upload answers with. */
let nextDocumentId = 'file-id-unset';
const intakePostBodies: Array<Record<string, unknown>> = [];

const authenticatedFetchMock = jest.fn(async (url: string, init?: RequestInit) => {
  if (url.includes('/api/intake/requests')) {
    intakePostBodies.push(JSON.parse(String(init?.body)));
    return {
      ok: true,
      status: 201,
      json: async () => ({ requestId: REQUEST_ID, documentId: 'd-1', runId: 'r-1', requestNumber: 'SR-0022' }),
    } as unknown as Response;
  }
  if (url.includes('/documents')) {
    return { ok: true, status: 200, json: async () => ({ documentId: nextDocumentId }) } as unknown as Response;
  }
  if (url.includes('/compose/active-document')) {
    return { ok: true, status: 200, json: async () => ({}) } as unknown as Response;
  }
  if (url.includes('/compose-outputs')) {
    return { ok: true, status: 200, json: async () => [] } as unknown as Response;
  }
  if (url.includes('/api/ai/capabilities')) {
    return { ok: true, status: 200, json: async () => ({ capabilities: [] }) } as unknown as Response;
  }
  throw httpError(404);
});

const captured: {
  onAttachmentReady?: (a: unknown) => void;
  onAttachmentsChanged?: (chips: unknown[]) => void;
} = {};

jest.mock('@spaarke/ui-components', () => {
  const actual = jest.requireActual('@spaarke/ui-components');
  return {
    ...actual,
    SprkChat: (props: ISprkChatProps) => {
      const p = props as ISprkChatProps & {
        onAttachmentReady?: (a: unknown) => void;
        onAttachmentsChanged?: (chips: unknown[]) => void;
      };
      captured.onAttachmentReady = p.onAttachmentReady;
      captured.onAttachmentsChanged = p.onAttachmentsChanged;
      return <div data-testid="sprkchat-stub">{p.transcriptFooterSlot}</div>;
    },
  };
});

jest.mock('@spaarke/ai-widgets', () => {
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const actual = jest.requireActual('@spaarke/ai-widgets') as any;
  return {
    ...actual,
    useAiSession: () => ({
      isAuthenticated: true,
      authenticatedFetch: authenticatedFetchMock,
      getAccessToken: jest.fn(async () => 'token'),
      bffBaseUrl: BFF,
      tenantId: 'test-tenant',
      chatSessionId: CHAT_SESSION,
      setChatSessionId: jest.fn(),
      clearChatSession: jest.fn(),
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
}));

// Import AFTER mocks.
import { ConversationPane } from '../ConversationPane';
import { httpError } from '../../../__tests__/helpers/httpError';
import { NDA_REQUEST_TYPE } from '../../../services/intakeSubmitService';

const bridgeRef: { current: ComposeActionBridgeValue | null } = { current: null };
function BridgeCapture(): null {
  bridgeRef.current = useComposeActionBridge();
  return null;
}

function renderPane(): void {
  const bus = new PaneEventBus();
  render(
    <FluentProvider theme={webLightTheme}>
      <PaneEventBusProvider bus={bus}>
        <ComposeActionBridgeProvider>
          <ConversationPane />
          <BridgeCapture />
        </ComposeActionBridgeProvider>
      </PaneEventBusProvider>
    </FluentProvider>
  );
}

async function flush(): Promise<void> {
  await act(async () => {
    for (let i = 0; i < 12; i++) await Promise.resolve();
  });
}

/** The chip list grows by one per call, as the composer's does. */
const chips: Array<{ id: string; filename: string; status: string }> = [];

/** Attaches a file to the chat; its `/documents` promotion answers with `sessionFileId`. */
async function uploadChatFile(fileName: string, sessionFileId: string): Promise<void> {
  nextDocumentId = sessionFileId;
  const id = `chip-${chips.length + 1}`;
  chips.push({ id, filename: fileName, status: 'ready' });
  await act(async () => {
    captured.onAttachmentReady!({
      id,
      filename: fileName,
      file: new File([new Uint8Array([10, 20, 30])], fileName, { type: DOCX_MIME }),
      contentType: DOCX_MIME,
      textContent: '',
    });
    captured.onAttachmentsChanged!([...chips]);
    for (let i = 0; i < 12; i++) await Promise.resolve();
  });
  await flush();
}

/** Opens a document in Compose, as the Compose tab does when a file is opened there. */
async function openInCompose(fileName: string, sessionFileId: string): Promise<void> {
  nextDocumentId = sessionFileId;
  await act(async () => {
    await bridgeRef.current!.registerActiveDocument({
      docxBytes: new Uint8Array([1, 2, 3]).buffer,
      fileName,
      documentSessionId: DOC_SESSION,
    });
    for (let i = 0; i < 12; i++) await Promise.resolve();
  });
  await flush();
}

const action = () => screen.queryByTestId('submit-as-request-action');

beforeEach(() => {
  authenticatedFetchMock.mockClear();
  intakePostBodies.length = 0;
  chips.length = 0;
  captured.onAttachmentReady = undefined;
  captured.onAttachmentsChanged = undefined;
  bridgeRef.current = null;
  nextDocumentId = 'file-id-unset';
  // jsdom lacks ResizeObserver (Fluent MessageBar / Dropdown).
  if (typeof globalThis.ResizeObserver === 'undefined') {
    class ResizeObserverStub {
      observe(): void {}
      unobserve(): void {}
      disconnect(): void {}
    }
    (globalThis as { ResizeObserver?: unknown }).ResizeObserver = ResizeObserverStub;
  }
});

describe('task 022: Submit as a request is offered only for a chat upload of the current session', () => {
  it('does NOT show the action for a document opened in Compose (it could belong to a secure matter)', async () => {
    renderPane();
    await openInCompose('secure-matter.docx', 'compose-file-1');

    // The Compose registration did upload the bytes (so the old ref-based gate WOULD have shown the action).
    expect(authenticatedFetchMock.mock.calls.some(([u]) => String(u).includes('/documents'))).toBe(true);
    expect(action()).not.toBeInTheDocument();
  });

  it('shows the action for a chat upload and submits THAT file, even when a document is opened in Compose afterwards', async () => {
    const user = userEvent.setup();
    renderPane();
    await uploadChatFile('chat-nda.docx', 'chat-file-1');
    expect(action()).toBeInTheDocument();

    await openInCompose('secure-matter.docx', 'compose-file-2');
    expect(action()).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: /submit as a request/i }));
    await user.click(await screen.findByTestId('submit-as-request-submit'));
    await screen.findByTestId('submit-as-request-success');

    expect(intakePostBodies).toHaveLength(1);
    // A .docx chat upload keeps "NDA review" preselected (097128de1d, e721effcfb), so the body carries its type.
    expect(intakePostBodies[0]).toEqual({
      sessionId: CHAT_SESSION,
      sessionFileId: 'chat-file-1',
      requestType: NDA_REQUEST_TYPE,
    });
  });

  it('re-mounts per file: the success bar of file A does not survive a newer chat upload B', async () => {
    const user = userEvent.setup();
    renderPane();
    await uploadChatFile('a.docx', 'chat-file-a');

    await user.click(screen.getByRole('button', { name: /submit as a request/i }));
    await user.click(await screen.findByTestId('submit-as-request-submit'));
    await screen.findByTestId('submit-as-request-success');

    await uploadChatFile('b.docx', 'chat-file-b');
    await waitFor(() => expect(screen.queryByTestId('submit-as-request-success')).not.toBeInTheDocument());
    expect(screen.getByRole('button', { name: /submit as a request/i })).toBeInTheDocument();
  });
});
