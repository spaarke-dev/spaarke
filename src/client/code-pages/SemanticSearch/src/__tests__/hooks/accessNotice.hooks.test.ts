/**
 * Access notices in the search hooks (#3528): later pages, new searches, retries and other failures.
 *
 * Both hooks run for real against a stubbed search service:
 *   - a later-page 503 ACCESS_CHECK_UNAVAILABLE keeps the loaded rows, stops paging and sets the partial notice
 *     (no error message)
 *   - the notice clears when a new search starts, and after a successful retry
 *   - a 403 still shows its own permission message and sets no notice
 *   - PARTIAL_RESULTS alone is the `withheld` notice; ACCESS_CHECK_UNAVAILABLE is `partial`, and a later page can
 *     raise `withheld` to `partial` but never lower it
 */

import { renderHook, act, waitFor } from '@testing-library/react';
import { ApiError } from '@spaarke/auth';
import type { DocumentSearchResponse, DocumentSearchResult, RecordSearchResponse, SearchFilters } from '../../types';
import { accessNoticeOf, mergeAccessNotice } from '../../utils/accessNotice';

const mockDocumentSearch = jest.fn();
const mockRecordSearch = jest.fn();
jest.mock('../../services/SemanticSearchApiService', () => ({ search: (...a: unknown[]) => mockDocumentSearch(...a) }));
jest.mock('../../services/RecordSearchApiService', () => ({ search: (...a: unknown[]) => mockRecordSearch(...a) }));

import { useSemanticSearch } from '../../hooks/useSemanticSearch';
import { useRecordSearch } from '../../hooks/useRecordSearch';

const filters: SearchFilters = {
  documentTypes: [],
  fileTypes: [],
  matterTypes: [],
  dateRange: { from: null, to: null },
  threshold: 0.5,
  searchMode: 'rrf',
};

const warnings = (codes: string[]) => (codes.length ? { warnings: codes.map(code => ({ code, message: code })) } : {});

function docPage(
  count: number,
  nextOffset: number | null,
  codes: string[] = [],
  prefix = 'doc'
): DocumentSearchResponse {
  const results: DocumentSearchResult[] = Array.from({ length: count }, (_, i) => ({
    documentId: `${prefix}-${i}`,
    name: `Document ${prefix}-${i}`,
    combinedScore: 0.9,
  }));
  return {
    results,
    metadata: {
      totalResults: count,
      returnedResults: count,
      searchDurationMs: 1,
      embeddingDurationMs: 1,
      nextOffset,
      ...warnings(codes),
    },
  } as DocumentSearchResponse;
}

function recordPage(count: number, totalCount: number, codes: string[] = [], prefix = 'rec'): RecordSearchResponse {
  return {
    results: Array.from({ length: count }, (_, i) => ({
      recordId: `${prefix}-${i}`,
      recordType: 'sprk_matter',
      recordName: `Record ${prefix}-${i}`,
      confidenceScore: 0.9,
    })),
    metadata: { totalCount, searchTime: 1, hybridMode: 'rrf', ...warnings(codes) },
  } as RecordSearchResponse;
}

const accessCheckUnavailable503 = () =>
  new ApiError('Service Unavailable', 503, {
    title: 'Service Unavailable',
    status: 503,
    code: 'ACCESS_CHECK_UNAVAILABLE',
    detail: 'Dataverse request timed out.',
  });

const forbidden403 = () => new ApiError('Forbidden', 403, { title: 'Forbidden', status: 403, detail: 'Not allowed.' });

const PERMISSION = 'You do not have permission to perform this search. Please sign in again.';

describe('accessNoticeOf / mergeAccessNotice', () => {
  it('ACCESS_CHECK_UNAVAILABLE with or without PARTIAL_RESULTS and rows shown is `partial` (warning)', () => {
    expect(accessNoticeOf(['ACCESS_CHECK_UNAVAILABLE'], 3)).toBe('partial');
    expect(accessNoticeOf(['PARTIAL_RESULTS', 'ACCESS_CHECK_UNAVAILABLE'], 3)).toBe('partial');
  });

  it('PARTIAL_RESULTS alone with rows shown is `withheld` (info), not `partial`', () => {
    expect(accessNoticeOf(['PARTIAL_RESULTS'], 3)).toBe('withheld');
  });

  it('empty page: ACCESS_CHECK_UNAVAILABLE is `unavailable`; PARTIAL_RESULTS alone and no warning are null', () => {
    expect(accessNoticeOf(['ACCESS_CHECK_UNAVAILABLE'], 0)).toBe('unavailable');
    expect(accessNoticeOf(['PARTIAL_RESULTS'], 0)).toBeNull();
    expect(accessNoticeOf([], 0)).toBeNull();
  });

  it('a notice is raised by a stronger one and never lowered', () => {
    expect(mergeAccessNotice('withheld', 'partial')).toBe('partial');
    expect(mergeAccessNotice('partial', 'withheld')).toBe('partial');
    expect(mergeAccessNotice('withheld', null)).toBe('withheld');
    expect(mergeAccessNotice(null, 'withheld')).toBe('withheld');
    expect(mergeAccessNotice(null, null)).toBeNull();
  });
});

