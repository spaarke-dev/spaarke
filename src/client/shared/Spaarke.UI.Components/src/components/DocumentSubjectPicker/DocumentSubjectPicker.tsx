/**
 * DocumentSubjectPicker - "choose what Legal reviews": a table of the requester's uploaded files, each with the type the
 * classifier recognised, so the requester can tick the 1-3 files that are the subject of the request.
 *
 * spaarke-intake-pipeline-r1 task 021c-6 (design notes/021c-design.md section 8). Generic over the request type (ADR-012):
 * the host passes rows, the selection, the request type's name and callbacks; it fetches and classifies nothing, and it
 * never knows which request type or classifier is behind the rows.
 *
 * Behaviour:
 *   - One row per file: name, type, confidence, status. A pending row shows a spinner and cannot be ticked. An unreadable or
 *     unavailable classification shows "Couldn't classify" and can still be ticked: the server re-derives the match itself.
 *   - Ticking a row the classifier did NOT rate as the request type (`source === 'classifier'`, `matchesRequestType === false`)
 *     shows an inline warning, "Not recognised as a {type} - it will still be reviewed", and an optional "Why is this a
 *     {type}?" box (at most {@link MAX_REASON_LENGTH} characters). The tick itself is the acknowledgement; there is no dialog.
 *   - A row the request type's review cannot read (`reviewable === false`, for example an NDA that is not a .docx) cannot be
 *     ticked and is never pre-ticked; it shows {@link DocumentSubjectPickerProps.notReviewableMessage} (task 021 review).
 *   - A tick beyond `maxSelected` is refused with a message; the selection is unchanged.
 *   - The selection is controlled. Pre-ticking the rows the classifier suggested is the host's job at the moment each
 *     classification settles (a picker that pre-ticked on mount would undo the requester's choice when the step is revisited):
 *     {@link applySuggestedSelection} is that rule, exported for hosts.
 *
 * Fluent v9 only, design tokens only (ADR-021). Main barrel only: not exported from `pcf-safe`.
 */
import * as React from 'react';
import {
  Badge,
  Button,
  Field,
  MessageBar,
  MessageBarBody,
  Spinner,
  Table,
  TableBody,
  TableCell,
  TableCellLayout,
  TableHeader,
  TableHeaderCell,
  TableRow,
  TableSelectionCell,
  Text,
  Textarea,
  makeStyles,
  tokens,
  useTableFeatures,
  useTableSelection,
  createTableColumn,
} from '@fluentui/react-components';

// ---------------------------------------------------------------------------
// Public types
// ---------------------------------------------------------------------------

/**
 * Longest "Why is this a {type}?" text the picker accepts: the submit route's limit, which is what the server stores
 * (`IntakeRunState.MaxStoredAssertionReasonLength`), so a note the picker allows is never cut. It is measured as
 * {@link storedReasonLength}, not as the text's own length.
 */
export const MAX_REASON_LENGTH = 150;

/**
 * The length of a note as the server stores and limits it: the trimmed text's JSON string form without the quotes
 * (`IntakeRunState.StoredReasonLength`). An apostrophe, `&` or non-ASCII letter counts 1; a quote, a backslash or a line break counts 2;
 * a character outside the Basic Multilingual Plane (an emoji) counts 12, because the server's encoder writes it as two six-character
 * escapes where `JSON.stringify` keeps its two UTF-16 units. A lone surrogate or U+2028/2029 may still differ; the server is the
 * authority, and a note it refuses gets the usual "choose documents and notes" refusal.
 */
export function storedReasonLength(text: string): number {
  const trimmed = text.trim();
  // A character outside the BMP is two UTF-16 units but one code point, so the difference counts those characters.
  const astral = trimmed.length - Array.from(trimmed).length;
  return JSON.stringify(trimmed).length - 2 + 10 * astral;
}

/** The longest prefix of `text` whose {@link storedReasonLength} is at most {@link MAX_REASON_LENGTH}; never splits a surrogate pair. */
export function fitReason(text: string): string {
  let end = Math.min(text.length, MAX_REASON_LENGTH);
  const cut = (n: number) => {
    const high = n > 0 && n < text.length && text.charCodeAt(n - 1) >= 0xd800 && text.charCodeAt(n - 1) <= 0xdbff;
    return high ? n - 1 : n;
  };
  end = cut(end);
  while (end > 0 && storedReasonLength(text.slice(0, end)) > MAX_REASON_LENGTH) {
    end = cut(end - 1);
  }
  return text.slice(0, end);
}

