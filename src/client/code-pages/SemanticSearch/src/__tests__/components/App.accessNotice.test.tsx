/**
 * App — the page says so when the server could not confirm which results the user may open (#3528).
 *
 * Before the fix the warnings were read into the types and rendered nowhere, so a search whose access check did not run
 * showed "No results found" (or nothing at all, for a 503). Here the REAL hooks and grid run against stubbed search
 * services, so the whole path (response -> hook -> App -> grid) is covered for documents and for records:
 *   - empty page + ACCESS_CHECK_UNAVAILABLE      -> the message and a Retry; never "No results found"
 *   - results + ACCESS_CHECK_UNAVAILABLE (with or without PARTIAL_RESULTS) -> a warning banner above the results\n *   - results + PARTIAL_RESULTS alone -> an info bar (no Retry, never 	ry again), results still shown
 *   - 503 with code ACCESS_CHECK_UNAVAILABLE      -> the message, not an error bar and not a permission message
 *   - no warning                                  -> unchanged ("No results found", no banner)
 */

import React from 'react';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { ApiError } from '@spaarke/auth';
import { DEFAULT_FILTERS } from '../../utils/initialFilters';

// The page's jest config does not resolve this shared-library subpath; the styles do not matter here.
jest.mock(
  '@spaarke/ui-components/components/DataGrid/cellStyles',
  () => ({ dataGridCellStyle: {}, dataGridHeaderCellStyle: {} }),
  { virtual: true }
);

const mockDocumentSearch = jest.fn();
const mockRecordSearch = jest.fn();
jest.mock('../../services/SemanticSearchApiService', () => ({ search: (...a: unknown[]) => mockDocumentSearch(...a) }));
jest.mock('../../services/RecordSearchApiService', () => ({ search: (...a: unknown[]) => mockRecordSearch(...a) }));
jest.mock('../../services/apiBase', () => ({ getBffBaseUrl: () => 'https://bff.example.test' }));
jest.mock('../../services/aiSearchIndexService', () => ({
  listActiveSearchIndexes: jest.fn(() => new Promise(() => {})),
}));
jest.mock('../../hooks/useFilterOptions', () => ({
  useFilterOptions: () => ({ documentTypes: [], fileTypes: [], matterTypes: [] }),
}));
jest.mock('../../hooks/useSavedSearches', () => ({
  useSavedSearches: () => ({ savedSearches: [], isLoading: false, saveSearch: jest.fn() }),
}));
jest.mock('../../hooks/useSearchViewDefinitions', () => ({
  useSearchViewDefinitions: (domain: string) => ({
    columns: [
      domain === 'documents'
        ? { name: 'name', displayName: 'Name', dataType: 'SingleLine.Text' }
        : { name: 'recordName', displayName: 'Name', dataType: 'SingleLine.Text' },
    ],
  }),
}));

// The filter pane stub is the only way to start a search: a Search button, as the real pane's.
jest.mock('../../components/SearchFilterPane', () => ({
  SearchFilterPane: (props: { onSearch: (q: string, f: typeof DEFAULT_FILTERS) => void }) => (
    <button onClick={() => props.onSearch('lease', DEFAULT_FILTERS)}>stub-search</button>
  ),
}));
const stub = () => null;
jest.mock('../../components/SearchCommandBar', () => ({ SearchCommandBar: stub }));
jest.mock('../../components/ViewToggleToolbar', () => ({ ViewToggleToolbar: stub }));
jest.mock('../../components/StatusBar', () => ({ StatusBar: stub }));
jest.mock('../../components/SearchResultsMap', () => ({ SearchResultsMap: stub }));
jest.mock('../../components/SearchResultsTreemap', () => ({ SearchResultsTreemap: stub }));
jest.mock('../../components/SearchResultsTimeline', () => ({ SearchResultsTimeline: stub }));
jest.mock('../../components/VisualizationSettings', () => ({ VisualizationSettings: stub }));
jest.mock('../../components/DocumentPreviewDialog', () => ({ DocumentPreviewDialog: stub }));
jest.mock('../../components/EntityRecordDialog', () => ({ openEntityRecord: jest.fn() }));

import { App } from '../../App';

