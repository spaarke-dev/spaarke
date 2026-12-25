/**
 * InvoiceFilesList — the Invoice record's read-only Files list (spec FR-13; R4 task 021; the list is the shared grid since
 * R4 D-25, #2960).
 *
 * Over ebilling's `GET /api/v1/external/invoices/{id}/files` and `.../files/{fileId}/content` (contract cited in
 * `web-api-client.ts`). It lists and downloads only: it renders no Upload, no Version history and no Delete.
 *
 * THE GRID. `<ExternalDataGrid configId={INVOICE_FILES_GRID}>`: the columns (File, Size, Added, Status), their fixed widths,
 * resize, ellipsis with a tooltip, the loading and empty states and sort come from the "External invoice files" grid
 * configuration (`config/external-invoice-files.gridconfiguration.json`; its id must be in the BFF's
 * `OutsideCounselGridConfigurationIds`). The rows are the files route's DTOs (the grid's `rowSource` is that read) and have
 * no Dataverse module, so their column metadata is the host's (`api/hostGridMetadata.ts`).
 *
 * ROW STATES (the list's `scanStatus`):
 *   - `Clean` and `NotScanned` are served: a Download row action (and the file name) saves the bytes (`bffApiBlob`, never a
 *     signed URL, Graph or an SPE pointer) as the row's `fileName`, because the content route sends no Content-Disposition name.
 *   - `Checking` (the malware scan has no verdict yet) shows "Checking file…" in the Status cell and no Download. Any value the
 *     SPA does not know is treated the same way (hide, don't guess).
 *   - There is no failed state: the BFF omits a malicious file from the list.
 *   - A content read that answers 409 `file_scan_pending` (the scan state changed after the list was read) turns the row
 *     into "Checking file…" and tells the user (the list is read again with that file marked); a later Refresh re-reads it.
 *
 * LIST FAILURES say what the status means: 404 (an invoice the caller cannot see, or no files route), 403 (the workforce
 * role ceiling), 503 (a retryable fault) and anything else (retryable). 503 and the generic failure offer Retry. A 503
 * `ebilling.disabled` (the kill switch both routes sit behind; off by default outside dev) is not an outage: one neutral
 * line and no Retry, on the list and on a content read alike. The message replaces the grid. Download failures reuse
 * DocumentLibrary's texts (`downloadFailureMessage`).
 *
 * ADR-021: Fluent v9 semantic tokens only. The shared `EmptyState` shows an invoice with no files.
 */
import * as React from 'react';
import { Button, MessageBar, MessageBarBody, Text, makeStyles, tokens } from '@fluentui/react-components';
import { ArrowDownloadRegular, DocumentRegular } from '@fluentui/react-icons';
import { TruncatedCellText } from '@spaarke/ui-components/components/DataGrid/TruncatedCellText';
import { EmptyState } from '@spaarke/ui-components/components/EmptyState';
import {
  getInvoiceFileContent,
  getInvoiceFiles,
  invoiceFileDisplayName,
  invoiceFileSaveName,
  isFileScanPendingError,
  isInvoiceFilesDisabledError,
  type InvoiceFileItem,
} from '../../../api/web-api-client';
import { gridDataverseClient } from '../../../services/gridDataverseClient';
import { ApiError } from '../../../types';
import { ExternalDataGrid } from '../../../widgets/ExternalDataGrid';
import { useAmbientTheme } from '../../../widgets/useAmbientTheme';
import { useGridSettings } from '../../../widgets/useGridSettings';
import {
  downloadFailureLogText,
  downloadFailureMessage,
  formatDate,
  formatFileSize,
  saveBlobAs,
} from '../../DocumentLibrary';

/**
 * The `sprk_gridconfiguration` record the invoice Files list renders with ("External invoice files": File, Size, Added,
 * Status; `config/external-invoice-files.gridconfiguration.json`). The ONE place the SPA names it.
 */
