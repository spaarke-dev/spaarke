/**
 * Unit tests for useSemanticSearch hook -- document search state management.
 *
 * Tests:
 * - Initial state (idle, empty results, no error)
 * - search() transitions: idle -> loading -> success
 * - search() error handling: 401, 403, 429, generic errors
 * - loadMore() pagination: appends results, offset calculation
 * - loadMore() guards: no-op when not in success state or no more results
 * - reset() clears all state back to idle
 * - Abort/cancellation: new search cancels in-flight request
 * - Edge cases: empty results, MAX_RESULTS cap
 *
 * @see useSemanticSearch.ts
 */

import { renderHook, act } from '@testing-library/react';
import type { DocumentSearchResponse, DocumentSearchResult, SearchFilters } from '../../types';
import { ApiError as ThrownApiError, AuthError } from '@spaarke/auth';

// ---------------------------------------------------------------------------
// Mocks
// ---------------------------------------------------------------------------

const mockSearch = jest.fn<Promise<DocumentSearchResponse>, [unknown]>();

jest.mock('../../services/SemanticSearchApiService', () => ({
  search: (...args: unknown[]) => mockSearch(...args),
}));

import { useSemanticSearch } from '../../hooks/useSemanticSearch';

// ---------------------------------------------------------------------------
// Fixtures
// ---------------------------------------------------------------------------

const defaultFilters: SearchFilters = {
  documentTypes: [],
  fileTypes: [],
  matterTypes: [],
  dateRange: { from: null, to: null },
  threshold: 0.5,
  searchMode: 'rrf',
};

const filtersWithTypes: SearchFilters = {
  documentTypes: ['Contract'],
  fileTypes: ['pdf'],
  matterTypes: [],
  dateRange: { from: '2025-01-01', to: null },
  threshold: 0.5,
  searchMode: 'rrf',
  entityTypes: ['matter'],
};

function makeResult(id: string, score = 0.9): DocumentSearchResult {
  return {
    documentId: id,
    name: `Document ${id}`,
    combinedScore: score,
    documentType: 'Contract',
    fileType: 'pdf',
  };
}

function makeResponse(
  results: DocumentSearchResult[],
  totalResults: number,
  durationMs = 200,
  nextOffset: number | null = null
): DocumentSearchResponse {
  return {
    results,
    metadata: {
      totalResults,
      returnedResults: results.length,
      searchDurationMs: durationMs,
      embeddingDurationMs: 30,
      nextOffset,
    },
  };
}

/** A full first page of 20 with more to come: the server says the next page starts at `nextOffset`. */
function firstPage(nextOffset = 20, prefix = 'doc'): DocumentSearchResponse {
  return makeResponse(
    Array.from({ length: 20 }, (_, i) => makeResult(`${prefix}-${i}`)),
    20,
    200,
    nextOffset
  );
}

// ---------------------------------------------------------------------------
// Tests
// ---------------------------------------------------------------------------

