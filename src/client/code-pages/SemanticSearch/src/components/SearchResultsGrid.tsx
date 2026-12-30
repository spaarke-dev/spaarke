/**
 * SearchResultsGrid — Grid view for search results using Fluent UI v9 DataGrid
 *
 * Accepts standardized IDatasetColumn[] and IDatasetRecord[] types for display,
 * using dataType-based cell rendering (matching ColumnRendererService patterns
 * from @spaarke/ui-components shared library).
 *
 * Features:
 *   - dataType-driven cell rendering (Percentage, DateOnly, Currency, etc.)
 *   - Sortable columns (asc/desc)
 *   - Multi-row selection with checkboxes
 *   - Infinite scroll via IntersectionObserver
 *   - Loading overlay for initial load and load-more
 *   - 44px row height (standard Spaarke grid row)
 *
 * @see hooks/useSearchViewDefinitions.ts — column definitions (Dataverse or fallback)
 * @see adapters/searchResultAdapter.ts — IDatasetRecord mapping
 * @see ColumnRendererService.tsx (shared library) — reference renderer patterns
 */

import React, { useMemo, useCallback, useRef, useEffect, useState } from 'react';
import {
  DataGrid,
  DataGridHeader,
  DataGridRow,
  DataGridHeaderCell,
  DataGridBody,
  DataGridCell,
  createTableColumn,
  Spinner,
  Text,
  makeStyles,
  tokens,
  type TableColumnDefinition,
  type DataGridProps,
  type TableRowId,
  type TableColumnSizingOptions,
} from '@fluentui/react-components';
import { dataGridCellStyle, dataGridHeaderCellStyle } from '@spaarke/ui-components/components/DataGrid/cellStyles';
import type { IDatasetColumn } from '../hooks/useSearchViewDefinitions';
import type { IDatasetRecord } from '../adapters/searchResultAdapter';
import type { SearchDomain } from '../types';

// =============================================
// Props
// =============================================

export interface SearchResultsGridProps {
  /** Mapped records to display (IDatasetRecord shape). */
  records: IDatasetRecord[];
  /** Total number of matching results (for status display). */
  totalCount: number;
  /** Whether initial search is in progress. */
  isLoading: boolean;
  /** Whether additional page is loading. */
  isLoadingMore: boolean;
  /** Whether more results are available. */
  hasMore: boolean;
  /**
   * True when loading stopped after several pages in a row brought nothing the user can open, while the search may
   * have more (#3422). The grid says the list is incomplete instead of presenting it as all there is.
   */
  searchStoppedEarly?: boolean;
  /** Active search domain tab (used for empty-state messaging). */
  activeDomain: SearchDomain;
  /** Column definitions from useSearchViewDefinitions (IDatasetColumn shape). */
  columns: IDatasetColumn[];
  /** Callback to load next page of results. */
  onLoadMore: () => void;
  /** Callback when row selection changes. */
  onSelectionChange: (selectedIds: string[]) => void;
  /** Callback when a column sort is requested. */
  onSort: (columnKey: string, direction: 'asc' | 'desc') => void;

  /**
   * Set of column names currently HIDDEN by the user. When supplied, the grid
   * filters its rendered columns through it. Lifted out of the grid so the
   * unified SearchCommandBar can host the column picker UI alongside the other
   * toolbar items (task 035 hardening follow-up — UI alignment with the
   * Spaarke dataset grid command-bar pattern). Optional for backward compat;
   * when undefined the grid renders all columns (no internal picker).
   */
  hiddenColumns?: Set<string>;
}

// =============================================
// DataType-based cell rendering
// =============================================

/** Render a cell value based on the column's dataType. Matches ColumnRendererService patterns. */
function renderByDataType(value: unknown, dataType: string): string {
  if (value == null || value === '') return '';

  switch (dataType) {
    case 'Percentage': {
      const num = typeof value === 'number' ? value : Number(value);
      if (isNaN(num)) return String(value);
      return `${Math.round(num * 100)}%`;
    }
    case 'DateAndTime.DateOnly': {
      if (typeof value !== 'string' && typeof value !== 'number') return String(value);
      try {
        return new Date(value as string | number).toLocaleDateString(undefined, {
          year: 'numeric',
          month: 'short',
          day: 'numeric',
        });
      } catch {
        return String(value);
      }
    }
    case 'Currency': {
      const num = typeof value === 'number' ? value : Number(value);
      if (isNaN(num)) return String(value);
      // A search result carries no ISO currency code, so the amount is the plain number (locale grouping, two decimals)
      // with no symbol: never a guessed currency (#3046; the shared DataGrid's rule for a row with no code).
      return new Intl.NumberFormat(undefined, {
        minimumFractionDigits: 2,
        maximumFractionDigits: 2,
      }).format(num);
    }
    case 'StringArray': {
      if (Array.isArray(value)) return value.join(', ');
      return typeof value === 'string' ? value : String(value);
    }
    case 'FileType': {
      return typeof value === 'string' ? value.toUpperCase() : String(value);
    }
    case 'EntityLink': {
      if (typeof value === 'object' && value !== null && 'name' in value) {
        return String((value as { name: string }).name);
      }
      return String(value);
    }
    default: {
      // SingleLine.Text and all other types
      if (typeof value === 'number') return value.toLocaleString();
      if (Array.isArray(value)) return value.join(', ');
      return String(value);
    }
  }
}

