/**
 * The lines grid (ebilling-r1 task 110, prototype LinesGrid): Indicators · Status · Date · Timekeeper · Narrative · Hours · Amount · Findings ·
 * Approved, with a row tick and the findings badge (severity and count; hovering lists the rules).
 *
 * DEF-074 (#3367): ONE indicator column replaces the per-value, roster, AI and Status-cell marks (low confidence, not on the roster, an AI
 * observation, added by a reviewer; `lineIndicators`), and the column headers carry the shared HeaderCellContent menu: sort on most columns,
 * a filter on Date, Timekeeper, Narrative, Indicators and Findings. The page owns the sort and the filters (it needs the shown lines for its
 * caption and the ticks); this grid draws the lines it is given, in the order it is given.
 *
 * Grid decision (task 110 constraint "grid decision"): the Fluent v9 `DataGrid` PRIMITIVE fed by the read model, not the Spaarke DataGrid
 * framework. The framework is FetchXML / config driven (`DataGrid.tsx` needs a `configId` and an `IDataverseClient`; overrides are cell
 * renderers only) and cannot take 100's read-model rows with row ticks and a per-value click. No virtualisation (F-5: 150 lines). Cells are
 * memoised components with plain props, so selecting a line re-renders only the rows whose props changed.
 *
 * Clicking a value selects the line and boxes THAT value on the PDF; clicking elsewhere on the row selects the line. The tick never
 * selects the line (its click stops there).
 */

import * as React from 'react';
import {
  Checkbox,
  DataGrid,
  DataGridBody,
  DataGridCell,
  DataGridHeader,
  DataGridHeaderCell,
  DataGridRow,
  Spinner,
  Tooltip,
  createTableColumn,
  makeStyles,
  mergeClasses,
  tokens,
  type TableColumnDefinition,
  type Theme,
} from '@fluentui/react-components';
import {
  ErrorCircle16Filled,
  Info16Regular,
  PersonAdd16Regular,
  PersonWarning16Regular,
  ScanText16Regular,
  Sparkle16Regular,
  Warning16Filled,
} from '@fluentui/react-icons';
import { HeaderCellContent, StatusBadge, thinScrollbarStyle, type ChipState } from '@spaarke/ui-components';
import type { ReviewLine } from '../services/invoiceReviewApi';
import {
  LINE_FILTER_DESCRIPTORS,
  findingsBadge,
  firstLowConfidenceField,
  hours,
  isAdjustment,
  isDecidable,
  lineAmountText,
  lineIndicators,
  lineStatusView,
  money,
  shortDate,
  timekeeperText,
  type LineFilterColumn,
  type LineIndicatorKind,
  type LineSort,
  type LineSortColumn,
} from '../services/reviewModel';

const useStyles = makeStyles({
  // ADR-051: the one grid scroller carries the shared thin scrollbar.
  root: { flex: 1, minHeight: 0, overflow: 'auto', ...thinScrollbarStyle },
  grid: { minWidth: '760px' },
  row: { cursor: 'pointer' },
  rowSelected: {
    backgroundColor: tokens.colorBrandBackground2,
    ':hover': { backgroundColor: tokens.colorBrandBackground2Hover },
  },
  rowDimmed: { color: tokens.colorNeutralForeground3 },
  value: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: tokens.spacingHorizontalXXS,
    background: 'none',
    border: 'none',
    padding: 0,
    margin: 0,
    font: 'inherit',
    color: 'inherit',
    textAlign: 'start',
    cursor: 'pointer',
    minWidth: 0,
    ':hover': { textDecorationLine: 'underline' },
    ':focus-visible': { outline: `${tokens.strokeWidthThick} solid ${tokens.colorStrokeFocus2}`, borderRadius: tokens.borderRadiusSmall },
  },
  valueActive: { textDecorationLine: 'underline', fontWeight: tokens.fontWeightSemibold },
  narrative: { overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap', minWidth: 0, display: 'block' },
  warn: { color: tokens.colorStatusWarningForeground1, flexShrink: 0 },
  ai: { color: tokens.colorBrandForeground1, flexShrink: 0 },
  informative: { color: tokens.colorNeutralForeground2, flexShrink: 0 },
  critical: { color: tokens.colorStatusDangerForeground1 },
  info: { color: tokens.colorNeutralForeground3 },
  badge: { display: 'inline-flex', alignItems: 'center', flexWrap: 'wrap', gap: tokens.spacingHorizontalXXS },
  indicator: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: tokens.spacingHorizontalXXS,
    borderRadius: tokens.borderRadiusSmall,
    cursor: 'pointer',
    ':focus-visible': { outline: `${tokens.strokeWidthThick} solid ${tokens.colorStrokeFocus2}` },
  },
  indicatorCount: { fontSize: tokens.fontSizeBase100, lineHeight: tokens.lineHeightBase100, color: tokens.colorNeutralForeground2 },
  // The Indicators header shows only the menu chevron (and the active-filter glyph); the word stays for assistive technology. The shared
  // header puts its label in a span titled with the label.
  indicatorsHeader: {
    display: 'inline-flex',
    minWidth: 0,
    '& [title="Indicators"]': {
      position: 'absolute',
      width: '1px',
      height: '1px',
      overflow: 'hidden',
      clip: 'rect(0 0 0 0)',
      whiteSpace: 'nowrap',
    },
  },
  muted: { color: tokens.colorNeutralForeground3 },
  empty: { padding: tokens.spacingHorizontalL, color: tokens.colorNeutralForeground3 },
});