/** Default for {@link DocumentSubjectPickerProps.notReviewableMessage}: the one file rule a review has today (NDA: .docx only). */
export const DEFAULT_NOT_REVIEWABLE_MESSAGE = 'Only Word (.docx) files can be reviewed';

/** Default for {@link DocumentSubjectPickerProps.maxSelected} (the run's `MaxSubjectsPerRun`). */
export const DEFAULT_MAX_SELECTED = 3;

/**
 * Where a row is in classification.
 *   - `pending`      - being checked; not tickable.
 *   - `classified`   - the classifier answered; `typeLabel`, `confidence` and `matchesRequestType` describe the answer.
 *   - `unreadable`   - the file could not be read (for example a scan); shown as "Couldn't classify".
 *   - `unavailable`  - the classifier could not answer (timeout, error); shown as "Couldn't classify".
 *   - `failed`       - the file never reached the server; `message` says why, and `onRetry` (when given) offers a retry.
 */
export type DocumentSubjectRowStatus = 'pending' | 'classified' | 'unreadable' | 'unavailable' | 'failed';

/** What decided the row's type: a document classifier, or only the file's generic profile (nothing is pre-ticked then). */
export type DocumentSubjectRowSource = 'classifier' | 'profile';

export interface DocumentSubjectRow {
  /** Stable id of the row. The selection and the reasons are keyed by it. */
  documentId: string;
  fileName: string;
  status: DocumentSubjectRowStatus;
  /** The recognised type's display name, or null. */
  typeLabel: string | null;
  /** 0..1, or null when there is none. */
  confidence: number | null;
  /** The document is the request type, as the classifier rated it. Meaningful for `source === 'classifier'`. */
  matchesRequestType: boolean;
  /** The classifier suggests ticking this row. */
  suggested: boolean;
  source: DocumentSubjectRowSource;
  /**
   * The request type's review can read this file's format (the classification route's `reviewable`). False: the row cannot be
   * ticked and is never pre-ticked. Use true when it is not known (a pending, failed or unanswered row): the server decides on submit.
   */
  reviewable: boolean;
  /** `failed` rows: the text to show. */
  message?: string;
}

export interface DocumentSubjectPickerProps {
  rows: readonly DocumentSubjectRow[];
  /** The ticked rows' `documentId`s. */
  selectedIds: readonly string[];
  /** Replaces the selection. Called with the new full selection; not called for a refused tick. */
  onSelectionChange: (selectedIds: string[]) => void;
  /** The requester's "why is this a {type}?" text per `documentId` (only rows with a warning show a box). */
  reasons: Readonly<Record<string, string>>;
  onReasonChange: (documentId: string, reason: string) => void;
  /** The request type in running text, lower case, e.g. "non-disclosure agreement": "Not recognised as a {label}". */
  requestTypeLabel: string;
  /** Most rows that can be ticked. Default {@link DEFAULT_MAX_SELECTED}. */
  maxSelected?: number;
  /** Retry for a `failed` row; omitted = no Retry button. */
  onRetry?: (documentId: string) => void;
  /** Disables every control (for example while submitting). */
  disabled?: boolean;
  /** Shown on a row that is not `reviewable`. Default {@link DEFAULT_NOT_REVIEWABLE_MESSAGE}. */
  notReviewableMessage?: string;
}

// ---------------------------------------------------------------------------
// Pure rules (exported for hosts and tests)
// ---------------------------------------------------------------------------

/** A row that can be ticked: it has settled, reached the server, and the request type's review can read it. */
export const isRowSelectable = (row: DocumentSubjectRow): boolean =>
  row.status !== 'pending' && row.status !== 'failed' && row.reviewable;

/** A settled row the request type's review cannot read: shown with the not-reviewable message instead of its status. */
const isNotReviewable = (row: DocumentSubjectRow): boolean =>
  row.status !== 'pending' && row.status !== 'failed' && !row.reviewable;

/** A row is settled when nothing more will change it without a retry: every status but `pending`. */
export const isRowSettled = (row: DocumentSubjectRow): boolean => row.status !== 'pending';

/** Ticking this row warrants the "not recognised" warning and the optional reason box. */
export const needsAssertion = (row: DocumentSubjectRow): boolean =>
  row.source === 'classifier' && !row.matchesRequestType && isRowSelectable(row);