describe('useSemanticSearch (documents) — access notices (#3528)', () => {
  beforeEach(() => {
    mockDocumentSearch.mockReset();
  });

  async function firstSearch(response: DocumentSearchResponse) {
    mockDocumentSearch.mockResolvedValueOnce(response);
    const hook = renderHook(() => useSemanticSearch());
    await act(async () => {
      hook.result.current.search('lease', filters);
    });
    await waitFor(() => expect(hook.result.current.searchState).toBe('success'));
    return hook;
  }

  it('a later-page 503 ACCESS_CHECK_UNAVAILABLE keeps the rows, stops paging and shows the partial notice', async () => {
    const { result } = await firstSearch(docPage(20, 20));
    expect(result.current.hasMore).toBe(true);
    expect(result.current.accessNotice).toBeNull();

    mockDocumentSearch.mockRejectedValueOnce(accessCheckUnavailable503());
    await act(async () => {
      result.current.loadMore();
    });
    await waitFor(() => expect(result.current.searchState).toBe('success'));

    expect(result.current.results).toHaveLength(20);
    expect(result.current.accessNotice).toBe('partial');
    expect(result.current.hasMore).toBe(false);
    expect(result.current.errorMessage).toBeNull();
  });

  it('PARTIAL_RESULTS alone is `withheld`; ACCESS_CHECK_UNAVAILABLE is `partial`', async () => {
    const withheld = await firstSearch(docPage(3, null, ['PARTIAL_RESULTS']));
    expect(withheld.result.current.accessNotice).toBe('withheld');
    withheld.unmount();

    mockDocumentSearch.mockReset();
    const partial = await firstSearch(docPage(3, null, ['PARTIAL_RESULTS', 'ACCESS_CHECK_UNAVAILABLE']));
    expect(partial.result.current.accessNotice).toBe('partial');
  });

  it('a later page raises `withheld` to `partial` and a clean later page leaves it', async () => {
    const { result } = await firstSearch(docPage(20, 20, ['PARTIAL_RESULTS']));
    expect(result.current.accessNotice).toBe('withheld');

    mockDocumentSearch.mockResolvedValueOnce(docPage(20, 40, [], 'p2'));
    await act(async () => {
      result.current.loadMore();
    });
    await waitFor(() => expect(result.current.results).toHaveLength(40));
    expect(result.current.accessNotice).toBe('withheld');

    mockDocumentSearch.mockResolvedValueOnce(docPage(5, null, ['ACCESS_CHECK_UNAVAILABLE'], 'p3'));
    await act(async () => {
      result.current.loadMore();
    });
    await waitFor(() => expect(result.current.results).toHaveLength(45));
    expect(result.current.accessNotice).toBe('partial');
  });

  it('the notice clears when a new search starts', async () => {
    const { result } = await firstSearch(docPage(3, null, ['ACCESS_CHECK_UNAVAILABLE']));
    expect(result.current.accessNotice).toBe('partial');

    mockDocumentSearch.mockReturnValueOnce(new Promise(() => {}));
    act(() => {
      result.current.search('lease again', filters);
    });
    expect(result.current.searchState).toBe('loading');
    expect(result.current.accessNotice).toBeNull();
  });

  it('the notice disappears after a successful retry', async () => {
    mockDocumentSearch.mockRejectedValueOnce(accessCheckUnavailable503());
    const { result } = renderHook(() => useSemanticSearch());
    await act(async () => {
      result.current.search('lease', filters);
    });
    await waitFor(() => expect(result.current.accessNotice).toBe('unavailable'));
    expect(result.current.errorMessage).toBeNull();

    mockDocumentSearch.mockResolvedValueOnce(docPage(3, null));
    await act(async () => {
      result.current.search('lease', filters);
    });
    await waitFor(() => expect(result.current.results).toHaveLength(3));
    expect(result.current.accessNotice).toBeNull();
  });

  it('a 403 still shows its own permission message and sets no notice', async () => {
    mockDocumentSearch.mockRejectedValueOnce(forbidden403());
    const { result } = renderHook(() => useSemanticSearch());
    await act(async () => {
      result.current.search('lease', filters);
    });
    await waitFor(() => expect(result.current.searchState).toBe('error'));

    expect(result.current.errorMessage).toBe(PERMISSION);
    expect(result.current.accessNotice).toBeNull();
  });

  it('a later-page 403 is still an error, not the partial notice', async () => {
    const { result } = await firstSearch(docPage(20, 20));

    mockDocumentSearch.mockRejectedValueOnce(forbidden403());
    await act(async () => {
      result.current.loadMore();
    });
    await waitFor(() => expect(result.current.searchState).toBe('error'));

    expect(result.current.errorMessage).toBe(PERMISSION);
    expect(result.current.accessNotice).toBeNull();
  });
});

