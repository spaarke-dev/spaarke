/**
 * Unit tests for useSemanticSearch hook
 *
 * @see useSemanticSearch.ts for implementation
 */
import { renderHook, act } from '@testing-library/react-hooks';
import { useSemanticSearch } from '../../hooks/useSemanticSearch';
import { SemanticSearchApiService } from '../../services';
import { SearchFilters, SearchMetadata, SearchResponse } from '../../types';

// Mock the API service
const mockSearch = jest.fn();
const mockApiService = {
  search: mockSearch,
} as unknown as SemanticSearchApiService;

// Helper to create mock response
// `paging` is the server's paging answer (metadata.nextOffset / nextCursor / stoppedEarly, #3422).
const createMockResponse = (
  results: number,
  total: number,
  startIndex = 0,
  paging: Partial<SearchMetadata> = {}
): SearchResponse => ({
  results: Array.from({ length: results }, (_, k) => k + startIndex).map(i => ({
    documentId: `doc-${i}`,
    name: `Document ${i}`,
    fileType: 'pdf',
    documentType: 'contract',
    matterName: null,
    matterId: null,
    createdAt: '2026-01-01',
    combinedScore: 0.95 - i * 0.01,
    highlights: ['test highlight'],
    fileUrl: `https://example.com/doc-${i}`,
    recordUrl: `https://crm.dynamics.com/doc-${i}`,
    createdBy: null,
    modifiedAt: null,
    modifiedBy: null,
    summary: null,
    tldr: null,
  })),
  totalCount: total,
  metadata: {
    searchTimeMs: 100,
    query: 'test query',
    ...paging,
  },
});

// A promise the test settles by hand, to hold one request in flight while something else happens.
function deferred<T>() {
  let settle!: (value: T) => void;
  let fail!: (reason: unknown) => void;
  const promise = new Promise<T>((resolve, reject) => {
    settle = resolve;
    fail = reject;
  });
  return { promise, resolve: settle, reject: fail };
}

// Default empty filters
const emptyFilters: SearchFilters = {
  documentTypes: [],
  matterTypes: [],
  dateRange: null,
  fileTypes: [],
  threshold: 0,
  searchMode: 'hybrid',
};