/**
 * The selection after a row settles: `current` plus the row when it is suggested and there is room. Never removes a tick and
 * never exceeds `maxSelected`. Returns `current` itself when nothing changes.
 */
export function applySuggestedSelection(
  current: readonly string[],
  row: DocumentSubjectRow,
  maxSelected: number = DEFAULT_MAX_SELECTED
): readonly string[] {
  if (!row.suggested || !isRowSelectable(row)) return current;
  if (current.includes(row.documentId) || current.length >= maxSelected) return current;
  return [...current, row.documentId];
}

const formatConfidence = (c: number | null): string => (c === null ? '—' : `${Math.round(c * 100)}%`);

// ---------------------------------------------------------------------------
// Styles
// ---------------------------------------------------------------------------

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalS },
  noteRow: {
    // A full-width row under a ticked file: Fluent's Table rows are flex containers, so one cell takes the whole width.
    flexDirection: 'column',
    alignItems: 'stretch',
    height: 'auto',
    minHeight: 'auto',
    paddingBottom: tokens.spacingVerticalS,
  },
  noteCell: {
    flexBasis: '100%',
    flexGrow: 1,
    flexDirection: 'column',
    alignItems: 'stretch',
    rowGap: tokens.spacingVerticalS,
    paddingLeft: tokens.spacingHorizontalXXL,
  },
  muted: { color: tokens.colorNeutralForeground3 },
  statusCell: { columnGap: tokens.spacingHorizontalS },
  count: { color: tokens.colorNeutralForeground3 },
});

// ---------------------------------------------------------------------------
// Component
// ---------------------------------------------------------------------------

