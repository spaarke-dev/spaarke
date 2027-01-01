/**
 * useInjectionQueue: a local Assistant message is shown only in the chat it was made in.
 */

import { act, renderHook } from '@testing-library/react';
import type { IChatMessage } from '@spaarke/ui-components';

import { useInjectionQueue } from '../useInjectionQueue';

const said = (content: string): IChatMessage => ({ role: 'Assistant', content, timestamp: '2027-01-01T00:00:00Z' });

function renderQueue(chatSessionId: string | null) {
  const view = renderHook(({ id }) => useInjectionQueue(id), { initialProps: { id: chatSessionId } });
  return {
    queue: () => view.result.current,
    show: (id: string | null) => view.rerender({ id }),
    shown: () => view.result.current.pendingInjection?.content ?? null,
    taken: () => act(() => view.result.current.handleLocalMessageInjected()),
  };
}

describe('useInjectionQueue', () => {
  it('shows the messages of the open chat in order', () => {
    const q = renderQueue('chat-a');
    act(() => {
      q.queue().enqueue(said('one'));
      q.queue().enqueue(said('two'));
    });

    expect(q.shown()).toBe('one');
    q.taken();
    expect(q.shown()).toBe('two');
    q.taken();
    expect(q.shown()).toBeNull();
  });

  it('drops the messages still waiting at a switch', () => {
    const q = renderQueue('chat-a');
    act(() => {
      q.queue().enqueue(said('one of A'));
      q.queue().enqueue(said('two of A'));
    });

    q.show('chat-b');

    expect(q.shown()).toBeNull();
    q.taken();
    expect(q.shown()).toBeNull();
  });

  it.each(['enqueue', 'inject'] as const)('does not show in chat B a message of chat A given to %s', (method) => {
    const q = renderQueue('chat-a');
    const forA = q.queue()[method];
    q.show('chat-b');
    act(() => q.queue().enqueue(said('of B')));

    act(() => forA(said('of A')));

    expect(q.shown()).toBe('of B');
    q.taken();
    expect(q.shown()).toBeNull();
  });

  it('shows a message of chat A made once A is open again', () => {
    const q = renderQueue('chat-a');
    const forA = q.queue().enqueue;
    q.show('chat-b');
    q.show('chat-a');

    act(() => forA(said('of A')));

    expect(q.shown()).toBe('of A');
  });

  it('does not show a message of a chat in the new one started after it', () => {
    const q = renderQueue('chat-a');
    const forA = q.queue().enqueue;
    q.show(null);

    act(() => forA(said('of A')));

    expect(q.shown()).toBeNull();
  });

  it('keeps the messages of a chat without a session id, also once it has one', () => {
    const q = renderQueue(null);
    const beforeTheId = q.queue().enqueue;
    act(() => {
      beforeTheId(said('one'));
      beforeTheId(said('two'));
    });

    q.show('chat-a');

    expect(q.shown()).toBe('one');
    q.taken();
    expect(q.shown()).toBe('two');
    q.taken();
    act(() => beforeTheId(said('three')));
    expect(q.shown()).toBe('three');
  });

  it('does not carry a chat without an id into a session the pane switches to', () => {
    const q = renderQueue(null);
    const forUnnamed = q.queue().enqueue;
    act(() => forUnnamed(said('waiting')));

    act(() => q.queue().openChat('chat-a'));
    q.show('chat-a');
    act(() => forUnnamed(said('late')));

    expect(q.shown()).toBeNull();
  });

  it('shows a message about the open chat in whichever chat that is', () => {
    const q = renderQueue('chat-a');
    const inOpenChat = q.queue().enqueueInOpenChat;
    q.show('chat-b');

    act(() => inOpenChat(said('of the open chat')));

    expect(q.shown()).toBe('of the open chat');
  });
});