export interface LinesGridProps {
  /** The lines to draw, already filtered and sorted by the page. Ticks, "select all" and the empty state read exactly these. */
  lines: ReviewLine[];
  checked: ReadonlySet<string>;
  onCheck: (lineIds: string[], on: boolean) => void;
  /** Ticks are offered (the caller can decide and the line is decidable). */
  canTick: boolean;
  selectedLineId: string | null;
  selectedField: string | null;
  onSelect: (lineId: string, field: string | null) => void;
  /** The column sort in force (null: invoice order) and its change. */
  sort: LineSort | null;
  onSortChange: (sort: LineSort | null) => void;
  /** The column filters in force (the shared header menu's state) and their change. */
  filters: ChipState;
  onFiltersChange: (filters: ChipState) => void;
  /** The active Fluent theme: the header menus are portals, which re-wrap themselves in it so dark mode reaches them. */
  theme?: Theme;
}

interface ValueProps {
  line: ReviewLine;
  field: string;
  active: boolean;
  onSelect: (lineId: string, field: string | null) => void;
  children: React.ReactNode;
  className?: string;
  label: string;
}

/** A value that boxes itself on the PDF when clicked. A low-confidence value keeps ", check this value" in its name; the mark is the indicator column's. */
const Value = React.memo(function Value({ line, field, active, onSelect, children, className, label }: ValueProps) {
  const s = useStyles();
  const low = line.fields[field]?.lowConfidence === true;
  return (
    <button
      type="button"
      className={mergeClasses(s.value, active && s.valueActive, className)}
      aria-label={`${label}, line ${line.sequence}${low ? ', check this value' : ''}. Show on the invoice`}
      onClick={e => {
        e.stopPropagation();
        onSelect(line.id, field);
      }}
    >
      {children}
    </button>
  );
});

const FindingsCell = React.memo(function FindingsCell({ line }: { line: ReviewLine }) {
  const s = useStyles();
  const badge = findingsBadge(line);
  if (badge.count === 0) return <span className={s.muted}>—</span>;
  const Icon = badge.severity === 'Critical' ? ErrorCircle16Filled : badge.severity === 'Warning' ? Warning16Filled : Info16Regular;
  const tone = badge.severity === 'Critical' ? s.critical : badge.severity === 'Warning' ? s.warn : s.info;
  return (
    <Tooltip content={badge.names.join(' · ')} relationship="description">
      <span className={s.badge} data-testid={`findings-${line.id}`} tabIndex={0} aria-label={`${badge.count} ${badge.count === 1 ? 'finding' : 'findings'}`}>
        <Icon className={tone} />
        {badge.count}
      </span>
    </Tooltip>
  );
});

const StatusCell = React.memo(function StatusCell({ line }: { line: ReviewLine }) {
  const view = lineStatusView(line);
  if (line.status === 'Pending') {
    return <Spinner size="extra-tiny" label={view.label} labelPosition="after" data-testid={`processing-${line.id}`} />;
  }
  return <StatusBadge label={view.label} tone={view.tone} />;
});

const INDICATOR_ICON: Readonly<Record<LineIndicatorKind, React.ComponentType<{ className?: string }>>> = {
  lowConfidence: ScanText16Regular,
  notOnRoster: PersonWarning16Regular,
  aiObservation: Sparkle16Regular,
  reviewerAdded: PersonAdd16Regular,
};

/**
 * The indicator cell: nothing with no mark, the top-priority icon with one, the icon and a small count with several. The tooltip is the
 * accessible name (one "; "-joined string, so the visible words are the name). It is a button (it acts): a click, or Enter / Space, selects the line, and for a
 * low-confidence mark its first low-confidence value, which the PDF boxes.
 */
