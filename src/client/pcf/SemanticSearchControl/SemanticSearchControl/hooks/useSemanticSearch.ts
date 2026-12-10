/**
 * useSemanticSearch hook
 *
 * Main React hook for managing search state and execution.
 * Handles search execution, pagination state, and result accumulation.
 *
 * @see spec.md for search behavior requirements
 */

import { useState, useCallback, useRef } from 'react';
import {
  SearchResult,
  SearchFilters,
  SearchScope,
  SearchState,
  SearchError,
  SearchOptions,
  SearchResponse,
} from '../types';
import { SemanticSearchApiService } from '../services';
import {
  accessNoticeOf,
  isAccessCheckUnavailable,
  mergeAccessNotice,
  warningCodesOf,
  type AccessNotice,
} from '../services/accessNotice';

/**
 * Default search options.
 *
 * `limit` is the page size: the control requests 25 documents on the first search AND on each `loadMore` call, and
 * the lazy-load sentinel in the parent fires `loadMore` as the user scrolls. Where a page starts is not an option
 * set here: the first page starts at offset 0, and each further page starts where the server said the last one
 * stopped (`metadata.nextOffset`, or `metadata.nextCursor` for an all-records search; see {@link PageStart}).
 */
const DEFAULT_OPTIONS: SearchOptions = {
  limit: 25,
  offset: 0,
  includeHighlights: true,
};

/**
 * How many pages in a row, across the first search and every load-more, may add no new row before the hook stops
 * loading. A page can add nothing while the server still offers more (every row on it was already shown, or was one
 * the user cannot open), and an empty page leaves the list's lazy-load sentinel in view, so the control would
 * request the next page at once; this bounds that chain.
 */
const MAX_EMPTY_PAGES_IN_A_ROW = 3;

/**
 * Where a page starts, as the server last said (#3439): an offset for a search within a record or document set, an
 * opaque cursor for an all-records search. The number of results shown is no guide: the server may read further than
 * one page to fill a page.
 */
type PageStart = { offset: number } | { cursor: string };

const FIRST_PAGE: PageStart = { offset: 0 };

/**
 * The next page's start from a response, or null when there is nothing more to load: the server has no next page, or
 * says it stopped checking for readable results (stoppedEarly).
 */
function nextPageOf(response: SearchResponse): PageStart | null {
  const metadata = response.metadata;
  if (metadata?.stoppedEarly === true) return null;
  if (metadata?.nextCursor) return { cursor: metadata.nextCursor };
  return typeof metadata?.nextOffset === 'number' ? { offset: metadata.nextOffset } : null;
}

/** The request options for a page starting at start. A cursor is sent with offset 0. */
function optionsFrom(start: PageStart): SearchOptions {
  return 'cursor' in start
    ? { ...DEFAULT_OPTIONS, offset: 0, cursor: start.cursor }
    : { ...DEFAULT_OPTIONS, offset: start.offset };
}

/** The server could not continue from the cursor (it expired, or the server restarted). */
function isCursorRefused(err: unknown): boolean {
  return (err as SearchError | null)?.code === 'INVALID_CURSOR';
}

/** What a search was asked, kept so every further page asks the same thing (even if the props change meanwhile). */
interface SearchTarget {
  query: string;
  filters: SearchFilters;
  scope: SearchScope;
  scopeId: string | null;
  searchIndexName: string | null | undefined;
}

/**
 * Return type for useSemanticSearch hook
 */
interface UseSemanticSearchResult {
  /** Current search results */
  results: SearchResult[];

  /**
   * Total count of results from API. At least the number loaded; the server's own total where it reports the whole
   * result set (a search within a record), otherwise the count on the last page it returned.
   */
  totalCount: number;

  /** Current search state */
  state: SearchState;

  /** Whether currently loading initial results */
  isLoading: boolean;

  /** Whether currently loading more results */
  isLoadingMore: boolean;

  /** Current error of a search (replaces the list), if any */
  error: SearchError | null;

  /**
   * Error of the last load-more, if it failed. The loaded results are kept; calling `loadMore` again asks for the
   * same page and clears this. Cleared by the next search or reset.
   */
  loadMoreError: SearchError | null;

  /** Whether more results are available */
  hasMore: boolean;

  /**
   * Set when the server could not confirm which documents the user may open (#3528): `unavailable` for an empty page
   * (the control says so and offers a retry, never "no results"), `partial` when some rows may be withheld. A 503
   * ACCESS_CHECK_UNAVAILABLE on the first page sets `unavailable` and leaves `error` null.
   */
  accessNotice: AccessNotice | null;

  /** Current query */
  query: string;

  /** Execute a new search (clears previous results) */
  search: (query: string, filters: SearchFilters) => Promise<void>;

  /** Load more results (pagination) */
  loadMore: () => Promise<void>;

  /** Clear all results and reset state */
  reset: () => void;
}

