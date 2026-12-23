/**
 * ConversationWorkspace.lazyScroll.test.tsx (#2936, ADR-051)
 *
 * The thread list reads its next page with the token of the page before it when the bottom sentinel comes into view, in All,
 * in Messages and for a record's private entries. jsdom has no IntersectionObserver, so a stub reports the sentinel in view
 * on demand.
 */
import * as React from 'react';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { ConversationWorkspace } from '../ConversationWorkspace';
import type { ConversationWorkspaceProps, IConversationRendererProps } from '../ConversationWorkspace';
import { throwingAuthenticatedFetch } from '../../../__tests__/helpers/authenticatedFetchDouble';

interface ObserverStub {
  callback: IntersectionObserverCallback;
  options?: IntersectionObserverInit;
  target: Element | null;
  disconnected: boolean;
}
let observers: ObserverStub[] = [];
const holder = globalThis as { IntersectionObserver?: unknown };
const original = holder.IntersectionObserver;

beforeEach(() => {
  observers = [];
  holder.IntersectionObserver = class {
    private readonly entry: ObserverStub;
    constructor(callback: IntersectionObserverCallback, options?: IntersectionObserverInit) {
      this.entry = { callback, options, target: null, disconnected: false };
      observers.push(this.entry);
    }
    observe(target: Element) {
      this.entry.target = target;
    }
    disconnect() {
      this.entry.disconnected = true;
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

const liveObservers = () => observers.filter(o => !o.disconnected && o.target);

/** The live observer reports the sentinel in view, `times` times before React renders again. */
async function scrollToEnd(times = 1) {
  await waitFor(() => expect(liveObservers()).toHaveLength(1));
  const [current] = liveObservers();
  await act(async () => {
    for (let i = 0; i < times; i++) {
      current.callback(
        [{ isIntersecting: true, target: current.target } as unknown as IntersectionObserverEntry],
        {} as IntersectionObserver
      );
    }
  });
}

interface Page {
  threads: Array<Record<string, unknown>>;
  next?: string;
}
type Pages = Record<string, Page | 'fail' | Promise<Page>>;

const thread = (id: string, extra: Record<string, unknown> = {}) => ({
  threadId: id,
  name: `Thread ${id}`,
  threadType: 100000000,
  createdOn: '2026-12-01T09:00:00Z',
  isPinned: false,
  ...extra,
});
const pair = (id: string, who: string) => thread(id, { name: 'Direct Conversation', counterpartName: who });

function json(body: unknown, status = 200): Response {
  return {
    ok: status < 300,
    status,
    headers: { get: () => 'application/json' },
    json: async () => body,
  } as unknown as Response;
}

/** `pages` is keyed `{all|direct|about}:{token}`; an empty token is the first page. */
function makeFetch(pages: Pages) {
  return throwingAuthenticatedFetch(async (url: string) => {
    if (/\/unread-count/.test(url)) return json({ unreadCount: 2 });
    if (url.includes('/by-regarding/')) {
      return json({
        entityType: 'sprk_matter',
        recordId: 'rec1',
        threads: [{ threadId: 'r1', name: 'Record thread' }],
        threadCount: 1,
      });
    }
    if (/\/api\/communications\/threads(\?|$)/.test(url)) {
      const q = new URL(url, 'https://bff.example.com').searchParams;
      const kind = q.get('about') ? 'about' : q.get('kind') === 'direct' ? 'direct' : 'all';
      const page = await pages[`${kind}:${q.get('pageToken') ?? ''}`];
      if (!page || page === 'fail') return json({ title: 'Error', status: 500, detail: 'boom' }, 500);
      return json({
        threads: page.threads,
        count: page.threads.length,
        nextPageToken: page.next ?? null,
        hasMore: !!page.next,
      });
    }
    return json({ title: 'ok' });
  });
}

function renderWorkspace(pages: Pages, overrides: Partial<ConversationWorkspaceProps> = {}) {
  const authenticatedFetch = makeFetch(pages);
  const renderConversation = jest.fn((p: IConversationRendererProps) => (
    <button onClick={() => p.onThreadRenamed('Renamed')}>{`open:${p.threadId}:${p.threadName}`}</button>
  ));
  render(
    <FluentProvider theme={webLightTheme}>
      <ConversationWorkspace
        authenticatedFetch={authenticatedFetch}
        renderConversation={renderConversation}
        {...overrides}
      />
    </FluentProvider>
  );
  const urls = (pattern: RegExp) =>
    (authenticatedFetch as jest.Mock).mock.calls.map(c => String(c[0])).filter(u => pattern.test(u));
  return { listUrls: () => urls(/\/api\/communications\/threads(\?|$)/), unreadUrls: () => urls(/\/unread-count/) };
}

const rowNames = () => screen.getAllByRole('listitem').map(r => r.textContent);

describe('ConversationWorkspace — lazy scroll (#2936, ADR-051)', () => {
  it('All: each page is asked for with the token before it and appended, and nothing is asked after the last', async () => {
    const { listUrls } = renderWorkspace({
      'all:': { threads: [thread('1'), thread('2')], next: 'tok-2' },
      'all:tok-2': { threads: [thread('3')], next: 'tok-3' },
      'all:tok-3': { threads: [thread('4')] },
    });
    await screen.findByText('Thread 2');

    await scrollToEnd();
    await screen.findByText('Thread 3');
    await scrollToEnd();
    await screen.findByText('Thread 4');

    expect(rowNames()).toEqual(['Thread 1', 'Thread 2', 'Thread 3', 'Thread 4']);
    expect(listUrls().map(u => new URL(u, 'https://x').searchParams.get('pageToken'))).toEqual([
      null,
      'tok-2',
      'tok-3',
    ]);
    await waitFor(() => expect(liveObservers()).toHaveLength(0));
    expect(screen.queryByRole('button', { name: /load more|next/i })).not.toBeInTheDocument();
  });

  it('the observer is rooted on the scroller that holds the list, and one page is asked for however often it reports', async () => {
    const { listUrls } = renderWorkspace({
      'all:': { threads: [thread('1')], next: 'tok-2' },
      'all:tok-2': { threads: [thread('2')] },
    });
    await screen.findByText('Thread 1');
    await waitFor(() => expect(liveObservers()).toHaveLength(1));
    expect(liveObservers()[0].options?.root).toBe(screen.getByRole('list').parentElement);

    await scrollToEnd(3);

    await screen.findByText('Thread 2');
    expect(listUrls()).toHaveLength(2);
  });

  it('no further page: no sentinel is watched', async () => {
    const { listUrls } = renderWorkspace({ 'all:': { threads: [thread('1')] } });
    await screen.findByText('Thread 1');

    expect(observers).toHaveLength(0);
    expect(listUrls()).toHaveLength(1);
  });

  it('Messages: the next page keeps kind=direct, and an empty page with more to come is not shown as "No messages yet."', async () => {
    const { listUrls } = renderWorkspace({
      'all:': { threads: [thread('1')] },
      'direct:': { threads: [], next: 'd-2' },
      'direct:d-2': { threads: [], next: 'd-3' },
      'direct:d-3': { threads: [pair('p1', 'Alice Archer')] },
    });
    await screen.findByText('Thread 1');
    fireEvent.click(screen.getByRole('tab', { name: 'Messages' }));

    await scrollToEnd();
    expect(screen.queryByText('No messages yet.')).not.toBeInTheDocument();
    await scrollToEnd();

    expect(await screen.findByText('Alice Archer')).toBeInTheDocument();
    expect(await screen.findByText('open:p1:Alice Archer')).toBeInTheDocument();
    expect(
      listUrls()
        .slice(1)
        .every(u => u.includes('kind=direct'))
    ).toBe(true);
  });

  it("a record's private entries page too", async () => {
    renderWorkspace(
      {
        'about:': { threads: [pair('p1', 'Alice Archer')], next: 'a-2' },
        'about:a-2': { threads: [pair('p2', 'Bob Baker')] },
      },
      { regarding: { entityType: 'sprk_matter', id: 'rec1' } }
    );
    await screen.findByText('Private · you and Alice Archer');

    await scrollToEnd();

    expect(await screen.findByText('Private · you and Bob Baker')).toBeInTheDocument();
    expect(rowNames()).toEqual(['Record thread', 'Private · you and Alice Archer', 'Private · you and Bob Baker']);
  });

  it('a private entry from a later page keeps its name in the pane when the list starts again', async () => {
    const { listUrls } = renderWorkspace(
      {
        'about:': { threads: [pair('p1', 'Alice Archer')], next: 'a-2' },
        'about:a-2': { threads: [pair('p2', 'Bob Baker')] },
      },
      { regarding: { entityType: 'sprk_matter', id: 'rec1' } }
    );
    await screen.findByText('Private · you and Alice Archer');
    await scrollToEnd();
    fireEvent.click(await screen.findByText('Private · you and Bob Baker'));

    // Any reload starts from the first page; a rename in the pane is the shortest way to one.
    fireEvent.click(await screen.findByText('open:p2:Private · you and Bob Baker'));

    await waitFor(() => expect(listUrls()).toHaveLength(3));
    await waitFor(() => expect(screen.queryByText('Private · you and Bob Baker')).not.toBeInTheDocument());
    expect(screen.getByText('open:p2:Private · you and Bob Baker')).toBeInTheDocument();
  });

  it('a page that arrives after the view changed is dropped', async () => {
    let release: (p: Page) => void = () => undefined;
    renderWorkspace({
      'all:': { threads: [thread('1')], next: 'tok-2' },
      'all:tok-2': new Promise<Page>(resolve => (release = resolve)),
      'direct:': { threads: [pair('p1', 'Alice Archer')] },
    });
    await screen.findByText('Thread 1');
    await scrollToEnd();
    expect(await screen.findByText('Loading more…')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('tab', { name: 'Messages' }));
    await screen.findByText('Alice Archer');
    await act(async () => release({ threads: [thread('2')], next: 'tok-3' }));

    expect(rowNames()).toEqual(['Alice Archer']);
    expect(screen.queryByText('Loading more…')).not.toBeInTheDocument();
    expect(liveObservers()).toHaveLength(0);
  });

  it('a failed page keeps the rows, reports the error and stops until "Try again"', async () => {
    const onError = jest.fn();
    const pages: Pages = { 'all:': { threads: [thread('1')], next: 'tok-2' }, 'all:tok-2': 'fail' };
    renderWorkspace(pages, { onError });
    await screen.findByText('Thread 1');

    await scrollToEnd();

    expect(await screen.findByText("Couldn't load more threads.")).toBeInTheDocument();
    expect(screen.getByText('Thread 1')).toBeInTheDocument();
    expect(onError).toHaveBeenCalledTimes(1);
    expect(liveObservers()).toHaveLength(0);

    pages['all:tok-2'] = { threads: [thread('2')] };
    const retry = screen.getByRole('button', { name: 'Try again' });
    retry.focus();
    fireEvent.click(retry);
    expect(screen.getByRole('list').parentElement).toHaveFocus();

    expect(await screen.findByText('Thread 2')).toBeInTheDocument();
    expect(screen.queryByText("Couldn't load more threads.")).not.toBeInTheDocument();
  });

  it('a page asks for the unread counts of its own rows only', async () => {
    const { unreadUrls } = renderWorkspace({
      'all:': { threads: [thread('1'), thread('2')], next: 'tok-2' },
      'all:tok-2': { threads: [thread('2'), thread('3')] },
    });
    await screen.findByText('Thread 2');
    await scrollToEnd();
    await screen.findByText('Thread 3');

    await waitFor(() => expect(screen.getAllByLabelText('2 unread messages')).toHaveLength(3));
    expect(rowNames()).toHaveLength(3);
    expect(unreadUrls().map(u => /threads\/([^/]+)\//.exec(u)?.[1])).toEqual(['1', '2', '3']);
  });

  it('an unread count still on its way when the scope changes to the same rows is shown', async () => {
    let release: () => void = () => undefined;
    const held = new Promise<void>(resolve => (release = resolve));
    const list = makeFetch({ 'all:': { threads: [thread('r1')] }, 'about:': { threads: [] } }) as unknown as (
      url: string
    ) => Promise<Response>;
    const authenticatedFetch = throwingAuthenticatedFetch(async (url: string) => {
      if (/\/unread-count/.test(url)) await held;
      return list(url);
    });
    const ui = (regarding?: ConversationWorkspaceProps['regarding']) => (
      <FluentProvider theme={webLightTheme}>
        <ConversationWorkspace authenticatedFetch={authenticatedFetch} regarding={regarding} />
      </FluentProvider>
    );
    const { rerender } = render(ui());
    await screen.findByText('Thread r1');

    rerender(ui({ entityType: 'sprk_matter', id: 'rec1' }));
    await screen.findByText('Record thread');
    await act(async () => release());

    expect(await screen.findByLabelText('2 unread messages')).toBeInTheDocument();
  });

  it('renaming a thread from a later page reloads from the first page and keeps its name in the pane', async () => {
    const { listUrls } = renderWorkspace({
      'all:': { threads: [thread('1')], next: 'tok-2' },
      'all:tok-2': { threads: [thread('2')] },
    });
    await screen.findByText('Thread 1');
    await scrollToEnd();
    fireEvent.click(await screen.findByText('Thread 2'));

    fireEvent.click(await screen.findByText('open:2:Thread 2'));

    await waitFor(() => expect(listUrls()).toHaveLength(3));
    await waitFor(() => expect(rowNames()).toEqual(['Thread 1']));
    expect(screen.getByText('open:2:Renamed')).toBeInTheDocument();
    // The selected row is not loaded, so the first row is the list's tab stop.
    expect(screen.getByRole('listitem')).toHaveAttribute('tabindex', '0');

    await scrollToEnd();
    expect(await screen.findByText('Thread 2')).toBeInTheDocument();
  });
});