describe('useSemanticSearch', () => {
  beforeEach(() => {
    jest.clearAllMocks();
  });

  it('should initialize with idle state', () => {
    const { result } = renderHook(() => useSemanticSearch(mockApiService, 'all', null));

    expect(result.current.results).toEqual([]);
    expect(result.current.totalCount).toBe(0);
    expect(result.current.state).toBe('idle');
    expect(result.current.isLoading).toBe(false);
    expect(result.current.isLoadingMore).toBe(false);
    expect(result.current.error).toBeNull();
    expect(result.current.hasMore).toBe(false);
    expect(result.current.query).toBe('');
  });

  it('should execute search successfully', async () => {
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 50, 0, { nextOffset: 10 }));

    const { result, waitFor } = renderHook(() => useSemanticSearch(mockApiService, 'matter', 'matter-1'));

    act(() => {
      result.current.search('test query', emptyFilters);
    });

    expect(result.current.isLoading).toBe(true);
    expect(result.current.state).toBe('loading');

    await waitFor(() => expect(['success', 'error']).toContain(result.current.state));

    expect(result.current.results).toHaveLength(10);
    expect(result.current.totalCount).toBe(50);
    expect(result.current.state).toBe('success');
    expect(result.current.isLoading).toBe(false);
    expect(result.current.hasMore).toBe(true);
    expect(result.current.query).toBe('test query');
  });

  it('should still search for an empty query (returns all documents in scope)', async () => {
    // Contract change: the hook's search() documents "Empty query is supported - returns
    // all documents in scope ordered by date", so an empty query MUST reach the API.
    mockSearch.mockResolvedValueOnce(createMockResponse(3, 3));
    const { result, waitFor } = renderHook(() => useSemanticSearch(mockApiService, 'all', null));

    await act(async () => {
      await result.current.search('', emptyFilters);
    });
    await waitFor(() => expect(result.current.state).toBe('success'));

    expect(mockSearch).toHaveBeenCalledTimes(1);
    expect(mockSearch.mock.calls[0][0]).toEqual(expect.objectContaining({ query: '' }));
    expect(result.current.results).toHaveLength(3);
  });

  it('should forward a whitespace-only query verbatim (trimming is the service/BFF concern)', async () => {
    mockSearch.mockResolvedValueOnce(createMockResponse(0, 0));
    const { result, waitFor } = renderHook(() => useSemanticSearch(mockApiService, 'all', null));

    await act(async () => {
      await result.current.search('   ', emptyFilters);
    });
    await waitFor(() => expect(result.current.state).toBe('success'));

    expect(mockSearch).toHaveBeenCalledTimes(1);
    expect(mockSearch.mock.calls[0][0]).toEqual(expect.objectContaining({ query: '   ' }));
  });

  it('should handle search error', async () => {
    const mockError = { message: 'Network error', retryable: true };
    mockSearch.mockRejectedValueOnce(mockError);

    const { result, waitFor } = renderHook(() => useSemanticSearch(mockApiService, 'all', null));

    act(() => {
      result.current.search('test query', emptyFilters);
    });

    await waitFor(() => expect(['success', 'error']).toContain(result.current.state));

    expect(result.current.state).toBe('error');
    expect(result.current.error).toEqual(mockError);
    expect(result.current.results).toEqual([]);
  });

  it('should load more results', async () => {
    // First search returns 10 of 50
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 10, 0, { nextOffset: 10 }));

    const { result, waitFor } = renderHook(() => useSemanticSearch(mockApiService, 'matter', 'matter-1'));

    // Initial search
    act(() => {
      result.current.search('test query', emptyFilters);
    });
    await waitFor(() => expect(['success', 'error']).toContain(result.current.state));

    expect(result.current.results).toHaveLength(10);

    // Load more returns the NEXT 10 (distinct documentIds - the hook dedupes by documentId)
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 10, 10, { nextOffset: 20 }));

    act(() => {
      result.current.loadMore();
    });

    expect(result.current.isLoadingMore).toBe(true);
    expect(result.current.state).toBe('loadingMore');

    await waitFor(() => expect(['success', 'error']).toContain(result.current.state));

    expect(result.current.results).toHaveLength(20);
    expect(result.current.state).toBe('success');
  });

  it('should drop already-seen documentIds when a later page overlaps (dedupe)', async () => {
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 10, 0, { nextOffset: 10 }));
    const { result, waitFor } = renderHook(() => useSemanticSearch(mockApiService, 'matter', 'matter-1'));

    act(() => {
      result.current.search('test query', emptyFilters);
    });
    await waitFor(() => expect(result.current.state).toBe('success'));

    // Page 2 repeats doc-8/doc-9 and adds doc-10/doc-11.
    mockSearch.mockResolvedValueOnce(createMockResponse(4, 4, 8, { nextOffset: 14 }));
    act(() => {
      result.current.loadMore();
    });
    await waitFor(() => expect(result.current.state).toBe('success'));

    expect(result.current.results.map(r => r.documentId)).toEqual(Array.from({ length: 12 }, (_, i) => `doc-${i}`));
  });

  it('should not load more when already loading', async () => {
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 10, 0, { nextOffset: 10 }));

    const { result, waitFor } = renderHook(() => useSemanticSearch(mockApiService, 'matter', 'matter-1'));

    // Start initial search (state -> 'loading')
    act(() => {
      result.current.search('test query', emptyFilters);
    });
    expect(result.current.state).toBe('loading');

    // Try to load more while loading
    await act(async () => {
      await result.current.loadMore();
    });
    await waitFor(() => expect(result.current.state).toBe('success'));

    // Should only have called search once (the initial one)
    expect(mockSearch).toHaveBeenCalledTimes(1);
  });

  it('should not load more when no more results', async () => {
    // Search returns all 10 results
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 10));

    const { result, waitFor } = renderHook(() => useSemanticSearch(mockApiService, 'all', null));

    act(() => {
      result.current.search('test query', emptyFilters);
    });
    await waitFor(() => expect(['success', 'error']).toContain(result.current.state));

    expect(result.current.hasMore).toBe(false);

    // Try to load more
    await act(async () => {
      await result.current.loadMore();
    });

    // Should only have called search once (initial)
    expect(mockSearch).toHaveBeenCalledTimes(1);
  });

  it('should reset state', async () => {
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 10, 0, { nextOffset: 10 }));

    const { result, waitFor } = renderHook(() => useSemanticSearch(mockApiService, 'matter', 'matter-1'));

    // Execute search
    act(() => {
      result.current.search('test query', emptyFilters);
    });
    await waitFor(() => expect(['success', 'error']).toContain(result.current.state));

    expect(result.current.results).toHaveLength(10);

    // Reset
    act(() => {
      result.current.reset();
    });

    expect(result.current.results).toEqual([]);
    expect(result.current.totalCount).toBe(0);
    expect(result.current.state).toBe('idle');
    expect(result.current.query).toBe('');
  });

  it('should pass scope and scopeId to API', async () => {
    mockSearch.mockResolvedValueOnce(createMockResponse(5, 5));

    const { result, waitFor } = renderHook(() => useSemanticSearch(mockApiService, 'matter', 'matter-123'));

    act(() => {
      result.current.search('test', emptyFilters);
    });
    await waitFor(() => expect(['success', 'error']).toContain(result.current.state));

    expect(mockSearch).toHaveBeenCalledWith(
      expect.objectContaining({
        scope: 'matter',
        scopeId: 'matter-123',
      }),
      undefined // searchIndexName not supplied -> forwarded as undefined
    );
  });

  it('should pass filters to API', async () => {
    mockSearch.mockResolvedValueOnce(createMockResponse(5, 5));

    const { result, waitFor } = renderHook(() => useSemanticSearch(mockApiService, 'all', null));

    const filters: SearchFilters = {
      documentTypes: ['contract'],
      matterTypes: [],
      dateRange: { from: '2026-01-01', to: '2026-01-31' },
      fileTypes: ['pdf'],
      threshold: 0,
      searchMode: 'hybrid',
    };

    act(() => {
      result.current.search('test', filters);
    });
    await waitFor(() => expect(['success', 'error']).toContain(result.current.state));

    expect(mockSearch).toHaveBeenCalledWith(
      expect.objectContaining({
        filters,
      }),
      undefined // searchIndexName not supplied -> forwarded as undefined
    );
  });
});

