/**
 * InvoiceSubmissionOutcome — the Processing and Result screens of an invoice submission (ebilling-r1 task 051,
 * FR-18).
 *
 * Reads one submission's status through the host's `getStatus` callback, polls while the server says Received or
 * Processing, and renders the terminal answer:
 *   - Accepted: the tracking number. An Accepted invoice held for its billing terms (`view.warning`, 082c) shows ONE
 *     warning bar with the server's sentence in place of the green bar, and its badge reads "In Review" in the warning tone
 *     (082c-3b, R4 2026-11-05) instead of green "Accepted".
 *   - While Processing, the 202's provisional warning (`submittedWarning`) is a quiet caption; the terminal view drops it.
 *   - Rejected: the reason code and a report slot the host renders (`renderReport`); a placeholder until task 134.
 *   - Failed: retry guidance.
 *   - iss052: "Open invoice" (an Accepted view with an `invoiceId`) and "Open {matter|project|work assignment}" (a known
 *     `coreRecord`), each only when the host passes its callback (`onOpenInvoice`, `onOpenRecord`); without them, nothing changes.
 *
 * Everything shown comes from the server, so leaving the page and returning (the host mounts this with the same
 * submission id) shows the same answer. No SPA auth, Xrm or BFF URL import (ADR-012); Fluent v9 tokens only (ADR-021).
 */
import * as React from 'react';
import {
  makeStyles,
  tokens,
  Button,
  Text,
  Spinner,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
} from '@fluentui/react-components';
import { StatusBadge } from '../StatusBadge';
import type { StatusBadgeTone } from '../StatusBadge';
import { invoiceSubmissionErrorMessage } from './messages';
import {
  InvoiceSubmissionError,
  invoiceSubmissionInvoiceIdOf,
  invoiceSubmissionRecordOf,
  isTerminalStatus,
} from './types';
import type {
  InvoiceCoreRecordKind,
  InvoiceSubmissionRecordRef,
  InvoiceSubmissionStatusView,
  InvoiceSubmissionWarning,
} from './types';

const DEFAULT_POLL_INTERVAL_MS = 2000;

/** The caption under "Processing" when the host gives none (ISS-062): the SPA's page keeps the result for a return visit. */
export const DEFAULT_PROCESSING_NOTE = 'You can leave this page. The result will be here when you come back.';

/** The badge for a held Accepted view: the owner's existing label for the invoice's statuscode 1, as partners see it in the Invoices grid. */
const IN_REVIEW_LABEL = 'In Review';

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalM,
    width: '100%',
    minWidth: 0,
    textAlign: 'left',
  },
  header: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: tokens.spacingHorizontalS,
  },
  tracking: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalXXS,
    paddingTop: tokens.spacingVerticalS,
    paddingBottom: tokens.spacingVerticalS,
    paddingLeft: tokens.spacingHorizontalM,
    paddingRight: tokens.spacingHorizontalM,
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    overflowWrap: 'anywhere',
  },
  caption: {
    color: tokens.colorNeutralForeground3,
  },
  processing: {
    display: 'flex',
    alignItems: 'center',
    gap: tokens.spacingHorizontalS,
  },
  reportSlot: {
    paddingTop: tokens.spacingVerticalS,
    paddingBottom: tokens.spacingVerticalS,
    paddingLeft: tokens.spacingHorizontalM,
    paddingRight: tokens.spacingHorizontalM,
    borderRadius: tokens.borderRadiusMedium,
    borderTopWidth: tokens.strokeWidthThin,
    borderRightWidth: tokens.strokeWidthThin,
    borderBottomWidth: tokens.strokeWidthThin,
    borderLeftWidth: tokens.strokeWidthThin,
    borderTopStyle: 'dashed',
    borderRightStyle: 'dashed',
    borderBottomStyle: 'dashed',
    borderLeftStyle: 'dashed',
    borderTopColor: tokens.colorNeutralStroke2,
    borderRightColor: tokens.colorNeutralStroke2,
    borderBottomColor: tokens.colorNeutralStroke2,
    borderLeftColor: tokens.colorNeutralStroke2,
    color: tokens.colorNeutralForeground3,
  },
  links: {
    display: 'flex',
    flexWrap: 'wrap',
    gap: tokens.spacingHorizontalS,
  },
});

