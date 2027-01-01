/**
 * ConversationPane.active-document-order.test.tsx — what the chat session is left pointing at when Compose tabs open,
 * switch and close faster than the server answers (#5143).
 *
 * The real ConversationPane and the real ComposeActionBridge are driven as the Compose and workspace panes drive them
 * (`registerActiveDocument` for the file in view, `withdrawActiveDocument` when none is). Every request waits until the
 * test answers it. The stand-in server keeps the session's active document as the BFF does: an upload points the session
 * at its file unless something was registered after the upload started, and a withdrawal clears only the file it names.
 */
import '@testing-library/jest-dom';
import { TextEncoder as NodeTextEncoder, TextDecoder as NodeTextDecoder } from 'util';
// eslint-disable-next-line @typescript-eslint/no-explicit-any
if (typeof (global as any).TextEncoder === 'undefined') (global as any).TextEncoder = NodeTextEncoder;
// eslint-disable-next-line @typescript-eslint/no-explicit-any
if (typeof (global as any).TextDecoder === 'undefined') (global as any).TextDecoder = NodeTextDecoder;
import React, { act } from 'react';
import { render } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

import { PaneEventBus, PaneEventBusProvider, type WorkspacePaneEvent } from '@spaarke/ai-widgets';
import type { ISprkChatProps } from '@spaarke/ui-components';
import {
  ComposeActionBridgeProvider,
  useComposeActionBridge,
  type ComposeActionBridgeValue,
} from '@spaarke/compose-components/context/composeActionBridge';

const BFF = 'https://test-bff.example.com';
const SESSION = '00000000-0000-0000-0000-0000000000a1';
const OTHER_SESSION = '00000000-0000-0000-0000-0000000000a2';
const DOCX_MIME = 'application/vnd.openxmlformats-officedocument.wordprocessingml.document';

/** The chat session the pane is in; null is a pane that has none yet. */
let mockSessionId: string | null = SESSION;

/** Requests not yet answered, by what they ask for: `session`, `upload A`, `show A`, `withdraw A`. */
let waiting: { what: string; settle: (refused: boolean, lost?: boolean) => void }[] = [];
/** Every pointer request, in the order sent. */
let pointers: string[] = [];
let uploads: string[] = [];
let sessionsCreated = 0;
let clock = 0;
/** The session's active document, as the server holds it. */
let active: { file: string; at: number } | null = null;

function held(what: string, answer: () => unknown, signal?: AbortSignal | null): Promise<Response> {
  return new Promise<Response>((resolve, reject) => {
    // As fetch does: an aborted request is rejected without an answer.
    signal?.addEventListener('abort', () => reject(new DOMException('The operation was aborted.', 'AbortError')));
    waiting.push({
      what,
      settle: (refused, lost) => {
        if (refused) {
          reject(httpError(503));
          return;
        }
        // The server does its work as it answers, whether or not the pane reads the body.
        const body = answer();
        if (lost) {
          reject(new TypeError('Failed to fetch'));
          return;
        }
        resolve({ ok: true, status: 200, json: async () => body } as unknown as Response);
      },
    });
  });
}

const authenticatedFetchMock = jest.fn((url: string, init?: RequestInit): Promise<Response> => {
  if (init?.method === 'POST' && url.endsWith('/api/ai/chat/sessions')) {
    sessionsCreated += 1;
    return held('session', () => ({ sessionId: SESSION }));
  }
  if (url.endsWith('/documents')) {
    const file = ((init!.body as FormData).get('file') as File).name.replace('.docx', '');
    const startedAt = (clock += 1);
    uploads.push(file);
    return held(`upload ${file}`, () => {
      if (!(active && active.at > startedAt)) active = { file, at: startedAt };
      return { documentId: `id-${file}` };
    });
  }
  if (url.endsWith('/api/compose/active-document')) {
    const body = JSON.parse(String(init!.body)) as { sessionFileId: string; visible: boolean };
    const file = body.sessionFileId.replace('id-', '');
    const what = `${body.visible ? 'show' : 'withdraw'} ${file}`;
    pointers.push(what);
    return held(
      what,
      () => {
        if (body.visible) active = { file, at: (clock += 1) };
        else if (active?.file === file) active = null;
        return {};
      },
      init?.signal
    );
  }
  return Promise.reject(httpError(404));
});

