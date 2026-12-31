/**
 * ConversationPane: opening another chat (History, `session_switch`) starts from that chat's own state.
 *
 * A resumed session does not fire `onSessionCreated`, so the pane clears the previous chat's suggestions and file ids
 * itself. Harness: the one of ConversationPane.event-path.test.tsx, with a session id that can change.
 */

import '@testing-library/jest-dom';
import React, { act } from 'react';
import { render, screen, fireEvent } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

import { PaneEventBus, PaneEventBusProvider } from '@spaarke/ai-widgets';
import { ComposeActionBridgeProvider, useComposeActionBridge } from '@spaarke/compose-components';
import type { ISprkChatProps, IChatMessage, AttachmentChip } from '@spaarke/ui-components';
import type { RunDocumentUploadedEventOptions } from '../DocumentUploadedEventStream';

// ---------------------------------------------------------------------------
// Mock SprkChat (prop capture + injection-lifecycle simulation),
// createConsumerDispatcher (dispatch spy), runDocumentUploadedEvent (run spy).
// ---------------------------------------------------------------------------

const sprkChatPropsRef: { current: ISprkChatProps | null } = { current: null };
/** Messages the (stubbed) SprkChat appended via injectLocalMessage, in order. */
const injectedMessages: IChatMessage[] = [];

const dispatchConsumerSpy = jest.fn(
  () => Promise.resolve({ streamId: 'stream-test', status: 'complete' as const })
);
const createConsumerDispatcherSpy = jest.fn((..._args: unknown[]) => dispatchConsumerSpy);

jest.mock('@spaarke/ui-components', () => {
  const actual = jest.requireActual('@spaarke/ui-components');
  const ReactActual = jest.requireActual('react') as typeof import('react');
  return {
    ...actual,
    SprkChat: (props: ISprkChatProps) => {
      sprkChatPropsRef.current = props;
      // Simulate the real SprkChat one-shot injection contract: on identity
      // change of injectLocalMessage, append + acknowledge — this drives the
      // host's injection queue drain (task 022b enqueueAssistantMessage).
      const lastInjectedRef = ReactActual.useRef<IChatMessage | null>(null);
      ReactActual.useEffect(() => {
        const message = props.injectLocalMessage ?? null;
        if (!message) {
          lastInjectedRef.current = null;
          return;
        }
        if (lastInjectedRef.current === message) return;
        lastInjectedRef.current = message;
        injectedMessages.push(message);
        props.onLocalMessageInjected?.();
      });
      // Render the host slot like the real component does (G-P2 round-1
      // finding 1: the consumer chip strip lives in transcriptFooterSlot,
      // inline at the end of the transcript).
      return <div data-testid="sprkchat-stub">{props.transcriptFooterSlot}</div>;
    },
    createConsumerDispatcher: (...args: unknown[]) =>
      (createConsumerDispatcherSpy as (...a: unknown[]) => unknown)(...args),
  };
});

const runEventSpy = jest.fn<Promise<void>, [RunDocumentUploadedEventOptions]>();

jest.mock('../DocumentUploadedEventStream', () => {
  const actual = jest.requireActual('../DocumentUploadedEventStream');
  return {
    ...actual,
    runDocumentUploadedEvent: (...args: [RunDocumentUploadedEventOptions]) =>
      runEventSpy(...args),
  };
});

// ---------------------------------------------------------------------------
// Mock @spaarke/ai-widgets useAiSession — non-null session id so the
// auto-promote effect (which feeds the Event batch) runs.
// ---------------------------------------------------------------------------

const SESSION_A = '00000000-0000-0000-0000-00000000000a';
const SESSION_B = '00000000-0000-0000-0000-00000000000b';
// The session of the pane. The mock below re-renders the pane when it changes, as AiSessionProvider does.
let mockSessionId: string | null = SESSION_A;
const mockSessionListeners = new Set<() => void>();
const mockSetSessionId = (id: string | null): void => {
  mockSessionId = id;
  mockSessionListeners.forEach((notify) => notify());
};
const authenticatedFetchMock = jest.fn();

