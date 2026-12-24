/**
 * ConversationWorkspace.unreadCounts.test.tsx
 *
 * The thread list asks for its unread counts a few at a time and shows each badge as its own answer arrives. Each count call
 * here is held until the test answers it.
 */
import * as React from 'react';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { ConversationWorkspace } from '../ConversationWorkspace';
import type { IConversationRendererProps } from '../ConversationWorkspace';
import { throwingAuthenticatedFetch } from '../../../__tests__/helpers/authenticatedFetchDouble';

const AT_ONCE = 6;

let reportInView: (() => void) | undefined;
const holder = globalThis as { IntersectionObserver?: unknown };
const original = holder.IntersectionObserver;

beforeEach(() => {
  reportInView = undefined;
  holder.IntersectionObserver = class {
    private readonly callback: IntersectionObserverCallback;
    constructor(callback: IntersectionObserverCallback) {
      this.callback = callback;
    }
    observe(target: Element) {
      reportInView = () =>
        this.callback(
          [{ isIntersecting: true, target } as unknown as IntersectionObserverEntry],
          {} as IntersectionObserver
        );
    }
    disconnect() {
      reportInView = undefined;
    }
    unobserve() {
      /* not used */
    }
    takeRecords() {
      return [];
    }
  };
});
afterEach(() => {
  holder.IntersectionObserver = original;
});

function json(body: unknown, status = 200): Response {
  return {
    ok: status < 300,
    status,
    headers: { get: () => 'application/json' },
    json: async () => body,
  } as unknown as Response;
}

const ids = (from: number, to: number) => Array.from({ length: to - from + 1 }, (_, i) => `t${from + i}`);
const page = (threadIds: string[], next?: string) => ({
  threads: threadIds.map(id => ({
    threadId: id,
    name: `Thread ${id}`,
    threadType: 100000000,
    createdOn: '2026-12-01T09:00:00Z',
    isPinned: false,
  })),
  count: threadIds.length,
  nextPageToken: next ?? null,
  hasMore: !!next,
});

function renderList(first: string[], second?: string[]) {
  const asked: string[] = [];
  const held = new Map<string, (r: Response) => void>();
  const authenticatedFetch = throwingAuthenticatedFetch(async (url: string) => {
    const count = /threads\/([^/]+)\/unread-count/.exec(url);
    if (count) {
      asked.push(count[1]);
      return new Promise<Response>(resolve => held.set(count[1], resolve));
    }
    if (/\/api\/communications\/threads(\?|$)/.test(url)) {
      const token = new URL(url, 'https://bff.example.com').searchParams.get('pageToken');
      return json(token ? page(second ?? []) : page(first, second ? 'tok-2' : undefined));
    }
    return json({ title: 'ok' });
  });
  const renderConversation = (p: IConversationRendererProps) => (
    <button onClick={p.onMarkThreadRead}>{`read:${p.threadId}`}</button>
  );
  const view = render(
    <FluentProvider theme={webLightTheme}>
      <ConversationWorkspace authenticatedFetch={authenticatedFetch} renderConversation={renderConversation} />
    </FluentProvider>
  );
  const answer = (id: string, unreadCount: number, status = 200) =>
    act(async () => held.get(id)?.(json(status === 200 ? { unreadCount } : { title: 'Error', status }, status)));
  return { asked, answer, unmount: view.unmount };
}

describe('ConversationWorkspace — unread counts', () => {
  it('asks for a few counts at a time, and for the next one when one is answered', async () => {
    const { asked, answer } = renderList(ids(1, 10));
    await screen.findByText('Thread t10');

    await waitFor(() => expect(asked).toEqual(ids(1, AT_ONCE)));
    await answer('t3', 1);

    expect(asked).toEqual(ids(1, AT_ONCE + 1));
  });

  it('shows a badge as soon as its own count arrives, while others are still on their way', async () => {
    const { asked, answer } = renderList(ids(1, 10));
    await waitFor(() => expect(asked).toHaveLength(AT_ONCE));

    await answer('t2', 4);

    expect(screen.getByLabelText('4 unread messages')).toBeInTheDocument();
  });

  it('one count that never answers holds back no other', async () => {
    const { asked, answer } = renderList(ids(1, 10));
    await waitFor(() => expect(asked).toHaveLength(AT_ONCE));

    for (const id of ids(2, 10)) await answer(id, 3);

    expect(asked).toEqual(ids(1, 10));
    expect(screen.getAllByLabelText('3 unread messages')).toHaveLength(9);
  });

  it('a failed count leaves its row without a badge and the rest go on', async () => {
    const warn = jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    const { asked, answer } = renderList(ids(1, 8));
    await waitFor(() => expect(asked).toHaveLength(AT_ONCE));

    await answer('t1', 0, 500);
    for (const id of ids(2, 8)) await answer(id, 3);

    expect(asked).toEqual(ids(1, 8));
    expect(screen.getAllByLabelText('3 unread messages')).toHaveLength(7);
    expect(warn).toHaveBeenCalledTimes(1);
    warn.mockRestore();
  });

  it("a further page's rows go ahead of the earlier rows still waiting, and no row is asked for twice", async () => {
    const { asked, answer } = renderList(ids(1, 9), ids(10, 11));
    await waitFor(() => expect(asked).toHaveLength(AT_ONCE));
    await waitFor(() => expect(reportInView).toBeDefined());
    await act(async () => reportInView?.());
    await screen.findByText('Thread t11');

    expect(asked).toHaveLength(AT_ONCE);
    for (const id of [...ids(1, 6), ...ids(10, 11), ...ids(7, 9)]) await answer(id, 2);

    expect(asked).toEqual([...ids(1, 6), ...ids(10, 11), ...ids(7, 9)]);
    expect(screen.getAllByLabelText('2 unread messages')).toHaveLength(11);
  });

  it('a further page loaded after every earlier count was answered gets its counts too', async () => {
    const { asked, answer } = renderList(ids(1, 8), ids(9, 16));
    await waitFor(() => expect(asked).toHaveLength(AT_ONCE));
    for (const id of ids(1, 8)) await answer(id, 2);
    await waitFor(() => expect(reportInView).toBeDefined());
    await act(async () => reportInView?.());
    await screen.findByText('Thread t16');

    await waitFor(() => expect(asked).toEqual(ids(1, 8 + AT_ONCE)));
    for (const id of ids(9, 16)) await answer(id, 2);

    expect(asked).toEqual(ids(1, 16));
    expect(screen.getAllByLabelText('2 unread messages')).toHaveLength(16);
  });

  it('a badge the user cleared is not brought back by a count that arrives later', async () => {
    const { asked, answer } = renderList(ids(1, 2));
    await waitFor(() => expect(asked).toEqual(['t1', 't2']));

    fireEvent.click(await screen.findByText('read:t1'));
    await answer('t1', 5);
    await answer('t2', 2);

    expect(screen.queryByLabelText('5 unread messages')).not.toBeInTheDocument();
    expect(screen.getByLabelText('2 unread messages')).toBeInTheDocument();
  });

  it('asks for nothing more once the list is gone', async () => {
    const { asked, answer, unmount } = renderList(ids(1, 10));
    await waitFor(() => expect(asked).toHaveLength(AT_ONCE));

    unmount();
    await answer('t1', 1);

    expect(asked).toHaveLength(AT_ONCE);
  });
});