export const INVOICE_FILES_GRID = '885658af-2ab9-4bd2-be7b-df002ca214b8';

/** The grid's props read off the wrapper (`typeof` is the one non-JSX use the grid guard allows). */
type FilesRowSource = NonNullable<React.ComponentProps<typeof ExternalDataGrid>['rowSource']>;
type FilesRecordOpen = NonNullable<React.ComponentProps<typeof ExternalDataGrid>['onRecordOpen']>;
type FilesRecordAction = NonNullable<React.ComponentProps<typeof ExternalDataGrid>['onRecordAction']>;

/** The grid's noun for its rows. */
const FILE_NOUN = { one: 'file', other: 'files' } as const;

const ACTION_DOWNLOAD = 'download';

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
    minWidth: 0,
  },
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

/** Which file states are served: only a scan verdict the BFF serves offers Download (anything else is "Checking"). */
function isServed(file: InvoiceFileItem): boolean {
  return file.scanStatus === 'Clean' || file.scanStatus === 'NotScanned';
}

/** What the Status column shows for a file that is not served; the sort label of a served file (whose cell is blank). */
const CHECKING_TEXT = 'Checking file…';
const READY_SORT_LABEL = 'Ready';

/**
 * A file as a grid row: the route's own members, the name it is shown under, `served` (the Download gate), and the Status label
 * in `@formattedValues` so a sort of the Status column orders by what the column says ("Checking file…" before the served
 * files, which share one label), not by the raw scan codes (Clean and NotScanned are both served).
 */
function fileGridRowOf(file: InvoiceFileItem, checking: ReadonlySet<string>): Record<string, unknown> {
  const served = isServed(file) && !checking.has(file.id);
  return {
    ...file,
    fileName: invoiceFileDisplayName(file),
    served,
    '@formattedValues': { scanStatus: served ? READY_SORT_LABEL : CHECKING_TEXT },
  };
}

/** Host renderers: the size and date as this list always showed them, and "Checking file…" where there is no Download. */
const FILE_LIST_OVERRIDES = {
  columnRenderers: {
    sizeBytes: (_value: unknown, row: Record<string, unknown>) => (
      <div data-testid="invoice-file-size">
        <TruncatedCellText text={formatFileSize(row.sizeBytes as number | null | undefined)} />
      </div>
    ),
    createdOn: (_value: unknown, row: Record<string, unknown>) => (
      <div data-testid="invoice-file-date">
        <TruncatedCellText text={formatDate(row.createdOn as string | null | undefined)} />
      </div>
    ),
    scanStatus: (_value: unknown, row: Record<string, unknown>) =>
      row.served === true ? null : (
        <div data-testid="invoice-file-checking">
          <TruncatedCellText text={CHECKING_TEXT} />
        </div>
      ),
  },
};

type LoadFailure = { status: number | undefined; disabled: boolean };

const INVOICE_FILES_DISABLED_TEXT = "Invoice files aren't available.";

/** Said when a click meets a file whose scan has no verdict yet (the name link is always a link in the grid), and on a 409. */
export const FILE_CHECKING_NOTICE = 'This file is still being checked. Try again in a few minutes.';

/** What the grid's own banner says if it ever shows one (the list shows the status-specific message itself). */
const LIST_LOAD_FAILED = "This invoice's files couldn't be loaded. Please try again.";

/** What a failed list read says, by status (never the server's detail text). `retry` marks the states worth retrying. */
export function filesListFailure(status: number | undefined, disabled = false): { message: string; retry: boolean } {
  // The eBilling kill switch is off for this environment: not an outage, so one neutral line and no Retry.
  if (disabled) return { message: INVOICE_FILES_DISABLED_TEXT, retry: false };
  if (status === 404) return { message: "This invoice's files aren't available.", retry: false };
  if (status === 403) return { message: "You don't have access to this invoice's files.", retry: false };
  if (status === 503)
    return { message: "This invoice's files couldn't be loaded just now. Please try again.", retry: true };
  return { message: "This invoice's files couldn't be loaded. Please try again.", retry: true };
}

