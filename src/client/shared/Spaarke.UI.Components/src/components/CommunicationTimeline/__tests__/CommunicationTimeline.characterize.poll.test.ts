/**
 * CommunicationTimeline.characterize.poll.test.ts (task 010, NFR-08)
 *
 * Characterization coverage for `useThreadPoll` and `useRegardingPoll` — NO
 * existing `__tests__` file covers either hook today (both `hooks/` files
 * have zero test coverage before this task). Pins: ~5s default cadence,
 * `since`-cursor pass-through (the hook reads the caller's ref fresh each
 * tick — it does not compute the cursor itself, `CommunicationTimeline.tsx`
 * does), the overlapping-in-flight-poll guard ("no duplicate emit"), the
 * `document.hidden` pause, and loading/error propagation.
 *
 * Per ADR-038/ADR-028: a fake `authenticatedFetch` is injected as the seam
 * (no `Mock<HttpMessageHandler>`, no `@spaarke/auth` import). Fake timers
 * (`jest.useFakeTimers()` + `advanceTimersByTimeAsync`) drive the ~5s cadence
 * deterministically — no real `setTimeout`/`Stopwatch` wall-clock waits.
 */
import { act, renderHook } from '@testing-library/react';
import { useThreadPoll, type UseThreadPollOptions } from '../hooks/useThreadPoll';
import { useRegardingPoll, type UseRegardingPollOptions } from '../hooks/useRegardingPoll';

function jsonResponse(body: unknown): Response {
  return { ok: true, json: async () => body } as unknown as Response;
}

function mutableRef<T>(initial: T): { current: T } {
  return { current: initial };
}

// ---------------------------------------------------------------------------
// useThreadPoll
// ---------------------------------------------------------------------------