const captured: {
  onDecorateOutboundBody?: (body: Record<string, unknown>) => Promise<unknown>;
  onAttachmentReady?: (a: unknown) => void;
  onAttachmentsChanged?: (chips: unknown[]) => void;
} = {};

jest.mock('@spaarke/ui-components', () => {
  const actual = jest.requireActual('@spaarke/ui-components');
  return {
    ...actual,
    SprkChat: (props: ISprkChatProps) => {
      const p = props as ISprkChatProps & typeof captured;
      captured.onDecorateOutboundBody = p.onDecorateOutboundBody;
      captured.onAttachmentReady = p.onAttachmentReady;
      captured.onAttachmentsChanged = p.onAttachmentsChanged;
      return <div data-testid="sprkchat-stub">{p.transcriptFooterSlot}</div>;
    },
  };
});

jest.mock('../DocumentUploadedEventStream', () => ({
  ...jest.requireActual('../DocumentUploadedEventStream'),
  runDocumentUploadedEvent: () => new Promise<void>(() => undefined),
}));

const mockSetChatSessionId = (id: string): void => {
  mockSessionId = id;
};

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
      chatSessionId: mockSessionId,
      setChatSessionId: mockSetChatSessionId,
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

const bridgeRef: { current: ComposeActionBridgeValue | null } = { current: null };
function BridgeCapture(): null {
  bridgeRef.current = useComposeActionBridge();
  return null;
}

let workspaceEvents: WorkspacePaneEvent[] = [];

function renderPane(): { switchSession: (id: string) => void } {
  const bus = new PaneEventBus();
  bus.subscribe('workspace', event => workspaceEvents.push(event as WorkspacePaneEvent));
  const tree = () => (
    <FluentProvider theme={webLightTheme}>
      <PaneEventBusProvider bus={bus}>
        <ComposeActionBridgeProvider>
          <ConversationPane />
          <BridgeCapture />
        </ComposeActionBridgeProvider>
      </PaneEventBusProvider>
    </FluentProvider>
  );
  const { rerender } = render(tree());
  return {
    switchSession: id => {
      mockSessionId = id;
      rerender(tree());
    },
  };
}

async function tick(): Promise<void> {
  for (let i = 0; i < 25; i++) await Promise.resolve();
}

/** The file comes into view, as its Compose tab says so. */
async function show(file: string, documentSessionId: string | undefined = `doc-session-${file}`): Promise<void> {
  await act(async () => {
    void bridgeRef.current!.registerActiveDocument({
      docxBytes: new Uint8Array([1, 2, 3]).buffer,
      fileName: `${file}.docx`,
      documentSessionId,
    });
    await tick();
  });
}

/** What is in view has no file: the last Compose tab closed, or another kind of tab took over. */
async function leave(): Promise<void> {
  await act(async () => {
    bridgeRef.current!.withdrawActiveDocument();
    await tick();
  });
}

async function answer(what: string, refused = false, lost = false): Promise<void> {
  const i = waiting.findIndex(request => request.what === what);
  expect(waiting.map(request => request.what)).toContain(what);
  const [request] = waiting.splice(i, 1);
  await act(async () => {
    request.settle(refused, lost);
    await tick();
  });
}

/** Shows a file the session does not hold yet, with both of its requests answered. */
async function open(file: string): Promise<void> {
  await show(file);
  await answer(`upload ${file}`);
  await answer(`show ${file}`);
}

beforeEach(() => {
  mockSessionId = SESSION;
  waiting = [];
  pointers = [];
  uploads = [];
  workspaceEvents = [];
  sessionsCreated = 0;
  clock = 0;
  active = null;
  authenticatedFetchMock.mockClear();
  captured.onDecorateOutboundBody = undefined;
  captured.onAttachmentReady = undefined;
  captured.onAttachmentsChanged = undefined;
  bridgeRef.current = null;
});