export interface InvoiceFilesListProps {
  invoiceId: string;
}

export const InvoiceFilesList: React.FC<InvoiceFilesListProps> = ({ invoiceId }) => {
  const styles = useStyles();
  const theme = useAmbientTheme();
  const [failure, setFailure] = React.useState<LoadFailure | null>(null);
  const [attempt, setAttempt] = React.useState(0);
  // Bumped when a content read answers 409 `file_scan_pending`: the grid re-reads, with that file marked "Checking".
  const [reloadSeq, setReloadSeq] = React.useState(0);
  // Files whose content answered 409 `file_scan_pending` after the list said they were served.
  const checkingIds = React.useRef<Set<string>>(new Set());
  // The files the last read returned, by id (a download needs the route's own name and content type, not the shown name).
  const filesById = React.useRef<Map<string, InvoiceFileItem>>(new Map());
  const [notice, setNotice] = React.useState<string | null>(null);
  // Each notice is a new message bar (keyed by this count): a second click on the same Checking file shows the same text, and
  // only a bar that mounts again is announced again.
  const [noticeSeq, setNoticeSeq] = React.useState(0);
  const showNotice = React.useCallback((text: string) => {
    setNotice(text);
    setNoticeSeq(n => n + 1);
  }, []);
  // A second click while the bytes are on their way starts nothing; the status line says so (`waitHint`).
  const downloading = React.useRef(false);
  const [downloadingName, setDownloadingName] = React.useState<string | null>(null);
  const [waitHint, setWaitHint] = React.useState(false);

  // A new invoice, or Retry, starts clean (a Refresh remounts the list: `FilesSection` keys it).
  React.useEffect(() => {
    checkingIds.current = new Set();
    setFailure(null);
    setNotice(null);
  }, [invoiceId, attempt]);

  const loadRows = React.useCallback<FilesRowSource>(
    async ({ signal }) => {
      try {
        const files = await getInvoiceFiles(invoiceId);
        if (!signal.aborted) {
          filesById.current = new Map(files.map(f => [f.id, f]));
          setFailure(null);
        }
        return { rows: files.map(f => fileGridRowOf(f, checkingIds.current)), hasMore: false };
      } catch (err) {
        console.error(`[InvoiceFilesList] Files list failed: ${downloadFailureLogText(err)}`);
        if (!signal.aborted) {
          setFailure({
            status: err instanceof ApiError ? err.statusCode : undefined,
            disabled: isInvoiceFilesDisabledError(err),
          });
        }
        throw new Error(LIST_LOAD_FAILED);
      }
    },
    [invoiceId]
  );
  const rowSourceKey = `${invoiceId}:${attempt}:${reloadSeq}`;

  const download = React.useCallback(
    async (fileId: string) => {
      const file = filesById.current.get(fileId);
      if (!file) return;
      if (downloading.current) {
        // Not swallowed in silence: the status line says a download is already running.
        setWaitHint(true);
        return;
      }
      downloading.current = true;
      setDownloadingName(invoiceFileDisplayName(file));
      setWaitHint(false);
      setNotice(null);
      try {
        saveBlobAs(await getInvoiceFileContent(invoiceId, file.id), invoiceFileSaveName(file));
      } catch (err) {
        if (isFileScanPendingError(err)) {
          checkingIds.current.add(file.id);
          showNotice(FILE_CHECKING_NOTICE);
          setReloadSeq(n => n + 1);
        } else if (isInvoiceFilesDisabledError(err)) {
          showNotice(INVOICE_FILES_DISABLED_TEXT);
        } else {
          console.error(`[InvoiceFilesList] Download failed for file ${file.id}: ${downloadFailureLogText(err)}`);
          showNotice(downloadFailureMessage(err));
        }
      } finally {
        downloading.current = false;
        setDownloadingName(null);
        setWaitHint(false);
      }
    },
    [invoiceId, showNotice]
  );

  // Hide, don't disable: Download is on a row only while the file is served (a Checking file offers none).
  const rowActions = React.useMemo(
    () => [
      {
        id: ACTION_DOWNLOAD,
        label: 'Download',
        ariaLabel: (row: Record<string, unknown>) => (row.fileName ? `Download ${String(row.fileName)}` : 'Download'),
        icon: <ArrowDownloadRegular />,
        isVisible: (row: Record<string, unknown>) => row.served === true,
      },
    ],
    []
  );

  const handleRecordAction = React.useCallback<FilesRecordAction>(
    (actionId, fileId) => {
      if (actionId === ACTION_DOWNLOAD) void download(fileId);
    },
    [download]
  );

  // The name is the grid's primary-name link, drawn as a link on every row. A file has no record to open, so its name does what
  // the row's Download does (the same route and errors) while the file is served; on a file that is being checked (or one whose
  // scan status is unknown) it says so, instead of doing nothing.
  const handleRecordOpen = React.useCallback<FilesRecordOpen>(
    (fileId, row) => {
      if (row?.served === true) void download(fileId);
      else showNotice(FILE_CHECKING_NOTICE);
    },
    [download, showNotice]
  );

  // The grid's column widths and sort are remembered per browser and "Clear all" (which also clears the column filters) is a command of its toolbar (FR-19, task 032).
  const { gridProps: gridSettingsProps, resetCommand } = useGridSettings(INVOICE_FILES_GRID);
  const gridCommands = React.useMemo(() => [resetCommand], [resetCommand]);

  if (failure) {
    const message = filesListFailure(failure.status, failure.disabled);
    return (
      <div className={styles.root} data-testid="record-detail-files">
        {notice && (
          <MessageBar key={noticeSeq} intent="warning" data-testid="invoice-files-notice">
            <MessageBarBody>{notice}</MessageBarBody>
          </MessageBar>
        )}
        <MessageBar intent="error" data-testid="invoice-files-error">
          <MessageBarBody>{message.message}</MessageBarBody>
        </MessageBar>
        {message.retry && (
          <div>
            <Button appearance="secondary" size="small" onClick={() => setAttempt(n => n + 1)}>
              Retry
            </Button>
          </div>
        )}
      </div>
    );
  }

  return (
    <div className={styles.root} data-testid="record-detail-files">
      {notice && (
        <MessageBar key={noticeSeq} intent="warning" data-testid="invoice-files-notice">
          <MessageBarBody>{notice}</MessageBarBody>
        </MessageBar>
      )}
      {/* Always in the page, so a screen reader announces the text when it appears. */}
      <div role="status" aria-live="polite" data-testid="invoice-files-status">
        {downloadingName && (
          <Text size={200}>
            {waitHint
              ? `Downloading ${downloadingName}… Wait for it to finish before starting another download.`
              : `Downloading ${downloadingName}…`}
          </Text>
        )}
      </div>
      <div className={styles.gridHost}>
        <ExternalDataGrid
          configId={INVOICE_FILES_GRID}
          dataverseClient={gridDataverseClient}
          theme={theme}
          rowSource={loadRows}
          rowSourceKey={rowSourceKey}
          rowActions={rowActions}
          onRecordAction={handleRecordAction}
          onRecordOpen={handleRecordOpen}
          overrides={FILE_LIST_OVERRIDES}
          truncateWithTooltip
          hostCommands={gridCommands}
          {...gridSettingsProps}
          rowNoun={FILE_NOUN}
          emptyState={
            <EmptyState
              size="compact"
              icon={<DocumentRegular />}
              heading="No files"
              description="No files have been submitted for this invoice."
            />
          }
        />
      </div>
    </div>
  );
};