const UNAVAILABLE_DOCS = "We couldn't confirm which documents you can open right now. Try again in a moment.";
const UNAVAILABLE_RECORDS = "We couldn't confirm which records you can open right now. Try again in a moment.";
const PARTIAL = "Some results may be missing because we couldn't confirm your access to them. Try again in a moment.";
const WITHHELD = 'Some results may not be shown. Search within a specific record for a complete list.';

beforeAll(() => {
  // jsdom has no IntersectionObserver; the grid only needs it to exist.
  (globalThis as unknown as { IntersectionObserver: unknown }).IntersectionObserver = class {
    observe(): void {}
    disconnect(): void {}
  };
});

function docResponse(names: string[], warningCodes: string[] = []) {
  return {
    results: names.map((name, i) => ({ documentId: `doc-${i}`, name, combinedScore: 0.9 })),
    metadata: {
      totalResults: names.length,
      returnedResults: names.length,
      searchDurationMs: 10,
      embeddingDurationMs: 1,
      ...(warningCodes.length ? { warnings: warningCodes.map(code => ({ code, message: code })) } : {}),
    },
  };
}

function recordResponse(names: string[], warningCodes?: string[]) {
  return {
    results: names.map((recordName, i) => ({
      recordId: `rec-${i}`,
      recordType: 'sprk_matter',
      recordName,
      confidenceScore: 0.9,
    })),
    metadata: {
      totalCount: names.length,
      searchTime: 10,
      hybridMode: 'rrf',
      ...(warningCodes ? { warnings: warningCodes.map(code => ({ code, message: code })) } : {}),
    },
  };
}

const accessCheckUnavailable503 = () =>
  new ApiError('Service Unavailable', 503, {
    title: 'Service Unavailable',
    status: 503,
    code: 'ACCESS_CHECK_UNAVAILABLE',
    detail: 'Dataverse request timed out.',
  });

async function runSearch(domain: 'documents' | 'matters' = 'documents') {
  render(
    <FluentProvider theme={webLightTheme}>
      <App
        initialQuery=""
        initialDomain={domain}
        initialScope="all"
        initialEntityId=""
        initialSavedSearchId=""
        isDark={false}
      />
    </FluentProvider>
  );
  fireEvent.click(screen.getByText('stub-search'));
}