describe('no file in view', () => {
  it('sends one visible:false for the active file, however many tab changes say so', async () => {
    renderPane();
    await open('A');

    await leave();
    await leave();
    await answer('withdraw A');
    await leave();

    expect(pointers).toEqual(['show A', 'withdraw A']);
    expect(uploads).toEqual(['A']);
    expect(active).toBeNull();
  });

  it('sends nothing, uploads nothing and creates no session when nothing is pointed at', async () => {
    mockSessionId = null;
    renderPane();

    await leave();

    expect(waiting).toEqual([]);
    expect([pointers, uploads, sessionsCreated]).toEqual([[], [], 0]);
  });

  it('registers the file again when it comes back into view', async () => {
    renderPane();
    await open('A');
    await leave();
    await answer('withdraw A');

    await show('A');
    await answer('show A');

    expect(pointers).toEqual(['show A', 'withdraw A', 'show A']);
    expect(uploads).toEqual(['A']);
    expect(active?.file).toBe('A');
  });
});

describe('two files', () => {
  it('sends only the registration of the one in view', async () => {
    renderPane();
    await open('A');
    await open('B');

    await show('A');
    await answer('show A');

    expect(pointers).toEqual(['show A', 'show B', 'show A']);
  });

  it('sends one pointer request for two registrations of a file in the same tick', async () => {
    renderPane();
    await open('A');

    await act(async () => {
      const file = { docxBytes: new Uint8Array([1, 2, 3]).buffer, fileName: 'A.docx' };
      void bridgeRef.current!.registerActiveDocument(file);
      void bridgeRef.current!.registerActiveDocument(file);
      await tick();
    });

    expect(pointers).toEqual(['show A', 'show A']);
  });
});

describe('closed before the server has answered', () => {
  const expectNotActive = (file: string) => {
    expect(waiting).toEqual([]);
    expect(pointers.slice(pointers.lastIndexOf(`withdraw ${file}`) + 1)).not.toContain(`show ${file}`);
    expect(active).toBeNull();
  };

  it('during session creation: the file does not end up active', async () => {
    mockSessionId = null;
    renderPane();
    await show('A');

    await leave();
    await answer('session');
    await answer('upload A');
    await answer('withdraw A');

    expect(pointers).toEqual(['withdraw A']);
    expectNotActive('A');
  });

  it('during the upload: the file does not end up active', async () => {
    renderPane();
    await show('A');

    await leave();
    await answer('upload A');
    await answer('withdraw A');

    expect(pointers).toEqual(['withdraw A']);
    expectNotActive('A');
  });

  it('during an upload that two registrations wait for: one visible:false', async () => {
    renderPane();
    await show('A');
    await show('A');

    await leave();
    await answer('upload A');
    await answer('withdraw A');

    expect(uploads).toEqual(['A']);
    expect(pointers).toEqual(['withdraw A']);
    expectNotActive('A');
  });

  it('during the upload of a second file: neither ends up active', async () => {
    renderPane();
    await open('A');
    await show('B');

    await leave();
    await answer('withdraw A');
    await answer('upload B');
    await answer('withdraw B');

    expect(pointers).toEqual(['show A', 'withdraw A', 'withdraw B']);
    expectNotActive('B');
  });

  it('while the registration is being answered: the withdrawal follows the answer', async () => {
    renderPane();
    await show('A');
    await answer('upload A');

    await leave();
    expect(pointers).toEqual(['show A']);
    await answer('show A');
    await answer('withdraw A');

    expect(pointers).toEqual(['show A', 'withdraw A']);
    expectNotActive('A');
  });

  it('after going back to an uploaded file while a first upload runs: neither ends up active', async () => {
    renderPane();
    await open('B');
    await show('A');
    await show('B');
    await answer('show B');

    await leave();
    await answer('withdraw B');
    await answer('upload A');
    await answer('withdraw A');

    expectNotActive('A');
  });
});

describe('answers that arrive out of order', () => {
  it('leaves a slow upload behind the file the user went back to, and closing that one withdraws it', async () => {
    renderPane();
    await open('B');
    await show('A');
    await show('B');
    await answer('show B');
    await answer('upload A');

    expect(pointers).toEqual(['show B', 'show B']);
    expect(active?.file).toBe('B');

    await leave();
    await answer('withdraw B');
    expect(active).toBeNull();
  });

  it('sends a newer registration only after the older one is answered', async () => {
    renderPane();
    await show('A');
    await answer('upload A');
    await show('B');
    await answer('upload B');

    expect(pointers).toEqual(['show A']);
    await answer('show A');
    await answer('show B');

    expect(pointers).toEqual(['show A', 'show B']);
    expect(active?.file).toBe('B');
  });

  it('goes on after a pointer request that was refused', async () => {
    renderPane();
    await show('A');
    await answer('upload A');
    await show('B');
    await answer('upload B');

    await answer('show A', true);
    await answer('show B');

    expect(active?.file).toBe('B');
  });
});

