/**
 * #3422: when loading stops after several pages in a row brought nothing the user can open, while the search may have
 * more, the grid says the list is incomplete instead of "No results found".
 */

import React from 'react';
import { render, screen } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { SearchResultsGrid, type SearchResultsGridProps } from '../../components/SearchResultsGrid';

// The page's jest config does not resolve this shared-library subpath; the styles do not matter here.
jest.mock(
  '@spaarke/ui-components/components/DataGrid/cellStyles',
  () => ({
    dataGridCellStyle: {},
    dataGridHeaderCellStyle: {},
  }),
  { virtual: true }
);

beforeAll(() => {
  // jsdom has no IntersectionObserver; the grid only needs it to exist.
  (globalThis as unknown as { IntersectionObserver: unknown }).IntersectionObserver = class {
    observe(): void {}
    disconnect(): void {}
  };
});

const DEFAULT_PROPS: SearchResultsGridProps = {
  records: [],
  totalCount: 0,
  isLoading: false,
  isLoadingMore: false,
  hasMore: false,
  activeDomain: 'documents',
  columns: [{ name: 'name', displayName: 'Name', dataType: 'SingleLine.Text' }],
  onLoadMore: jest.fn(),
  onSelectionChange: jest.fn(),
  onSort: jest.fn(),
};

function renderGrid(props: Partial<SearchResultsGridProps> = {}) {
  return render(
    <FluentProvider theme={webLightTheme}>
      <SearchResultsGrid {...DEFAULT_PROPS} {...props} />
    </FluentProvider>
  );
}

describe('SearchResultsGrid when loading stopped early', () => {
  it('says "No results found" when the search has nothing', () => {
    renderGrid();
    expect(screen.getByText('No results found')).toBeTruthy();
    expect(screen.queryByText('No results you can open yet')).toBeNull();
  });

  it('does not say "No results found" when loading stopped while more may exist', () => {
    renderGrid({ searchStoppedEarly: true });
    expect(screen.getByText('No results you can open yet')).toBeTruthy();
    expect(screen.queryByText('No results found')).toBeNull();
  });

  it('says more results may exist at the end of a list that stopped early', () => {
    renderGrid({
      records: [{ id: 'a', entityName: 'sprk_document', name: 'Lease.docx' }],
      totalCount: 1,
      searchStoppedEarly: true,
    });
    expect(screen.getByText('More results may exist. Refine your search query or filters to see them.')).toBeTruthy();
  });

  it('shows no such note on a complete list', () => {
    renderGrid({ records: [{ id: 'a', entityName: 'sprk_document', name: 'Lease.docx' }], totalCount: 1 });
    expect(screen.queryByText(/More results may exist/)).toBeNull();
  });
});