describe('useSemanticSearch', () => {
  beforeEach(() => {
    jest.clearAllMocks();
    // Drop queued once-responses a previous test did not consume.
    mockSearch.mockReset();
  });

  // --- Initial state ---

  describe('initial state', () => {
    it('should start with idle searchState', () => {
      const { result } = renderHook(() => useSemanticSearch());

      expect(result.current.searchState).toBe('idle');
    });

    it('should start with empty results', () => {
      const { result } = renderHook(() => useSemanticSearch());

      expect(result.current.results).toEqual([]);
      expect(result.current.totalCount).toBe(0);
    });

    it('should start with no error', () => {
      const { result } = renderHook(() => useSemanticSearch());

      expect(result.current.errorMessage).toBeNull();
    });

    it('should start with no search time', () => {
      const { result } = renderHook(() => useSemanticSearch());

      expect(result.current.searchTime).toBeNull();
    });

    it('should start with hasMore false', () => {
      const { result } = renderHook(() => useSemanticSearch());

      expect(result.current.hasMore).toBe(false);
    });
  });

  // --- search() happy path ---

  describe('search() — success', () => {
    it('should transition to loading state immediately', () => {
      // Use a promise that never resolves to capture the loading state
      mockSearch.mockReturnValue(new Promise(() => {}));
      const { result } = renderHook(() => useSemanticSearch());

      act(() => {
        result.current.search('employment contracts', defaultFilters);
      });

      expect(result.current.searchState).toBe('loading');
    });

    it('should transition to success state after API resolves', async () => {
      const response = makeResponse([makeResult('doc-1')], 1);
      mockSearch.mockResolvedValue(response);
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('employment contracts', defaultFilters);
      });

      expect(result.current.searchState).toBe('success');
    });

    it('should populate results from API response', async () => {
      const results = [makeResult('doc-1'), makeResult('doc-2')];
      const response = makeResponse(results, 2);
      mockSearch.mockResolvedValue(response);
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('contracts', defaultFilters);
      });

      expect(result.current.results).toEqual(results);
      expect(result.current.totalCount).toBe(2);
    });

    it('should record search duration', async () => {
      const response = makeResponse([makeResult('doc-1')], 1, 456);
      mockSearch.mockResolvedValue(response);
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('test', defaultFilters);
      });

      expect(result.current.searchTime).toBe(456);
    });

    it('should handle empty results', async () => {
      const response = makeResponse([], 0);
      mockSearch.mockResolvedValue(response);
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('nonexistent query', defaultFilters);
      });

      expect(result.current.searchState).toBe('success');
      expect(result.current.results).toEqual([]);
      expect(result.current.totalCount).toBe(0);
      expect(result.current.hasMore).toBe(false);
    });

    it('should clear previous results when starting a new search', async () => {
      const firstResponse = makeResponse([makeResult('doc-1')], 1);
      const secondResponse = makeResponse([makeResult('doc-2')], 1);
      mockSearch.mockResolvedValueOnce(firstResponse).mockResolvedValueOnce(secondResponse);
      const { result } = renderHook(() => useSemanticSearch());

      // First search
      await act(async () => {
        result.current.search('first', defaultFilters);
      });
      expect(result.current.results[0].documentId).toBe('doc-1');

      // Second search — should replace results
      await act(async () => {
        result.current.search('second', defaultFilters);
      });
      expect(result.current.results).toHaveLength(1);
      expect(result.current.results[0].documentId).toBe('doc-2');
    });

    it('should pass correct request shape to API service', async () => {
      mockSearch.mockResolvedValue(makeResponse([], 0));
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('employment dispute', filtersWithTypes);
      });

      expect(mockSearch).toHaveBeenCalledWith({
        query: 'employment dispute',
        scope: 'all',
        filters: {
          documentTypes: ['Contract'],
          fileTypes: ['pdf'],
          entityTypes: ['matter'],
          // #3093: the local day '2025-01-01' is sent as the UTC instant of local midnight.
          dateRange: {
            field: 'createdAt',
            from: new Date(2025, 0, 1).toISOString(),
            to: undefined,
          },
        },
        options: {
          limit: 20,
          offset: 0,
          includeHighlights: true,
          hybridMode: 'rrf',
        },
      });
    });

    // #3165: the Matter Type selection was kept in the page's filters but never sent.
    it('sends the chosen matter types', async () => {
      mockSearch.mockResolvedValue(makeResponse([], 0));
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('lease', { ...defaultFilters, matterTypes: ['mt-1'] });
      });

      const body = mockSearch.mock.calls[0][0] as { filters?: Record<string, unknown> };
      expect(body.filters).toEqual({ matterTypes: ['mt-1'] });
    });

    // FR-CP-04 — searchIndexName forwarding (Task 042)

    it('should include searchIndexName in request body when non-empty', async () => {
      mockSearch.mockResolvedValue(makeResponse([], 0));
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('contracts', defaultFilters, 'spaarke-file-index');
      });

      const callArg = mockSearch.mock.calls[0][0] as Record<string, unknown>;
      expect(callArg.searchIndexName).toBe('spaarke-file-index');
    });

    it('should trim searchIndexName before forwarding', async () => {
      mockSearch.mockResolvedValue(makeResponse([], 0));
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('test', defaultFilters, '  spaarke-file-index  ');
      });

      const callArg = mockSearch.mock.calls[0][0] as Record<string, unknown>;
      expect(callArg.searchIndexName).toBe('spaarke-file-index');
    });

    it('should omit searchIndexName from request body when empty string', async () => {
      mockSearch.mockResolvedValue(makeResponse([], 0));
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('test', defaultFilters, '');
      });

      const callArg = mockSearch.mock.calls[0][0] as Record<string, unknown>;
      expect(callArg).not.toHaveProperty('searchIndexName');
    });

    it('should omit searchIndexName from request body when whitespace-only', async () => {
      mockSearch.mockResolvedValue(makeResponse([], 0));
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('test', defaultFilters, '   ');
      });

      const callArg = mockSearch.mock.calls[0][0] as Record<string, unknown>;
      expect(callArg).not.toHaveProperty('searchIndexName');
    });

    it('should omit searchIndexName from request body when undefined', async () => {
      mockSearch.mockResolvedValue(makeResponse([], 0));
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('test', defaultFilters);
      });

      const callArg = mockSearch.mock.calls[0][0] as Record<string, unknown>;
      expect(callArg).not.toHaveProperty('searchIndexName');
    });

    it('should omit searchIndexName from request body when null', async () => {
      mockSearch.mockResolvedValue(makeResponse([], 0));
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('test', defaultFilters, null);
      });

      const callArg = mockSearch.mock.calls[0][0] as Record<string, unknown>;
      expect(callArg).not.toHaveProperty('searchIndexName');
    });

    it('should reuse searchIndexName in loadMore() request body', async () => {
      // First page — captures searchIndexName into the ref
      mockSearch.mockResolvedValueOnce(firstPage());
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('test', defaultFilters, 'spaarke-file-index');
      });

      // Second page — loadMore should reuse the captured index
      mockSearch.mockResolvedValueOnce(makeResponse([makeResult('doc-20')], 1));
      await act(async () => {
        result.current.loadMore();
      });

      const secondCall = mockSearch.mock.calls[1][0] as Record<string, unknown>;
      expect(secondCall.searchIndexName).toBe('spaarke-file-index');
    });

    it('should not leak searchIndexName from prior search after reset()', async () => {
      mockSearch.mockResolvedValue(makeResponse([], 0));
      const { result } = renderHook(() => useSemanticSearch());

      // First search with a searchIndexName
      await act(async () => {
        result.current.search('test', defaultFilters, 'spaarke-file-index');
      });

      // Reset, then search without index — must not carry over via loadMore
      act(() => {
        result.current.reset();
      });

      await act(async () => {
        result.current.search('test2', defaultFilters);
      });

      const secondCall = mockSearch.mock.calls[1][0] as Record<string, unknown>;
      expect(secondCall).not.toHaveProperty('searchIndexName');
    });

    it('should not include empty filter arrays in request', async () => {
      mockSearch.mockResolvedValue(makeResponse([], 0));
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('test', defaultFilters);
      });

      const callArg = mockSearch.mock.calls[0][0] as Record<string, unknown>;
      expect(callArg.filters).toBeUndefined();
    });

    // #3318: the server's total is the count on the returned page, so "total > loaded" never held and the page never
    // loaded a second page. The server's next offset says whether more exist.
    it('should set hasMore when the server reports a next page, though the total equals the page', async () => {
      mockSearch.mockResolvedValue(firstPage());
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('test', defaultFilters);
      });

      expect(result.current.totalCount).toBe(20);
      expect(result.current.hasMore).toBe(true);
    });

    it('should set hasMore false when the server reports no next page, whatever the total', async () => {
      mockSearch.mockResolvedValue(makeResponse([makeResult('doc-1')], 50));
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('test', defaultFilters);
      });

      expect(result.current.hasMore).toBe(false);
    });

    it('should set hasMore false when all results are loaded', async () => {
      const response = makeResponse([makeResult('doc-1')], 1);
      mockSearch.mockResolvedValue(response);
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('test', defaultFilters);
      });

      expect(result.current.hasMore).toBe(false);
    });
  });

  // --- search() error handling ---

  describe('scope degradation for record-less fragments (task 080)', () => {
    // `scope: 'entity'` means "search WITHIN this one parent record", so it is only expressible when
    // we actually have that record's id. A dropdown row selected without a URL envelope has none —
    // it means "search every document whose parent is of this type", which is a CROSS-RECORD search.
    //
    // Sending `scope: 'entity'` with no entityId used to be a silent no-op; the BFF authorization
    // filter now rejects it with 400 ENTITY_ID_REQUIRED, because there is no record to evaluate the
    // caller's access against. These tests pin the degradation that keeps the page working.

    const fragmentWithoutRecord = {
      scope: 'entity' as const,
      entityType: 'workassignment',
      searchIndexName: 'idx-wa',
    };

    function lastRequestBody() {
      return mockSearch.mock.calls[mockSearch.mock.calls.length - 1][0] as Record<string, unknown>;
    }

    it('degrades an entity fragment with no entityId to cross-record scope', async () => {
      mockSearch.mockResolvedValue(makeResponse([], 0));
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('contracts', defaultFilters, null, null, null, fragmentWithoutRecord);
      });

      const body = lastRequestBody();
      expect(body.scope).toBe('all');
      expect(body.entityId).toBeUndefined();
      // The entity-TYPE narrowing is dropped rather than moved to filters.entityTypes: the server's
      // ValidEntityTypes allow-list (matter/project/invoice/account/contact) does not contain
      // 'workassignment', so forwarding it would be a 400 INVALID_ENTITY_TYPES. Task 080 follow-up F-2.
      expect(body.entityType).toBeUndefined();
    });

    it('keeps entity scope when the URL envelope supplied a record id', async () => {
      mockSearch.mockResolvedValue(makeResponse([], 0));
      const { result } = renderHook(() => useSemanticSearch());
      const matterId = '11111111-1111-1111-1111-111111111111';

      await act(async () => {
        result.current.search('contracts', defaultFilters, null, null, matterId, {
          scope: 'entity',
          entityType: 'matter',
          searchIndexName: 'idx-matter',
        });
      });

      const body = lastRequestBody();
      expect(body.scope).toBe('entity');
      expect(body.entityType).toBe('matter');
      expect(body.entityId).toBe(matterId);
    });

    it('passes an explicit all-scope fragment through unchanged', async () => {
      mockSearch.mockResolvedValue(makeResponse([], 0));
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('contracts', defaultFilters, null, null, null, {
          scope: 'all',
          searchIndexName: 'idx-all',
        });
      });

      expect(lastRequestBody().scope).toBe('all');
    });

    it('applies the same degradation on loadMore so both pages use one scope', async () => {
      // If search() and loadMore() disagreed about the shape to send, the first page and the next
      // would be authorized against different scopes — one filtered, one rejected.
      mockSearch.mockResolvedValueOnce(makeResponse([makeResult('doc-1')], 1, 200, 3));
      mockSearch.mockResolvedValueOnce(makeResponse([makeResult('doc-2')], 1));
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('contracts', defaultFilters, null, null, null, fragmentWithoutRecord);
      });

      await act(async () => {
        result.current.loadMore();
      });

      expect(mockSearch).toHaveBeenCalledTimes(2);
      const body = lastRequestBody();
      expect(body.scope).toBe('all');
      expect(body.entityType).toBeUndefined();
      expect(body.entityId).toBeUndefined();
    });
  });

  // search() goes through @spaarke/auth's authenticatedFetch, which THROWS ApiError(message, status,
  // problemDetails) / AuthError before handleApiResponse sees a non-OK response. These are the shapes
  // production delivers; the plain-object rejections further down are handleApiResponse's own shape.
  describe('search() — errors authenticatedFetch throws', () => {
    const run = async (err: unknown) => {
      mockSearch.mockRejectedValue(err);
      const { result } = renderHook(() => useSemanticSearch());
      await act(async () => {
        result.current.search('test', defaultFilters);
      });
      return result.current;
    };

    it("shows the server's ProblemDetails detail", async () => {
      const problem = { title: 'Validation Error', status: 400, detail: 'Query exceeds maximum length.' };
      const state = await run(new ThrownApiError(problem.detail, 400, problem));
      expect(state.searchState).toBe('error');
      expect(state.errorMessage).toBe('Query exceeds maximum length.');
    });

    it('falls back to the ProblemDetails title', async () => {
      const problem = { title: 'Index not allowed', status: 400 };
      expect((await run(new ThrownApiError(problem.title, 400, problem))).errorMessage).toBe('Index not allowed');
    });

    it('shows the generic sentence, not "HTTP 500", when the body was not ProblemDetails', async () => {
      expect((await run(new ThrownApiError('HTTP 500', 500, null))).errorMessage).toBe('An unexpected error occurred.');
    });

    it('shows the sign-in sentence for an exhausted 401 (AuthError)', async () => {
      const state = await run(new AuthError('Authentication failed after all retry attempts', 'auth_exhausted'));
      expect(state.errorMessage).toBe('You do not have permission to perform this search. Please sign in again.');
    });

    it('shows the sign-in sentence for a 403', async () => {
      expect((await run(new ThrownApiError('Forbidden', 403, { title: 'Forbidden', status: 403 }))).errorMessage).toBe(
        'You do not have permission to perform this search. Please sign in again.'
      );
    });

    it('shows the rate-limit sentence for a 429', async () => {
      expect((await run(new ThrownApiError('HTTP 429', 429, null))).errorMessage).toBe(
        'Too many requests. Please wait a moment and try again.'
      );
    });
  });

  describe('search() — error handling', () => {
    it('should handle generic Error objects', async () => {
      mockSearch.mockRejectedValue(new Error('Network connection lost'));
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('test', defaultFilters);
      });

      expect(result.current.searchState).toBe('error');
      expect(result.current.errorMessage).toBe('Network connection lost');
    });

    it('should handle unknown error types', async () => {
      mockSearch.mockRejectedValue('string error');
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('test', defaultFilters);
      });

      expect(result.current.errorMessage).toBe('An unexpected error occurred.');
    });

    it('should clear error when executing a new search', async () => {
      // First: cause an error
      mockSearch.mockRejectedValueOnce(new Error('fail'));
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('test', defaultFilters);
      });
      expect(result.current.errorMessage).not.toBeNull();

      // Second: successful search should clear error
      mockSearch.mockResolvedValueOnce(makeResponse([], 0));
      await act(async () => {
        result.current.search('test2', defaultFilters);
      });
      expect(result.current.errorMessage).toBeNull();
    });
  });

  // --- loadMore() ---

  describe('loadMore()', () => {
    it('should append results to existing set', async () => {
      mockSearch.mockResolvedValueOnce(firstPage(20, 'p1'));
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('test', defaultFilters);
      });
      expect(result.current.results).toHaveLength(20);

      mockSearch.mockResolvedValueOnce(firstPage(40, 'p2'));

      await act(async () => {
        result.current.loadMore();
      });

      expect(result.current.results).toHaveLength(40);
      expect(result.current.results[0].documentId).toBe('p1-0');
      expect(result.current.results[20].documentId).toBe('p2-0');
      // The count shown is what is loaded, not the last page's own count.
      expect(result.current.totalCount).toBe(40);
      expect(result.current.hasMore).toBe(true);
    });

    it('should transition through loadingMore state', async () => {
      mockSearch.mockResolvedValueOnce(firstPage());
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('test', defaultFilters);
      });

      // loadMore with a never-resolving promise to capture loading state
      mockSearch.mockReturnValueOnce(new Promise(() => {}));
      act(() => {
        result.current.loadMore();
      });

      expect(result.current.searchState).toBe('loadingMore');
    });

    // #3422: a page can be filled from further down the index than its own size, so the next page starts where the
    // server says, not at the number of results already shown.
    it("should send the server's next offset, not the number of results shown", async () => {
      mockSearch.mockResolvedValueOnce(firstPage(37));
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('test query', defaultFilters);
      });

      mockSearch.mockResolvedValueOnce(makeResponse([makeResult('doc-37')], 1));
      await act(async () => {
        result.current.loadMore();
      });

      const secondCall = mockSearch.mock.calls[1][0] as Record<string, unknown>;
      const options = secondCall.options as Record<string, unknown>;
      expect(options.offset).toBe(37);
      expect(result.current.hasMore).toBe(false);
    });

    it('should show a document that comes back on a later page once', async () => {
      // A query-text search returns one row per matching passage, so the same document can match again further down.
      mockSearch.mockResolvedValueOnce(makeResponse([makeResult('a'), makeResult('b')], 2, 200, 2));
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('lease', defaultFilters);
      });

      mockSearch.mockResolvedValueOnce(makeResponse([makeResult('b'), makeResult('c')], 2));
      await act(async () => {
        result.current.loadMore();
      });

      expect(result.current.results.map(r => r.documentId)).toEqual(['a', 'b', 'c']);
      expect(result.current.totalCount).toBe(3);
    });

    it('should fetch on past a page with nothing new, up to a limit', async () => {
      // A page can be empty while more exist (every document on it was one the user cannot open). An empty page shows
      // no list end to scroll to, so the hook fetches on by itself, three pages at most.
      mockSearch
        .mockResolvedValueOnce(makeResponse([], 0, 200, 15))
        .mockResolvedValueOnce(makeResponse([makeResult('found')], 1, 200, 45));
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('*', defaultFilters);
      });

      expect(mockSearch).toHaveBeenCalledTimes(2);
      expect((mockSearch.mock.calls[1][0] as { options: { offset: number } }).options.offset).toBe(15);
      expect(result.current.results.map(r => r.documentId)).toEqual(['found']);
      expect(result.current.hasMore).toBe(true);
    });

    it('should stop after three pages in a row with nothing new', async () => {
      mockSearch.mockResolvedValue(makeResponse([], 0, 200, 15));
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('*', defaultFilters);
      });

      expect(mockSearch).toHaveBeenCalledTimes(3);
      expect(result.current.searchState).toBe('success');
      expect(result.current.results).toEqual([]);
      // The server still reports more, so the page must not present the empty list as all there is.
      expect(result.current.stoppedEarly).toBe(true);
      expect(result.current.hasMore).toBe(false);
    });

    it("should continue a cross-record search with the server's cursor, sent back unchanged", async () => {
      mockSearch.mockResolvedValueOnce({
        ...firstPage(20),
        metadata: { ...firstPage(20).metadata, nextOffset: null, nextCursor: 'opaque-1' },
      });
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('*', defaultFilters);
      });
      expect(result.current.hasMore).toBe(true);

      mockSearch.mockResolvedValueOnce(makeResponse([makeResult('next-0')], 1));
      await act(async () => {
        result.current.loadMore();
      });

      const options = (mockSearch.mock.calls[1][0] as { options: Record<string, unknown> }).options;
      expect(options.cursor).toBe('opaque-1');
      expect(options.offset).toBe(0);
      expect(result.current.results).toHaveLength(21);
    });

    it('should stop at an empty page the server says it stopped checking early', async () => {
      mockSearch.mockResolvedValue({
        ...makeResponse([], 0),
        metadata: { ...makeResponse([], 0).metadata, nextCursor: 'opaque-2', stoppedEarly: true },
      });
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('*', defaultFilters);
      });

      expect(mockSearch).toHaveBeenCalledTimes(1);
      expect(result.current.stoppedEarly).toBe(true);
      expect(result.current.hasMore).toBe(false);
    });

    it('should keep the results and say more may exist when the cursor has expired', async () => {
      mockSearch.mockResolvedValueOnce({
        ...firstPage(20),
        metadata: { ...firstPage(20).metadata, nextOffset: null, nextCursor: 'opaque-3' },
      });
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('*', defaultFilters);
      });

      const problem = { title: 'Invalid Cursor', status: 400, detail: 'Run the search again.', code: 'INVALID_CURSOR' };
      mockSearch.mockRejectedValueOnce(new ThrownApiError(problem.detail, 400, problem));
      await act(async () => {
        result.current.loadMore();
      });

      expect(result.current.searchState).toBe('success');
      expect(result.current.errorMessage).toBeNull();
      expect(result.current.results).toHaveLength(20);
      expect(result.current.stoppedEarly).toBe(true);
      expect(result.current.hasMore).toBe(false);
    });

    it('should not report stopping early when the search simply has nothing', async () => {
      mockSearch.mockResolvedValueOnce(makeResponse([], 0));
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('*', defaultFilters);
      });

      expect(mockSearch).toHaveBeenCalledTimes(1);
      expect(result.current.stoppedEarly).toBe(false);
    });

    it('should count pages with nothing new across load-more calls', async () => {
      // Each load-more brings a page with nothing new; the limit spans calls, so the scroll cannot fetch forever.
      mockSearch.mockResolvedValueOnce(firstPage(20));
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('*', defaultFilters);
      });

      mockSearch.mockResolvedValue(makeResponse([makeResult('doc-0')], 1, 200, 40));
      await act(async () => {
        result.current.loadMore();
      });

      expect(mockSearch).toHaveBeenCalledTimes(4);
      expect(result.current.results).toHaveLength(20);
      expect(result.current.stoppedEarly).toBe(true);
      expect(result.current.hasMore).toBe(false);

      act(() => {
        result.current.loadMore();
      });
      expect(mockSearch).toHaveBeenCalledTimes(4);
    });

    it('should start the empty-page count again after a page that adds results', async () => {
      mockSearch
        .mockResolvedValueOnce(makeResponse([], 0, 200, 20))
        .mockResolvedValueOnce(makeResponse([], 0, 200, 40))
        .mockResolvedValueOnce(makeResponse([makeResult('a')], 1, 200, 60));
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('*', defaultFilters);
      });
      expect(result.current.hasMore).toBe(true);

      mockSearch
        .mockResolvedValueOnce(makeResponse([], 0, 200, 80))
        .mockResolvedValueOnce(makeResponse([], 0, 200, 100))
        .mockResolvedValueOnce(makeResponse([makeResult('b')], 1, 200, 120));
      await act(async () => {
        result.current.loadMore();
      });

      expect(mockSearch).toHaveBeenCalledTimes(6);
      expect(result.current.results.map(r => r.documentId)).toEqual(['a', 'b']);
      expect(result.current.stoppedEarly).toBe(false);
    });

    it('should clear stopping early on a new search', async () => {
      mockSearch.mockResolvedValue(makeResponse([], 0, 200, 15));
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('*', defaultFilters);
      });
      expect(result.current.stoppedEarly).toBe(true);

      mockSearch.mockReset();
      mockSearch.mockResolvedValueOnce(firstPage(20));
      await act(async () => {
        result.current.search('lease', defaultFilters);
      });

      expect(result.current.stoppedEarly).toBe(false);
      expect(result.current.hasMore).toBe(true);
    });

    it('should be no-op when searchState is not success', () => {
      const { result } = renderHook(() => useSemanticSearch());

      // State is idle, loadMore should do nothing
      act(() => {
        result.current.loadMore();
      });

      expect(mockSearch).not.toHaveBeenCalled();
      expect(result.current.searchState).toBe('idle');
    });

    it('should be no-op when hasMore is false', async () => {
      // Load exactly all results (no more to fetch)
      const response = makeResponse([makeResult('doc-1')], 1);
      mockSearch.mockResolvedValueOnce(response);
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('test', defaultFilters);
      });
      expect(result.current.hasMore).toBe(false);

      mockSearch.mockClear();
      act(() => {
        result.current.loadMore();
      });

      expect(mockSearch).not.toHaveBeenCalled();
    });

    it('should handle error during loadMore', async () => {
      mockSearch.mockResolvedValueOnce(firstPage());
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('test', defaultFilters);
      });

      mockSearch.mockRejectedValueOnce(new Error('Load failed'));
      await act(async () => {
        result.current.loadMore();
      });

      expect(result.current.searchState).toBe('error');
      expect(result.current.errorMessage).toBe('Load failed');
      // Original results should still be present (not cleared on loadMore error)
      expect(result.current.results).toHaveLength(20);
    });
  });
  // --- reset() ---

  describe('reset()', () => {
    it('should clear results and reset to idle', async () => {
      mockSearch.mockResolvedValue(makeResponse([makeResult('doc-1')], 1, 100));
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('test', defaultFilters);
      });
      expect(result.current.results).toHaveLength(1);

      act(() => {
        result.current.reset();
      });

      expect(result.current.results).toEqual([]);
      expect(result.current.totalCount).toBe(0);
      expect(result.current.searchState).toBe('idle');
      expect(result.current.errorMessage).toBeNull();
      expect(result.current.searchTime).toBeNull();
      expect(result.current.hasMore).toBe(false);
    });

    it('should clear error state', async () => {
      mockSearch.mockRejectedValue(new Error('fail'));
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('test', defaultFilters);
      });
      expect(result.current.searchState).toBe('error');

      act(() => {
        result.current.reset();
      });

      expect(result.current.searchState).toBe('idle');
      expect(result.current.errorMessage).toBeNull();
    });
  });

  // --- Cancellation ---

  describe('cancellation', () => {
    it('should discard results from cancelled search when new search starts', async () => {
      let resolveFirst: (value: DocumentSearchResponse) => void;
      const firstPromise = new Promise<DocumentSearchResponse>(resolve => {
        resolveFirst = resolve;
      });
      mockSearch.mockReturnValueOnce(firstPromise);

      const secondResponse = makeResponse([makeResult('second')], 1);
      mockSearch.mockResolvedValueOnce(secondResponse);

      const { result } = renderHook(() => useSemanticSearch());

      // Start first search
      act(() => {
        result.current.search('first', defaultFilters);
      });

      // Start second search before first completes (cancels first)
      await act(async () => {
        result.current.search('second', defaultFilters);
      });

      // Now resolve the first (should be discarded since aborted)
      await act(async () => {
        resolveFirst!(makeResponse([makeResult('first')], 1));
      });

      // Results should be from the second search only
      expect(result.current.results).toHaveLength(1);
      expect(result.current.results[0].documentId).toBe('second');
    });

    it('should not surface error from cancelled request', async () => {
      let rejectFirst: (reason: unknown) => void;
      const firstPromise = new Promise<DocumentSearchResponse>((_, reject) => {
        rejectFirst = reject;
      });
      mockSearch.mockReturnValueOnce(firstPromise);

      const secondResponse = makeResponse([makeResult('doc-1')], 1);
      mockSearch.mockResolvedValueOnce(secondResponse);

      const { result } = renderHook(() => useSemanticSearch());

      // Start first search
      act(() => {
        result.current.search('first', defaultFilters);
      });

      // Start second search (cancels first)
      await act(async () => {
        result.current.search('second', defaultFilters);
      });

      // First rejects after cancellation
      await act(async () => {
        rejectFirst!(new Error('aborted'));
      });

      // Should be in success state from second search, not error
      expect(result.current.searchState).toBe('success');
      expect(result.current.errorMessage).toBeNull();
    });
  });

  // --- Edge cases ---

  describe('edge cases', () => {
    it('should cap hasMore at MAX_RESULTS (1000)', async () => {
      // A first page of 1000 with a next page reported: the cap stops loading more.
      const results = Array.from({ length: 1000 }, (_, i) => makeResult(`doc-${i}`));
      mockSearch.mockResolvedValue(makeResponse(results, 1000, 200, 1000));
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('test', defaultFilters);
      });

      expect(result.current.hasMore).toBe(false);
    });

    it('should handle AbortError from DOMException', async () => {
      const abortError = new DOMException('The operation was aborted', 'AbortError');
      mockSearch.mockRejectedValue(abortError);
      const { result } = renderHook(() => useSemanticSearch());

      await act(async () => {
        result.current.search('test', defaultFilters);
      });

      expect(result.current.errorMessage).toBe('Search was cancelled.');
    });
  });
});
