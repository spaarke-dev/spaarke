/**
 * useSemanticSearch hook -- Document search state management.
 *
 * Manages search execution, pagination, cancellation, and result accumulation
 * for document semantic search via the BFF API.
 *
 * Adapted from the PCF SemanticSearchControl hook but simplified for the
 * code page context: no PCF apiService dependency, uses module-level search()
 * function directly, and adds AbortController-based cancellation.
 *
 * @see SemanticSearchApiService — API client (POST /api/ai/search)
 * @see types/index.ts — DocumentSearchRequest, DocumentSearchResponse, etc.
 */

import { useState, useCallback, useRef } from 'react';
import { isApiError, isAuthFailure, problemOf } from '@spaarke/auth';
import { toUtcDateRangeBounds } from '@spaarke/ui-components/components/SearchFilters';
import { search as searchDocuments } from '../services/SemanticSearchApiService';
import type {
  DocumentSearchRequest,
  DocumentSearchResult,
  DocumentSearchResponse,
  SearchFilters,
  SearchState,
} from '../types';
import type { SearchRequestFragment } from '../services/targetEntityNormalize';
import {
  accessNoticeOf,
  isAccessCheckUnavailable,
  mergeAccessNotice,
  warningCodesOf,
  type AccessNotice,
} from '../utils/accessNotice';

/** Number of results fetched per page */
const PAGE_SIZE = 20;

/** Hard ceiling on total loaded results to prevent runaway memory usage */
const MAX_RESULTS = 1000;

/**
 * Return type for the useSemanticSearch hook.
 */
export interface UseSemanticSearchReturn {
  /** Current accumulated search results */
  results: DocumentSearchResult[];
  /** Total matching documents reported by the API */
  totalCount: number;
  /** Current search execution state */
  searchState: SearchState;
  /** Whether more results can be loaded via loadMore() */
  hasMore: boolean;
  /**
   * True when more results may exist but loading stopped after several pages in a row brought nothing new (#3422).
   * The page says so rather than presenting the list as complete.
   */
  stoppedEarly: boolean;
  /**
   * Set when the server could not confirm which documents the user may open (#3528): `unavailable` for an empty page
   * (the page says so and offers a retry, never "no results"), `partial` when some rows may be withheld.
   */
  accessNotice: AccessNotice | null;
  /** User-friendly error message when searchState is "error", otherwise null */
  errorMessage: string | null;
  /** Search execution duration in milliseconds, or null if no search has completed */
  searchTime: number | null;
  /**
   * Execute a new search, clearing previous results.
   *
   * @param query - Search query text.
   * @param filters - Active search filters.
   * @param searchIndexName - Optional Azure AI Search index name to route the
   *   request to (FR-CP-04 / FR-PCF-03 — sourced from the
   *   `searchIndexName` URL envelope param parsed by `parseUrlParams`).
   *   When non-empty (after trimming), the value is forwarded in the BFF
   *   request body so the server resolves the request against that index.
   *   When null / undefined / empty / whitespace-only, the field is OMITTED
   *   entirely from the body and the BFF falls through to its existing
   *   tenant default index chain (FR-BFF-04). Empty string MUST NOT be
   *   sent — absence is the protocol signal for "use server default".
   */
  /**
   * Execute a new search.
   *
   * Phase G (2026-06-10): when `requestFragment` is provided, its
   * `scope` / `entityType` / `searchIndexName` win over the legacy
   * `searchIndexName` / `scope` / `entityId` arguments below. The fragment
   * comes from `targetEntityNormalize.buildSearchRequestFragment` and
   * represents the dropdown-selected `sprk_aisearchindex` row.
   *
   * The legacy positional args remain to support the auto-search-on-mount
   * code path (URL envelope → PCF-style scope), which doesn't yet have a
   * fragment in hand.
   */
  search: (
    query: string,
    filters: SearchFilters,
    searchIndexName?: string | null,
    scope?: string | null,
    entityId?: string | null,
    requestFragment?: SearchRequestFragment | null
  ) => void;
  /** Load the next page of results (appends to existing) */
  loadMore: () => void;
  /** Reset all state to initial idle values */
  reset: () => void;
}