describe('App — access could not be confirmed (#3528), documents', () => {
  beforeEach(() => {
    mockDocumentSearch.mockReset();
    mockRecordSearch.mockReset();
  });

  it('empty page + ACCESS_CHECK_UNAVAILABLE: says so with a Retry, never "No results found"', async () => {
    mockDocumentSearch.mockResolvedValue(docResponse([], ['ACCESS_CHECK_UNAVAILABLE']));
    await runSearch();

    expect(await screen.findByText(UNAVAILABLE_DOCS)).toBeInTheDocument();
    expect(screen.getByTestId('access-notice-retry')).toBeInTheDocument();
    expect(screen.queryByText(/No results/)).not.toBeInTheDocument();
    expect(screen.queryByText(/timed out|timeout/i)).not.toBeInTheDocument();
  });

  it('Retry runs the same search again', async () => {
    mockDocumentSearch.mockResolvedValueOnce(docResponse([], ['ACCESS_CHECK_UNAVAILABLE']));
    mockDocumentSearch.mockResolvedValueOnce(docResponse(['Lease.docx']));
    await runSearch();

    fireEvent.click(await screen.findByTestId('access-notice-retry'));

    expect(await screen.findByText('Lease.docx')).toBeInTheDocument();
    expect(mockDocumentSearch).toHaveBeenCalledTimes(2);
    expect(mockDocumentSearch.mock.calls[1][0]).toEqual(mockDocumentSearch.mock.calls[0][0]);
    expect(screen.queryByText(UNAVAILABLE_DOCS)).not.toBeInTheDocument();
  });

  it('results + ACCESS_CHECK_UNAVAILABLE: a banner above the results, results still shown', async () => {
    mockDocumentSearch.mockResolvedValue(docResponse(['Lease.docx'], ['ACCESS_CHECK_UNAVAILABLE']));
    await runSearch();

    expect(await screen.findByText(PARTIAL)).toBeInTheDocument();
    expect(screen.getByText('Lease.docx')).toBeInTheDocument();
    expect(screen.queryByText(UNAVAILABLE_DOCS)).not.toBeInTheDocument();
  });

  it('results + PARTIAL_RESULTS alone: an info bar, no Retry, never "try again", results still shown', async () => {
    mockDocumentSearch.mockResolvedValue(docResponse(['Lease.docx'], ['PARTIAL_RESULTS']));
    await runSearch();

    expect(await screen.findByText(WITHHELD)).toBeInTheDocument();
    expect(screen.getByTestId('access-notice-withheld')).toBeInTheDocument();
    expect(screen.getByText('Lease.docx')).toBeInTheDocument();
    expect(screen.queryByText(PARTIAL)).not.toBeInTheDocument();
    expect(screen.queryByTestId('access-notice-retry')).not.toBeInTheDocument();
    expect(screen.queryByText(/try again|timed out|timeout/i)).not.toBeInTheDocument();
  });

  it('results + ACCESS_CHECK_UNAVAILABLE and PARTIAL_RESULTS together: the warning copy, not the info copy', async () => {
    mockDocumentSearch.mockResolvedValue(docResponse(['Lease.docx'], ['PARTIAL_RESULTS', 'ACCESS_CHECK_UNAVAILABLE']));
    await runSearch();

    expect(await screen.findByText(PARTIAL)).toBeInTheDocument();
    expect(screen.getByTestId('access-notice-partial')).toBeInTheDocument();
    expect(screen.queryByText(WITHHELD)).not.toBeInTheDocument();
  });

  it('a 403 still shows its own permission message, not the access notice', async () => {
    mockDocumentSearch.mockRejectedValue(
      new ApiError('Forbidden', 403, { title: 'Forbidden', status: 403, detail: 'Not allowed.' })
    );
    await runSearch();

    expect(await screen.findByText(/do not have permission/i)).toBeInTheDocument();
    expect(screen.queryByText(UNAVAILABLE_DOCS)).not.toBeInTheDocument();
    expect(screen.queryByText(PARTIAL)).not.toBeInTheDocument();
    expect(screen.queryByText(WITHHELD)).not.toBeInTheDocument();
  });

  it('the notice is gone after a new search that returns clean results', async () => {
    mockDocumentSearch.mockResolvedValueOnce(docResponse(['Lease.docx'], ['ACCESS_CHECK_UNAVAILABLE']));
    mockDocumentSearch.mockResolvedValueOnce(docResponse(['Lease.docx']));
    await runSearch();
    expect(await screen.findByText(PARTIAL)).toBeInTheDocument();

    fireEvent.click(screen.getByText('stub-search'));

    await waitFor(() => expect(mockDocumentSearch).toHaveBeenCalledTimes(2));
    await waitFor(() => expect(screen.queryByText(PARTIAL)).not.toBeInTheDocument());
    expect(screen.getByText('Lease.docx')).toBeInTheDocument();
  });

  it('503 ACCESS_CHECK_UNAVAILABLE: the message, not an error bar and not a permission message', async () => {
    mockDocumentSearch.mockRejectedValue(accessCheckUnavailable503());
    await runSearch();

    expect(await screen.findByText(UNAVAILABLE_DOCS)).toBeInTheDocument();
    expect(screen.queryByText(/Dataverse request timed out/)).not.toBeInTheDocument();
    expect(screen.queryByText(/do not have permission/i)).not.toBeInTheDocument();
    expect(screen.queryByText(/No results/)).not.toBeInTheDocument();
  });

  it('a 503 without that code is still the generic error', async () => {
    mockDocumentSearch.mockRejectedValue(
      new ApiError('Service Unavailable', 503, { title: 'Service Unavailable', status: 503, detail: 'Try later.' })
    );
    await runSearch();

    expect(await screen.findByText('Try later.')).toBeInTheDocument();
    expect(screen.queryByText(UNAVAILABLE_DOCS)).not.toBeInTheDocument();
  });

  it('no warning: unchanged. An empty page says "No results found" and shows no banner', async () => {
    mockDocumentSearch.mockResolvedValue(docResponse([]));
    await runSearch();

    expect(await screen.findByText('No results found')).toBeInTheDocument();
    expect(screen.queryByText(UNAVAILABLE_DOCS)).not.toBeInTheDocument();
    expect(screen.queryByText(PARTIAL)).not.toBeInTheDocument();
  });

  it('no warning: results are shown with no banner', async () => {
    mockDocumentSearch.mockResolvedValue(docResponse(['Lease.docx']));
    await runSearch();

    expect(await screen.findByText('Lease.docx')).toBeInTheDocument();
    expect(screen.queryByText(PARTIAL)).not.toBeInTheDocument();
  });

  it('PARTIAL_RESULTS with nothing shown is unchanged ("No results found")', async () => {
    mockDocumentSearch.mockResolvedValue(docResponse([], ['PARTIAL_RESULTS']));
    await runSearch();

    expect(await screen.findByText('No results found')).toBeInTheDocument();
    expect(screen.queryByText(PARTIAL)).not.toBeInTheDocument();
    expect(screen.queryByText(WITHHELD)).not.toBeInTheDocument();
  });
});

