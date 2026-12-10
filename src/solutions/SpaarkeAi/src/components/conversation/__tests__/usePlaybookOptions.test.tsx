/**
 * usePlaybookOptions — spaarke-ai-platform-consolidation-r1 task 010 (FR-01, #3650).
 *
 * A Console playbook-picker click runs the playbook as a chat turn: the hook hands one message
 * naming the chosen candidate to `sendChatTurn` (the host's `pendingOutboundMessage` seam, which
 * SprkChat POSTs to /api/ai/chat/sessions/{sessionId}/messages). It makes no request of its own.
 *
 * Covers: the turn text, one send per click, no session, a failed send (ApiError / AuthError /
 * plain error / synchronous throw), an id the hook never received, no retry, and ADR-015 logging.
 */

import { renderHook, act } from '@testing-library/react';
// The real error classes (the jest map points @spaarke/auth at a stub that re-exports them).
import { ApiError, AuthError } from '@spaarke/auth';
import type { IChatMessage } from '@spaarke/ui-components';

import { usePlaybookOptions, type PlaybookOptionsHandlers, type PlaybookOptionsPayloadShape } from '../usePlaybookOptions';

const PLAYBOOK_ID = '00000000-0000-0000-0000-000000000001';
const OTHER_ID = '00000000-0000-0000-0000-000000000002';

function payload(): PlaybookOptionsPayloadShape {
  return {
    candidates: [
      {
        playbookId: PLAYBOOK_ID,
        playbookCode: 'PB-001',
        displayName: 'Summarize Contract',
        confidence: 0.92,
        reason: 'top-confidence',
      },
      {
        playbookId: OTHER_ID,
        playbookCode: 'PB-002',
        displayName: 'Risk Review',
        confidence: 0.86,
        reason: 'top-confidence',
      },
    ],
    libraryModalCta: true,
    sessionAttachmentIds: ['file-id-1'],
    rerankInvoked: false,
    rerankReason: null,
  };
}

interface Harness {
  inject: jest.Mock<void, [IChatMessage]>;
  sendChatTurn: jest.Mock<void | Promise<void>, [string]>;
}

function setup(chatSessionId: string | null = 'session-abc-123'): Harness & {
  result: { current: PlaybookOptionsHandlers };
} {
  const inject = jest.fn<void, [IChatMessage]>();
  const sendChatTurn = jest.fn<void | Promise<void>, [string]>();
  const { result } = renderHook(() => usePlaybookOptions({ chatSessionId, inject, sendChatTurn }));
  return { inject, sendChatTurn, result };
}

/** Let the hook's void async IIFE settle. */
async function settle(): Promise<void> {
  await act(async () => {
    await Promise.resolve();
    await Promise.resolve();
  });
}

const FAILURE_TEXT = "I couldn't start that playbook. Please try again.";