/**
 * Map an API SearchFilters (client-side) to the DocumentSearchFilters shape
 * expected by the API request body. Only includes non-empty filter values.
 */
function buildDocumentFilters(filters: SearchFilters) {
  const docFilters: Record<string, unknown> = {};

  if (filters.documentTypes.length > 0) {
    docFilters.documentTypes = filters.documentTypes;
  }
  if (filters.fileTypes.length > 0) {
    docFilters.fileTypes = filters.fileTypes;
  }
  // Matter type record ids; the index carries the matter type of each document's matter or
  // project (#3165). Before, the selection was never sent.
  if (filters.matterTypes.length > 0) {
    docFilters.matterTypes = filters.matterTypes;
  }
  if (filters.entityTypes && filters.entityTypes.length > 0) {
    docFilters.entityTypes = filters.entityTypes;
  }
  if (filters.dateRange.from || filters.dateRange.to) {
    // The filter's dates are the user's LOCAL days; send local midnight .. 23:59:59.999 as UTC
    // instants (#3093 — a bare `to` date was read as midnight, excluding that whole day).
    docFilters.dateRange = {
      field: 'createdAt',
      ...toUtcDateRangeBounds(filters.dateRange),
    };
  }

  return Object.keys(docFilters).length > 0 ? docFilters : undefined;
}

/**
 * FR-CP-04 — Build the conditional `searchIndexName` body fragment.
 *
 *   - Non-empty trimmed string → `{ searchIndexName: <trimmed> }` (the BFF
 *     validates against `appsettings.AiSearch.AllowedIndexes` and returns
 *     400 INDEX_NOT_ALLOWED on miss).
 *   - null / undefined / empty / whitespace-only → `{}` so the key is
 *     OMITTED entirely from the body and the BFF falls through to its
 *     existing tenant default index chain (FR-BFF-04). Sending `""` is
 *     incorrect — absence is the protocol signal for "use server default".
 *
 * Returned as a partial fragment so the caller can `...spread` it onto the
 * request body, preserving the property's absence when empty.
 */
function buildSearchIndexNameFragment(searchIndexName: string | null | undefined): { searchIndexName?: string } {
  const trimmed = typeof searchIndexName === 'string' ? searchIndexName.trim() : '';
  return trimmed.length > 0 ? { searchIndexName: trimmed } : {};
}

/**
 * How many pages in a row, across the first search and every load-more, may come back with nothing new before the
 * hook stops loading (#3422). A page can be empty while more results exist (every document on it was one the user
 * cannot open, or one already shown), and an empty page gives the list no end to scroll to, so the hook fetches on by
 * itself, but not without limit. When it stops, `stoppedEarly` is true and the page says so.
 */
const MAX_EMPTY_PAGES_IN_A_ROW = 3;

/**
 * Where a page starts, as the server last said (#3422): an offset for a search within a record or document set, an
 * opaque cursor for a cross-record search.
 */
type PageStart = { offset: number } | { cursor: string };

const FIRST_PAGE: PageStart = { offset: 0 };

/** The next page's start from a response, or null when there is nothing more. */
function nextPageOf(response: DocumentSearchResponse): PageStart | null {
  const { nextCursor, nextOffset } = response.metadata;
  if (nextCursor) return { cursor: nextCursor };
  return typeof nextOffset === 'number' ? { offset: nextOffset } : null;
}

/** The request options for a page starting at `start`. A cursor is sent with offset 0. */
function optionsFrom(requestBody: DocumentSearchRequest, start: PageStart): DocumentSearchRequest['options'] {
  const options = requestBody.options ?? { limit: PAGE_SIZE, offset: 0, includeHighlights: true, hybridMode: 'rrf' };
  return 'cursor' in start ? { ...options, offset: 0, cursor: start.cursor } : { ...options, offset: start.offset };
}

/** One or more pages fetched from a start until something new arrives. */
interface FetchedPages {
  added: DocumentSearchResult[];
  totalResults: number;
  nextPage: PageStart | null;
  searchDurationMs: number;
  /** How many pages were fetched. When `added` is empty, every one of them added nothing. */
  pagesFetched: number;
  /** The server said the last page was empty because it stopped checking early; fetching stopped there. */
  serverStoppedEarly: boolean;
  /** Warning codes the server returned on any of the pages fetched (#3528). */
  warningCodes: string[];
}

