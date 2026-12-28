/**
 * DocketReviewQueueWidgetPaging - a list read page by page by continuation, loaded as its end comes into view (ADR-051: no pager).
 *
 * The queue has no total. A continuation means there may be more, also after a short or empty page. A continuation that has expired
 * starts the list again at page one, once by itself; should it expire again, the person is asked.
 */

import * as React from 'react';
import { CODE_INVALID_CONTINUATION, type ReviewCall, type ReviewFailure } from './DocketReviewQueueWidgetModel';

export interface ReviewPageOf<I> {
  items: I[];
  continuation: string | null;
  /** The page's note that something is missing from the list. Once true it stays true for the list. */
  flag: boolean;
}

interface ListState<I> {
  phase: 'loading' | 'ready' | 'failed';
  items: I[];
  continuation: string | null;
  flag: boolean;
  /** The first page's failure, or the next page's. */
  failure: ReviewFailure | null;
  loadingMore: boolean;
  expired: boolean;
  pages: number;
}

const empty = <I>(expired: boolean): ListState<I> => ({
  phase: 'loading',
  items: [],
  continuation: null,
  flag: false,
  failure: null,
  loadingMore: false,
  expired,
  pages: 0,
});

export interface PagedList<I> extends ListState<I> {
  /** Put on an element at the end of the list: the next page is read when it comes into view. */
  sentinelRef: (node: Element | null) => void;
  /** Read the next page again after it failed. */
  retryMore(): void;
  /** Read again from page one. */
  refresh(): void;
  /** Read again from page one, keeping the rows on screen until the answer is there. */
  reload(): void;
  /** Change the rows already read, from an answer of the server. */
  update(change: (items: I[]) => I[]): void;
}

export function usePagedList<I>(
  load: (continuation: string | null) => Promise<ReviewCall<ReviewPageOf<I>>>,
  /** The list's identity: another value reads another list. */
  key: string
): PagedList<I> {
  const [state, setState] = React.useState<ListState<I>>(() => empty<I>(false));
  const [sentinel, sentinelRef] = React.useState<Element | null>(null);
  const loadRef = React.useRef(load);
  loadRef.current = load;
  // Answers of an earlier list are dropped.
  const generation = React.useRef(0);
  const reading = React.useRef(false);
  /** True once an expired list has been started again by itself, until the person reads it again. */
  const restarted = React.useRef(false);

  const start = React.useCallback((expired: boolean, keep = false) => {
    const mine = ++generation.current;
    reading.current = false;
    setState(previous =>
      keep ? { ...empty<I>(expired), items: previous.items, flag: previous.flag } : empty<I>(expired)
    );
    void loadRef.current(null).then(result => {
      if (mine !== generation.current) return;
      setState(
        result.ok
          ? {
              phase: 'ready',
              items: result.value.items,
              continuation: result.value.continuation,
              flag: result.value.flag,
              failure: null,
              loadingMore: false,
              expired,
              pages: 1,
            }
          : { ...empty<I>(expired), phase: 'failed', failure: result }
      );
    });
  }, []);

  React.useEffect(() => {
    restarted.current = false;
    start(false);
    return () => {
      generation.current += 1;
    };
  }, [start, key]);

  const { continuation, phase } = state;
  const loadMore = React.useCallback(() => {
    if (reading.current || phase !== 'ready' || continuation === null) return;
    reading.current = true;
    const mine = generation.current;
    setState(previous => ({ ...previous, loadingMore: true, failure: null }));
    void loadRef.current(continuation).then(result => {
      if (mine !== generation.current) return;
      reading.current = false;
      if (!result.ok && result.code === CODE_INVALID_CONTINUATION && !restarted.current) {
        restarted.current = true;
        start(true);
        return;
      }
      setState(previous =>
        result.ok
          ? {
              ...previous,
              items: previous.items.concat(result.value.items),
              continuation: result.value.continuation,
              flag: previous.flag || result.value.flag,
              loadingMore: false,
              pages: previous.pages + 1,
            }
          : { ...previous, loadingMore: false, failure: result }
      );
    });
  }, [continuation, phase, start]);

  const failed = state.failure !== null;
  React.useEffect(() => {
    // A failed page is read again only when asked.
    if (!sentinel || failed || continuation === null || typeof IntersectionObserver === 'undefined') return undefined;
    // A new observer after every page: it reports at once when the end of the list is still in view.
    const observer = new IntersectionObserver(entries => {
      if (entries.some(e => e.isIntersecting)) loadMore();
    });
    observer.observe(sentinel);
    return () => observer.disconnect();
  }, [sentinel, failed, continuation, loadMore, state.pages]);

  const refresh = React.useCallback(() => {
    restarted.current = false;
    start(false);
  }, [start]);
  const reload = React.useCallback(() => {
    restarted.current = false;
    start(false, true);
  }, [start]);
  const update = React.useCallback(
    (change: (items: I[]) => I[]) => setState(previous => ({ ...previous, items: change(previous.items) })),
    []
  );

  return { ...state, sentinelRef, retryMore: loadMore, refresh, reload, update };
}