describe('usePlaybookOptions.handleSelectPlaybook (chat dispatch)', () => {
  let errSpy: jest.SpyInstance;
  let warnSpy: jest.SpyInstance;

  beforeEach(() => {
    errSpy = jest.spyOn(console, 'error').mockImplementation(() => {});
    warnSpy = jest.spyOn(console, 'warn').mockImplementation(() => {});
    jest.spyOn(console, 'log').mockImplementation(() => {});
  });

  afterEach(() => {
    jest.restoreAllMocks();
  });

  it('sends exactly one chat turn naming the clicked candidate, and injects nothing', async () => {
    const { result, inject, sendChatTurn } = setup();
    act(() => result.current.handlePlaybookOptions(payload()));
    inject.mockClear();

    act(() => result.current.handleSelectPlaybook(OTHER_ID, ['file-id-1']));
    await settle();

    expect(sendChatTurn).toHaveBeenCalledTimes(1);
    expect(sendChatTurn).toHaveBeenCalledWith('Run the Risk Review playbook');
    expect(inject).not.toHaveBeenCalled();
  });

  it('makes no network request of its own (the send path is the host seam)', async () => {
    const fetchSpy = jest.fn();
    const original = (globalThis as { fetch?: unknown }).fetch;
    (globalThis as { fetch?: unknown }).fetch = fetchSpy;
    try {
      const { result } = setup();
      act(() => result.current.handlePlaybookOptions(payload()));
      act(() => result.current.handleSelectPlaybook(PLAYBOOK_ID, []));
      await settle();
      expect(fetchSpy).not.toHaveBeenCalled();
    } finally {
      (globalThis as { fetch?: unknown }).fetch = original;
    }
  });

  it('with no chat session sends nothing and injects an Assistant message', async () => {
    const { result, inject, sendChatTurn } = setup(null);
    act(() => result.current.handlePlaybookOptions(payload()));
    inject.mockClear();

    act(() => result.current.handleSelectPlaybook(PLAYBOOK_ID, ['file-id-1']));
    await settle();

    expect(sendChatTurn).not.toHaveBeenCalled();
    expect(inject).toHaveBeenCalledTimes(1);
    const msg = inject.mock.calls[0][0];
    expect(msg.role).toBe('Assistant');
    expect(msg.content).toBe('Start a conversation first, then choose a playbook.');
  });

  it.each([
    ['ApiError(500)', () => new ApiError('Server error', 500, { title: 'Server error', status: 500 })],
    ['ApiError(404)', () => new ApiError('Not Found', 404, { title: 'Not Found', status: 404 })],
    ['AuthError', () => new AuthError('Authentication failed after all retry attempts', 'auth_exhausted')],
    ['a plain Error', () => new Error('boom')],
  ])('a send that rejects with %s shows the failure message and does not retry', async (_name, makeError) => {
    const { result, inject, sendChatTurn } = setup();
    sendChatTurn.mockRejectedValue(makeError());
    act(() => result.current.handlePlaybookOptions(payload()));
    inject.mockClear();

    act(() => result.current.handleSelectPlaybook(PLAYBOOK_ID, []));
    await settle();

    expect(sendChatTurn).toHaveBeenCalledTimes(1);
    expect(inject).toHaveBeenCalledTimes(1);
    expect(inject.mock.calls[0][0]).toMatchObject({ role: 'Assistant', content: FAILURE_TEXT });
  });

  it('a send that throws synchronously shows the failure message', async () => {
    const { result, inject, sendChatTurn } = setup();
    sendChatTurn.mockImplementation(() => {
      throw new ApiError('Bad gateway', 502, { title: 'Bad gateway', status: 502 });
    });
    act(() => result.current.handlePlaybookOptions(payload()));
    inject.mockClear();

    act(() => result.current.handleSelectPlaybook(PLAYBOOK_ID, []));
    await settle();

    expect(sendChatTurn).toHaveBeenCalledTimes(1);
    expect(inject.mock.calls[0][0].content).toBe(FAILURE_TEXT);
  });

  it('an id the hook never received sends nothing and shows the failure message', async () => {
    const { result, inject, sendChatTurn } = setup();
    // No handlePlaybookOptions call, so there is no display name to put in the turn.
    act(() => result.current.handleSelectPlaybook(PLAYBOOK_ID, []));
    await settle();

    expect(sendChatTurn).not.toHaveBeenCalled();
    expect(inject).toHaveBeenCalledTimes(1);
    expect(inject.mock.calls[0][0].content).toBe(FAILURE_TEXT);
  });

  it('names candidates from every payload received, not only the latest', async () => {
    const { result, sendChatTurn } = setup();
    act(() => result.current.handlePlaybookOptions(payload()));
    act(() =>
      result.current.handlePlaybookOptions({
        ...payload(),
        candidates: [
          { playbookId: 'late-id', playbookCode: 'PB-009', displayName: 'Late Candidate', confidence: 0.7, reason: 'x' },
        ],
      })
    );

    act(() => result.current.handleSelectPlaybook(PLAYBOOK_ID, []));
    await settle();

    expect(sendChatTurn).toHaveBeenCalledWith('Run the Summarize Contract playbook');
  });

  it('ADR-015: logs carry counts, booleans and status codes only, never the playbook name or id', async () => {
    const logSpy = console.log as unknown as jest.SpyInstance;
    const { result, sendChatTurn } = setup();
    sendChatTurn.mockRejectedValue(new ApiError('Server error', 500, { title: 'Server error', status: 500 }));
    act(() => result.current.handlePlaybookOptions(payload()));
    act(() => result.current.handleSelectPlaybook(PLAYBOOK_ID, []));
    await settle();

    const allArgs = [...logSpy.mock.calls, ...errSpy.mock.calls, ...warnSpy.mock.calls].flat();
    for (const arg of allArgs) {
      if (typeof arg === 'string') {
        expect(arg).not.toContain('Summarize Contract');
        expect(arg).not.toContain(PLAYBOOK_ID);
      }
      expect(typeof arg === 'object' && arg !== null).toBe(false);
    }
  });
});

describe('usePlaybookOptions.handlePlaybookOptions', () => {
  it('injects the structured playbook_options Assistant message', () => {
    jest.spyOn(console, 'log').mockImplementation(() => {});
    const { result, inject } = setup();
    act(() => result.current.handlePlaybookOptions(payload()));

    expect(inject).toHaveBeenCalledTimes(1);
    const msg = inject.mock.calls[0][0];
    expect(msg.role).toBe('Assistant');
    expect(msg.content).toContain('Which playbook');
    expect(msg.metadata).toMatchObject({ responseType: 'playbook_options' });
    jest.restoreAllMocks();
  });
});