describe('App — access could not be confirmed (#3528), records', () => {
  beforeEach(() => {
    mockDocumentSearch.mockReset();
    mockRecordSearch.mockReset();
  });

  it('empty page + ACCESS_CHECK_UNAVAILABLE: says so with a Retry, never "No results found"', async () => {
    mockRecordSearch.mockResolvedValue(recordResponse([], ['ACCESS_CHECK_UNAVAILABLE']));
    await runSearch('matters');

    expect(await screen.findByText(UNAVAILABLE_RECORDS)).toBeInTheDocument();
    expect(screen.getByTestId('access-notice-retry')).toBeInTheDocument();
    expect(screen.queryByText(/No results/)).not.toBeInTheDocument();
  });

  it('results + PARTIAL_RESULTS alone: an info bar, no Retry, never "try again"', async () => {
    mockRecordSearch.mockResolvedValue(recordResponse(['Acme v. Beta'], ['PARTIAL_RESULTS']));
    await runSearch('matters');

    expect(await screen.findByText(WITHHELD)).toBeInTheDocument();
    expect(screen.getByText('Acme v. Beta')).toBeInTheDocument();
    expect(screen.queryByText(PARTIAL)).not.toBeInTheDocument();
    expect(screen.queryByTestId('access-notice-retry')).not.toBeInTheDocument();
    expect(screen.queryByText(/try again|timed out|timeout/i)).not.toBeInTheDocument();
  });

  it('results + ACCESS_CHECK_UNAVAILABLE: the warning copy', async () => {
    mockRecordSearch.mockResolvedValue(recordResponse(['Acme v. Beta'], ['ACCESS_CHECK_UNAVAILABLE']));
    await runSearch('matters');

    expect(await screen.findByText(PARTIAL)).toBeInTheDocument();
    expect(screen.queryByText(WITHHELD)).not.toBeInTheDocument();
  });

  it('a 403 still shows its own permission message, not the access notice', async () => {
    mockRecordSearch.mockRejectedValue(
      new ApiError('Forbidden', 403, { title: 'Forbidden', status: 403, detail: 'Not allowed.' })
    );
    await runSearch('matters');

    expect(await screen.findByText(/do not have permission/i)).toBeInTheDocument();
    expect(screen.queryByText(UNAVAILABLE_RECORDS)).not.toBeInTheDocument();
  });

  it('503 ACCESS_CHECK_UNAVAILABLE: the message, not an error bar', async () => {
    mockRecordSearch.mockRejectedValue(accessCheckUnavailable503());
    await runSearch('matters');

    expect(await screen.findByText(UNAVAILABLE_RECORDS)).toBeInTheDocument();
    expect(screen.queryByText(/Dataverse request timed out/)).not.toBeInTheDocument();
  });

  it('no warnings field at all (the server does not send one yet): unchanged', async () => {
    mockRecordSearch.mockResolvedValue(recordResponse([]));
    await runSearch('matters');

    await waitFor(() => expect(screen.getByText('No results found')).toBeInTheDocument());
    expect(screen.queryByText(UNAVAILABLE_RECORDS)).not.toBeInTheDocument();
  });
});
