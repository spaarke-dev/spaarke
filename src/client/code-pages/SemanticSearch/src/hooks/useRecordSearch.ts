/**
 * useRecordSearch hook -- Entity record search state management.
 *
 * Manages search execution, pagination, cancellation, and result accumulation
 * for record-level semantic search (Matters, Projects, Invoices) via the BFF API.
 *
 * Mirrors useSemanticSearch but operates on RecordSearchResult[] and requires
 * a recordTypes parameter to specify which Dataverse entity types to search.
 *
 * Domain-to-recordTypes mapping is done by the caller:
 *   - Matters  -> ["sprk_matter"]
 *   - Projects -> ["sprk_project"]
 *   - Invoices -> ["sprk_invoice"]
 *
 * @see RecordSearchApiService — API client (POST /api/ai/search/records)
 * @see types/index.ts — RecordSearchRequest, RecordSearchResponse, etc.
 */

import { useState, useCallback, useRef } from 'react';
import { isApiError, isAuthFailure, problemOf } from '@spaarke/auth';
import { search as searchRecords } from '../services/RecordSearchApiService';
import type {
  RecordSearchFilters,
  RecordSearchRequest,
  RecordSearchResult,
  RecordSearchResponse,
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
 * Return type for the useRecordSearch hook.
 */
export interface UseRecordSearchReturn {
  /** Current accumulated record search results */
  results: RecordSearchResult[];
  /** Total matching records reported by the API */
  totalCount: number;
  /** Current search execution state */
  searchState: SearchState;
  /** Whether more results can be loaded via loadMore() */
  hasMore: boolean;
  /**
   * Set when the server could not confirm which records the user may open (#3528): `unavailable` for an empty page,
   * `partial` when some rows may be withheld. Read from `metadata.warnings`, which the server may not send yet.
   */
  accessNotice: AccessNotice | null;
  /** User-friendly error message when searchState is "error", otherwise null */
  errorMessage: string | null;
  /** Search execution duration in milliseconds, or null if no search has completed */
  searchTime: number | null;
  /**
   * Execute a new record search, clearing previous results.
   *
   * @param query - Search query text.
   * @param recordTypes - Dataverse entity logical names to search.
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
   * Execute a new record search.
   *
   * Phase G (2026-06-10): when `requestFragment` is provided, its
   * `searchIndexName` wins over the legacy `searchIndexName` argument.
   * The fragment also influences `recordTypes` derivation at the caller
   * — for record-level search, the caller passes recordTypes derived from
   * the fragment.entityType (e.g., entityType='matter' → ['sprk_matter']).
   */
  search: (
    query: string,
    recordTypes: string[],
    filters: SearchFilters,
    searchIndexName?: string | null,
    requestFragment?: SearchRequestFragment | null
  ) => void;
  /** Load the next page of results (appends to existing) */
  loadMore: () => void;
  /** Reset all state to initial idle values */
  reset: () => void;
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

/** Record types that carry a matter type in the records index (#3165). */
const MATTER_TYPED_RECORDS: ReadonlySet<string> = new Set(['sprk_matter', 'sprk_project']);

/**
 * The record-search `filters` body (#3165): the matter types, only when every record type
 * searched carries one. Before, record search sent no filter at all, so a Matter Type chosen
 * on Matters did nothing. Sent for matters and projects; an invoice has no matter type, so a
 * selection kept from another domain must not empty an invoice search.
 */
export function buildRecordFilters(
  filters: SearchFilters,
  recordTypes: readonly string[]
): { filters?: RecordSearchFilters } {
  const typed = recordTypes.length > 0 && recordTypes.every(t => MATTER_TYPED_RECORDS.has(t));
  return typed && filters.matterTypes.length > 0 ? { filters: { matterTypes: filters.matterTypes } } : {};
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
  // AbortError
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
 * React hook for record semantic search state management.
 *
 * Provides search(), loadMore(), and reset() actions along with reactive
 * state for results, loading indicators, errors, and pagination.
 *
 * @example
 * ```tsx
 * const {
 *     results, totalCount, searchState, hasMore,
 *     errorMessage, searchTime, search, loadMore, reset,
 * } = useRecordSearch();
 *
 * // Search for matters
 * search("employment dispute", ["sprk_matter"], filters);
 *
 * // Load next page when user scrolls
 * if (hasMore) loadMore();
 * ```
 */
export function useRecordSearch(): UseRecordSearchReturn {
  // --- State ---
  const [results, setResults] = useState<RecordSearchResult[]>([]);
  const [totalCount, setTotalCount] = useState(0);
  const [searchState, setSearchState] = useState<SearchState>('idle');
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const [accessNotice, setAccessNotice] = useState<AccessNotice | null>(null);
  const [searchTime, setSearchTime] = useState<number | null>(null);

  // --- Refs (stable across renders, used by loadMore) ---
  const currentQueryRef = useRef('');
  const currentRecordTypesRef = useRef<string[]>([]);
  const currentFiltersRef = useRef<SearchFilters | null>(null);
  // FR-CP-04 — captured at search() time so loadMore() reuses the same
  // index routing across pages. null means "not provided / use BFF default".
  const currentSearchIndexNameRef = useRef<string | null>(null);
  // Phase G (2026-06-10) — captured at search() time so loadMore() reuses
  // the same dropdown-derived index routing across pages.
  const currentRequestFragmentRef = useRef<SearchRequestFragment | null>(null);
  const abortControllerRef = useRef<AbortController | null>(null);

  // --- Derived ---
  const hasMore = totalCount > results.length && results.length < MAX_RESULTS;

  /**
   * Execute a new record search, clearing previous results.
   *
   * Cancels any in-flight request before starting. Stores query, recordTypes,
   * and filters in refs so loadMore() can reuse them for subsequent pages.
   */
  const search = useCallback(
    (
      query: string,
      recordTypes: string[],
      filters: SearchFilters,
      searchIndexName?: string | null,
      requestFragment?: SearchRequestFragment | null
    ): void => {
      // Cancel any in-flight request
      abortControllerRef.current?.abort();
      const controller = new AbortController();
      abortControllerRef.current = controller;

      // Store for loadMore (FR-CP-04: same index routing across pages)
      currentQueryRef.current = query;
      currentRecordTypesRef.current = recordTypes;
      currentFiltersRef.current = filters;
      currentRequestFragmentRef.current = requestFragment ?? null;
      currentSearchIndexNameRef.current =
        typeof searchIndexName === 'string' && searchIndexName.trim().length > 0 ? searchIndexName.trim() : null;

      // Reset state for new search
      setResults([]);
      setTotalCount(0);
      setErrorMessage(null);
      setAccessNotice(null);
      setSearchTime(null);
      setSearchState('loading');

      // Phase G (2026-06-10) — request-body `searchIndexName` derivation:
      //   1. Fragment.searchIndexName if a fragment was supplied
      //   2. Else the legacy `searchIndexName` argument
      const effectiveSearchIndexName = requestFragment ? (requestFragment.searchIndexName ?? null) : searchIndexName;

      // FR-CP-04 — Conditionally include `searchIndexName` in the body. The
      // spread + cast pattern keeps `RecordSearchRequest` untouched while
      // still forwarding the field to the BFF. JSON.stringify in the API
      // service serializes the field when present; when absent the key is
      // omitted entirely (NOT sent as empty string).
      const requestBody = {
        query,
        recordTypes,
        ...buildRecordFilters(filters, recordTypes),
        options: {
          limit: PAGE_SIZE,
          offset: 0,
          hybridMode: filters.searchMode,
        },
        ...buildSearchIndexNameFragment(effectiveSearchIndexName),
      } as RecordSearchRequest;

      searchRecords(requestBody)
        .then((response: RecordSearchResponse) => {
          // If this request was cancelled, discard the result
          if (controller.signal.aborted) return;

          setAccessNotice(accessNoticeOf(warningCodesOf(response.metadata.warnings), response.results.length));
          setResults(response.results);
          setTotalCount(response.metadata.totalCount);
          setSearchTime(response.metadata.searchTime);
          setSearchState('success');
        })
        .catch((err: unknown) => {
          // If this request was cancelled, do not surface the error
          if (controller.signal.aborted) return;

          // #3528: the server could not check which records the user may open: say so, offer a retry.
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
    if (searchState !== 'success' || !hasMore) return;

    const filters = currentFiltersRef.current;
    if (!filters) return;

    // Cancel any prior in-flight loadMore
    abortControllerRef.current?.abort();
    const controller = new AbortController();
    abortControllerRef.current = controller;

    setSearchState('loadingMore');

    // Capture current length for offset (stable at call time)
    const currentLength = results.length;

    // FR-CP-04 — Reuse the same `searchIndexName` captured at search() time.
    // Phase G (2026-06-10) — fragment.searchIndexName wins over legacy ref.
    const lmFragment = currentRequestFragmentRef.current;
    const lmEffectiveSearchIndexName = lmFragment
      ? (lmFragment.searchIndexName ?? null)
      : currentSearchIndexNameRef.current;

    const requestBody = {
      query: currentQueryRef.current,
      recordTypes: currentRecordTypesRef.current,
      ...buildRecordFilters(filters, currentRecordTypesRef.current),
      options: {
        limit: PAGE_SIZE,
        offset: currentLength,
        hybridMode: filters.searchMode,
      },
      ...buildSearchIndexNameFragment(lmEffectiveSearchIndexName),
    } as RecordSearchRequest;

    searchRecords(requestBody)
      .then((response: RecordSearchResponse) => {
        if (controller.signal.aborted) return;

        const loaded = results.length + response.results.length;
        setAccessNotice(prev =>
          mergeAccessNotice(prev, accessNoticeOf(warningCodesOf(response.metadata.warnings), loaded))
        );
        setResults(prev => [...prev, ...response.results]);
        setTotalCount(response.metadata.totalCount);
        setSearchState('success');
      })
      .catch((err: unknown) => {
        if (controller.signal.aborted) return;

        // #3528: the check for a further page could not run. Keep what is shown, say some may be missing, and load no
        // more (a total at what is loaded ends the paging).
        if (isAccessCheckUnavailable(err)) {
          setAccessNotice('partial');
          setTotalCount(results.length);
          setSearchState('success');
          return;
        }

        setErrorMessage(extractErrorMessage(err));
        setSearchState('error');
      });
  }, [searchState, hasMore, results.length]);

  /**
   * Reset all state back to idle defaults and cancel any in-flight request.
   */
  const reset = useCallback((): void => {
    abortControllerRef.current?.abort();
    abortControllerRef.current = null;
    currentQueryRef.current = '';
    currentRecordTypesRef.current = [];
    currentFiltersRef.current = null;
    currentSearchIndexNameRef.current = null;
    currentRequestFragmentRef.current = null;

    setResults([]);
    setTotalCount(0);
    setSearchState('idle');
    setErrorMessage(null);
    setAccessNotice(null);
    setSearchTime(null);
  }, []);

  return {
    results,
    totalCount,
    searchState,
    hasMore,
    accessNotice,
    errorMessage,
    searchTime,
    search,
    loadMore,
    reset,
  };
}