/** The noun of each core record kind, for "Open {record}". */
const RECORD_NOUN: Readonly<Record<InvoiceCoreRecordKind, string>> = {
  matter: 'matter',
  project: 'project',
  workassignment: 'work assignment',
};

export interface InvoiceSubmissionOutcomeProps {
  /** The submission to show. */
  submissionId: string;
  /** The tracking number already known (the 202 body), shown until the first status read returns. */
  trackingNumber?: string | null;
  /**
   * ebilling-r1 082c-3: the 202's PROVISIONAL warning (`InvoiceSubmissionAccepted.warning`). Shown as a quiet caption under
   * Processing and dropped as soon as a terminal status arrives: the status view's own `warning` (or none) is then
   * authoritative. Absent, null or blank renders nothing. Not kept across a reload (the resume route has no 202).
   */
  submittedWarning?: InvoiceSubmissionWarning | null;
  /** The host's status callback. */
  getStatus: (submissionId: string) => Promise<InvoiceSubmissionStatusView>;
  /** Milliseconds between status reads while the submission is still being processed. Default 2000. */
  pollIntervalMs?: number;
  /**
   * ISS-062: the caption under "Processing", which tells the user they need not wait. Default
   * {@link DEFAULT_PROCESSING_NOTE} (the SPA's page keeps the result for a return visit). A host whose users are told the
   * outcome another way (the internal wizard: the submitter's bell notification) says so here. Blank falls back to the default.
   */
  processingNote?: string;
  /**
   * The host's slot for a Rejected submission's on-screen report. Absent: a placeholder is shown (the real report
   * and PDF download arrive with task 134).
   */
  renderReport?: (status: InvoiceSubmissionStatusView) => React.ReactNode;
  /**
   * Optional (task 052): keep reading the status after a terminal answer while this returns true for it. The internal
   * host uses it for a held (blocked) submission, which is Rejected but is decided afterwards (Override / Return), so the
   * screen follows the server to Accepted instead of showing a stale Rejected. Absent: a terminal answer stops the poll.
   */
  keepPolling?: (status: InvoiceSubmissionStatusView) => boolean;
  /** Optional (task 052): extra content under the Accepted message (the internal host notes an override here). */
  renderAccepted?: (status: InvoiceSubmissionStatusView) => React.ReactNode;
  /**
   * Optional (iss048): called with every status read, so a host that shows something else about this submission (the wizard's
   * result heading and icon) follows the SAME poll instead of starting a second one. Absent: nothing changes.
   */
  onStatusChange?: (status: InvoiceSubmissionStatusView) => void;
  /**
   * Optional (iss052): opens the invoice. With it, an Accepted view whose `invoiceId` is a GUID shows "Open invoice" (the server
   * sends the id only for an invoice the caller may see). Absent: no such action, the screen is unchanged.
   */
  onOpenInvoice?: (invoiceId: string) => void;
  /**
   * Optional (iss052): opens the matter, project or work assignment the invoice was filed against. With it, any view whose
   * `coreRecord` is a known kind and a GUID shows "Open {matter|project|work assignment}". Absent: no such action.
   */
  onOpenRecord?: (record: InvoiceSubmissionRecordRef) => void;
  /**
   * Optional (iss052 fix round 1): whether the Rejected bar names the stored reason code ("Reason: {code}"). Default true (the
   * internal host, unchanged). A firm-facing host passes false: the bar then says "The invoice was rejected." and the code is
   * never shown as text (EB-D-210: a firm sees a code only with its firm-safe description, which the host's report carries).
   * Only the rendering changes; every decision that reads the code (the record-setup refusal, the result heading) is the same.
   */
  showReasonCode?: boolean;
}

/** The warning when it carries a sentence to show; null for a missing, null or blank one (nothing renders). */
export function nonBlank(warning: InvoiceSubmissionWarning | null | undefined): InvoiceSubmissionWarning | null {
  // The wire is untrusted: a non-string message (a number, null) renders nothing rather than throwing.
  return warning && typeof warning.message === 'string' && warning.message.trim() !== '' ? warning : null;
}

function toneFor(status: string | null | undefined): StatusBadgeTone {
  if (status === 'Accepted') return 'success';
  if (status === 'Rejected') return 'critical';
  if (status === 'Failed') return 'warning';
  return 'info';
}