describe('an upload that was refused', () => {
  it('still withdraws the earlier active file when both tabs close', async () => {
    renderPane();
    await open('A');
    await show('B');
    await answer('upload B', true);

    await leave();
    await answer('withdraw A');

    expect(pointers).toEqual(['show A', 'withdraw A']);
    expect(active).toBeNull();
  });

  it('still withdraws a slower earlier file that reached the session afterwards', async () => {
    renderPane();
    await show('A');
    await show('B');
    await answer('upload B', true);
    await answer('upload A');

    await leave();
    await answer('withdraw A');

    expect(pointers).toEqual(['withdraw A']);
    expect(active).toBeNull();
  });
});

describe('a withdrawal that failed', () => {
  it('is sent again at the next tab change', async () => {
    renderPane();
    await open('A');

    await leave();
    await answer('withdraw A', true);
    expect(active?.file).toBe('A');
    await leave();
    await answer('withdraw A');
    await leave();

    expect(pointers).toEqual(['show A', 'withdraw A', 'withdraw A']);
    expect(active).toBeNull();
  });
});

describe('a registration that failed', () => {
  /** A is the active file; the registration of B, uploaded earlier, is waiting for an answer. */
  async function registerBAfterA(): Promise<void> {
    renderPane();
    await open('B');
    await open('A');
    await show('B');
  }

  it('leaves both files to withdraw when it was refused', async () => {
    await registerBAfterA();
    await answer('show B', true);

    await leave();
    await answer('withdraw A');
    await answer('withdraw B');

    expect(pointers).toEqual(['show B', 'show A', 'show B', 'withdraw A', 'withdraw B']);
    expect(active).toBeNull();
  });

  it('leaves both files to withdraw when the server acted and the answer was lost', async () => {
    await registerBAfterA();
    await answer('show B', false, true);
    expect(active?.file).toBe('B');

    await leave();
    await answer('withdraw A');
    await answer('withdraw B');

    expect(pointers).toEqual(['show B', 'show A', 'show B', 'withdraw A', 'withdraw B']);
    expect(active).toBeNull();
  });

  it('leaves a file whose upload ends after it to withdraw as well', async () => {
    renderPane();
    await open('A');
    await show('B');
    await show('A');
    await answer('show A', true);
    await answer('upload B');
    expect(active?.file).toBe('B');

    await leave();
    await answer('withdraw A');
    await answer('withdraw B');

    expect(active).toBeNull();
  });

  it('leaves only that file to withdraw once it is registered again', async () => {
    await registerBAfterA();
    await answer('show B', true);
    await show('B');
    await answer('show B');

    await leave();
    await answer('withdraw B');

    expect(waiting).toEqual([]);
    expect(pointers).toEqual(['show B', 'show A', 'show B', 'show B', 'withdraw B']);
    expect(active).toBeNull();
  });

  it('keeps only the file whose withdrawal failed', async () => {
    await registerBAfterA();
    await answer('show B', true);

    await leave();
    await answer('withdraw A', true);
    await answer('withdraw B');
    await leave();
    await answer('withdraw A');

    expect(pointers).toEqual(['show B', 'show A', 'show B', 'withdraw A', 'withdraw B', 'withdraw A']);
    expect(active).toBeNull();
  });

  it('sends no further withdrawal once a newer registration is asked for', async () => {
    await registerBAfterA();
    await answer('show B', true);

    await leave();
    await show('A');
    await answer('withdraw A');
    await answer('show A');

    expect(pointers).toEqual(['show B', 'show A', 'show B', 'withdraw A', 'show A']);
    expect(active?.file).toBe('A');
  });
});