// =============================================
// Styles
// =============================================

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    width: '100%',
    height: '100%',
    position: 'relative',
    overflow: 'hidden',
  },
  gridContainer: {
    flex: 1,
    overflow: 'auto',
    position: 'relative',
  },
  loadingOverlay: {
    position: 'absolute',
    top: 0,
    left: 0,
    right: 0,
    bottom: 0,
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    backgroundColor: tokens.colorNeutralBackground1,
    opacity: 0.85,
    zIndex: 10,
  },
  loadMoreContainer: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    padding: tokens.spacingVerticalM,
  },
  emptyState: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    justifyContent: 'center',
    height: '100%',
    gap: tokens.spacingVerticalS,
    color: tokens.colorNeutralForeground3,
    padding: tokens.spacingVerticalXXL,
  },
  sentinel: {
    height: '1px',
    width: '100%',
  },
  // Cell + header styles come from the @spaarke/ui-components DataGrid framework itself, so this
  // grid renders like InvoicesPage / EventsPage / KPI grids and cannot drift from them (#2866;
  // the hand-copied header had kept an older Background2 / Foreground1 header).
  cell: dataGridCellStyle,
  headerCell: dataGridHeaderCellStyle,
});

// Stable identity for "no hidden columns" — keeps useMemo deps stable when
// host doesn't supply the hiddenColumns prop.
const EMPTY_HIDDEN_SET: Set<string> = new Set();

// =============================================
// Component
// =============================================