/**
 * #3439 — further pages are requested where the server says the next page starts: its `nextOffset` for a search
 * within a record, its `nextCursor` (sent with offset 0) for an all-records search. The count shown is no guide:
 * the server may read further than one page to fill a page, and `totalCount` is the count on the returned page.
 */
describe('useSemanticSearch paging (#3439)', () => {
  beforeEach(() => {
    jest.resetAllMocks();
  });

  const doSearch = async (result: { current: ReturnType<typeof useSemanticSearch> }) => {
    await act(async () => {
      await result.current.search('test query', emptyFilters);
    });
  };
  const doLoadMore = async (result: { current: ReturnType<typeof useSemanticSearch> }) => {
    await act(async () => {
      await result.current.loadMore();
    });
  };
  const sentOptions = (call: number) => mockSearch.mock.calls[call][0].options;

  it('entity scope: asks for page 2 at the server nextOffset, not at the number shown, and stops when it is null', async () => {
    // The server read 40 rows to fill a page of 10 and says page 2 starts at 40.
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 10, 0, { nextOffset: 40 }));
    mockSearch.mockResolvedValueOnce(createMockResponse(5, 5, 10, { nextOffset: null }));
    const { result } = renderHook(() => useSemanticSearch(mockApiService, 'matter', 'matter-1'));

    await doSearch(result);
    expect(result.current.hasMore).toBe(true);

    await doLoadMore(result);
    expect(mockSearch).toHaveBeenCalledTimes(2);
    expect(sentOptions(1).offset).toBe(40);
    expect(sentOptions(1).cursor).toBeUndefined();
    expect(result.current.results).toHaveLength(15);
    expect(result.current.hasMore).toBe(false);

    await doLoadMore(result);
    expect(mockSearch).toHaveBeenCalledTimes(2);
  });

  it('entity scope: a first page with no nextOffset is the whole result set', async () => {
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 10, 0, { nextOffset: null }));
    const { result } = renderHook(() => useSemanticSearch(mockApiService, 'matter', 'matter-1'));

    await doSearch(result);

    expect(result.current.hasMore).toBe(false);
    await doLoadMore(result);
    expect(mockSearch).toHaveBeenCalledTimes(1);
  });

  it('all scope: sends the cursor with offset 0 for page 2, and stops when nextCursor is null', async () => {
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 10, 0, { nextCursor: 'cursor-1' }));
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 10, 10, { nextCursor: 'cursor-2' }));
    mockSearch.mockResolvedValueOnce(createMockResponse(3, 3, 20, { nextCursor: null }));
    const { result } = renderHook(() => useSemanticSearch(mockApiService, 'all', null));

    await doSearch(result);
    expect(sentOptions(0).cursor).toBeUndefined();
    expect(sentOptions(0).offset).toBe(0);
    expect(result.current.hasMore).toBe(true);

    await doLoadMore(result);
    expect(sentOptions(1)).toEqual(expect.objectContaining({ offset: 0, cursor: 'cursor-1' }));

    await doLoadMore(result);
    expect(sentOptions(2)).toEqual(expect.objectContaining({ offset: 0, cursor: 'cursor-2' }));
    expect(result.current.results).toHaveLength(23);
    expect(result.current.hasMore).toBe(false);

    await doLoadMore(result);
    expect(mockSearch).toHaveBeenCalledTimes(3);
  });

  it('shows a document returned on two pages once, keeping the first', async () => {
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 10, 0, { nextOffset: 10 }));
    // Page 2: doc-9 again (a text query can match one document on two pages) plus doc-10..11.
    const page2 = createMockResponse(3, 3, 9, { nextOffset: 13 });
    page2.results[0] = { ...page2.results[0], name: 'Second copy of doc-9' };
    mockSearch.mockResolvedValueOnce(page2);
    const { result } = renderHook(() => useSemanticSearch(mockApiService, 'matter', 'matter-1'));

    await doSearch(result);
    await doLoadMore(result);

    expect(result.current.results.map(r => r.documentId)).toEqual(Array.from({ length: 12 }, (_, i) => `doc-${i}`));
    expect(result.current.results[9].name).toBe('Document 9');
  });

  it('a page that adds nothing new still advances to the server next offset', async () => {
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 10, 0, { nextOffset: 10 }));
    mockSearch.mockResolvedValueOnce(createMockResponse(4, 4, 6, { nextOffset: 30 })); // doc-6..9, all shown
    mockSearch.mockResolvedValueOnce(createMockResponse(2, 2, 10, { nextOffset: null }));
    const { result } = renderHook(() => useSemanticSearch(mockApiService, 'matter', 'matter-1'));

    await doSearch(result);
    await doLoadMore(result);
    expect(result.current.results).toHaveLength(10);
    expect(result.current.hasMore).toBe(true);

    await doLoadMore(result);
    expect(sentOptions(2).offset).toBe(30);
    expect(result.current.results).toHaveLength(12);
  });

  it('a refused cursor on load-more keeps the results shown, sets no error and loads no more', async () => {
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 10, 0, { nextCursor: 'cursor-1' }));
    mockSearch.mockRejectedValueOnce({ message: 'Invalid search request.', code: 'INVALID_CURSOR', retryable: false });
    const { result } = renderHook(() => useSemanticSearch(mockApiService, 'all', null));

    await doSearch(result);
    await doLoadMore(result);

    expect(mockSearch).toHaveBeenCalledTimes(2);
    expect(result.current.results).toHaveLength(10);
    expect(result.current.error).toBeNull();
    expect(result.current.state).toBe('success');
    expect(result.current.hasMore).toBe(false);

    await doLoadMore(result);
    expect(mockSearch).toHaveBeenCalledTimes(2);
  });

  it('any other load-more failure keeps the loaded list and is reported as a load-more error, not a search error', async () => {
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 10, 0, { nextCursor: 'cursor-1' }));
    mockSearch.mockRejectedValueOnce({ message: 'Unavailable', code: 'HTTP_503', retryable: true });
    mockSearch.mockResolvedValueOnce(createMockResponse(3, 3, 10, { nextCursor: null }));
    const { result } = renderHook(() => useSemanticSearch(mockApiService, 'all', null));

    await doSearch(result);
    await doLoadMore(result);

    // The list is not replaced by an error state: the rows stay, the failure is its own field.
    expect(result.current.results).toHaveLength(10);
    expect(result.current.error).toBeNull();
    expect(result.current.state).toBe('success');
    expect(result.current.loadMoreError).toEqual(expect.objectContaining({ code: 'HTTP_503' }));
    expect(result.current.hasMore).toBe(true);

    // Retry is loadMore again: it asks for the SAME page and clears the failure when it works.
    await doLoadMore(result);
    expect(sentOptions(2)).toEqual(expect.objectContaining({ offset: 0, cursor: 'cursor-1' }));
    expect(result.current.loadMoreError).toBeNull();
    expect(result.current.results).toHaveLength(13);
  });

  it('a new search or reset clears a load-more failure', async () => {
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 10, 0, { nextOffset: 10 }));
    mockSearch.mockRejectedValueOnce({ message: 'Unavailable', code: 'HTTP_503', retryable: true });
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 10, 0, { nextOffset: 10 }));
    mockSearch.mockRejectedValueOnce({ message: 'Unavailable', code: 'HTTP_503', retryable: true });
    const { result } = renderHook(() => useSemanticSearch(mockApiService, 'matter', 'matter-1'));

    await doSearch(result);
    await doLoadMore(result);
    expect(result.current.loadMoreError).not.toBeNull();
    await doSearch(result);
    expect(result.current.loadMoreError).toBeNull();

    await doLoadMore(result);
    expect(result.current.loadMoreError).not.toBeNull();
    act(() => result.current.reset());
    expect(result.current.loadMoreError).toBeNull();
  });

  it('a load-more from a render before a new search started asks for nothing (no old page start on the new search)', async () => {
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 10, 0, { nextOffset: 40 }));
    const fresh = deferred<SearchResponse>();
    mockSearch.mockReturnValueOnce(fresh.promise);
    const { result } = renderHook(() => useSemanticSearch(mockApiService, 'matter', 'matter-1'));

    await doSearch(result);
    // The sentinel's callback as it was before the new search, still holding that render's state.
    const loadMoreFromOldRender = result.current.loadMore;
    let searching: Promise<void> = Promise.resolve();
    act(() => {
      searching = result.current.search('another query', emptyFilters);
    });
    await act(async () => {
      await loadMoreFromOldRender();
    });

    expect(mockSearch).toHaveBeenCalledTimes(2);
    expect(mockSearch.mock.calls[1][0].query).toBe('another query');
    expect(sentOptions(1).offset).toBe(0);

    await act(async () => {
      fresh.resolve(createMockResponse(2, 2, 100, { nextOffset: null }));
      await searching;
    });
    expect(result.current.results.map(r => r.documentId)).toEqual(['doc-100', 'doc-101']);
  });

  it('a page that finishes after a new search started does not touch the new search (late success)', async () => {
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 10, 0, { nextOffset: 10 }));
    const late = deferred<SearchResponse>();
    mockSearch.mockReturnValueOnce(late.promise);
    mockSearch.mockResolvedValueOnce(createMockResponse(2, 2, 100, { nextOffset: null }));
    const { result } = renderHook(() => useSemanticSearch(mockApiService, 'matter', 'matter-1'));

    await doSearch(result);
    let pending: Promise<void> = Promise.resolve();
    act(() => {
      pending = result.current.loadMore();
    });
    // A new search starts while page 2 of the old one is still on its way.
    await doSearch(result);
    expect(result.current.results.map(r => r.documentId)).toEqual(['doc-100', 'doc-101']);

    await act(async () => {
      late.resolve(createMockResponse(10, 99, 10, { nextOffset: 20 }));
      await pending;
    });

    expect(result.current.results.map(r => r.documentId)).toEqual(['doc-100', 'doc-101']);
    expect(result.current.totalCount).toBe(2);
    expect(result.current.hasMore).toBe(false);
    expect(result.current.state).toBe('success');
  });

  it('a page that fails after a new search started does not report an error on the new search (late failure)', async () => {
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 10, 0, { nextOffset: 10 }));
    const late = deferred<SearchResponse>();
    mockSearch.mockReturnValueOnce(late.promise);
    mockSearch.mockResolvedValueOnce(createMockResponse(2, 2, 100, { nextOffset: 2 }));
    const { result } = renderHook(() => useSemanticSearch(mockApiService, 'matter', 'matter-1'));

    await doSearch(result);
    let pending: Promise<void> = Promise.resolve();
    act(() => {
      pending = result.current.loadMore();
    });
    await doSearch(result);

    await act(async () => {
      late.reject({ message: 'Unavailable', code: 'HTTP_503', retryable: true });
      await pending;
    });

    expect(result.current.loadMoreError).toBeNull();
    expect(result.current.error).toBeNull();
    expect(result.current.state).toBe('success');
    expect(result.current.results).toHaveLength(2);
    expect(result.current.hasMore).toBe(true);
  });

  it('a page that finishes after reset() does not bring results back', async () => {
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 10, 0, { nextOffset: 10 }));
    const late = deferred<SearchResponse>();
    mockSearch.mockReturnValueOnce(late.promise);
    const { result } = renderHook(() => useSemanticSearch(mockApiService, 'matter', 'matter-1'));

    await doSearch(result);
    let pending: Promise<void> = Promise.resolve();
    act(() => {
      pending = result.current.loadMore();
    });
    act(() => {
      result.current.reset();
    });
    await act(async () => {
      late.resolve(createMockResponse(10, 10, 10, { nextOffset: 20 }));
      await pending;
    });

    expect(result.current.results).toEqual([]);
    expect(result.current.state).toBe('idle');
    expect(result.current.hasMore).toBe(false);
  });

  it('two load-more calls for the same page send one request', async () => {
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 10, 0, { nextOffset: 10 }));
    const slow = deferred<SearchResponse>();
    mockSearch.mockReturnValueOnce(slow.promise);
    const { result } = renderHook(() => useSemanticSearch(mockApiService, 'matter', 'matter-1'));

    await doSearch(result);
    // Both calls come from the same render, before state shows loadingMore.
    const loadMore = result.current.loadMore;
    let first: Promise<void> = Promise.resolve();
    let second: Promise<void> = Promise.resolve();
    act(() => {
      first = loadMore();
      second = loadMore();
    });
    await act(async () => {
      slow.resolve(createMockResponse(5, 5, 10, { nextOffset: null }));
      await Promise.all([first, second]);
    });

    expect(mockSearch).toHaveBeenCalledTimes(2);
    expect(result.current.results).toHaveLength(15);
  });

  it('shows the server total after a load-more, and never less than what is loaded', async () => {
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 50, 0, { nextOffset: 10 }));
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 50, 10, { nextOffset: 20 }));
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 5, 20, { nextOffset: null })); // total below loaded
    const { result } = renderHook(() => useSemanticSearch(mockApiService, 'matter', 'matter-1'));

    await doSearch(result);
    expect(result.current.totalCount).toBe(50);
    await doLoadMore(result);
    expect(result.current.totalCount).toBe(50);
    await doLoadMore(result);
    expect(result.current.results).toHaveLength(30);
    expect(result.current.totalCount).toBe(30);
  });

  it('keeps routing load-more to the index the search used, even if the bound index name changes meanwhile', async () => {
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 10, 0, { nextOffset: 10 }));
    mockSearch.mockResolvedValueOnce(createMockResponse(2, 2, 10, { nextOffset: null }));
    const { result, rerender } = renderHook(
      ({ index }: { index: string }) => useSemanticSearch(mockApiService, 'matter', 'matter-1', index),
      { initialProps: { index: 'index-a' } }
    );

    await doSearch(result);
    rerender({ index: 'index-b' });
    await doLoadMore(result);

    expect(mockSearch.mock.calls[0][1]).toBe('index-a');
    expect(mockSearch.mock.calls[1][1]).toBe('index-a');
  });

  it('stops loading after three pages in a row that add nothing new, even though the server offers more', async () => {
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 10, 0, { nextOffset: 10 }));
    // Every further page repeats rows already shown.
    mockSearch.mockResolvedValue(createMockResponse(4, 4, 6, { nextOffset: 99 }));
    const { result } = renderHook(() => useSemanticSearch(mockApiService, 'matter', 'matter-1'));

    await doSearch(result);
    await doLoadMore(result);
    await doLoadMore(result);
    expect(result.current.hasMore).toBe(true);
    await doLoadMore(result);

    expect(mockSearch).toHaveBeenCalledTimes(4);
    expect(result.current.results).toHaveLength(10);
    expect(result.current.hasMore).toBe(false);
    await doLoadMore(result);
    expect(mockSearch).toHaveBeenCalledTimes(4);
  });

  it('a page with new rows resets the count of empty pages', async () => {
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 10, 0, { nextOffset: 10 }));
    mockSearch.mockResolvedValueOnce(createMockResponse(4, 4, 6, { nextOffset: 20 })); // empty (1)
    mockSearch.mockResolvedValueOnce(createMockResponse(4, 4, 6, { nextOffset: 30 })); // empty (2)
    mockSearch.mockResolvedValueOnce(createMockResponse(2, 2, 10, { nextOffset: 40 })); // new rows: reset
    mockSearch.mockResolvedValueOnce(createMockResponse(4, 4, 6, { nextOffset: 50 })); // empty (1)
    const { result } = renderHook(() => useSemanticSearch(mockApiService, 'matter', 'matter-1'));

    await doSearch(result);
    for (let i = 0; i < 4; i++) await doLoadMore(result);

    expect(result.current.results).toHaveLength(12);
    expect(result.current.hasMore).toBe(true);
  });

  it('stops loading when the server says it stopped early, even with a cursor still offered', async () => {
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 10, 0, { nextCursor: 'cursor-1' }));
    mockSearch.mockResolvedValueOnce(createMockResponse(0, 0, 10, { nextCursor: 'cursor-2', stoppedEarly: true }));
    const { result } = renderHook(() => useSemanticSearch(mockApiService, 'all', null));

    await doSearch(result);
    await doLoadMore(result);

    expect(result.current.results).toHaveLength(10);
    expect(result.current.state).toBe('success');
    expect(result.current.hasMore).toBe(false);

    await doLoadMore(result);
    expect(mockSearch).toHaveBeenCalledTimes(2);
  });

  it('a new search starts again from the first page', async () => {
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 10, 0, { nextOffset: 40 }));
    mockSearch.mockResolvedValueOnce(createMockResponse(10, 10, 0, { nextOffset: 10 }));
    mockSearch.mockResolvedValueOnce(createMockResponse(2, 2, 10, { nextOffset: null }));
    const { result } = renderHook(() => useSemanticSearch(mockApiService, 'matter', 'matter-1'));

    await doSearch(result);
    await doSearch(result);
    await doLoadMore(result);

    expect(sentOptions(1).offset).toBe(0);
    expect(sentOptions(2).offset).toBe(10);
  });
});