jest.mock('@spaarke/ai-widgets', () => {
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const actual = jest.requireActual('@spaarke/ai-widgets') as any;
  const ReactActual = jest.requireActual('react') as typeof import('react');
  return {
    ...actual,
    useAiSession: () => {
      const chatSessionId = ReactActual.useSyncExternalStore(
        (notify) => {
          mockSessionListeners.add(notify);
          return () => mockSessionListeners.delete(notify);
        },
        () => mockSessionId
      );
      return {
      isAuthenticated: true,
      authenticatedFetch: authenticatedFetchMock, // one identity: effects depend on it
      getAccessToken: jest.fn(async () => 'token'),
      bffBaseUrl: 'https://test-bff.example.com',
      tenantId: 'test-tenant',
      chatSessionId,
      setChatSessionId: mockSetSessionId,
      clearChatSession: () => mockSetSessionId(null),
      clearPlaybookId: jest.fn(),
      playbookId: undefined,
      setPlaybookId: jest.fn(),
      entityContext: null,
      contextMapping: null,
      isLoadingContextMapping: false,
      streaming: { onPaneEvent: null },
      streamingState: { isStreaming: false, tokenCount: 0 },
      turnCount: 0,
      isLoading: false,
      };
    },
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

// Import AFTER the mocks.
import { ConversationPane } from '../ConversationPane';
import { FINISHED_IN_ANOTHER_CHAT_MESSAGE } from '../useConsumerChips';

// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------

const bridgeRef: { current: ReturnType<typeof useComposeActionBridge> | null } = { current: null };
function BridgeProbe(): null {
  bridgeRef.current = useComposeActionBridge();
  return null;
}

function renderPane(): { bus: PaneEventBus } {
  const bus = new PaneEventBus();
  render(
    <FluentProvider theme={webLightTheme}>
      <PaneEventBusProvider bus={bus}>
        <ComposeActionBridgeProvider>
          <ConversationPane />
          <BridgeProbe />
        </ComposeActionBridgeProvider>
      </PaneEventBusProvider>
    </FluentProvider>
  );
  return { bus };
}

function makeReadyChip(id: string, filename: string): AttachmentChip {
  return {
    id,
    filename,
    sizeBytes: 11,
    mimeType: 'text/plain',
    status: 'ready',
    textContent: 'hello world',
  };
}

/**
 * Simulate an upload batch: per-file onAttachmentReady (held File capture) +
 * a ready-chip onAttachmentsChanged tick, then flush the async promote IIFEs
 * (fetch → 202 json → Event-batch queue).
 */
async function uploadBatch(files: Array<{ id: string; filename: string }>): Promise<void> {
  const props = sprkChatPropsRef.current;
  expect(props).not.toBeNull();
  act(() => {
    for (const f of files) {
      props?.onAttachmentReady?.({
        filename: f.filename,
        contentType: 'text/plain',
        textContent: 'hello world',
        file: new File(['hello world'], f.filename, { type: 'text/plain' }),
      });
    }
  });
  await act(async () => {
    props?.onAttachmentsChanged?.(files.map((f) => makeReadyChip(f.id, f.filename)));
  });
  // Flush promote-effect microtasks. Promotions run SEQUENTIALLY since the
  // G-P1 Defect-2 fix (manifest write-race mitigation), so a multi-file batch
  // needs several rounds (each promoteOne awaits fetch → json → queue).
  await act(async () => {
    for (let i = 0; i < 12; i++) {
      await Promise.resolve();
    }
  });
}

/** The captured options of the (single expected) Event run. */
function capturedRun(): RunDocumentUploadedEventOptions {
  expect(runEventSpy).toHaveBeenCalledTimes(1);
  return runEventSpy.mock.calls[0][0];
}

beforeEach(() => {
  mockSessionId = SESSION_A;
  jest.useFakeTimers();
  sprkChatPropsRef.current = null;
  injectedMessages.length = 0;
  dispatchConsumerSpy.mockClear();
  createConsumerDispatcherSpy.mockClear();
  runEventSpy.mockReset();
  // Default: capture options; keep the stream "open" (never settles) so
  // handler-driven assertions are isolated from resolution timing.
  runEventSpy.mockImplementation(() => new Promise<void>(() => undefined));
  authenticatedFetchMock.mockReset();
  let docCounter = 0;
  authenticatedFetchMock.mockImplementation(async (url: unknown) => {
    if (typeof url === 'string' && url.includes('/documents')) {
      docCounter += 1;
      // Bind the id at CALL time — json() runs later, after further calls.
      const documentId = `doc-${docCounter}`;
      return {
        ok: true,
        status: 202,
        json: async () => ({ documentId, filename: documentId, status: 'ready' }),
      };
    }
    return { ok: true, status: 200, json: async () => ({}) };
  });
});

afterEach(() => {
  jest.useRealTimers();
});

const CHIPS_A = [{ targetBindingId: 'b-summarize', label: 'Summarize: a.txt', args: { fileIds: ['doc-1'] } }];
const CHIP_A = 'consumer-chip-b-summarize';

async function openChat(bus: PaneEventBus, sessionId: string): Promise<void> {
  await act(async () => {
    bus.dispatch('conversation', { type: 'session_switch', sessionId });
    for (let i = 0; i < 12; i++) await Promise.resolve();
  });
}

/** The next `/documents` answer waits until the returned function is called. */
function holdDocumentUpload(): () => Promise<void> {
  let answer: (value: unknown) => void = () => undefined;
  authenticatedFetchMock.mockImplementationOnce(() => new Promise((resolve) => (answer = resolve)));
  return () =>
    act(async () => {
      answer({ ok: true, status: 202, json: async () => ({ documentId: 'doc-held', status: 'ready' }) });
      for (let i = 0; i < 12; i++) await Promise.resolve();
    });
}

async function registerInCompose(fileName: string): Promise<void> {
  await act(async () => {
    void bridgeRef.current!.registerActiveDocument({ docxBytes: new ArrayBuffer(8), fileName });
    for (let i = 0; i < 12; i++) await Promise.resolve();
  });
}

const documentUploads = (sessionId: string): unknown[] =>
  authenticatedFetchMock.mock.calls.filter((c) => String(c[0]).includes(`${sessionId}/documents`));

const activeDocuments = (): unknown[] =>
  authenticatedFetchMock.mock.calls
    .filter((c) => String(c[0]).includes('/compose/active-document'))
    .map((c) => JSON.parse((c[1] as RequestInit).body as string));

/** Chat A with one uploaded file and its suggestion on screen. */
async function chatAWithASuggestion(): Promise<{ bus: PaneEventBus; run: RunDocumentUploadedEventOptions }> {
  const { bus } = renderPane();
  await uploadBatch([{ id: 'chip-a', filename: 'a.txt' }]);
  const run = capturedRun();
  expect(run.sessionId).toBe(SESSION_A);
  await act(async () => run.handlers.onChips?.(CHIPS_A));
  expect(screen.getByTestId(CHIP_A)).toBeInTheDocument();
  return { bus, run };
}

describe('Opening another chat clears the state of the previous one (#5059)', () => {
  it('removes the suggestions of the previous chat', async () => {
    const { bus } = await chatAWithASuggestion();
    act(() => jest.advanceTimersByTime(250));
    const messagesBefore = injectedMessages.length;

    await openChat(bus, SESSION_B);

    expect(mockSessionId).toBe(SESSION_B);
    expect(screen.queryByTestId(CHIP_A)).toBeNull();
    // Nothing of the previous chat is sent to, or announced in, the one now open.
    act(() => jest.advanceTimersByTime(31_000));
    expect(injectedMessages).toHaveLength(messagesBefore);
    expect(authenticatedFetchMock.mock.calls.filter((c) => String(c[0]).includes(`${SESSION_B}/documents`))).toHaveLength(0);
    expect(runEventSpy).toHaveBeenCalledTimes(1);
  });

  it('does not show a suggestion of the previous chat that arrives after the switch', async () => {
    const { bus, run } = await chatAWithASuggestion();
    await openChat(bus, SESSION_B);

    const messagesBefore = injectedMessages.length;

    await act(async () => {
      run.handlers.onClassification?.({ fileId: 'doc-1', fileName: 'a.txt', docType: 'Contract', confidence: 0.9 } as never);
      run.handlers.onNotice?.({ message: 'About a.txt' } as never);
      run.handlers.onError?.('About a.txt');
      run.handlers.onChips?.(CHIPS_A);
    });

    expect(screen.queryByTestId(CHIP_A)).toBeNull();
    expect(injectedMessages).toHaveLength(messagesBefore);
  });

  it('keeps a file that was still being sent in the chat it was sent to', async () => {
    const { bus } = renderPane();
    const release = holdDocumentUpload();
    await uploadBatch([{ id: 'chip-a', filename: 'a.txt' }]);
    await openChat(bus, SESSION_B);

    await release();

    act(() => jest.advanceTimersByTime(31_000));
    expect(runEventSpy).not.toHaveBeenCalled();
  });

  it('does not use the previous chat\'s file for a file of the same name', async () => {
    const { bus } = await chatAWithASuggestion();
    await openChat(bus, SESSION_B);

    await registerInCompose('a.txt');

    expect(documentUploads(SESSION_B)).toHaveLength(1);
    expect(activeDocuments()).toEqual([expect.objectContaining({ sessionId: SESSION_B, sessionFileId: 'doc-2' })]);
  });

  it('does not make a document opened in the previous chat the active one of the chat now open', async () => {
    const { bus } = renderPane();
    const release = holdDocumentUpload();
    await registerInCompose('c.docx');
    await openChat(bus, SESSION_B);

    await release();

    expect(documentUploads(SESSION_A)).toHaveLength(1);
    expect(activeDocuments()).toEqual([]);
    expect(runEventSpy).not.toHaveBeenCalled();
  });

  it('suggests again for a tab when the user comes back to its chat', async () => {
    const { bus } = renderPane();
    const focus = async (): Promise<void> => {
      await act(async () => {
        bus.dispatch('workspace', {
          type: 'active_widget_changed',
          widgetType: 'document-viewer',
          widgetContextType: 'document',
          tabId: 'tab-1',
          displayName: 'a.txt',
        } as never);
        for (let i = 0; i < 6; i++) await Promise.resolve();
      });
    };
    const suggestCalls = (): number =>
      authenticatedFetchMock.mock.calls.filter((c) => String(c[0]).includes(`${SESSION_A}/suggest`)).length;
    await focus();
    await focus();
    expect(suggestCalls()).toBe(1);

    await openChat(bus, SESSION_B);
    await openChat(bus, SESSION_A);
    await focus();

    expect(suggestCalls()).toBe(2);
  });

  it('shows neither the result nor the next steps of an action started in the previous chat, and says so', async () => {
    let finish: (value: unknown) => void = () => undefined;
    dispatchConsumerSpy.mockImplementationOnce(() => new Promise((resolve) => (finish = resolve)) as never);
    const { bus } = await chatAWithASuggestion();
    fireEvent.click(screen.getByTestId(CHIP_A));
    await openChat(bus, SESSION_B);

    await act(async () => {
      finish({ streamId: 's', status: 'complete', result: 'Text about a.txt', chips: [{ bindingId: 'b-next', label: 'Next step' }] });
      for (let i = 0; i < 5; i++) await Promise.resolve();
    });

    expect(screen.queryByTestId('consumer-chip-b-next')).toBeNull();
    const said = injectedMessages.map((m) => m.content);
    expect(said).toContain(FINISHED_IN_ANOTHER_CHAT_MESSAGE);
    expect(said.join()).not.toContain('Text about a.txt');
  });

  it('shows the suggestions of the chat that was opened', async () => {
    const { bus } = await chatAWithASuggestion();
    await openChat(bus, SESSION_B);
    await uploadBatch([{ id: 'chip-b', filename: 'b.txt' }]);

    const run = runEventSpy.mock.calls[1][0];
    expect(run.sessionId).toBe(SESSION_B);
    await act(async () => run.handlers.onChips?.([{ targetBindingId: 'b-of-b', label: 'Summarize: b.txt' }]));

    expect(screen.getByTestId('consumer-chip-b-of-b')).toBeInTheDocument();
  });

  it.each(['file analysis', 'started action'])(
    'a %s of the previous chat neither locks the message box nor unlocks it while the open chat has its own',
    async (kind) => {
      const finish: Array<() => void> = [];
      const pending = (): Promise<never> =>
        new Promise((resolve) => finish.push(() => resolve({ streamId: 's', status: 'complete' } as never)));
      if (kind === 'file analysis') runEventSpy.mockImplementation(pending);
      else dispatchConsumerSpy.mockImplementationOnce(pending).mockImplementationOnce(pending);
      const settle = (index: number): Promise<void> =>
        act(async () => {
          finish[index]();
          for (let i = 0; i < 5; i++) await Promise.resolve();
        });
      const start = async (file: string): Promise<void> => {
        await uploadBatch([{ id: `chip-${file}`, filename: file }]);
        if (kind === 'file analysis') return;
        await act(async () => runEventSpy.mock.lastCall![0].handlers.onChips?.(CHIPS_A));
        fireEvent.click(screen.getByTestId(CHIP_A));
      };
      if (kind === 'started action') runEventSpy.mockResolvedValue(undefined);
      const { bus } = renderPane();
      await start('a.txt');
      expect(sprkChatPropsRef.current?.inputBusy).toBe(true);

      await openChat(bus, SESSION_B);
      expect(sprkChatPropsRef.current?.inputBusy).toBe(false);
      await start('b.txt');
      await settle(0);
      expect(sprkChatPropsRef.current?.inputBusy).toBe(true);
      await settle(1);
      expect(sprkChatPropsRef.current?.inputBusy).toBe(false);
    }
  );

  it('keeps the suggestions when the open chat is chosen again', async () => {
    const { bus } = await chatAWithASuggestion();

    await openChat(bus, SESSION_A);

    expect(screen.getByTestId(CHIP_A)).toBeInTheDocument();
  });
});