describe('a pointer request that never answers', () => {
  afterEach(() => {
    jest.useRealTimers();
  });

  /** The time passes with no answer to the request that is waiting. */
  async function wait(ms: number): Promise<void> {
    await act(async () => {
      jest.advanceTimersByTime(ms);
      await tick();
    });
  }

  it('is given up after 15 seconds, so the next one is sent', async () => {
    jest.useFakeTimers();
    renderPane();
    await show('A');
    await answer('upload A');
    await show('B');
    await answer('upload B');

    await wait(14_999);
    expect(pointers).toEqual(['show A']);
    await wait(1);
    expect(pointers).toEqual(['show A', 'show B']);
    await answer('show B');
    expect(active?.file).toBe('B');
  });

  it('leaves its file to withdraw once it is given up', async () => {
    jest.useFakeTimers();
    renderPane();
    await show('A');
    await answer('upload A');
    await leave();

    await wait(15_000);
    await answer('withdraw A');

    expect(pointers).toEqual(['show A', 'withdraw A']);
    expect(active).toBeNull();
  });
});

describe('another chat session', () => {
  it('is not sent the file the earlier session was pointed at', async () => {
    const { switchSession } = renderPane();
    await open('A');

    switchSession(OTHER_SESSION);
    await leave();

    expect(pointers).toEqual(['show A']);
  });
});

describe('going back to an earlier chat session', () => {
  it('withdraws the file it was pointed at, after another file was opened elsewhere', async () => {
    const { switchSession } = renderPane();
    await open('A');
    switchSession(OTHER_SESSION);
    await open('B');

    switchSession(SESSION);
    await leave();

    expect(waiting.map(request => request.what)).toEqual(['withdraw A']);
  });

  it('withdraws a file whose upload ended while the other session was open', async () => {
    const { switchSession } = renderPane();
    await show('A');
    switchSession(OTHER_SESSION);
    await answer('upload A');

    switchSession(SESSION);
    await leave();

    expect(waiting.map(request => request.what)).toEqual(['withdraw A']);
  });
});

describe('two uploads at once', () => {
  it('withdraws both files when nothing is in view', async () => {
    renderPane();
    await open('X');
    await show('B');
    await show('A');
    await leave();
    await answer('upload B');
    await answer('upload A');
    expect(active?.file).toBe('A');

    while (waiting.length > 0) await answer(waiting[0].what);

    expect(pointers.slice(1).sort()).toEqual(['withdraw A', 'withdraw B', 'withdraw X']);
    expect(active).toBeNull();
  });

  it('withdraws both files after the registration of one was refused', async () => {
    renderPane();
    await show('B');
    await show('A');
    await show('B');
    await answer('upload B');
    await answer('upload A');
    await answer('show B', true);
    expect(active?.file).toBe('A');

    await leave();
    while (waiting.length > 0) await answer(waiting[0].what);

    expect(active).toBeNull();
  });

  it('keeps a file that is uploaded while another is being registered', async () => {
    renderPane();
    await open('A');
    await show('B');
    await show('A');
    await answer('upload B');
    await answer('show A');

    await leave();

    await answer('withdraw A');
    await answer('withdraw B');
    expect(active).toBeNull();
  });
});

describe('a file attached in the chat', () => {
  it('stays the source document when the tab of an earlier Compose file closes', async () => {
    renderPane();
    // No document session, so "revise this document" opens the source document instead of editing an open one.
    await act(async () => {
      void bridgeRef.current!.registerActiveDocument({
        docxBytes: new Uint8Array([1, 2, 3]).buffer,
        fileName: 'A.docx',
      });
      await tick();
    });
    await answer('upload A');
    await answer('show A');

    await act(async () => {
      captured.onAttachmentReady!({
        id: 'chip-1',
        filename: 'U.docx',
        file: new File([new Uint8Array([4, 5])], 'U.docx', { type: DOCX_MIME }),
        contentType: DOCX_MIME,
        textContent: '',
      });
      captured.onAttachmentsChanged!([{ id: 'chip-1', filename: 'U.docx', status: 'ready' }]);
      await tick();
    });
    await answer('upload U');

    await leave();
    await answer('withdraw A');
    await act(async () => {
      await captured.onDecorateOutboundBody!({ message: 'revise this document' });
      await tick();
    });

    const opened = workspaceEvents.filter(event => event.type === 'widget_load').pop();
    expect(opened?.widgetData).toEqual(
      expect.objectContaining({
        compose: expect.objectContaining({
          upload: expect.objectContaining({ sessionFileId: 'id-U' }),
        }),
      })
    );
    expect(active?.file).toBe('U');
  });
});
