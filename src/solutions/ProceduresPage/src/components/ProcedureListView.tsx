/**
 * The Procedure list (ebilling-r1 task 196, design note 3.1; owner choice A1): Name, Type, Applies to, Firm, Status, latest version, with
 * filters Status (Active by default, or Retired), Type and Firm. The rows are exactly what the `Xrm.WebApi` read returned
 * (`procedureList.ts`); opening one loads the Procedure through `GET /procedures/{id}`. A row enables no write button (uac-r2 condition 1):
 * the only write here is New Procedure, hidden after a 403.
 *
 * Grid: the Fluent v9 `DataGrid` primitive, as RuleReview's list (the Spaarke DataGrid framework needs a `sprk_gridconfiguration` record).
 */

import * as React from 'react';
import {
  Button,
  DataGrid,
  DataGridBody,
  DataGridCell,
  DataGridHeader,
  DataGridHeaderCell,
  DataGridRow,
  Dropdown,
  Field,
  Option,
  Spinner,
  TableCellLayout,
  Text,
  createTableColumn,
  makeStyles,
  tokens,
  type TableColumnDefinition,
} from '@fluentui/react-components';
import { AddRegular, ArrowClockwiseRegular } from '@fluentui/react-icons';
import { DataverseLookupField, thinScrollbarStyle, type ILookupItem } from '@spaarke/ui-components';
import { NoticeBar, ProcedureStatusBadge, VersionStatusBadge } from './Notices';
import { APPLIES_TO_LABEL, PROCEDURE_TYPES, TYPE_LABEL } from '../services/procedureApi';
import { FIRM_TABLE, type Lookups } from '../services/lookups';
import { LIST_LIMIT, type ProcedureList, type ProcedureListFilters, type ProcedureListRow } from '../services/procedureList';
import type { Notice } from '../services/procedureActions';

const useStyles = makeStyles({
  root: {
    display: 'flex', flexDirection: 'column', height: '100%', boxSizing: 'border-box', gap: tokens.spacingVerticalM,
    padding: tokens.spacingHorizontalL, backgroundColor: tokens.colorNeutralBackground1, color: tokens.colorNeutralForeground1,
  },
  header: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalS },
  title: { flexGrow: 1 },
  filters: { display: 'flex', flexWrap: 'wrap', alignItems: 'flex-end', gap: tokens.spacingHorizontalM },
  filter: { minWidth: '180px' },
  body: { flexGrow: 1, minHeight: 0, overflow: 'auto', ...thinScrollbarStyle },
  empty: { padding: tokens.spacingHorizontalXXL, textAlign: 'center', color: tokens.colorNeutralForeground3 },
  row: { cursor: 'pointer' },
  version: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalXS, flexWrap: 'wrap' },
  muted: { color: tokens.colorNeutralForeground3 },
});

export interface ProcedureListViewProps {
  /** Null while a read is in flight. */
  list: ProcedureList | null;
  notice: Notice | null;
  filters: ProcedureListFilters;
  firm: ILookupItem | null;
  lookups: Lookups;
  /** New Procedure is shown (false after a 403). */
  canCreate: boolean;
  onFilters: (filters: ProcedureListFilters, firm: ILookupItem | null) => void;
  onOpen: (procedureId: string) => void;
  onRefresh: () => void;
  onCreate: () => void;
  onDismissNotice: () => void;
}

const ANY = '__any__';