const IndicatorCell = React.memo(function IndicatorCell({ line, onSelect }: { line: ReviewLine; onSelect: (lineId: string, field: string | null) => void }) {
  const s = useStyles();
  const marks = lineIndicators(line);
  if (marks.length === 0) return null;
  const top = marks[0];
  const Icon = INDICATOR_ICON[top.kind];
  const pick = () => onSelect(line.id, top.kind === 'lowConfidence' ? firstLowConfidenceField(line) : null);
  return (
    <Tooltip content={marks.map(m => m.text).join('; ')} relationship="label">
      <span
        role="button"
        tabIndex={0}
        className={s.indicator}
        data-testid={`indicator-${line.id}`}
        data-indicators={marks.map(m => m.kind).join(' ')}
        onClick={e => {
          e.stopPropagation();
          pick();
        }}
        onKeyDown={e => {
          if (e.key === 'Enter' || e.key === ' ') {
            e.preventDefault();
            e.stopPropagation();
            pick();
          }
        }}
      >
        <Icon className={top.tone === 'warning' ? s.warn : top.tone === 'brand' ? s.ai : s.informative} />
        {marks.length > 1 && <span className={s.indicatorCount}>{marks.length}</span>}
      </span>
    </Tooltip>
  );
});

export function LinesGrid({ lines, checked, onCheck, canTick, selectedLineId, selectedField, onSelect, sort, onSortChange, filters, onFiltersChange, theme }: LinesGridProps) {
  const s = useStyles();
  const tickable = React.useMemo(() => (canTick ? lines.filter(isDecidable).map(l => l.id) : []), [canTick, lines]);
  const allTicked = tickable.length > 0 && tickable.every(id => checked.has(id));
  const someTicked = tickable.some(id => checked.has(id));

  const columns = React.useMemo<TableColumnDefinition<ReviewLine>[]>(() => {
    const active = (line: ReviewLine, field: string) => line.id === selectedLineId && field === selectedField;
    /** A header with the shared column menu: sort when `sortable`, "Filter by" when the column has a filter. */
    const menuHeader = (id: LineSortColumn | LineFilterColumn, label: string, opts: { sortable: boolean; filterable: boolean }) => {
      const sortColumn = opts.sortable ? (id as LineSortColumn) : null;
      return (
        <HeaderCellContent
          label={label}
          descriptor={opts.filterable ? LINE_FILTER_DESCRIPTORS[id as LineFilterColumn] : undefined}
          state={filters}
          onStateChange={onFiltersChange}
          theme={theme}
          sortDirection={sortColumn && sort?.column === sortColumn ? sort.direction : null}
          onSortChange={sortColumn ? direction => onSortChange(direction ? { column: sortColumn, direction } : null) : undefined}
        />
      );
    };
    return [
      createTableColumn<ReviewLine>({
        columnId: 'tick',
        renderHeaderCell: () =>
          canTick ? (
            <Checkbox
              aria-label="Select all lines that can be decided"
              checked={allTicked ? true : someTicked ? 'mixed' : false}
              disabled={tickable.length === 0}
              onChange={(_, d) => onCheck(tickable, d.checked === true)}
            />
          ) : null,
        renderCell: line =>
          canTick && isDecidable(line) ? (
            <Checkbox
              aria-label={`Select line ${line.sequence}`}
              checked={checked.has(line.id)}
              onClick={e => e.stopPropagation()}
              onChange={(_, d) => onCheck([line.id], d.checked === true)}
            />
          ) : null,
      }),
      createTableColumn<ReviewLine>({
        columnId: 'indicators',
        renderHeaderCell: () => <span className={s.indicatorsHeader}>{menuHeader('indicators', 'Indicators', { sortable: false, filterable: true })}</span>,
        renderCell: line => <IndicatorCell line={line} onSelect={onSelect} />,
      }),
      createTableColumn<ReviewLine>({
        columnId: 'status',
        renderHeaderCell: () => menuHeader('status', 'Status', { sortable: true, filterable: false }),
        renderCell: line => <StatusCell line={line} />,
      }),
      createTableColumn<ReviewLine>({
        columnId: 'date',
        renderHeaderCell: () => menuHeader('date', 'Date', { sortable: true, filterable: true }),
        renderCell: line => (
          <Value line={line} field="Date" label="Date" active={active(line, 'Date')} onSelect={onSelect}>
            {shortDate(line.date)}
          </Value>
        ),
      }),
      createTableColumn<ReviewLine>({
        columnId: 'timekeeper',
        renderHeaderCell: () => menuHeader('timekeeper', 'Timekeeper', { sortable: true, filterable: true }),
        renderCell: line =>
          isAdjustment(line) || line.type === 'Expense' ? (
            <span className={s.muted}>{timekeeperText(line)}</span>
          ) : (
            <Value line={line} field="TimekeeperAsBilled" label="Timekeeper" active={active(line, 'TimekeeperAsBilled')} onSelect={onSelect}>
              <span className={s.narrative}>{line.timekeeper?.name ?? line.timekeeperAsBilled ?? '—'}</span>
            </Value>
          ),
      }),
      createTableColumn<ReviewLine>({
        columnId: 'narrative',
        renderHeaderCell: () => menuHeader('narrative', 'Narrative', { sortable: true, filterable: true }),
        renderCell: line => (
          <Value line={line} field="Narrative" label="Narrative" active={active(line, 'Narrative')} onSelect={onSelect} className={s.narrative}>
            <span className={s.narrative}>{line.narrative ?? '—'}</span>
          </Value>
        ),
      }),
      createTableColumn<ReviewLine>({
        columnId: 'hours',
        renderHeaderCell: () => menuHeader('hours', 'Hours', { sortable: true, filterable: false }),
        renderCell: line =>
          line.type === 'Fee' ? (
            <Value line={line} field="Hours" label="Hours" active={active(line, 'Hours')} onSelect={onSelect}>
              {hours(line.quantity)}
            </Value>
          ) : (
            <span className={s.muted}>—</span>
          ),
      }),
      createTableColumn<ReviewLine>({
        columnId: 'amount',
        renderHeaderCell: () => menuHeader('amount', 'Amount', { sortable: true, filterable: false }),
        renderCell: line => (
          <Value line={line} field="Amount" label="Amount" active={active(line, 'Amount')} onSelect={onSelect}>
            {lineAmountText(line)}
          </Value>
        ),
      }),
      createTableColumn<ReviewLine>({
        columnId: 'findings',
        renderHeaderCell: () => menuHeader('findings', 'Findings', { sortable: true, filterable: true }),
        renderCell: line => <FindingsCell line={line} />,
      }),
      createTableColumn<ReviewLine>({
        columnId: 'approved',
        renderHeaderCell: () => menuHeader('approved', 'Approved', { sortable: true, filterable: false }),
        renderCell: line => <span className={line.approvedAmount === null ? s.muted : undefined}>{money(line.approvedAmount)}</span>,
      }),
    ];
  }, [allTicked, canTick, checked, filters, onCheck, onFiltersChange, onSelect, onSortChange, s, selectedField, selectedLineId, someTicked, sort, theme, tickable]);

  return (
    <div className={s.root}>
      <DataGrid
        className={s.grid}
        items={lines}
        columns={columns}
        getRowId={(line: ReviewLine) => line.id}
        size="small"
        focusMode="composite"
        aria-label="Invoice lines"
        // Fluent applies columnSizingOptions only with resizableColumns; without it every column got an equal share
        // (76 px each on dev at 1440 wide, Narrative unreadable). Auto-fit keeps the columns inside the grid down to
        // their minimum widths; below that the grid scrolls sideways (its own minWidth).
        resizableColumns
        columnSizingOptions={{
          tick: { idealWidth: 32, minWidth: 32 },
          indicators: { idealWidth: 56, minWidth: 52 },
          status: { idealWidth: 110, minWidth: 96 },
          date: { idealWidth: 96, minWidth: 88 },
          timekeeper: { idealWidth: 140, minWidth: 100 },
          narrative: { idealWidth: 260, minWidth: 120 },
          hours: { idealWidth: 72, minWidth: 64 },
          amount: { idealWidth: 100, minWidth: 88 },
          findings: { idealWidth: 84, minWidth: 72 },
          approved: { idealWidth: 100, minWidth: 88 },
        }}
      >
        <DataGridHeader>
          <DataGridRow>
            {column => (
              <DataGridHeaderCell aria-sort={sort?.column === column.columnId ? (sort.direction === 'asc' ? 'ascending' : 'descending') : undefined}>
                {column.renderHeaderCell()}
              </DataGridHeaderCell>
            )}
          </DataGridRow>
        </DataGridHeader>
        <DataGridBody<ReviewLine>>
          {({ item, rowId }) => (
            <DataGridRow<ReviewLine>
              key={rowId}
              data-testid={`line-row-${item.id}`}
              aria-selected={item.id === selectedLineId}
              className={mergeClasses(s.row, item.id === selectedLineId && s.rowSelected, isAdjustment(item) && s.rowDimmed)}
              onClick={() => onSelect(item.id, null)}
            >
              {({ renderCell }) => <DataGridCell>{renderCell(item)}</DataGridCell>}
            </DataGridRow>
          )}
        </DataGridBody>
      </DataGrid>
      {lines.length === 0 && (
        <div className={s.empty} data-testid="no-lines">
          No lines to show.
        </div>
      )}
    </div>
  );
}
