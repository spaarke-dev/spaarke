/**
 * Invoices — the invoices of a Project or Matter (R3 task 050, FR-02; moved from R3's record-detail modal, task 005; the list
 * is the shared grid since R4 D-25, #2960).
 *
 * ROWS. POST /api/v1/external/api/dataverse/fetch on sprk_invoice filtered by this record's lookup (`detail.invoicesBy`): the
 * SAME Tier-2-scoped module read the Invoices tab runs, so a row shows here exactly when the tab shows it for this record.
 * The read is the grid's `rowSource` (one page; `moreRecords` is the grid's `truncated`), never the grid's own FetchXML, so no
 * new BFF route and no new column is read (`INVOICE_COLUMNS`, `INVOICE_ORDER` are R3's).
 *
 * THE GRID. `<ExternalDataGrid configId={RECORD_INVOICES_GRID}>`: the columns (Invoice, Status, Review detail, Total), their
 * fixed widths, resize, ellipsis with a tooltip, the loading, empty, error and incomplete-list states, and sort come from the
 * "External record invoices" grid configuration (`config/external-record-invoices.gridconfiguration.json`; its id must be in
 * the BFF's `OutsideCounselGridConfigurationIds`). The Invoice cell is the grid's name link: the invoice number, or the
 * invoice name when the number is blank (set on the row below). Review detail is drawn by the SPA (a host renderer): text
 * only while the invoice is In Review, the one gate in `reviewDetail.ts`. There are no row actions: an invoice is opened,
 * and Submit invoice is the section's header action (`sectionActions.invoices`, offered by its action host).
 *
 * OPEN (task 013, owner 2026-11-14). A row's name opens that invoice's record in a child modal over this record
 * (`useChildRecordOpener`); closing it re-reads this section (the grid re-reads in place: `rowSourceKey`, so the user's sort
 * and widths are kept) and focus returns to the row (`useChildRecordRowTags` marks the links `refocusChildRecordRow` finds).
 * Inside a child record there is no opener, and a click does nothing (one child level only; no child template lists an
 * Invoices section).
 *
 * Refresh (or Try again) changes `refreshSignal`, which re-reads the list.
 */
import * as React from 'react';
import { makeStyles } from '@fluentui/react-components';
import { EmptyState } from '@spaarke/ui-components/components/EmptyState';
import { EMPTY_VALUE, formatDetailValue } from '../../detail/RecordDetailFields';
import { gridDataverseClient } from '../../../services/gridDataverseClient';
import { ExternalDataGrid } from '../../../widgets/ExternalDataGrid';
import { useAmbientTheme } from '../../../widgets/useAmbientTheme';
import { useGridSettings } from '../../../widgets/useGridSettings';
import { useChildRecordOpener } from '../childRecord';
import { buildFetchXml, postFetch } from '../recordReads';
import type { RecordSectionContext } from '../recordTemplate.types';
import { REVIEW_DETAIL_COLUMN } from '../reviewDetail';
import { REVIEW_DETAIL_COLUMN_RENDERERS } from '../reviewDetailRenderers';
import { useChildRecordRowTags } from '../useChildRecordRowTags';
import { RecordSectionCard } from './RecordSectionCard';

/**
 * The `sprk_gridconfiguration` record the record Invoices list renders with ("External record invoices": Invoice, Status,
 * Review detail, Total; `config/external-record-invoices.gridconfiguration.json`). The ONE place the SPA names it.
 *
 * It is NOT the workspace Invoices widget's configuration (`3ff4102c...`, used by `InvoicesWidget`): that one has different
 * columns and is mounted on a different host (the workspace, over the module read seam), so the record list has its own row.
 */
export const RECORD_INVOICES_GRID = '5697ed77-9be7-431d-b786-ee03d2040e7d';

/** The grid's props read off the wrapper (`typeof` is the one non-JSX use the grid guard allows). */
type InvoicesRowSource = NonNullable<React.ComponentProps<typeof ExternalDataGrid>['rowSource']>;
type InvoicesRecordOpen = NonNullable<React.ComponentProps<typeof ExternalDataGrid>['onRecordOpen']>;

const useStyles = makeStyles({
  // The shared grid fills its parent (height 100%, its rows scroll inside). A list in a record card has no height of its own,
  // so this host gives the grid a ceiling: with a few rows the grid is as tall as its rows, with many it scrolls.
  gridHost: {
    display: 'flex',
    flexDirection: 'column',
    width: '100%',
    minWidth: 0,
    maxHeight: 'min(70vh, 720px)',
  },
});

export const INVOICE_COLUMNS = [
  'sprk_invoiceid',
  'sprk_name',
  'sprk_invoicenumber',
  'sprk_invoicedate',
  'statuscode',
  // R4 task 020 (FR-11): on the invoice module's ReadableColumns (ebilling 082c-2, live on dev); shown only while In Review.
  REVIEW_DETAIL_COLUMN,
  'sprk_totalamount',
] as const;
const INVOICE_ORDER = { attribute: 'sprk_invoicedate', descending: true };

/** What the grid's error banner says when the list could not be read (a message fit for users: no status, no detail). */
const LIST_LOAD_FAILED = 'The invoices could not be loaded just now.';