export const SearchResultsGrid: React.FC<SearchResultsGridProps> = ({
  records,
  totalCount,
  isLoading,
  isLoadingMore,
  hasMore,
  searchStoppedEarly = false,
  activeDomain,
  columns,
  onLoadMore,
  onSelectionChange,
  onSort,
  hiddenColumns,
}) => {
  const styles = useStyles();
  const sentinelRef = useRef<HTMLDivElement>(null);
  const gridContainerRef = useRef<HTMLDivElement>(null);
  const [selectedRows, setSelectedRows] = useState<Set<TableRowId>>(new Set());
  const [sortState, setSortState] = useState<{
    columnKey: string;
    direction: 'asc' | 'desc';
  } | null>(null);

  // Resolve effective hidden-column set. When the host (App.tsx) supplies the
  // prop, use it; otherwise treat all columns as visible.
  const effectiveHidden = hiddenColumns ?? EMPTY_HIDDEN_SET;

  // Suppress unused-var warning — totalCount + activeDomain reserved for future
  // status display + domain-aware behavior.
  void totalCount;
  void activeDomain;

  // --- Infinite scroll via IntersectionObserver ---
  useEffect(() => {
    const sentinel = sentinelRef.current;
    if (!sentinel) return;

    const observer = new IntersectionObserver(
      entries => {
        const entry = entries[0];
        if (entry.isIntersecting && hasMore && !isLoadingMore && !isLoading) {
          onLoadMore();
        }
      },
      {
        root: gridContainerRef.current,
        rootMargin: '200px',
        threshold: 0,
      }
    );

    observer.observe(sentinel);
    return () => observer.disconnect();
  }, [hasMore, isLoadingMore, isLoading, onLoadMore]);

  // --- Visible columns (filtered by user selection) ---
  const visibleColumns = useMemo(
    () => columns.filter(col => !effectiveHidden.has(col.name)),
    [columns, effectiveHidden]
  );

  // --- Map IDatasetColumn to Fluent TableColumnDefinition ---
  type GridItem = IDatasetRecord & { _rowId: number };

  const tableColumns: TableColumnDefinition<GridItem>[] = useMemo(
    () =>
      visibleColumns.map(col =>
        createTableColumn<GridItem>({
          columnId: col.name,
          compare: (a, b) => {
            const aVal = a[col.name];
            const bVal = b[col.name];
            if (typeof aVal === 'number' && typeof bVal === 'number') {
              return aVal - bVal;
            }
            return String(aVal ?? '').localeCompare(String(bVal ?? ''));
          },
          renderHeaderCell: () => col.displayName,
          renderCell: item => {
            const value = item[col.name];
            return renderByDataType(value, col.dataType);
          },
        })
      ),
    [visibleColumns]
  );

  // --- Column sizing options (from visualSizeFactor → pixel widths) ---
  const columnSizingOptions: TableColumnSizingOptions = useMemo(() => {
    const options: TableColumnSizingOptions = {};
    for (const col of visibleColumns) {
      const defaultWidth = col.visualSizeFactor ? Math.round(col.visualSizeFactor * 100) : 150;
      options[col.name] = {
        defaultWidth,
        minWidth: Math.max(80, Math.round(defaultWidth * 0.5)),
        idealWidth: defaultWidth,
      };
    }
    return options;
  }, [visibleColumns]);

  // --- Selection handler ---
  const handleSelectionChange: DataGridProps['onSelectionChange'] = useCallback(
    (_event: unknown, data: { selectedItems: Set<TableRowId> }) => {
      setSelectedRows(data.selectedItems);
      const ids = Array.from(data.selectedItems)
        .map(rowId => {
          const record = records[rowId as number];
          return record?.id ?? '';
        })
        .filter(Boolean);
      onSelectionChange(ids);
    },
    [records, onSelectionChange]
  );

  // --- Sort handler ---
  const handleSortChange = useCallback(
    (
      _event: React.MouseEvent,
      data: {
        sortColumn?: string | number;
        sortDirection: 'ascending' | 'descending';
      }
    ) => {
      const colKey = String(data.sortColumn ?? '');
      const direction = data.sortDirection === 'ascending' ? ('asc' as const) : ('desc' as const);
      setSortState({ columnKey: colKey, direction });
      onSort(colKey, direction);
    },
    [onSort]
  );

  // --- Items with row IDs ---
  const items: GridItem[] = useMemo(() => records.map((r, i) => ({ ...r, _rowId: i })), [records]);

  // --- Empty state ---
  if (!isLoading && records.length === 0) {
    return (
      <div className={styles.root}>
        <div className={styles.emptyState}>
          <Text size={400} weight="semibold">
            {searchStoppedEarly ? 'No results you can open yet' : 'No results found'}
          </Text>
          <Text size={200}>
            {searchStoppedEarly
              ? `None of the results searched so far are ones you can open. Refine your search query or filters for ${activeDomain}.`
              : `Try adjusting your search query or filters for ${activeDomain}`}
          </Text>
        </div>
      </div>
    );
  }

  return (
    <div className={styles.root}>
      {/* Loading overlay for initial search */}
      {isLoading && (
        <div className={styles.loadingOverlay}>
          <Spinner size="medium" label="Searching..." />
        </div>
      )}

      {/* Column picker is now hosted by the unified SearchCommandBar in App.tsx —
          state lifted via the optional `hiddenColumns` prop. Task 035 UI alignment. */}

      <div className={styles.gridContainer} ref={gridContainerRef}>
        <DataGrid
          items={items}
          columns={tableColumns}
          selectionMode="multiselect"
          selectedItems={selectedRows}
          onSelectionChange={handleSelectionChange}
          sortable
          onSortChange={handleSortChange}
          resizableColumns
          columnSizingOptions={columnSizingOptions}
          getRowId={(item: GridItem) => item._rowId}
          style={{ minWidth: '100%' }}
          aria-label="Search results"
          {...(sortState
            ? {
                defaultSortState: {
                  sortColumn: sortState.columnKey,
                  sortDirection: sortState.direction === 'asc' ? 'ascending' : 'descending',
                },
              }
            : {})}
        >
          <DataGridHeader>
            <DataGridRow
              selectionCell={{
                checkboxIndicator: { 'aria-label': 'Select all rows' },
              }}
            >
              {({ renderHeaderCell }) => (
                <DataGridHeaderCell className={styles.headerCell}>{renderHeaderCell()}</DataGridHeaderCell>
              )}
            </DataGridRow>
          </DataGridHeader>
          <DataGridBody<GridItem>>
            {({ item, rowId }) => (
              <DataGridRow<GridItem>
                key={rowId}
                selectionCell={{
                  checkboxIndicator: { 'aria-label': 'Select row' },
                }}
              >
                {({ renderCell }) => <DataGridCell className={styles.cell}>{renderCell(item)}</DataGridCell>}
              </DataGridRow>
            )}
          </DataGridBody>
        </DataGrid>

        {/* Load-more spinner */}
        {isLoadingMore && (
          <div className={styles.loadMoreContainer}>
            <Spinner size="small" label="Loading more results..." />
          </div>
        )}

        {/* #3422: loading stopped while the search may have more */}
        {searchStoppedEarly && !isLoadingMore && (
          <div className={styles.loadMoreContainer}>
            <Text size={200}>More results may exist. Refine your search query or filters to see them.</Text>
          </div>
        )}

        {/* Infinite scroll sentinel */}
        <div ref={sentinelRef} className={styles.sentinel} />
      </div>
    </div>
  );
};

export default SearchResultsGrid;