/**
 * Hook for managing semantic search state.
 *
 * @param apiService - SemanticSearchApiService instance
 * @param scope - Search scope (all, matter, custom)
 * @param scopeId - ID for scoped searches (matterId, etc.)
 *
 * @example
 * ```tsx
 * const {
 *   results,
 *   isLoading,
 *   hasMore,
 *   search,
 *   loadMore
 * } = useSemanticSearch(apiService, 'all', null);
 *
 * // Execute search
 * await search('contract terms', filters);
 *
 * // Load more when scrolling
 * if (hasMore) {
 *   await loadMore();
 * }
 * ```
 */
export function useSemanticSearch(
  apiService: SemanticSearchApiService,
  scope: SearchScope,
  scopeId: string | null,
  /**
   * FR-PCF-02 (Wave 9 wiring) — Azure AI Search index name forwarded into
   * every search/loadMore call. Sourced from the PCF manifest's
   * `searchIndexName` bound property (task 030) which itself binds to the
   * scope record's `sprk_searchindexname` Dataverse field.
   *
   * - Non-empty trimmed string → forwarded to the BFF in the request body
   *   so the request routes to that index.
   * - `null` / `undefined` / empty / whitespace → service omits the field
   *   entirely (per `SemanticSearchApiService.transformRequest`) and the
   *   BFF falls through to its tenant default index chain (FR-BFF-04).
   *
   * Captured when `search` runs; every further page of that search uses the same index.
   */
  searchIndexName?: string | null
): UseSemanticSearchResult {
  // Search state
  const [results, setResults] = useState<SearchResult[]>([]);
  const [totalCount, setTotalCount] = useState(0);
  const [state, setState] = useState<SearchState>('idle');
  const [error, setError] = useState<SearchError | null>(null);
  const [loadMoreError, setLoadMoreError] = useState<SearchError | null>(null);
  const [accessNotice, setAccessNotice] = useState<AccessNotice | null>(null);
  const [query, setQuery] = useState('');

  // What the current search was asked (query, filters, scope, index), read by loadMore.
  const targetRef = useRef<SearchTarget | null>(null);

  // Bumped by every search() and reset(). A response that arrives after the generation moved on belongs to a search
  // that is no longer shown; it is dropped, so it can never overwrite the newer search's results or state.
  const generationRef = useRef(0);

  // True while a loadMore request is in flight, so two calls from the same render (a sentinel firing twice) send one.
  const loadMoreInFlightRef = useRef(false);

  // Pages in a row, across search() and loadMore(), that added no new row.
  const emptyStreakRef = useRef(0);

  // Where the next page starts, as the server reported it (#3439). Null means there is nothing more to load. The old
  // test (shown < total) never held: the server's total is the count on the returned page.
  const [nextPage, setNextPage] = useState<PageStart | null>(null);
  const hasMore = nextPage !== null;

  // The rows loaded so far and where the next page starts, kept in step with the state above but written at once.
  // loadMore reads these, not its render's copies: a loadMore from a render before search() or reset() then sees
  // nothing more to load, instead of asking for the new search with the old search's page start.
  const loadedRef = useRef<{ rows: SearchResult[]; next: PageStart | null }>({ rows: [], next: null });
  const setLoaded = useCallback((rows: SearchResult[], next: PageStart | null) => {
    loadedRef.current = { rows, next };
    setResults(rows);
    setNextPage(next);
  }, []);

  // Derived loading states
  const isLoading = state === 'loading';
  const isLoadingMore = state === 'loadingMore';

  /**
   * The next page to offer after a page that added `added` new rows: what the server said, unless this is the
   * MAX_EMPTY_PAGES_IN_A_ROW-th page in a row that added nothing, which ends the loading.
   */
  const settleNextPage = useCallback((response: SearchResponse, added: number): PageStart | null => {
    emptyStreakRef.current = added > 0 ? 0 : emptyStreakRef.current + 1;
    const next = nextPageOf(response);
    return emptyStreakRef.current >= MAX_EMPTY_PAGES_IN_A_ROW ? null : next;
  }, []);

  /**
   * Execute a new search (clears previous results).
   * Empty query is supported — returns all documents in scope ordered by date.
   */
  const search = useCallback(
    async (searchQuery: string, filters: SearchFilters): Promise<void> => {
      const generation = ++generationRef.current;
      loadMoreInFlightRef.current = false;
      emptyStreakRef.current = 0;
      const target: SearchTarget = { query: searchQuery, filters, scope, scopeId, searchIndexName };
      targetRef.current = target;

      // Update state
      setQuery(searchQuery);
      setState('loading');
      setError(null);
      setLoadMoreError(null);
      setAccessNotice(null);

      // Clear previous results
      setLoaded([], null);
      setTotalCount(0);

      try {
        // Single source of truth is the AI Search index: the wizard pipeline + "Send to Index" ribbon populate it with
        // parentEntityType/parentEntityId on every chunk, so one semantic search (filtered by parent) returns the
        // complete set. Both this control and the Code Page query the same path.
        const response = await apiService.search(
          {
            query: searchQuery,
            scope,
            scopeId,
            filters,
            options: optionsFrom(FIRST_PAGE),
          },
          // FR-PCF-02 (Wave 9 wiring) — forward manifest-bound index name.
          searchIndexName ?? undefined
        );
        if (generation !== generationRef.current) return;

        setLoaded(response.results, settleNextPage(response, response.results.length));
        setTotalCount(Math.max(response.results.length, response.totalCount));
        setAccessNotice(accessNoticeOf(warningCodesOf(response.metadata?.warnings), response.results.length));
        setState('success');
      } catch (err) {
        if (generation !== generationRef.current) return;
        // #3528: the server could not check which documents the user may open (503 ACCESS_CHECK_UNAVAILABLE). Not an
        // error and not "no results": the control says it could not confirm access and offers a retry.
        if (isAccessCheckUnavailable(err)) {
          setAccessNotice('unavailable');
          setState('success');
          return;
        }
        const searchError = err as SearchError;
        console.error('[useSemanticSearch] Search error:', searchError);
        setError(searchError);
        setState('error');
      }
    },
    [apiService, scope, scopeId, searchIndexName, settleNextPage, setLoaded]
  );

  /**
   * Load more results (pagination). A failure keeps the loaded results and is reported in `loadMoreError`; calling
   * this again asks for the same page.
   */
  const loadMore = useCallback(async (): Promise<void> => {
    // Don't load more if already loading or no more results
    const target = targetRef.current;
    const pageStart = loadedRef.current.next;
    if (state === 'loading' || state === 'loadingMore' || pageStart === null || target === null) {
      return;
    }
    if (loadMoreInFlightRef.current) return;
    loadMoreInFlightRef.current = true;
    const generation = generationRef.current;

    setLoadMoreError(null);
    setState('loadingMore');

    try {
      // Further pages continue the same search: plain `search()` with the page start the server gave. The query,
      // filters, scope and index are the ones the search used, not whatever the props are now.
      const response = await apiService.search(
        {
          query: target.query,
          scope: target.scope,
          scopeId: target.scopeId,
          filters: target.filters,
          // #3439: continue where the server said the last page stopped (its next offset, or an all-records
          // search's cursor) — not at the number of results shown.
          options: optionsFrom(pageStart),
        },
        // FR-PCF-02 (Wave 9 wiring) — the index the search used, so every page routes to the same index.
        target.searchIndexName ?? undefined
      );
      if (generation !== generationRef.current) return;

      // Append new results to existing. A text query can return one document on two pages; it is shown once, from
      // the first page it arrived on.
      const loaded = loadedRef.current.rows;
      const seen = new Set(loaded.map(r => r.documentId));
      const fresh = response.results.filter(r => {
        if (seen.has(r.documentId)) return false;
        seen.add(r.documentId);
        return true;
      });
      setLoaded([...loaded, ...fresh], settleNextPage(response, fresh.length));
      // A notice already shown stays; a page that reports a withheld row adds one.
      setAccessNotice(prev =>
        mergeAccessNotice(
          prev,
          accessNoticeOf(warningCodesOf(response.metadata?.warnings), loaded.length + fresh.length)
        )
      );
      // The server's total is the whole result set on a search within a record, else the count on the returned
      // page; the count shown is at least what is loaded.
      setTotalCount(Math.max(loaded.length + fresh.length, response.totalCount));
      setState('success');
    } catch (err) {
      if (generation !== generationRef.current) return;
      // A cursor expires after a while: keep what is shown and load no more, rather than showing an error.
      if (isCursorRefused(err)) {
        setLoaded(loadedRef.current.rows, null);
        setState('success');
        return;
      }
      // #3528: the check for a further page could not run (503 ACCESS_CHECK_UNAVAILABLE). Keep what is shown, load no
      // more, and say some may be missing, rather than the generic "temporarily unavailable" line.
      if (isAccessCheckUnavailable(err)) {
        setLoaded(loadedRef.current.rows, null);
        setAccessNotice('partial');
        setState('success');
        return;
      }
      // Keep the loaded list; the page that failed stays next, so a retry asks for it again.
      console.error('[useSemanticSearch] Load more error:', err);
      setLoadMoreError(err as SearchError);
      setState('success');
    } finally {
      // A newer search() or reset() has already cleared the flag for its own requests; leave it.
      if (generation === generationRef.current) loadMoreInFlightRef.current = false;
    }
  }, [apiService, state, settleNextPage, setLoaded]);

  /**
   * Clear all results and reset state
   */
  const reset = useCallback(() => {
    generationRef.current++;
    loadMoreInFlightRef.current = false;
    emptyStreakRef.current = 0;
    targetRef.current = null;
    setLoaded([], null);
    setTotalCount(0);
    setState('idle');
    setError(null);
    setLoadMoreError(null);
    setAccessNotice(null);
    setQuery('');
  }, [setLoaded]);

  return {
    results,
    totalCount,
    state,
    isLoading,
    isLoadingMore,
    error,
    loadMoreError,
    hasMore,
    accessNotice,
    query,
    search,
    loadMore,
    reset,
  };
}

export default useSemanticSearch;