export const DocumentSubjectPicker: React.FC<DocumentSubjectPickerProps> = ({
  rows,
  selectedIds,
  onSelectionChange,
  reasons,
  onReasonChange,
  requestTypeLabel,
  maxSelected = DEFAULT_MAX_SELECTED,
  onRetry,
  disabled = false,
  notReviewableMessage = DEFAULT_NOT_REVIEWABLE_MESSAGE,
}) => {
  const styles = useStyles();
  const [limitMessage, setLimitMessage] = React.useState<string | null>(null);

  const rowList = React.useMemo(() => [...rows], [rows]);
  const rowById = React.useMemo(() => new Map(rowList.map(r => [r.documentId, r])), [rowList]);
  // Only ticked rows that still exist and can be ticked count (a retry can replace a row).
  const selected = React.useMemo(() => new Set(selectedIds.filter(id => rowById.has(id))), [selectedIds, rowById]);

  const columns = React.useMemo(
    () => [
      createTableColumn<DocumentSubjectRow>({ columnId: 'file' }),
      createTableColumn<DocumentSubjectRow>({ columnId: 'type' }),
      createTableColumn<DocumentSubjectRow>({ columnId: 'confidence' }),
      createTableColumn<DocumentSubjectRow>({ columnId: 'status' }),
    ],
    []
  );

  const { getRows, selection } = useTableFeatures<DocumentSubjectRow>(
    { columns, items: rowList, getRowId: item => item.documentId },
    [
      useTableSelection({
        selectionMode: 'multiselect',
        selectedItems: selected,
        onSelectionChange: (_e, data) => {
          const next = [...data.selectedItems].map(String);
          // Only ticks the picker allows reach here; a refused tick leaves the selection as it was.
          const added = next.filter(id => !selected.has(id));
          const blockedAdd = added.some(id => {
            const r = rowById.get(id);
            return !r || !isRowSelectable(r);
          });
          if (blockedAdd) return;
          if (next.length > maxSelected) {
            setLimitMessage(
              `You can choose up to ${maxSelected} document${maxSelected === 1 ? '' : 's'}. Untick one to choose another.`
            );
            return;
          }
          setLimitMessage(null);
          onSelectionChange(next);
        },
      }),
    ]
  );

  const tableRows = getRows();

  return (
    <div className={styles.root} data-testid="document-subject-picker">
      <Text className={styles.count}>
        {selected.size} of {maxSelected} selected
      </Text>
      {limitMessage && (
        <MessageBar intent="warning" role="status">
          <MessageBarBody>{limitMessage}</MessageBarBody>
        </MessageBar>
      )}
      <Table aria-label="Documents to review" size="small">
        <TableHeader>
          <TableRow>
            <TableSelectionCell type="checkbox" invisible />
            <TableHeaderCell>File</TableHeaderCell>
            <TableHeaderCell>Type</TableHeaderCell>
            <TableHeaderCell>Confidence</TableHeaderCell>
            <TableHeaderCell>Status</TableHeaderCell>
          </TableRow>
        </TableHeader>
        <TableBody>
          {tableRows.map(({ item: row, rowId }) => {
            const ticked = selected.has(row.documentId);
            const selectable = isRowSelectable(row) && !disabled;
            const showNote = ticked && needsAssertion(row);
            return (
              <React.Fragment key={row.documentId}>
                <TableRow aria-selected={ticked}>
                  <TableSelectionCell
                    type="checkbox"
                    checked={ticked}
                    checkboxIndicator={{ 'aria-label': `Choose ${row.fileName}`, disabled: !selectable }}
                    onClick={e => selection.toggleRow(e, rowId)}
                    onKeyDown={e => {
                      if (e.key === ' ' || e.key === 'Enter') {
                        e.preventDefault();
                        selection.toggleRow(e, rowId);
                      }
                    }}
                  />
                  <TableCell>
                    <TableCellLayout truncate title={row.fileName}>
                      {row.fileName}
                    </TableCellLayout>
                  </TableCell>
                  <TableCell>
                    <TableCellLayout>
                      {row.status === 'classified' && row.typeLabel ? (
                        row.typeLabel
                      ) : (
                        <span className={styles.muted}>—</span>
                      )}
                    </TableCellLayout>
                  </TableCell>
                  <TableCell>
                    <TableCellLayout>
                      {row.status === 'classified' ? (
                        formatConfidence(row.confidence)
                      ) : (
                        <span className={styles.muted}>—</span>
                      )}
                    </TableCellLayout>
                  </TableCell>
                  <TableCell>
                    <TableCellLayout className={styles.statusCell}>
                      {isNotReviewable(row) ? (
                        <>
                          <Badge appearance="tint" color="warning">
                            Can’t be reviewed
                          </Badge>
                          <Text size={200}>{notReviewableMessage}</Text>
                        </>
                      ) : (
                        <RowStatus row={row} onRetry={disabled ? undefined : onRetry} />
                      )}
                    </TableCellLayout>
                  </TableCell>
                </TableRow>
                {showNote && (
                  <TableRow className={styles.noteRow} appearance="none" data-testid={`assertion-${row.documentId}`}>
                    <TableCell className={styles.noteCell}>
                      <MessageBar intent="warning">
                        <MessageBarBody>
                          Not recognised as a {requestTypeLabel} — it will still be reviewed
                        </MessageBarBody>
                      </MessageBar>
                      <Field
                        label={`Why is this a ${requestTypeLabel}? (optional)`}
                        hint={`${storedReasonLength(reasons[row.documentId] ?? '')} / ${MAX_REASON_LENGTH}`}
                      >
                        <Textarea
                          resize="vertical"
                          rows={2}
                          disabled={disabled}
                          maxLength={MAX_REASON_LENGTH}
                          value={reasons[row.documentId] ?? ''}
                          onChange={(_e, d) => onReasonChange(row.documentId, fitReason(d.value))}
                        />
                      </Field>
                    </TableCell>
                  </TableRow>
                )}
              </React.Fragment>
            );
          })}
        </TableBody>
      </Table>
    </div>
  );
};

/** The status cell of one row. */
const RowStatus: React.FC<{ row: DocumentSubjectRow; onRetry?: (documentId: string) => void }> = ({ row, onRetry }) => {
  switch (row.status) {
    case 'pending':
      return <Spinner size="extra-tiny" label="Checking…" labelPosition="after" />;
    case 'unreadable':
    case 'unavailable':
      return (
        <Badge appearance="tint" color="warning">
          Couldn’t classify
        </Badge>
      );
    case 'failed':
      return (
        <>
          <Badge appearance="tint" color="danger">
            Not added
          </Badge>
          <Text size={200}>{row.message ?? 'The file could not be added.'}</Text>
          {onRetry && (
            <Button size="small" appearance="subtle" onClick={() => onRetry(row.documentId)}>
              Retry
            </Button>
          )}
        </>
      );
    default:
      return row.suggested ? (
        <Badge appearance="tint" color="success">
          Suggested
        </Badge>
      ) : (
        <Badge appearance="tint" color="informative">
          Checked
        </Badge>
      );
  }
};

export default DocumentSubjectPicker;
