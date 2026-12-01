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

/**
 * Default search options.
 *
 * v1.1.49 — `limit` raised from 8 → 25 to power the lazy-load infinite scroll
 * (Item 9). The PCF requests 25 docs per page on initial load AND each
 * `loadMore` call; the sentinel-driven hook in the parent fires `loadMore`
 * as the user scrolls. The BFF already supports `offset`/`count` on the
 * /api/ai/search endpoint (SemanticSearchEndpoints → BuildSearchOptions
 * passes `Skip = offset`, `Size = limit`).
 */
const DEFAULT_OPTIONS: SearchOptions = {
  limit: 25,
  offset: 0,
  includeHighlights: true,
};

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

/**
 * Return type for useSemanticSearch hook
 */
interface UseSemanticSearchResult {
  /** Current search results */
  results: SearchResult[];

  /** Total count of results from API */
  totalCount: number;

  /** Current search state */
  state: SearchState;

  /** Whether currently loading initial results */
  isLoading: boolean;

  /** Whether currently loading more results */
  isLoadingMore: boolean;

  /** Current error, if any */
  error: SearchError | null;

  /** Whether more results are available */
  hasMore: boolean;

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
   * every search/searchUnion/loadMore call. Sourced from the PCF manifest's
   * `searchIndexName` bound property (task 030) which itself binds to the
   * scope record's `sprk_searchindexname` Dataverse field.
   *
   * - Non-empty trimmed string → forwarded to the BFF in the request body
   *   so the request routes to that index.
   * - `null` / `undefined` / empty / whitespace → service omits the field
   *   entirely (per `SemanticSearchApiService.transformRequest`) and the
   *   BFF falls through to its tenant default index chain (FR-BFF-04).
   */
  searchIndexName?: string | null
): UseSemanticSearchResult {
  // Search state
  const [results, setResults] = useState<SearchResult[]>([]);
  const [totalCount, setTotalCount] = useState(0);
  const [state, setState] = useState<SearchState>('idle');
  const [error, setError] = useState<SearchError | null>(null);
  const [query, setQuery] = useState('');

  // Track current filters to use in loadMore
  const filtersRef = useRef<SearchFilters>({
    documentTypes: [],
    matterTypes: [],
    dateRange: null,
    fileTypes: [],
    threshold: 50,
    searchMode: 'hybrid',
    associatedOnly: true,
  });

  // Where the next page starts, as the server reported it (#3439). Null means there is nothing more to load. The old
  // test (shown < total) never held: the server's total is the count on the returned page.
  const [nextPage, setNextPage] = useState<PageStart | null>(null);
  const hasMore = nextPage !== null;

  // Derived loading states
  const isLoading = state === 'loading';
  const isLoadingMore = state === 'loadingMore';

  /**
   * Execute a new search (clears previous results).
   * Empty query is supported — returns all documents in scope ordered by date.
   */
  const search = useCallback(
    async (searchQuery: string, filters: SearchFilters): Promise<void> => {
      // Update state
      setQuery(searchQuery);
      filtersRef.current = filters;
      setState('loading');
      setError(null);

      // Clear previous results
      setResults([]);
      setTotalCount(0);
      setNextPage(null);

      try {
        // multi-container-multi-index-r1 (post-Phase D UAT): single source-of-truth
        // is now the AI Search index. The wizard pipeline + "Send to Index" ribbon
        // reliably populate `spaarke-files-index` with parentEntityType/parentEntityId
        // on every chunk, so the semantic search (filtered by parent) returns the
        // complete set. The previous `searchUnion` (semantic + Dataverse-associated
        // merged client-side) was an indexing-reliability workaround and is retired
        // — it caused the PCF and Code Page surfaces to drift since the Code Page
        // never had the union. Both surfaces now query the same path identically.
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

        setResults(response.results);
        setTotalCount(Math.max(response.results.length, response.totalCount));
        setNextPage(nextPageOf(response));
        setState('success');
      } catch (err) {
        const searchError = err as SearchError;
        console.error('[useSemanticSearch] Search error:', searchError);
        setError(searchError);
        setState('error');
      }
    },
    [apiService, scope, scopeId, searchIndexName]
  );

  /**
   * Load more results (pagination)
   */
  const loadMore = useCallback(async (): Promise<void> => {
    // Don't load more if already loading or no more results
    if (state === 'loading' || state === 'loadingMore' || nextPage === null) {
      return;
    }

    setState('loadingMore');

    try {
      // v1.1.49 — loadMore uses plain `search()` (NOT searchUnion). The
      // initial union returns up to N (semantic) + M (associated) docs at
      // offset=0; subsequent pages continue paginating the SEMANTIC path
      // only — the Dataverse-associated path returns its full small N up
      // front and has no meaningful "next page". Newly appended semantic
      // docs are deduped by id below so the union remains coherent.
      const response = await apiService.search(
        {
          query,
          scope,
          scopeId,
          filters: filtersRef.current,
          // #3439: continue where the server said the last page stopped (its next offset, or an all-records
          // search's cursor) — not at the number of results shown.
          options: optionsFrom(nextPage),
        },
        // FR-PCF-02 (Wave 9 wiring) — forward manifest-bound index name on
        // the paginated semantic path too, so subsequent pages route to the
        // same index as the initial union.
        searchIndexName ?? undefined
      );

      // Append new results to existing, defensive-deduping by documentId so
      // any overlap with the initial associated-only page is collapsed.
      // A text query can return one document on two pages; it is shown once, from the first page it arrived on.
      const seen = new Set(results.map(r => r.documentId));
      const fresh = response.results.filter(r => {
        if (seen.has(r.documentId)) return false;
        seen.add(r.documentId);
        return true;
      });
      setResults([...results, ...fresh]);
      // The server's total is the count on the returned page; the count shown is at least what is loaded.
      setTotalCount(Math.max(results.length + fresh.length, response.totalCount));
      setNextPage(nextPageOf(response));
      setState('success');
    } catch (err) {
      // A cursor expires after a while: keep what is shown and load no more, rather than showing an error.
      if (isCursorRefused(err)) {
        setNextPage(null);
        setState('success');
        return;
      }
      const searchError = err as SearchError;
      setError(searchError);
      setState('error');
    }
  }, [apiService, scope, scopeId, query, results, state, nextPage, searchIndexName]);

  /**
   * Clear all results and reset state
   */
  const reset = useCallback(() => {
    setResults([]);
    setTotalCount(0);
    setNextPage(null);
    setState('idle');
    setError(null);
    setQuery('');
    filtersRef.current = {
      documentTypes: [],
      matterTypes: [],
      dateRange: null,
      fileTypes: [],
      threshold: 0,
      searchMode: 'hybrid',
    };
  }, []);

  return {
    results,
    totalCount,
    state,
    isLoading,
    isLoadingMore,
    error,
    hasMore,
    query,
    search,
    loadMore,
    reset,
  };
}

export default useSemanticSearch;