export const ProcedureListView: React.FC<ProcedureListViewProps> = ({
  list, notice, filters, firm, lookups, canCreate, onFilters, onOpen, onRefresh, onCreate, onDismissNotice,
}) => {
  const s = useStyles();

  const columns = React.useMemo<TableColumnDefinition<ProcedureListRow>[]>(
    () => [
      createTableColumn<ProcedureListRow>({
        columnId: 'name',
        renderHeaderCell: () => 'Name',
        renderCell: r => <TableCellLayout truncate>{r.name}</TableCellLayout>,
      }),
      createTableColumn<ProcedureListRow>({
        columnId: 'type',
        renderHeaderCell: () => 'Type',
        renderCell: r => <TableCellLayout truncate>{TYPE_LABEL[r.type] ?? r.type}</TableCellLayout>,
      }),
      createTableColumn<ProcedureListRow>({
        columnId: 'appliesTo',
        renderHeaderCell: () => 'Applies to',
        renderCell: r => <TableCellLayout truncate>{APPLIES_TO_LABEL[r.appliesTo] ?? r.appliesTo}</TableCellLayout>,
      }),
      createTableColumn<ProcedureListRow>({
        columnId: 'firm',
        renderHeaderCell: () => 'Firm',
        renderCell: r => <TableCellLayout truncate>{r.firmName ?? (r.firmId ? r.firmId : '—')}</TableCellLayout>,
      }),
      createTableColumn<ProcedureListRow>({
        columnId: 'status',
        renderHeaderCell: () => 'Status',
        renderCell: r => <ProcedureStatusBadge status={r.status} />,
      }),
      createTableColumn<ProcedureListRow>({
        columnId: 'latest',
        renderHeaderCell: () => 'Latest version',
        renderCell: r =>
          r.latestVersion ? (
            <div className={s.version}>
              <Text>{r.latestVersion.versionNumber}</Text>
              <VersionStatusBadge status={r.latestVersion.status} />
              <Text size={200} className={s.muted}>
                {r.latestVersion.effectiveFrom ?? '—'} to {r.latestVersion.effectiveTo ?? 'open'}
              </Text>
            </div>
          ) : (
            <Text className={s.muted}>None</Text>
          ),
      }),
    ],
    [s]
  );

  return (
    <div className={s.root} data-testid="procedure-list">
      <div className={s.header}>
        <Text as="h1" size={500} weight="semibold" className={s.title}>
          Procedures
        </Text>
        <Button icon={<ArrowClockwiseRegular />} appearance="subtle" onClick={onRefresh} aria-label="Refresh the list" data-testid="list-refresh" />
        {canCreate && (
          <Button icon={<AddRegular />} appearance="primary" onClick={onCreate} data-testid="procedure-new">
            New Procedure
          </Button>
        )}
      </div>

      <div className={s.filters}>
        <Field label="Status" className={s.filter}>
          <Dropdown
            value={filters.status}
            selectedOptions={[filters.status]}
            onOptionSelect={(_, d) => onFilters({ ...filters, status: d.optionValue === 'Retired' ? 'Retired' : 'Active' }, firm)}
            data-testid="filter-status"
          >
            <Option value="Active">Active</Option>
            <Option value="Retired">Retired</Option>
          </Dropdown>
        </Field>
        <Field label="Type" className={s.filter}>
          <Dropdown
            value={filters.type ? (TYPE_LABEL[filters.type] ?? filters.type) : 'Any type'}
            selectedOptions={[filters.type ?? ANY]}
            onOptionSelect={(_, d) => onFilters({ ...filters, type: d.optionValue && d.optionValue !== ANY ? d.optionValue : null }, firm)}
            data-testid="filter-type"
          >
            <Option value={ANY}>Any type</Option>
            {PROCEDURE_TYPES.map(t => (
              <Option key={t} value={t}>
                {TYPE_LABEL[t]}
              </Option>
            ))}
          </Dropdown>
        </Field>
        <div className={s.filter}>
          <DataverseLookupField
            label="Firm"
            entityType={FIRM_TABLE}
            placeholder="Any firm"
            value={firm}
            onChange={item => onFilters({ ...filters, firmId: item?.id.toLowerCase() ?? null }, item)}
            navigationService={lookups.navigationService}
            onSearch={q => lookups.searchFirms(q)}
            minSearchLength={2}
          />
        </div>
      </div>

      {notice && <NoticeBar notice={notice} onDismiss={onDismissNotice} onRetry={onRefresh} />}
      {list?.truncated && (
        <Text className={s.muted} data-testid="list-truncated">
          The first {LIST_LIMIT} Procedures are shown. Narrow the filters to see the rest.
        </Text>
      )}

      <div className={s.body}>
        {list === null ? (
          <div className={s.empty}>
            <Spinner label="Loading Procedures" />
          </div>
        ) : list.rows.length === 0 ? (
          <div className={s.empty} data-testid="list-empty">
            <Text>No Procedures match these filters.</Text>
          </div>
        ) : (
          // Fluent v9 DataGrid primitive, as RuleReview's list: the shared Spaarke DataGrid needs a `sprk_gridconfiguration` record.
          <DataGrid items={list.rows} columns={columns} getRowId={(r: ProcedureListRow) => r.id} focusMode="composite" size="small">
            <DataGridHeader>
              <DataGridRow>{({ renderHeaderCell }) => <DataGridHeaderCell>{renderHeaderCell()}</DataGridHeaderCell>}</DataGridRow>
            </DataGridHeader>
            <DataGridBody<ProcedureListRow>>
              {({ item, rowId }) => (
                <DataGridRow<ProcedureListRow> key={rowId} className={s.row} onClick={() => onOpen(item.id)} data-testid={`procedure-row-${item.id}`}>
                  {({ renderCell }) => <DataGridCell>{renderCell(item)}</DataGridCell>}
                </DataGridRow>
              )}
            </DataGridBody>
          </DataGrid>
        )}
      </div>
    </div>
  );
};