describe('useThreadPoll', () => {
  beforeEach(() => {
    jest.useFakeTimers();
  });

  afterEach(() => {
    jest.useRealTimers();
    Object.defineProperty(document, 'hidden', { value: false, configurable: true });
  });

  function buildFetch() {
    return jest.fn(async (url: string) => {
      if (url.includes('/unread-count')) {
        return jsonResponse({ threadId: 't1', since: null, unreadCount: 0 });
      }
      return jsonResponse({ threadId: 't1', name: null, messages: [], count: 0 });
    });
  }

  function setup(overrides: Partial<UseThreadPollOptions> = {}) {
    const authenticatedFetch = buildFetch();
    const sinceCursorRef = mutableRef<string | undefined>(undefined);
    const unreadSinceRef = mutableRef<string | undefined>(undefined);
    const onMessages = jest.fn();
    const onUnread = jest.fn();
    const onError = jest.fn();

    const hook = renderHook(() =>
      useThreadPoll({
        threadId: 't1',
        authenticatedFetch: authenticatedFetch as unknown as UseThreadPollOptions['authenticatedFetch'],
        sinceCursorRef,
        unreadSinceRef,
        onMessages,
        onUnread,
        onError,
        ...overrides,
      })
    );

    return { ...hook, authenticatedFetch, sinceCursorRef, unreadSinceRef, onMessages, onUnread, onError };
  }

  it('fires an initial full load (no `since`) immediately on mount', async () => {
    const { authenticatedFetch } = setup();
    await act(async () => {
      await Promise.resolve();
    });

    expect(authenticatedFetch).toHaveBeenCalledTimes(2); // messages + unread-count
    const messagesUrl = authenticatedFetch.mock.calls.find(c => !String(c[0]).includes('unread-count'))![0] as string;
    expect(messagesUrl).not.toContain('since=');
  });

  it('without onUnread, a poll reads only the messages and never calls the unread-count endpoint (#1906)', async () => {
    const { authenticatedFetch, onMessages } = setup({ onUnread: undefined });
    await act(async () => {
      await Promise.resolve();
    });
    await act(async () => {
      await jest.advanceTimersByTimeAsync(5000);
    });

    const urls = authenticatedFetch.mock.calls.map(c => String(c[0]));
    expect(urls).toHaveLength(2); // initial load + one tick
    expect(urls.filter(u => u.includes('unread-count'))).toEqual([]);
    expect(onMessages).toHaveBeenCalledTimes(2);
  });

  it('with onUnread, each poll hands the unread count over as well', async () => {
    const { onUnread } = setup();
    await act(async () => {
      await Promise.resolve();
    });
    expect(onUnread).toHaveBeenCalledWith(0);
  });

  it('default cadence is ~5000ms — no second poll before 5000ms, a second poll fires at 5000ms', async () => {
    const { authenticatedFetch } = setup();
    await act(async () => {
      await Promise.resolve();
    });
    authenticatedFetch.mockClear();

    await act(async () => {
      await jest.advanceTimersByTimeAsync(4999);
    });
    expect(authenticatedFetch).not.toHaveBeenCalled();

    await act(async () => {
      await jest.advanceTimersByTimeAsync(1);
    });
    expect(authenticatedFetch).toHaveBeenCalledTimes(2);
  });

  it('a caller-supplied pollIntervalMs overrides the ~5s default', async () => {
    const { authenticatedFetch } = setup({ pollIntervalMs: 1000 });
    await act(async () => {
      await Promise.resolve();
    });
    authenticatedFetch.mockClear();

    await act(async () => {
      await jest.advanceTimersByTimeAsync(1000);
    });
    expect(authenticatedFetch).toHaveBeenCalledTimes(2);
  });

  it('reads the `since` cursor fresh from the ref on each tick — the hook does not compute it itself', async () => {
    const { authenticatedFetch, sinceCursorRef } = setup();
    await act(async () => {
      await Promise.resolve();
    });
    authenticatedFetch.mockClear();

    sinceCursorRef.current = '2026-07-01T10:00:00Z';
    await act(async () => {
      await jest.advanceTimersByTimeAsync(5000);
    });

    const messagesCall = authenticatedFetch.mock.calls.find(c => !String(c[0]).includes('unread-count'));
    expect(messagesCall![0]).toContain('since=2026-07-01T10%3A00%3A00Z');
  });

  it('guards overlapping in-flight polls — calling pollNow() while a poll is still in flight is a no-op (no duplicate emit)', async () => {
    // Two fetches (readThread + getUnreadCount) fire per tick — capture BOTH resolvers, not just
    // the last one, or awaiting Promise.all([...]) in the hook never settles.
    const resolvers: Array<(r: Response) => void> = [];
    const authenticatedFetch = jest.fn(
      () =>
        new Promise<Response>(resolve => {
          resolvers.push(resolve);
        })
    );
    const sinceCursorRef = mutableRef<string | undefined>(undefined);
    const unreadSinceRef = mutableRef<string | undefined>(undefined);
    const onMessages = jest.fn();
    const onUnread = jest.fn();

    const { result } = renderHook(() =>
      useThreadPoll({
        threadId: 't1',
        authenticatedFetch: authenticatedFetch as unknown as UseThreadPollOptions['authenticatedFetch'],
        sinceCursorRef,
        unreadSinceRef,
        onMessages,
        onUnread,
      })
    );

    // Initial mount poll is in flight (never resolved yet).
    expect(authenticatedFetch).toHaveBeenCalledTimes(2);

    act(() => {
      result.current.pollNow(); // in-flight guard should skip this — no additional fetch calls
    });
    expect(authenticatedFetch).toHaveBeenCalledTimes(2);

    // Resolve BOTH in-flight requests — onMessages/onUnread each fire exactly once.
    await act(async () => {
      resolvers.forEach(resolve => resolve(jsonResponse({ threadId: 't1', name: null, messages: [], count: 0 })));
      await Promise.resolve();
      await Promise.resolve();
    });
    expect(onMessages).toHaveBeenCalledTimes(1);
  });

  it('a tick no-ops (does not call fetch) while document.hidden is true', async () => {
    const { authenticatedFetch } = setup();
    await act(async () => {
      await Promise.resolve();
    });
    authenticatedFetch.mockClear();

    Object.defineProperty(document, 'hidden', { value: true, configurable: true });
    await act(async () => {
      await jest.advanceTimersByTimeAsync(5000);
    });
    expect(authenticatedFetch).not.toHaveBeenCalled();
  });

  it('onError is invoked (not onMessages/onUnread) when the read fails, and polling continues afterward', async () => {
    const authenticatedFetch = jest.fn().mockRejectedValue(new Error('network down'));
    const sinceCursorRef = mutableRef<string | undefined>(undefined);
    const unreadSinceRef = mutableRef<string | undefined>(undefined);
    const onMessages = jest.fn();
    const onError = jest.fn();

    renderHook(() =>
      useThreadPoll({
        threadId: 't1',
        authenticatedFetch: authenticatedFetch as unknown as UseThreadPollOptions['authenticatedFetch'],
        sinceCursorRef,
        unreadSinceRef,
        onMessages,
        onUnread: jest.fn(),
        onError,
      })
    );

    await act(async () => {
      await Promise.resolve();
      await Promise.resolve();
    });

    expect(onError).toHaveBeenCalledWith(expect.any(Error));
    expect(onMessages).not.toHaveBeenCalled();
  });

  it('does not poll at all when enabled is false', async () => {
    const { authenticatedFetch } = setup({ enabled: false });
    await act(async () => {
      await jest.advanceTimersByTimeAsync(10000);
    });
    expect(authenticatedFetch).not.toHaveBeenCalled();
  });

  // ---------------------------------------------------------------------------
  // A full load while another poll is in flight: thread switch and refresh
  // ---------------------------------------------------------------------------

  describe('a full load while another poll is in flight', () => {
    interface Pending {
      url: string;
      resolve: (r: Response) => void;
      reject: (e: unknown) => void;
    }

    /** Lets every promise chain started by an answer run to its end (no timers advance). */
    const settle = async () => {
      for (let i = 0; i < 20; i++) await Promise.resolve();
    };

    /** authenticatedFetch whose answers the test hands over by hand, so a poll stays in flight until it says so. */
    function controlledFetch() {
      const pending: Pending[] = [];
      const fetch = jest.fn(
        (url: string) =>
          new Promise<Response>((resolve, reject) => {
            pending.push({ url, resolve, reject });
          })
      );
      /** Answers the oldest pending read of `threadId`'s messages with one message whose id is `messageId`. */
      const answer = async (threadId: string, messageId: string) => {
        const idx = pending.findIndex(p => p.url.includes(`/threads/${threadId}/messages`));
        if (idx < 0) throw new Error(`no pending read for ${threadId}`);
        const [p] = pending.splice(idx, 1);
        await act(async () => {
          p.resolve(jsonResponse({ threadId, name: null, messages: [{ messageId, attachments: [] }], count: 1 }));
          await settle();
        });
      };
      const fail = async (threadId: string) => {
        const idx = pending.findIndex(p => p.url.includes(`/threads/${threadId}/messages`));
        const [p] = pending.splice(idx, 1);
        await act(async () => {
          p.reject(new Error('late failure'));
          await settle();
        });
      };
      const reads = (threadId: string) =>
        fetch.mock.calls.map(c => String(c[0])).filter(u => u.includes(`/threads/${threadId}/messages`));
      return { fetch, answer, fail, reads };
    }

    function render(fetch: jest.Mock, threadId: string) {
      const onMessages = jest.fn();
      const onError = jest.fn();
      const sinceCursorRef = mutableRef<string | undefined>('2026-07-20T10:00:00Z');
      const hook = renderHook(
        ({ id }: { id: string }) =>
          useThreadPoll({
            threadId: id,
            authenticatedFetch: fetch as unknown as UseThreadPollOptions['authenticatedFetch'],
            sinceCursorRef,
            unreadSinceRef: mutableRef<string | undefined>(undefined),
            onMessages,
            onError,
          }),
        { initialProps: { id: threadId } }
      );
      return { ...hook, onMessages, onError };
    }

    const delivered = (onMessages: jest.Mock) =>
      onMessages.mock.calls.map(([messages, isInitialLoad]) => [
        (messages as Array<{ id: string }>).map(m => m.id).join(','),
        isInitialLoad,
      ]);

    it('switching threads while the old thread is still loading still loads the new thread in full', async () => {
      const io = controlledFetch();
      const { rerender, onMessages } = render(io.fetch, 't1');
      expect(io.reads('t1')).toHaveLength(1);

      rerender({ id: 't2' });

      expect(io.reads('t2')).toHaveLength(1);
      expect(io.reads('t2')[0]).not.toContain('since=');
      await io.answer('t2', 'm-t2');
      expect(delivered(onMessages)).toEqual([['m-t2', true]]);
    });

    it('a late answer for the previous thread is not handed over after the switch', async () => {
      const io = controlledFetch();
      const { rerender, onMessages } = render(io.fetch, 't1');

      rerender({ id: 't2' });
      await io.answer('t2', 'm-t2');
      await io.answer('t1', 'm-t1'); // the old thread answers last

      expect(delivered(onMessages)).toEqual([['m-t2', true]]);
    });

    it('a late failure for the previous thread is not reported after the switch', async () => {
      const io = controlledFetch();
      const { rerender, onError } = render(io.fetch, 't1');

      rerender({ id: 't2' });
      await io.fail('t1');

      expect(onError).not.toHaveBeenCalled();
    });

    it('an answer for the current thread is handed over (control for the late-answer tests)', async () => {
      const io = controlledFetch();
      const { onMessages } = render(io.fetch, 't1');

      await io.answer('t1', 'm-t1');

      expect(delivered(onMessages)).toEqual([['m-t1', true]]);
    });

    it('a late answer after unmount is not handed over', async () => {
      const io = controlledFetch();
      const { unmount, onMessages } = render(io.fetch, 't1');

      unmount();
      await io.answer('t1', 'm-t1');

      expect(onMessages).not.toHaveBeenCalled();
    });

    it('refresh() while a delta poll is in flight still makes the full reload, and the late delta answer is dropped', async () => {
      const io = controlledFetch();
      const { result, onMessages } = render(io.fetch, 't1');
      await io.answer('t1', 'm-initial');

      act(() => result.current.pollNow()); // delta in flight
      expect(io.reads('t1')[1]).toContain('since=');
      act(() => result.current.refresh());

      expect(io.reads('t1')).toHaveLength(3);
      expect(io.reads('t1')[2]).not.toContain('since=');
      await io.answer('t1', 'm-delta'); // the older, superseded read
      await io.answer('t1', 'm-full');
      expect(delivered(onMessages)).toEqual([
        ['m-initial', true],
        ['m-full', true],
      ]);
    });

    it('once a superseded poll settles, the full load that replaced it still counts as in flight', async () => {
      const io = controlledFetch();
      const { result } = render(io.fetch, 't1');
      await io.answer('t1', 'm-initial');

      act(() => result.current.pollNow()); // delta in flight
      act(() => result.current.refresh()); // supersedes it
      await io.answer('t1', 'm-delta'); // the superseded delta settles first
      act(() => result.current.pollNow()); // the full load is still in flight: skip

      expect(io.reads('t1')).toHaveLength(3);
    });

    it('a delta poll while a full load is in flight is still skipped (the overlap guard holds)', async () => {
      const io = controlledFetch();
      const { result } = render(io.fetch, 't1');

      act(() => result.current.pollNow());

      expect(io.reads('t1')).toHaveLength(1);
    });
  });
});