/**
 * Fetch from `start`, following the server's next page, until at least one result not already in `loadedIds`
 * arrives, there is nothing more, the server says it stopped early, or `maxPages` pages added nothing. A document
 * seen again (a query-text search returns one row per matching passage) is shown once.
 */
async function fetchNewResults(
  requestBody: DocumentSearchRequest,
  start: PageStart,
  loadedIds: ReadonlySet<string>,
  signal: AbortSignal,
  maxPages: number
): Promise<FetchedPages> {
  const seen = new Set(loadedIds);
  let next: PageStart | null = start;
  let totalResults = 0;
  let searchDurationMs = 0;
  let pagesFetched = 0;
  const warningCodes = new Set<string>();

  for (let page = 0; page < maxPages && next !== null && !signal.aborted; page++) {
    pagesFetched++;
    const response: DocumentSearchResponse = await searchDocuments({
      ...requestBody,
      options: optionsFrom(requestBody, next),
    } as DocumentSearchRequest);

    const added: DocumentSearchResult[] = [];
    for (const r of response.results) {
      if (r.documentId) {
        if (seen.has(r.documentId)) continue;
        seen.add(r.documentId);
      }
      added.push(r);
    }

    for (const code of warningCodesOf(response.metadata.warnings)) warningCodes.add(code);
    totalResults = response.metadata.totalResults;
    searchDurationMs += response.metadata.searchDurationMs;
    next = nextPageOf(response);

    if (added.length > 0) {
      return {
        added,
        totalResults,
        nextPage: next,
        searchDurationMs,
        pagesFetched,
        serverStoppedEarly: false,
        warningCodes: [...warningCodes],
      };
    }
    if (response.metadata.stoppedEarly === true) {
      return {
        added: [],
        totalResults,
        nextPage: next,
        searchDurationMs,
        pagesFetched,
        serverStoppedEarly: true,
        warningCodes: [...warningCodes],
      };
    }
  }

  return {
    added: [],
    totalResults,
    nextPage: next,
    searchDurationMs,
    pagesFetched,
    serverStoppedEarly: false,
    warningCodes: [...warningCodes],
  };
}

/** #3422: the server could not continue from the cursor (it expired, or the server restarted). */
function isCursorRefused(err: unknown): boolean {
  return isApiError(err) && err.status === 400 && problemOf(err)?.code === 'INVALID_CURSOR';
}

/**
 * Extract a user-friendly error message from an API error or generic Error.
 */
function extractErrorMessage(err: unknown): string {
  // What authenticatedFetch THROWS (handleApiResponse only ever receives a 2xx): AuthError once
  // its 401 retries are spent, ApiError(message, status, problemDetails) for anything else. The server's
  // text is in problemDetails / message, not top-level detail/title.
  if (isAuthFailure(err)) {
    return 'You do not have permission to perform this search. Please sign in again.';
  }
  if (isApiError(err)) {
    if (err.status === 429) {
      return 'Too many requests. Please wait a moment and try again.';
    }
    if (err.status === 403) {
      return 'You do not have permission to perform this search. Please sign in again.';
    }
    const problem = problemOf(err);
    return problem?.detail || problem?.title || 'An unexpected error occurred.';
  }
  // AbortError (should not surface, but guard)
  if (err instanceof DOMException && err.name === 'AbortError') {
    return 'Search was cancelled.';
  }
  // Generic Error
  if (err instanceof Error) {
    return err.message;
  }
  return 'An unexpected error occurred.';
}

/**
 * React hook for document semantic search state management.
 *
 * Provides search(), loadMore(), and reset() actions along with reactive
 * state for results, loading indicators, errors, and pagination.
 *
 * @example
 * ```tsx
 * const {
 *     results, totalCount, searchState, hasMore,
 *     errorMessage, searchTime, search, loadMore, reset,
 * } = useSemanticSearch();
 *
 * // Execute a search
 * search("employment contracts 2024", filters);
 *
 * // Load next page when user scrolls
 * if (hasMore) loadMore();
 * ```
 */
