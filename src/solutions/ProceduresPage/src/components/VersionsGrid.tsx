/**
 * The versions of one Procedure (ebilling-r1 task 196, design note 3.3): number, status, effective from / to, previous version, document,
 * and the version's actions. Only what `GET /procedures/{id}` returned is shown.
 *
 * Grid decision (as RuleReview's lists and InvoiceReview's `LinesGrid`): the Fluent v9 `DataGrid` primitive fed by the read, not the
 * Spaarke DataGrid framework, which is FetchXML / `sprk_gridconfiguration` driven (`configId` required) and has no configuration for a
 * BFF read model. Which buttons a row shows is decided by `versionControls` (never by the row itself).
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
  Link,
  Spinner,
  TableCellLayout,
  Text,
  createTableColumn,
  makeStyles,
  tokens,
  type TableColumnDefinition,
} from '@fluentui/react-components';
import { VersionStatusBadge } from './Notices';
import type { ProcedureVersionView, ProcedureView } from '../services/procedureApi';
import { versionControls, type DraftingState, type PageAccess } from '../services/procedureActions';

const useStyles = makeStyles({
  actions: { display: 'flex', flexWrap: 'wrap', gap: tokens.spacingHorizontalXS, paddingBlock: tokens.spacingVerticalXXS },
  status: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalXS, flexWrap: 'wrap' },
  muted: { color: tokens.colorNeutralForeground3 },
});

export type VersionAction = 'changeDates' | 'upload' | 'openFile' | 'startDrafting' | 'openRules' | 'publish' | 'retire';

export interface VersionsGridProps {
  view: ProcedureView;
  access: PageAccess;
  drafting: Record<string, DraftingState>;
  busy: boolean;
  onAction: (action: VersionAction, version: ProcedureVersionView) => void;
}

const DRAFTING_LABEL: Partial<Record<DraftingState, string>> = {
  pending: 'Drafting…',
  drafted: 'Rules drafted',
  notFinished: 'Drafting not finished',
  didNotFinish: 'Drafting did not finish',
};

export const VersionsGrid: React.FC<VersionsGridProps> = ({ view, access, drafting, busy, onAction }) => {
  const s = useStyles();
  const numberOf = React.useCallback((id: string | null) => view.versions.find(v => v.id === id)?.versionNumber, [view]);
  const items = React.useMemo(() => [...view.versions].sort((a, b) => b.versionNumber - a.versionNumber), [view]);

  const columns = React.useMemo<TableColumnDefinition<ProcedureVersionView>[]>(
    () => [
      createTableColumn<ProcedureVersionView>({
        columnId: 'number',
        renderHeaderCell: () => 'Version',
        renderCell: v => <TableCellLayout>{v.versionNumber}</TableCellLayout>,
      }),
      createTableColumn<ProcedureVersionView>({
        columnId: 'status',
        renderHeaderCell: () => 'Status',
        renderCell: v => {
          const d = drafting[v.id] ?? 'none';
          return (
            <div className={s.status}>
              <VersionStatusBadge status={v.status} />
              {DRAFTING_LABEL[d] && (
                <Text size={200} className={s.muted} data-testid={`drafting-${v.id}`}>
                  {d === 'pending' && <Spinner size="extra-tiny" as="span" />} {DRAFTING_LABEL[d]}
                </Text>
              )}
            </div>
          );
        },
      }),
      createTableColumn<ProcedureVersionView>({
        columnId: 'from',
        renderHeaderCell: () => 'Effective from',
        renderCell: v => <TableCellLayout>{v.effectiveFrom ?? '—'}</TableCellLayout>,
      }),
      createTableColumn<ProcedureVersionView>({
        columnId: 'to',
        renderHeaderCell: () => 'Effective to',
        renderCell: v => <TableCellLayout>{v.effectiveTo ?? '—'}</TableCellLayout>,
      }),
      createTableColumn<ProcedureVersionView>({
        columnId: 'previous',
        renderHeaderCell: () => 'Previous',
        renderCell: v => <TableCellLayout>{v.previousVersionId ? (numberOf(v.previousVersionId) ?? '—') : '—'}</TableCellLayout>,
      }),
      createTableColumn<ProcedureVersionView>({
        columnId: 'document',
        renderHeaderCell: () => 'Document',
        renderCell: v => (
          <TableCellLayout truncate>
            {v.fileId ? (
              <Link onClick={() => onAction('openFile', v)} data-testid={`open-file-${v.id}`}>
                {v.fileName ?? 'Open document'}
              </Link>
            ) : (
              <span className={s.muted}>None</span>
            )}
          </TableCellLayout>
        ),
      }),
      createTableColumn<ProcedureVersionView>({
        columnId: 'actions',
        renderHeaderCell: () => 'Actions',
        renderCell: v => {
          const d = drafting[v.id] ?? 'none';
          const c = versionControls(access, view, v, d);
          const btn = (action: VersionAction, label: string, opts: { disabled?: boolean; primary?: boolean } = {}) => (
            <Button
              size="small"
              appearance={opts.primary ? 'primary' : 'secondary'}
              disabled={busy || opts.disabled}
              onClick={() => onAction(action, v)}
              data-testid={`${action}-${v.id}`}
            >
              {label}
            </Button>
          );
          return (
            <div className={s.actions}>
              {c.upload && btn('upload', v.fileId ? 'Replace document' : 'Upload document')}
              {c.startDrafting && btn('startDrafting', d === 'notFinished' || d === 'didNotFinish' ? 'Start drafting again' : 'Start drafting')}
              {d === 'drafted' && view.ruleSetId && btn('openRules', 'Open rules')}
              {c.publish && btn('publish', 'Publish', { disabled: !c.publishEnabled, primary: true })}
              {c.changeDates && btn('changeDates', 'Change dates')}
              {c.retire && btn('retire', 'Retire')}
            </div>
          );
        },
      }),
    ],
    [access, busy, drafting, numberOf, onAction, s, view]
  );

  if (items.length === 0) {
    return (
      <Text className={s.muted} data-testid="versions-empty">
        No versions yet.
      </Text>
    );
  }

  // Fluent v9 DataGrid primitive, not the shared Spaarke DataGrid: that one needs a `sprk_gridconfiguration` record (`configId`), and
  // this grid has none (its rows come from GET /procedures/{id}, not FetchXML).
  return (
    <DataGrid items={items} columns={columns} getRowId={(v: ProcedureVersionView) => v.id} size="small" data-testid="versions-grid">
      <DataGridHeader>
        <DataGridRow>{({ renderHeaderCell }) => <DataGridHeaderCell>{renderHeaderCell()}</DataGridHeaderCell>}</DataGridRow>
      </DataGridHeader>
      <DataGridBody<ProcedureVersionView>>
        {({ item, rowId }) => (
          <DataGridRow<ProcedureVersionView> key={rowId} data-testid={`version-row-${item.id}`}>
            {({ renderCell }) => <DataGridCell>{renderCell(item)}</DataGridCell>}
          </DataGridRow>
        )}
      </DataGridBody>
    </DataGrid>
  );
};