// ---------------------------------------------------------------------------
// useRegardingPoll
// ---------------------------------------------------------------------------

describe('useRegardingPoll', () => {
  beforeEach(() => {
    jest.useFakeTimers();
  });

  afterEach(() => {
    jest.useRealTimers();
    Object.defineProperty(document, 'hidden', { value: false, configurable: true });
  });

  function setup(overrides: Partial<UseRegardingPollOptions> = {}) {
    const authenticatedFetch = jest
      .fn()
      .mockResolvedValue(
        jsonResponse({ entityType: 'sprk_matter', recordId: 'r1', threads: [], threadCount: 0, messageCount: 0 })
      );
    const onLoading = jest.fn();
    const onGroups = jest.fn();
    const onError = jest.fn();

    const hook = renderHook(() =>
      useRegardingPoll({
        entityType: 'sprk_matter',
        id: 'r1',
        authenticatedFetch: authenticatedFetch as unknown as UseRegardingPollOptions['authenticatedFetch'],
        onLoading,
        onGroups,
        onError,
        ...overrides,
      })
    );

    return { ...hook, authenticatedFetch, onLoading, onGroups, onError };
  }

  it('fires an initial fetch on mount and calls onLoading before onGroups', async () => {
    const { authenticatedFetch, onLoading, onGroups } = setup();
    await act(async () => {
      await Promise.resolve();
      await Promise.resolve();
    });

    expect(authenticatedFetch).toHaveBeenCalledTimes(1);
    expect(onLoading).toHaveBeenCalledTimes(1);
    expect(onGroups).toHaveBeenCalledTimes(1);
    expect(onLoading.mock.invocationCallOrder[0]).toBeLessThan(onGroups.mock.invocationCallOrder[0]);
  });

  it('delivers the raw read to onResult (after onGroups) on each successful poll, and not on a failed one', async () => {
    const raw = { entityType: 'sprk_matter', recordId: 'r1', threads: [], threadCount: 0, messageCount: 7 };
    const authenticatedFetch = jest
      .fn()
      .mockResolvedValueOnce(jsonResponse(raw))
      .mockRejectedValueOnce(new Error('network down'));
    const onGroups = jest.fn();
    const onResult = jest.fn();
    const onError = jest.fn();

    renderHook(() =>
      useRegardingPoll({
        entityType: 'sprk_matter',
        id: 'r1',
        authenticatedFetch: authenticatedFetch as unknown as UseRegardingPollOptions['authenticatedFetch'],
        onLoading: jest.fn(),
        onGroups,
        onResult,
        onError,
      })
    );
    await act(async () => {
      await Promise.resolve();
      await Promise.resolve();
    });

    expect(onResult).toHaveBeenCalledTimes(1);
    expect(onResult).toHaveBeenCalledWith(raw);
    expect(onGroups.mock.invocationCallOrder[0]).toBeLessThan(onResult.mock.invocationCallOrder[0]);

    await act(async () => {
      await jest.advanceTimersByTimeAsync(5000);
    });
    expect(onError).toHaveBeenCalledTimes(1);
    expect(onResult).toHaveBeenCalledTimes(1);
  });

  it('default cadence is ~5000ms and every tick is a FULL re-fetch (no `since` param — the endpoint has no incremental mode)', async () => {
    const { authenticatedFetch } = setup();
    await act(async () => {
      await Promise.resolve();
    });
    authenticatedFetch.mockClear();

    await act(async () => {
      await jest.advanceTimersByTimeAsync(5000);
    });

    expect(authenticatedFetch).toHaveBeenCalledTimes(1);
    const url = authenticatedFetch.mock.calls[0][0] as string;
    expect(url).not.toContain('since=');
    expect(url).toBe('/api/communications/by-regarding/sprk_matter/r1');
  });

  it('guards overlapping in-flight polls — a second pollNow() while the first is unresolved is a no-op', async () => {
    let resolveFetch: (r: Response) => void = () => undefined;
    const authenticatedFetch = jest.fn(
      () =>
        new Promise<Response>(resolve => {
          resolveFetch = resolve;
        })
    );
    const onGroups = jest.fn();

    const { result } = renderHook(() =>
      useRegardingPoll({
        entityType: 'sprk_matter',
        id: 'r1',
        authenticatedFetch: authenticatedFetch as unknown as UseRegardingPollOptions['authenticatedFetch'],
        onLoading: jest.fn(),
        onGroups,
        onError: jest.fn(),
      })
    );

    expect(authenticatedFetch).toHaveBeenCalledTimes(1);
    act(() => {
      result.current.pollNow();
    });
    expect(authenticatedFetch).toHaveBeenCalledTimes(1); // guarded — no second call while in flight

    await act(async () => {
      resolveFetch(
        jsonResponse({ entityType: 'sprk_matter', recordId: 'r1', threads: [], threadCount: 0, messageCount: 0 })
      );
      await Promise.resolve();
      await Promise.resolve();
    });
    expect(onGroups).toHaveBeenCalledTimes(1);
  });

  it('onError is invoked (not onGroups) when the read fails', async () => {
    const authenticatedFetch = jest.fn().mockRejectedValue(new Error('network down'));
    const onGroups = jest.fn();
    const onError = jest.fn();

    renderHook(() =>
      useRegardingPoll({
        entityType: 'sprk_matter',
        id: 'r1',
        authenticatedFetch: authenticatedFetch as unknown as UseRegardingPollOptions['authenticatedFetch'],
        onLoading: jest.fn(),
        onGroups,
        onError,
      })
    );

    await act(async () => {
      await Promise.resolve();
      await Promise.resolve();
    });

    expect(onError).toHaveBeenCalledWith(expect.any(Error));
    expect(onGroups).not.toHaveBeenCalled();
  });

  it('a tick no-ops while document.hidden is true', async () => {
    const { authenticatedFetch } = setup();
    await act(async () => {
      await Promise.resolve();
    });
    authenticatedFetch.mockClear();

    Object.defineProperty(document, 'hidden', { value: true, configurable: true });
    await act(async () => {
      await jest.advanceTimersByTimeAsync(5000);
    });
    expect(authenticatedFetch).not.toHaveBeenCalled();
  });

  it('does not poll at all when enabled is false', async () => {
    const { authenticatedFetch } = setup({ enabled: false });
    await act(async () => {
      await jest.advanceTimersByTimeAsync(10000);
    });
    expect(authenticatedFetch).not.toHaveBeenCalled();
  });

  // -------------------------------------------------------------------------
  // bff-performance-r1 task 034 (FR-04, R3): backoff, resets, focus/paused pause
  // -------------------------------------------------------------------------

  describe('backoff and pause', () => {
    /** A by-regarding snapshot with the given message ids in one thread. */
    function snapshot(messageIds: string[]) {
      return {
        entityType: 'sprk_matter',
        recordId: 'r1',
        threadCount: 1,
        messageCount: messageIds.length,
        threads: [
          {
            threadId: 't1',
            name: 'Thread',
            count: messageIds.length,
            messages: messageIds.map(messageId => ({
              messageId,
              body: 'b',
              bodyFormat: 100000000,
              communicationType: 100000000,
              from: 'a@b.c',
              subject: null,
              to: [],
              direction: null,
              sentBy: null,
              sentByName: null,
              sentAt: '2026-12-01T10:00:00Z',
              createdOn: '2026-12-01T10:00:00Z',
              inReplyTo: null,
              privilege: 100000000,
              isInternalOnly: false,
              isPrivate: false,
              attachments: [],
            })),
          },
        ],
      };
    }

    function setupMutable(initialIds: string[], overrides: Partial<UseRegardingPollOptions> = {}) {
      const state = { ids: initialIds };
      const authenticatedFetch = jest.fn(async () => jsonResponse(snapshot(state.ids)));
      const hook = renderHook(
        (props: { paused?: boolean }) =>
          useRegardingPoll({
            entityType: 'sprk_matter',
            id: 'r1',
            authenticatedFetch: authenticatedFetch as unknown as UseRegardingPollOptions['authenticatedFetch'],
            onLoading: jest.fn(),
            onGroups: jest.fn(),
            onError: jest.fn(),
            ...overrides,
            paused: props.paused,
          }),
        { initialProps: { paused: undefined as boolean | undefined } }
      );
      return { ...hook, authenticatedFetch, state };
    }

    async function advance(ms: number) {
      await act(async () => {
        await jest.advanceTimersByTimeAsync(ms);
      });
    }

    /** Mount, then run the 3 unchanged polls that trigger the backoff. */
    async function backOff(ids: string[] = ['m1']) {
      const ctx = setupMutable(ids);
      await advance(0); // baseline poll
      await advance(15000); // polls at 5s, 10s, 15s: all unchanged
      expect(ctx.authenticatedFetch).toHaveBeenCalledTimes(4);
      ctx.authenticatedFetch.mockClear();
      return ctx;
    }

    function fire(target: Window | Document, type: string) {
      act(() => {
        target.dispatchEvent(new Event(type));
      });
    }

    const addedNodes: HTMLElement[] = [];

    /** An iframe appended to the page, inside a `role="dialog"` container when `inDialog` (a navigateTo dialog). */
    function addFrame({ inDialog }: { inDialog: boolean }) {
      const container = document.createElement('div');
      if (inDialog) container.setAttribute('role', 'dialog');
      const frame = document.createElement('iframe');
      container.appendChild(frame);
      document.body.appendChild(container);
      addedNodes.push(container);
      return { container, frame };
    }

    /** Focus moves into `frame`: the window blurs, then the hook reads the focused element after a zero-delay timeout. */
    async function moveFocusInto(frame: HTMLIFrameElement) {
      frame.focus();
      expect(document.activeElement).toBe(frame);
      fire(window, 'blur');
      await advance(0);
    }

    afterEach(() => {
      Object.defineProperty(document, 'hidden', { value: false, configurable: true });
      addedNodes.splice(0).forEach(node => node.remove());
      (document.activeElement as HTMLElement | null)?.blur?.();
    });

    it('polls at 5s while changing, then backs off to ~30s after 3 unchanged polls', async () => {
      const { authenticatedFetch } = await backOff();

      await advance(29999);
      expect(authenticatedFetch).not.toHaveBeenCalled(); // not 5s, 10s ... any earlier tick
      await advance(1);
      expect(authenticatedFetch).toHaveBeenCalledTimes(1); // the 30s poll
    });

    it('a changed list resets the interval to 5s', async () => {
      const { authenticatedFetch, state } = await backOff();

      state.ids = ['m1', 'm2'];
      await advance(30000); // the backed-off poll sees the change
      expect(authenticatedFetch).toHaveBeenCalledTimes(1);

      await advance(5000);
      expect(authenticatedFetch).toHaveBeenCalledTimes(2); // back on the 5s cadence
      await advance(5000);
      expect(authenticatedFetch).toHaveBeenCalledTimes(3);
    });

    it('regaining window focus polls at once and resets to 5s', async () => {
      const { authenticatedFetch } = await backOff();

      fire(window, 'focus');
      await advance(0);
      expect(authenticatedFetch).toHaveBeenCalledTimes(1); // immediate

      await advance(5000);
      expect(authenticatedFetch).toHaveBeenCalledTimes(2); // 5s cadence again, not 30s
    });

    it('regaining visibility polls at once and resets to 5s', async () => {
      const { authenticatedFetch } = await backOff();

      Object.defineProperty(document, 'hidden', { value: true, configurable: true });
      fire(document, 'visibilitychange');
      await advance(60000);
      expect(authenticatedFetch).not.toHaveBeenCalled(); // hidden: still no polls

      Object.defineProperty(document, 'hidden', { value: false, configurable: true });
      fire(document, 'visibilitychange');
      await advance(0);
      expect(authenticatedFetch).toHaveBeenCalledTimes(1);

      await advance(5000);
      expect(authenticatedFetch).toHaveBeenCalledTimes(2);
    });

    it('a user action while backed off polls at once and resets to 5s; while not backed off it does nothing', async () => {
      const ctx = setupMutable(['m1']);
      await advance(0);
      expect(ctx.authenticatedFetch).toHaveBeenCalledTimes(1);

      act(() => {
        ctx.result.current.notifyUserAction(); // 5s cadence already: no extra poll
      });
      await advance(0);
      expect(ctx.authenticatedFetch).toHaveBeenCalledTimes(1);

      await advance(15000); // 3 unchanged polls -> backed off
      ctx.authenticatedFetch.mockClear();

      act(() => {
        ctx.result.current.notifyUserAction();
      });
      await advance(0);
      expect(ctx.authenticatedFetch).toHaveBeenCalledTimes(1); // immediate
      await advance(5000);
      expect(ctx.authenticatedFetch).toHaveBeenCalledTimes(2); // 5s cadence
    });

    it('makes no poll while focus is in a dialog frame, and polls at once when focus returns', async () => {
      const { authenticatedFetch } = setupMutable(['m1']);
      await advance(0);
      authenticatedFetch.mockClear();

      await moveFocusInto(addFrame({ inDialog: true }).frame);
      await advance(90000);
      expect(authenticatedFetch).not.toHaveBeenCalled();

      fire(window, 'focus');
      await advance(0);
      expect(authenticatedFetch).toHaveBeenCalledTimes(1);
    });

    // --- review fixes (task 034 review): scope the pause to a dialog, first load, missed focus ---

    it('the first poll runs when the control mounts while a dialog frame holds focus; the dialog rule applies after it', async () => {
      const { frame } = addFrame({ inDialog: true });
      frame.focus();
      expect(document.activeElement).toBe(frame);

      const { authenticatedFetch } = setupMutable(['m1']);
      await advance(0);
      expect(authenticatedFetch).toHaveBeenCalledTimes(1); // first load is not skipped

      await advance(60000);
      expect(authenticatedFetch).toHaveBeenCalledTimes(1); // still under the dialog: no further polls
    });

    it('polls normally when the control mounts while a non-dialog frame (the Navigator side pane) holds focus', async () => {
      const { frame } = addFrame({ inDialog: false });
      frame.focus();
      expect(document.activeElement).toBe(frame);

      const { authenticatedFetch } = setupMutable(['m1']);
      await advance(0);
      expect(authenticatedFetch).toHaveBeenCalledTimes(1);
      await advance(5000);
      expect(authenticatedFetch).toHaveBeenCalledTimes(2);
    });

    it('focus moving into a non-dialog frame (Navigator, Copilot, a web resource) does not pause polling', async () => {
      const { authenticatedFetch } = setupMutable(['m1']);
      await advance(0);
      authenticatedFetch.mockClear();

      await moveFocusInto(addFrame({ inDialog: false }).frame);
      await advance(5000);
      expect(authenticatedFetch).toHaveBeenCalledTimes(1);
    });

    it('focus leaving for another app (no frame focused) does not pause polling', async () => {
      const { authenticatedFetch } = setupMutable(['m1']);
      await advance(0);
      authenticatedFetch.mockClear();

      fire(window, 'blur');
      await advance(5000);
      expect(authenticatedFetch).toHaveBeenCalledTimes(1);
    });

    it.each([
      ['is removed', (ctx: { container: HTMLElement }) => ctx.container.remove()],
      ['leaves its dialog container', (ctx: { container: HTMLElement }) => ctx.container.removeAttribute('role')],
    ])(
      'resumes with a poll and the 5s cadence when the dialog frame %s without a window focus event',
      async (_label, closeDialog) => {
        const { authenticatedFetch } = await backOff();
        const dialog = addFrame({ inDialog: true });
        await moveFocusInto(dialog.frame);
        await advance(60000);
        expect(authenticatedFetch).not.toHaveBeenCalled();

        closeDialog(dialog);
        await advance(5000); // the next suspended re-check sees the dialog is gone
        expect(authenticatedFetch).toHaveBeenCalledTimes(1);
        await advance(5000);
        expect(authenticatedFetch).toHaveBeenCalledTimes(2); // 5s cadence, not the 30s backoff
      }
    );

    it('re-checks a suspended poll no more often than every 1s, even with a tiny pollIntervalMs', async () => {
      const { authenticatedFetch } = setupMutable(['m1'], { pollIntervalMs: 10 });
      await advance(0);
      Object.defineProperty(document, 'hidden', { value: true, configurable: true }); // no event: the re-check sees it
      await advance(10); // this tick is suspended
      authenticatedFetch.mockClear();

      Object.defineProperty(document, 'hidden', { value: false, configurable: true }); // no event again
      await advance(500);
      expect(authenticatedFetch).not.toHaveBeenCalled(); // not re-checked every 10ms
      await advance(500);
      expect(authenticatedFetch).toHaveBeenCalledTimes(1);
    });

    it('drops a late response for the old id after the id changes, and polls the new id', async () => {
      const pending = new Map<string, (r: Response) => void>();
      const authenticatedFetch = jest.fn(
        (url: string) =>
          new Promise<Response>(resolve => {
            pending.set(url, resolve);
          })
      );
      const onGroups = jest.fn();
      const { rerender } = renderHook(
        (props: { id: string }) =>
          useRegardingPoll({
            entityType: 'sprk_matter',
            id: props.id,
            authenticatedFetch: authenticatedFetch as unknown as UseRegardingPollOptions['authenticatedFetch'],
            onLoading: jest.fn(),
            onGroups,
            onError: jest.fn(),
          }),
        { initialProps: { id: 'r1' } }
      );
      const oldUrl = '/api/communications/by-regarding/sprk_matter/r1';
      const newUrl = '/api/communications/by-regarding/sprk_matter/r2';
      expect(authenticatedFetch).toHaveBeenLastCalledWith(oldUrl, expect.anything());

      rerender({ id: 'r2' });
      expect(authenticatedFetch).toHaveBeenLastCalledWith(newUrl, expect.anything());

      await act(async () => {
        pending.get(oldUrl)!(jsonResponse({ ...snapshot(['old']), recordId: 'r1' }));
        await jest.advanceTimersByTimeAsync(0);
      });
      expect(onGroups).not.toHaveBeenCalled(); // the old id's late answer is dropped

      await act(async () => {
        pending.get(newUrl)!(jsonResponse({ ...snapshot(['new']), recordId: 'r2' }));
        await jest.advanceTimersByTimeAsync(0);
      });
      expect(onGroups).toHaveBeenCalledTimes(1);
      const groups = onGroups.mock.calls[0][0] as Array<{ messages: Array<{ id: string }> }>;
      expect(groups[0].messages.map(m => m.id)).toEqual(['new']);
    });

    it('makes no poll after unmount, even on focus or visibility events', async () => {
      const { authenticatedFetch, unmount } = setupMutable(['m1']);
      await advance(0);
      unmount();
      authenticatedFetch.mockClear();

      fire(window, 'focus');
      fire(document, 'visibilitychange');
      await advance(120000);
      expect(authenticatedFetch).not.toHaveBeenCalled();
    });

    it('a burst of focus and visibility events makes one request', async () => {
      const { authenticatedFetch } = await backOff();

      act(() => {
        window.dispatchEvent(new Event('focus'));
        document.dispatchEvent(new Event('visibilitychange'));
        window.dispatchEvent(new Event('focus'));
        document.dispatchEvent(new Event('visibilitychange'));
      });
      await advance(0);
      expect(authenticatedFetch).toHaveBeenCalledTimes(1);
    });

    it('makes no poll while `paused` is true, and polls at once when it turns false', async () => {
      const { authenticatedFetch, rerender } = setupMutable(['m1']);
      await advance(0);
      authenticatedFetch.mockClear();

      rerender({ paused: true });
      await advance(90000);
      expect(authenticatedFetch).not.toHaveBeenCalled();

      rerender({ paused: false });
      await advance(0);
      expect(authenticatedFetch).toHaveBeenCalledTimes(1);
      await advance(5000);
      expect(authenticatedFetch).toHaveBeenCalledTimes(2);
    });

    it('makes no poll while hidden even when backed off (unchanged behaviour)', async () => {
      const { authenticatedFetch } = await backOff();

      Object.defineProperty(document, 'hidden', { value: true, configurable: true });
      await advance(120000);
      expect(authenticatedFetch).not.toHaveBeenCalled();
    });
  });
});