/** A Failed submission refused by the record's ownership setup (a `record_owner_*` reason): resubmitting cannot fix it. */
export function isRecordSetupRefusal(view: InvoiceSubmissionStatusView | null | undefined): boolean {
  return (
    view?.status === 'Failed' &&
    typeof view.outcomeReasonCode === 'string' &&
    view.outcomeReasonCode.startsWith('record_owner_')
  );
}

/** Received and Processing (and a status the BFF could not name) all read as Processing. */
function labelFor(status: string | null | undefined): string {
  return isTerminalStatus(status) ? (status as string) : 'Processing';
}

export const InvoiceSubmissionOutcome: React.FC<InvoiceSubmissionOutcomeProps> = ({
  submissionId,
  trackingNumber,
  submittedWarning,
  getStatus,
  pollIntervalMs = DEFAULT_POLL_INTERVAL_MS,
  processingNote,
  renderReport,
  keepPolling,
  renderAccepted,
  onStatusChange,
  onOpenInvoice,
  onOpenRecord,
  showReasonCode = true,
}) => {
  const styles = useStyles();
  const [view, setView] = React.useState<InvoiceSubmissionStatusView | null>(null);
  // A read the server refused for good (not found / no access): polling stops and the message is shown.
  const [loadError, setLoadError] = React.useState<string | null>(null);
  // A read that failed in transit: the last known state stays on screen and polling continues.
  const [stale, setStale] = React.useState(false);

  // The latest callback, without restarting the poll when the host re-renders with a new function identity.
  const getStatusRef = React.useRef(getStatus);
  getStatusRef.current = getStatus;
  const keepPollingRef = React.useRef(keepPolling);
  keepPollingRef.current = keepPolling;
  const onStatusChangeRef = React.useRef(onStatusChange);
  onStatusChangeRef.current = onStatusChange;

  React.useEffect(() => {
    let cancelled = false;
    let timer: ReturnType<typeof setTimeout> | undefined;

    const tick = async (): Promise<void> => {
      try {
        const next = await getStatusRef.current(submissionId);
        if (cancelled) return;
        setView(next);
        onStatusChangeRef.current?.(next);
        setLoadError(null);
        setStale(false);
        if (isTerminalStatus(next.status) && !keepPollingRef.current?.(next)) return;
      } catch (err) {
        if (cancelled) return;
        if (err instanceof InvoiceSubmissionError && (err.statusCode === 403 || err.statusCode === 404)) {
          setLoadError(invoiceSubmissionErrorMessage(err));
          return;
        }
        setStale(true);
      }
      timer = setTimeout(() => void tick(), pollIntervalMs);
    };

    void tick();
    return () => {
      cancelled = true;
      if (timer !== undefined) clearTimeout(timer);
    };
  }, [submissionId, pollIntervalMs]);

  if (loadError) {
    return (
      <div className={styles.root}>
        <MessageBar intent="error" role="alert">
          <MessageBarBody>{loadError}</MessageBarBody>
        </MessageBar>
      </div>
    );
  }

  const status = view?.status ?? null;
  const tracking = view?.trackingNumber ?? trackingNumber ?? null;
  const terminal = isTerminalStatus(status);
  // 082c-3: the terminal view is authoritative. Its warning (a held Accepted invoice) replaces the green bar; with none, the invoice is not
  // held and the 202's provisional note is dropped with the Processing state it sat under. A blank message renders nothing.
  const heldWarning = status === 'Accepted' ? nonBlank(view?.warning) : null;
  const provisionalWarning = terminal ? null : nonBlank(submittedWarning);
  // 082c-3b (R4 2026-11-05): held is decided once, here, for both the badge and the held bar below. A held Accepted view reads "In Review"
  // in the warning tone; an un-held or released (overridden: no warning) Accepted view keeps the green "Accepted" badge.
  const held = heldWarning !== null;
  const badgeLabel = held ? IN_REVIEW_LABEL : labelFor(status);
  const badgeTone: StatusBadgeTone = held ? 'warning' : toneFor(status);
  // iss048: every RecordOwnershipResolver refusal (`record_owner_*`) is about the chosen record's setup, so it refuses a resubmission the
  // same way; "Submit it again" would send the firm in a loop. The reason code itself is not shown to the user.
  const recordSetupRefusal = isRecordSetupRefusal(view);
  // iss052: the links, each only when the host can open it and the server named it. No id is ever shown as text.
  const openableInvoice = onOpenInvoice ? invoiceSubmissionInvoiceIdOf(view) : null;
  const openableRecord = onOpenRecord ? invoiceSubmissionRecordOf(view) : null;

  return (
    <div className={styles.root} data-testid="invoice-submission-outcome">
      <div className={styles.header}>
        <StatusBadge label={badgeLabel} tone={badgeTone} />
        {view?.firmInvoiceNumber && (
          <Text size={200} className={styles.caption}>
            Invoice {view.firmInvoiceNumber}
          </Text>
        )}
      </div>

      {tracking && (
        <div className={styles.tracking}>
          <Text size={200} className={styles.caption}>
            Tracking number
          </Text>
          <Text size={500} weight="semibold" data-testid="invoice-tracking-number">
            {tracking}
          </Text>
        </div>
      )}

      {!terminal && (
        <div className={styles.processing} role="status">
          <Spinner size="tiny" />
          <Text size={300}>Processing</Text>
        </div>
      )}
      {!terminal && (
        <Text size={200} className={styles.caption} data-testid="invoice-submission-processing-note">
          {typeof processingNote === 'string' && processingNote.trim() !== ''
            ? processingNote
            : DEFAULT_PROCESSING_NOTE}
        </Text>
      )}
      {provisionalWarning && (
        <Text size={200} className={styles.caption} role="status" data-testid="invoice-submission-provisional-warning">
          {provisionalWarning.message}
        </Text>
      )}

      {stale && (
        <MessageBar intent="warning">
          <MessageBarBody>The latest status could not be loaded. Trying again.</MessageBarBody>
        </MessageBar>
      )}

      {heldWarning && (
        // 082c-3 (R4 item 3): ONE warning bar in place of the green Accepted bar (not stacked), in a polite status region, not an alert.
        <MessageBar intent="warning" role="status" politeness="polite" data-testid="invoice-submission-held-warning">
          <MessageBarBody>
            <MessageBarTitle>Received: on hold for review</MessageBarTitle>
            {heldWarning.message}
            {tracking ? ` Quote tracking number ${tracking} if you contact us about it.` : ''}
          </MessageBarBody>
        </MessageBar>
      )}
      {status === 'Accepted' && !held && (
        <MessageBar intent="success">
          <MessageBarBody>
            <MessageBarTitle>Accepted</MessageBarTitle>
            The invoice was accepted{tracking ? `. Quote tracking number ${tracking} if you contact us about it.` : '.'}
          </MessageBarBody>
        </MessageBar>
      )}
      {status === 'Accepted' && view && renderAccepted?.(view)}

      {status === 'Rejected' && view && (
        <>
          <MessageBar intent="error" role="alert">
            <MessageBarBody>
              <MessageBarTitle>Rejected</MessageBarTitle>
              {showReasonCode && view.outcomeReasonCode
                ? `Reason: ${view.outcomeReasonCode}`
                : 'The invoice was rejected.'}
            </MessageBarBody>
          </MessageBar>
          {renderReport ? (
            renderReport(view)
          ) : (
            <div className={styles.reportSlot} data-testid="invoice-report-placeholder">
              <Text size={200}>The detailed report for this invoice will be shown here.</Text>
            </div>
          )}
        </>
      )}

      {status === 'Failed' && (
        <MessageBar intent="warning" role="alert">
          <MessageBarBody>
            <MessageBarTitle>We could not process this invoice</MessageBarTitle>
            {recordSetupRefusal
              ? ` because of how the record you chose is set up. Submitting it again will not help until that is fixed. Contact the team${
                  tracking ? ` and quote tracking number ${tracking}` : ''
                }.`
              : `Submit it again. If it keeps failing, contact the team${
                  tracking ? ` and quote tracking number ${tracking}` : ''
                }.`}
          </MessageBarBody>
        </MessageBar>
      )}

      {(openableInvoice || openableRecord) && (
        <div className={styles.links} data-testid="invoice-submission-links">
          {openableInvoice && (
            <Button appearance="secondary" onClick={() => onOpenInvoice?.(openableInvoice)}>
              Open invoice
            </Button>
          )}
          {openableRecord && (
            <Button appearance="secondary" onClick={() => onOpenRecord?.(openableRecord)}>
              Open {RECORD_NOUN[openableRecord.kind]}
            </Button>
          )}
        </div>
      )}
    </div>
  );
};

InvoiceSubmissionOutcome.displayName = 'InvoiceSubmissionOutcome';