/** The grid's noun for its rows (its incomplete-list notice says "only 1 invoice could be shown"). */
const INVOICE_NOUN = { one: 'invoice', other: 'invoices' } as const;

/** No rows (a module constant: the tagging effect does not re-run on a new empty array). */
const NO_ROWS: ReadonlyArray<Record<string, unknown>> = [];

/** Host renderers: Review detail is text only while the invoice is In Review (a module constant: no re-resolve per render). */
const INVOICE_LIST_OVERRIDES = { columnRenderers: REVIEW_DETAIL_COLUMN_RENDERERS };

/** What the Invoice cell shows: the number, or the name when the number is blank (R3's rule), or a dash when both are. */
function invoiceLabelOf(row: Record<string, unknown>): string {
  const number = formatDetailValue(row, { attribute: 'sprk_invoicenumber' });
  return number !== EMPTY_VALUE ? number : formatDetailValue(row, { attribute: 'sprk_name' });
}

/** An invoice as a grid row: the route's own members, with the Invoice cell (the grid's first column) set to its label. */
function gridRowOf(row: Record<string, unknown>): Record<string, unknown> {
  return { ...row, sprk_invoicenumber: invoiceLabelOf(row) };
}

const InvoiceList: React.FC<{ parentAttribute: string; parentId: string; refreshSignal: number }> = ({
  parentAttribute,
  parentId,
  refreshSignal,
}) => {
  const styles = useStyles();
  const theme = useAmbientTheme();
  const openChild = useChildRecordOpener();
  const gridHostRef = React.useRef<HTMLDivElement | null>(null);
  // The rows the last read returned, for marking the name links (focus returns to the row that opened a child).
  const [listed, setListed] = React.useState<ReadonlyArray<Record<string, unknown>>>([]);

  const loadRows = React.useCallback<InvoicesRowSource>(
    async ({ signal }) => {
      try {
        const result = await postFetch(
          'sprk_invoice',
          buildFetchXml('sprk_invoice', INVOICE_COLUMNS, { attribute: parentAttribute, value: parentId }, INVOICE_ORDER)
        );
        const rows = (result.entities ?? []).map(gridRowOf);
        if (!signal.aborted) setListed(rows);
        // One page: the module read answers its capped list at once, and says when it was cut short (`moreRecords`).
        return { rows, hasMore: false, truncated: result.moreRecords === true };
      } catch (err) {
        console.error('[InvoicesSection] Failed to load invoices:', err);
        // The grid shows this message as is: no status code, no server detail.
        throw new Error(LIST_LOAD_FAILED);
      }
    },
    [parentAttribute, parentId]
  );
  // A new record, or the template's Refresh / a closed invoice child, re-reads page 1 in place.
  const rowSourceKey = `${parentAttribute}:${parentId}:${refreshSignal}`;

  // Only where a child may open (there is no opener inside a child record): no marker on a row that opens nothing.
  useChildRecordRowTags(gridHostRef, 'sprk_invoice', openChild ? listed : NO_ROWS, 'sprk_invoiceid', invoiceLabelOf);

  // The name is the grid's link. In the record template it opens the invoice over this record and re-reads this section on
  // close; with no opener the click is a no-op: the grid cannot draw the name as plain text, and its own default (Xrm
  // navigation) must not run in this Xrm-free host, so a handler is always passed.
  const handleRecordOpen = React.useCallback<InvoicesRecordOpen>(
    invoiceId => {
      if (!openChild) return;
      const active = document.activeElement;
      openChild(
        'sprk_invoice',
        invoiceId,
        active instanceof HTMLElement && active !== document.body ? active : null,
        'invoices'
      );
    },
    [openChild]
  );

  // The grid's column widths and sort are remembered per browser and "Clear all" (which also clears the column filters) is a
  // command of its toolbar (FR-19, task 032).
  const { gridProps: gridSettingsProps, resetCommand } = useGridSettings(RECORD_INVOICES_GRID);
  const gridCommands = React.useMemo(() => [resetCommand], [resetCommand]);

  return (
    <div data-testid="record-detail-invoices">
      <div className={styles.gridHost} ref={gridHostRef}>
        <ExternalDataGrid
          configId={RECORD_INVOICES_GRID}
          dataverseClient={gridDataverseClient}
          theme={theme}
          rowSource={loadRows}
          rowSourceKey={rowSourceKey}
          onRecordOpen={handleRecordOpen}
          overrides={INVOICE_LIST_OVERRIDES}
          truncateWithTooltip
          hostCommands={gridCommands}
          {...gridSettingsProps}
          rowNoun={INVOICE_NOUN}
          emptyState={<EmptyState size="compact" heading="No invoices" description="No invoices for this record." />}
        />
      </div>
    </div>
  );
};

export const InvoicesSection: React.FC<RecordSectionContext> = ({ detail, recordId, refreshSignal, headerActions }) => {
  // No invoice lookup to this record type (a work assignment): no section and no read.
  if (!detail.invoicesBy) return null;
  // `headerActions`: whatever the config lists under `sectionActions.invoices` (Submit invoice, task 010), offered by its
  // action host exactly as in the toolbar.
  return (
    <RecordSectionCard id="invoices" actions={headerActions}>
      <InvoiceList parentAttribute={detail.invoicesBy} parentId={recordId} refreshSignal={refreshSignal} />
    </RecordSectionCard>
  );
};