export function useSemanticSearch(): UseSemanticSearchReturn {
  // --- State ---
  const [results, setResults] = useState<DocumentSearchResult[]>([]);
  const [totalCount, setTotalCount] = useState(0);
  const [searchState, setSearchState] = useState<SearchState>('idle');
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const [searchTime, setSearchTime] = useState<number | null>(null);
  // #3318 / #3422: where the next page starts, as the server reported it. Null means nothing more to load.
  const [nextPage, setNextPage] = useState<PageStart | null>(null);
  const [stoppedEarly, setStoppedEarly] = useState(false);
  const [accessNotice, setAccessNotice] = useState<AccessNotice | null>(null);
  // Pages in a row, across search() and loadMore(), that brought nothing new.
  const emptyStreakRef = useRef(0);

  // --- Refs (stable across renders, used by loadMore) ---
  const currentQueryRef = useRef('');
  const currentFiltersRef = useRef<SearchFilters | null>(null);
  // FR-CP-04 — captured at search() time so loadMore() reuses the same
  // index routing across pages. null means "not provided / use BFF default".
  const currentSearchIndexNameRef = useRef<string | null>(null);
  // multi-container-multi-index-r1 UAT 2026-06-09 fix: scope + entityId from
  // the URL envelope MUST be sent to the BFF on each search/loadMore so the
  // code page mirrors the PCF's entity-scoped view (instead of the previously
  // hardcoded `scope: 'all'`). null means "tenant-wide / no entity scope".
  const currentScopeRef = useRef<string | null>(null);
  const currentEntityIdRef = useRef<string | null>(null);
  // Phase G (2026-06-10) — when a dropdown-derived request fragment is
  // supplied, it takes precedence over the legacy scope/entityId mapping.
  // Captured here so loadMore() reuses the same routing across pages.
  const currentRequestFragmentRef = useRef<SearchRequestFragment | null>(null);
  const abortControllerRef = useRef<AbortController | null>(null);

  // --- Derived ---
  // #3318: the server says whether more results exist. The old test (total > loaded) never held, because the total
  // is the count on the returned page.
  const hasMore = nextPage !== null && !stoppedEarly && results.length < MAX_RESULTS;

  /**
   * #3422: counts pages in a row that brought nothing new, across search() and loadMore() calls, and stops
   * loading once the count reaches MAX_EMPTY_PAGES_IN_A_ROW while the server still reports more.
   */
  const recordEmptyStreak = useCallback((fetched: FetchedPages): void => {
    if (fetched.added.length > 0) {
      emptyStreakRef.current = 0;
      return;
    }
    emptyStreakRef.current += fetched.pagesFetched;
    if (
      fetched.nextPage !== null &&
      (fetched.serverStoppedEarly || emptyStreakRef.current >= MAX_EMPTY_PAGES_IN_A_ROW)
    ) {
      setStoppedEarly(true);
    }
  }, []);

  /**
   * Execute a new document search, clearing previous results.
   *
   * Cancels any in-flight request before starting. Stores query and filters
   * in refs so loadMore() can reuse them for subsequent pages.
   */
  const search = useCallback(
    (
      query: string,
      filters: SearchFilters,
      searchIndexName?: string | null,
      scope?: string | null,
      entityId?: string | null,
      requestFragment?: SearchRequestFragment | null
    ): void => {
      // Cancel any in-flight request
      abortControllerRef.current?.abort();
      const controller = new AbortController();
      abortControllerRef.current = controller;

      // Store for loadMore (FR-CP-04: same index routing across pages)
      currentQueryRef.current = query;
      currentFiltersRef.current = filters;
      currentRequestFragmentRef.current = requestFragment ?? null;
      currentSearchIndexNameRef.current =
        typeof searchIndexName === 'string' && searchIndexName.trim().length > 0 ? searchIndexName.trim() : null;
      currentScopeRef.current = typeof scope === 'string' && scope.trim().length > 0 ? scope.trim() : null;
      currentEntityIdRef.current = typeof entityId === 'string' && entityId.trim().length > 0 ? entityId.trim() : null;

      // Reset state for new search
      setResults([]);
      setTotalCount(0);
      setNextPage(null);
      setStoppedEarly(false);
      setAccessNotice(null);
      emptyStreakRef.current = 0;
      setErrorMessage(null);
      setSearchTime(null);
      setSearchState('loading');

      // Phase G (2026-06-10) — request-body construction precedence:
      //   1. If `requestFragment` is provided (from `buildSearchRequestFragment`
      //      driven by the Search Index dropdown), use its scope/entityType/
      //      searchIndexName verbatim.
      //   2. Otherwise fall back to the legacy URL-envelope-driven mapping
      //      (PCF-style `scope` + `entityId` → BFF `entity` + `entityType`).
      //      This branch preserves the auto-search-on-mount behavior for code
      //      pages opened from a PCF entity form.
      let bffScope: string;
      let bffEntityType: string | undefined;
      let bffEntityId: string | undefined;
      let effectiveSearchIndexName: string | null;

      if (requestFragment) {
        // Phase G path — fragment wins.
        //
        // The fragment does NOT carry entityId — the dropdown is the user selecting
        // an index/scope, not narrowing to a specific record. An entityId is only
        // available when the page was LAUNCHED from a record (URL envelope), which
        // lets us combine "dropdown picks the Matter index" + "envelope brought a
        // matter ID".
        const fragmentEntityId =
          requestFragment.scope === 'entity' && currentEntityIdRef.current ? currentEntityIdRef.current : undefined;

        if (requestFragment.scope === 'entity' && !fragmentEntityId) {
          // unified-access-control-r2 task 080 — degrade to cross-record search.
          //
          // `scope: 'entity'` means "search WITHIN this one parent record", so it is
          // only expressible when we actually have that record's id. Sending it
          // without one used to be a silent no-op and is now a hard 400
          // (ENTITY_ID_REQUIRED) — the BFF authorization filter requires a real
          // record to evaluate the caller's access against.
          //
          // A dropdown row selected without an envelope means "search every document
          // whose parent is of this type", which is a CROSS-RECORD search, not a
          // record-scoped one. `scope: 'all'` is the shape for that, and as of task
          // 080 the BFF authorizes those results row by row against each document's
          // parent — so this is a filtered search, not the tenant-wide read that task
          // 070 closed.
          //
          // The entity-TYPE narrowing is dropped rather than moved to
          // `filters.entityTypes`, because that field's server-side allow-list
          // (ValidEntityTypes: matter/project/invoice/account/contact) does not
          // contain the types that reach this branch — 'document', 'event' and
          // 'workassignment' would each be rejected with 400 INVALID_ENTITY_TYPES.
          // Reconciling those three vocabularies is task 080 follow-up F-2.
          bffScope = 'all';
          bffEntityType = undefined;
        } else {
          bffScope = requestFragment.scope;
          bffEntityType = requestFragment.entityType;
        }

        bffEntityId = fragmentEntityId;
        effectiveSearchIndexName = requestFragment.searchIndexName ?? null;
      } else {
        // Legacy path — multi-container-multi-index-r1 UAT 2026-06-09 fix.
        // PCF→BFF contract mapping (mirrors SemanticSearchApiService.transformRequest
        // in the PCF): URL envelope sends PCF-style `scope` ('matter', 'project',
        // 'invoice', 'account', 'contact', 'document') + `entityId`. BFF
        // SemanticSearchRequest expects `scope='entity' + entityType + entityId`
        // for entity scopes, or `scope='all'` for tenant-wide.
        const ENTITY_SCOPES = ['matter', 'project', 'invoice', 'account', 'contact', 'document'];
        const incomingScope = currentScopeRef.current;
        const incomingEntityId = currentEntityIdRef.current;

        if (incomingScope && ENTITY_SCOPES.includes(incomingScope) && incomingEntityId) {
          bffScope = 'entity';
          bffEntityType = incomingScope;
          bffEntityId = incomingEntityId;
        } else if (incomingScope === 'entity' && incomingEntityId) {
          // Already-translated form (paranoia branch — shouldn't happen from PCF
          // but defensive in case callers send the BFF shape directly).
          bffScope = 'entity';
          bffEntityType = undefined; // caller must include in filters if needed
          bffEntityId = incomingEntityId;
        } else {
          bffScope = 'all';
          bffEntityType = undefined;
          bffEntityId = undefined;
        }
        effectiveSearchIndexName = currentSearchIndexNameRef.current;
      }

      // FR-CP-04 — Conditionally include `searchIndexName` in the body. The
      // spread + cast pattern keeps `DocumentSearchRequest` untouched while
      // still forwarding the field to the BFF. JSON.stringify in the API
      // service serializes the field when present; when absent the key is
      // omitted entirely (NOT sent as empty string).
      const requestBody = {
        query,
        scope: bffScope,
        ...(bffEntityType ? { entityType: bffEntityType } : {}),
        ...(bffEntityId ? { entityId: bffEntityId } : {}),
        filters: buildDocumentFilters(filters),
        options: {
          limit: PAGE_SIZE,
          offset: 0,
          includeHighlights: true,
          hybridMode: filters.searchMode,
        },
        ...buildSearchIndexNameFragment(effectiveSearchIndexName),
      } as DocumentSearchRequest;

      fetchNewResults(requestBody, FIRST_PAGE, new Set(), controller.signal, MAX_EMPTY_PAGES_IN_A_ROW)
        .then((fetched: FetchedPages) => {
          // If this request was cancelled, discard the result
          if (controller.signal.aborted) return;

          recordEmptyStreak(fetched);
          setAccessNotice(accessNoticeOf(fetched.warningCodes, fetched.added.length));
          setResults(fetched.added);
          setTotalCount(Math.max(fetched.added.length, fetched.totalResults));
          setNextPage(fetched.nextPage);
          setSearchTime(fetched.searchDurationMs);
          setSearchState('success');
        })
        .catch((err: unknown) => {
          // If this request was cancelled, do not surface the error
          if (controller.signal.aborted) return;

          // #3528: the server could not check which documents the user may open. Not an error and not "no results":
          // the page says it could not confirm access and offers a retry.
          if (isAccessCheckUnavailable(err)) {
            setAccessNotice('unavailable');
            setSearchState('success');
            return;
          }

          setErrorMessage(extractErrorMessage(err));
          setSearchState('error');
        });
    },
    []
  );

  /**
   * Load the next page of results, appending to the existing set.
   *
   * No-op if the current state is not "success" or if there are no more
   * results to fetch.
   */
  const loadMore = useCallback((): void => {
    // hasMore implies a next page (TypeScript narrows nextPage to non-null through it).
    if (searchState !== 'success' || !hasMore) return;

    const filters = currentFiltersRef.current;
    if (!filters) return;

    // Cancel any prior in-flight loadMore
    abortControllerRef.current?.abort();
    const controller = new AbortController();
    abortControllerRef.current = controller;

    setSearchState('loadingMore');

    // #3422: continue where the server said the last page stopped (an offset, or a cross-record search's cursor). A
    // page can be filled from further down the index than its own size, so the number of results shown is no guide.
    const start = nextPage;
    const loadedIds = new Set(results.map(r => r.documentId).filter((id): id is string => !!id));

    // FR-CP-04 — Reuse the same `searchIndexName` captured at search() time
    // so pagination stays bound to the same index. Phase G (2026-06-10) —
    // same precedence as search(): captured fragment wins over legacy
    // scope/entityId mapping.
    let lmBffScope: string;
    let lmBffEntityType: string | undefined;
    let lmBffEntityId: string | undefined;
    let lmEffectiveSearchIndexName: string | null;

    const lmFragment = currentRequestFragmentRef.current;
    if (lmFragment) {
      const lmFragmentEntityId =
        lmFragment.scope === 'entity' && currentEntityIdRef.current ? currentEntityIdRef.current : undefined;

      // Same degradation as search() — see the long note there. Kept in both places
      // deliberately: if the two branches disagree about what shape to send, the first
      // page and the next page would be authorized against different scopes.
      if (lmFragment.scope === 'entity' && !lmFragmentEntityId) {
        lmBffScope = 'all';
        lmBffEntityType = undefined;
      } else {
        lmBffScope = lmFragment.scope;
        lmBffEntityType = lmFragment.entityType;
      }

      lmBffEntityId = lmFragmentEntityId;
      lmEffectiveSearchIndexName = lmFragment.searchIndexName ?? null;
    } else {
      const ENTITY_SCOPES = ['matter', 'project', 'invoice', 'account', 'contact', 'document'];
      const lmIncomingScope = currentScopeRef.current;
      const lmIncomingEntityId = currentEntityIdRef.current;
      if (lmIncomingScope && ENTITY_SCOPES.includes(lmIncomingScope) && lmIncomingEntityId) {
        lmBffScope = 'entity';
        lmBffEntityType = lmIncomingScope;
        lmBffEntityId = lmIncomingEntityId;
      } else {
        lmBffScope = 'all';
        lmBffEntityType = undefined;
        lmBffEntityId = undefined;
      }
      lmEffectiveSearchIndexName = currentSearchIndexNameRef.current;
    }

    const requestBody = {
      query: currentQueryRef.current,
      scope: lmBffScope,
      ...(lmBffEntityType ? { entityType: lmBffEntityType } : {}),
      ...(lmBffEntityId ? { entityId: lmBffEntityId } : {}),
      filters: buildDocumentFilters(filters),
      options: {
        limit: PAGE_SIZE,
        offset: 0,
        includeHighlights: true,
        hybridMode: filters.searchMode,
      },
      ...buildSearchIndexNameFragment(lmEffectiveSearchIndexName),
    } as DocumentSearchRequest;

    fetchNewResults(
      requestBody,
      start,
      loadedIds,
      controller.signal,
      Math.max(1, MAX_EMPTY_PAGES_IN_A_ROW - emptyStreakRef.current)
    )
      .then((fetched: FetchedPages) => {
        if (controller.signal.aborted) return;

        recordEmptyStreak(fetched);

        const loaded = results.length + fetched.added.length;
        // A notice already shown stays; a page that reports a withheld row adds one.
        setAccessNotice(prev => mergeAccessNotice(prev, accessNoticeOf(fetched.warningCodes, loaded)));

        setResults(prev => [...prev, ...fetched.added]);
        // The server's total is a count for the returned page on most paths; the count shown is what is loaded,
        // unless the server reports a larger total for the whole result set.
        setTotalCount(Math.max(loaded, fetched.totalResults));
        setNextPage(fetched.nextPage);
        setSearchState('success');
      })
      .catch((err: unknown) => {
        if (controller.signal.aborted) return;

        // #3422: a cursor expires after a while. Keep what is shown and say more may exist, rather than an error.
        if (isCursorRefused(err)) {
          setStoppedEarly(true);
          setSearchState('success');
          return;
        }

        // #3528: the check for a further page could not run. Keep what is shown, load no more, and say some may be
        // missing, rather than an error or a list that looks complete.
        if (isAccessCheckUnavailable(err)) {
          setAccessNotice('partial');
          setNextPage(null);
          setSearchState('success');
          return;
        }

        setErrorMessage(extractErrorMessage(err));
        setSearchState('error');
      });
  }, [searchState, hasMore, nextPage, results]);

  /**
   * Reset all state back to idle defaults and cancel any in-flight request.
   */
  const reset = useCallback((): void => {
    abortControllerRef.current?.abort();
    abortControllerRef.current = null;
    currentQueryRef.current = '';
    currentFiltersRef.current = null;
    currentSearchIndexNameRef.current = null;
    currentScopeRef.current = null;
    currentEntityIdRef.current = null;
    currentRequestFragmentRef.current = null;

    setResults([]);
    setTotalCount(0);
    setNextPage(null);
    setStoppedEarly(false);
    setAccessNotice(null);
    emptyStreakRef.current = 0;
    setSearchState('idle');
    setErrorMessage(null);
    setSearchTime(null);
  }, []);

  return {
    results,
    totalCount,
    searchState,
    hasMore,
    stoppedEarly,
    accessNotice,
    errorMessage,
    searchTime,
    search,
    loadMore,
    reset,
  };
}