describe('useRecordSearch (records) — access notices (#3528)', () => {
  beforeEach(() => {
    mockRecordSearch.mockReset();
  });

  async function firstSearch(response: RecordSearchResponse) {
    mockRecordSearch.mockResolvedValueOnce(response);
    const hook = renderHook(() => useRecordSearch());
    await act(async () => {
      hook.result.current.search('acme', ['sprk_matter'], filters);
    });
    await waitFor(() => expect(hook.result.current.searchState).toBe('success'));
    return hook;
  }

  it('a later-page 503 ACCESS_CHECK_UNAVAILABLE keeps the rows, stops paging and shows the partial notice', async () => {
    const { result } = await firstSearch(recordPage(20, 50));
    expect(result.current.hasMore).toBe(true);
    expect(result.current.accessNotice).toBeNull();

    mockRecordSearch.mockRejectedValueOnce(accessCheckUnavailable503());
    await act(async () => {
      result.current.loadMore();
    });
    await waitFor(() => expect(result.current.searchState).toBe('success'));

    expect(result.current.results).toHaveLength(20);
    expect(result.current.totalCount).toBe(20);
    expect(result.current.accessNotice).toBe('partial');
    expect(result.current.hasMore).toBe(false);
    expect(result.current.errorMessage).toBeNull();
  });

  it('PARTIAL_RESULTS alone is `withheld`; ACCESS_CHECK_UNAVAILABLE is `partial`', async () => {
    const withheld = await firstSearch(recordPage(3, 3, ['PARTIAL_RESULTS']));
    expect(withheld.result.current.accessNotice).toBe('withheld');
    withheld.unmount();

    mockRecordSearch.mockReset();
    const partial = await firstSearch(recordPage(3, 3, ['PARTIAL_RESULTS', 'ACCESS_CHECK_UNAVAILABLE']));
    expect(partial.result.current.accessNotice).toBe('partial');
  });

  it('a later page raises `withheld` to `partial` and a clean later page leaves it', async () => {
    const { result } = await firstSearch(recordPage(20, 60, ['PARTIAL_RESULTS']));
    expect(result.current.accessNotice).toBe('withheld');

    mockRecordSearch.mockResolvedValueOnce(recordPage(20, 60, [], 'p2'));
    await act(async () => {
      result.current.loadMore();
    });
    await waitFor(() => expect(result.current.results).toHaveLength(40));
    expect(result.current.accessNotice).toBe('withheld');

    mockRecordSearch.mockResolvedValueOnce(recordPage(20, 60, ['ACCESS_CHECK_UNAVAILABLE'], 'p3'));
    await act(async () => {
      result.current.loadMore();
    });
    await waitFor(() => expect(result.current.results).toHaveLength(60));
    expect(result.current.accessNotice).toBe('partial');
  });

  it('the notice clears when a new search starts', async () => {
    const { result } = await firstSearch(recordPage(3, 3, ['ACCESS_CHECK_UNAVAILABLE']));
    expect(result.current.accessNotice).toBe('partial');

    mockRecordSearch.mockReturnValueOnce(new Promise(() => {}));
    act(() => {
      result.current.search('acme again', ['sprk_matter'], filters);
    });
    expect(result.current.searchState).toBe('loading');
    expect(result.current.accessNotice).toBeNull();
  });

  it('the notice disappears after a successful retry', async () => {
    mockRecordSearch.mockRejectedValueOnce(accessCheckUnavailable503());
    const { result } = renderHook(() => useRecordSearch());
    await act(async () => {
      result.current.search('acme', ['sprk_matter'], filters);
    });
    await waitFor(() => expect(result.current.accessNotice).toBe('unavailable'));
    expect(result.current.errorMessage).toBeNull();

    mockRecordSearch.mockResolvedValueOnce(recordPage(3, 3));
    await act(async () => {
      result.current.search('acme', ['sprk_matter'], filters);
    });
    await waitFor(() => expect(result.current.results).toHaveLength(3));
    expect(result.current.accessNotice).toBeNull();
  });

  it('a 403 still shows its own permission message and sets no notice', async () => {
    mockRecordSearch.mockRejectedValueOnce(forbidden403());
    const { result } = renderHook(() => useRecordSearch());
    await act(async () => {
      result.current.search('acme', ['sprk_matter'], filters);
    });
    await waitFor(() => expect(result.current.searchState).toBe('error'));

    expect(result.current.errorMessage).toBe(PERMISSION);
    expect(result.current.accessNotice).toBeNull();
  });

  it('a later-page 403 is still an error, not the partial notice', async () => {
    const { result } = await firstSearch(recordPage(20, 50));

    mockRecordSearch.mockRejectedValueOnce(forbidden403());
    await act(async () => {
      result.current.loadMore();
    });
    await waitFor(() => expect(result.current.searchState).toBe('error'));

    expect(result.current.errorMessage).toBe(PERMISSION);
    expect(result.current.accessNotice).toBeNull();
  });
});
