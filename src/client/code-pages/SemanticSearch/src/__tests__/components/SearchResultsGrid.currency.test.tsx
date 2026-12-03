/**
 * #3046: a Currency cell in the search results grid never guesses US dollars. A search result carries no ISO currency
 * code (the record has `id`, `entityName` and its column values only), so the cell is the plain two-decimal number with
 * no currency symbol, the same rule the shared DataGrid follows when a row has no code.
 */

import React from 'react';
import { render, screen } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { SearchResultsGrid, type SearchResultsGridProps } from '../../components/SearchResultsGrid';
import { getColumnsForDomain } from '../../config/domainColumns';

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

const PROPS: SearchResultsGridProps = {
  records: [
    { id: 'r-1', entityName: 'sprk_invoice', name: 'INV-1', amount: 1234.5 },
    { id: 'r-2', entityName: 'sprk_invoice', name: 'INV-2', amount: '99.5' },
  ],
  totalCount: 2,
  isLoading: false,
  isLoadingMore: false,
  hasMore: false,
  activeDomain: 'invoices',
  columns: [
    { name: 'name', displayName: 'Name', dataType: 'SingleLine.Text' },
    { name: 'amount', displayName: 'Amount', dataType: 'Currency' },
  ],
  onLoadMore: jest.fn(),
  onSelectionChange: jest.fn(),
  onSort: jest.fn(),
};

describe('SearchResultsGrid Currency cells (#3046)', () => {
  it('shows the plain two-decimal number with no currency symbol, never dollars', () => {
    const { container } = render(
      <FluentProvider theme={webLightTheme}>
        <SearchResultsGrid {...PROPS} />
      </FluentProvider>
    );

    expect(screen.getByText('1,234.50')).toBeTruthy();
    expect(screen.getByText('99.50')).toBeTruthy(); // a numeric string reads as an amount too
    expect(container.textContent).not.toMatch(/\$|USD/);
  });

  it('a value that is not a number is shown as it is (control: nothing invented)', () => {
    render(
      <FluentProvider theme={webLightTheme}>
        <SearchResultsGrid
          {...PROPS}
          records={[{ id: 'r-3', entityName: 'sprk_invoice', name: 'INV-3', amount: 'n/a' }]}
        />
      </FluentProvider>
    );
    expect(screen.getByText('n/a')).toBeTruthy();
  });
});

describe('domainColumns fallback Currency column (#3046)', () => {
  it('renders the plain two-decimal number with no currency symbol', () => {
    const amount = getColumnsForDomain('invoices').find(c => c.key === 'amount');
    expect(amount?.render).toBeDefined();
    const shown = amount!.render!(1234.5, {} as never);
    expect(shown).toBe('1,234.50');
    expect(String(shown)).not.toMatch(/\$|USD/);
  });
});
