/**
 * CreateInvoiceWizard.tsx
 * The internal "Create invoice" wizard (ebilling-r1 task 052; FR-19, D-19, D-24, D-91, ADR-002).
 *
 * It is the shared `InvoiceSubmissionWizard` (task 051) mounted against the INTERNAL submission routes (task 044): the user chooses
 * the core record (matter, project or work assignment) and, where the record has more than one linked firm, the firm; uploads the
 * invoice PDF; gives the firm invoice number (D-91); and sees the server's result (Processing, then Accepted with the tracking number,
 * or Rejected). The server creates the invoice. No code here creates `sprk_invoice` or `sprk_invoicesubmission` (FR-17): the client
 * previews and calls the server only.
 *
 * A submission the rejection rule would reject is held, not lost (D-101). The result screen then shows the findings and, per the
 * SERVER's own answer (task 105), Override (the eBilling Override privilege, a mandatory reason) and Return to firm
 * (`BlockedSubmissionPanel`).
 *
 * The follow-on cards the earlier wizard offered (Send Email / Add To Do / Assign Work, bound to the new invoice) are gone: the
 * invoice is created asynchronously by the server after processing, so its id is not known when the wizard finishes.
 *
 * Dependencies are injected via props (no solution-specific imports, ADR-012):
 *   - dataService: IDataService, Dataverse READS for the record picker
 *   - authenticatedFetch / bffBaseUrl: the BFF transport
 *
 * Default export enables React.lazy() dynamic import (same pattern as CreateEventWizard).
 *
 * @see InvoiceSubmission/InvoiceSubmissionWizard.tsx — the shared flow
 * @see internalInvoiceSubmission.ts — the adapter onto the internal routes
 * @see BlockedSubmissionPanel.tsx — findings, Override, Return to firm
 */
import * as React from 'react';
import {
  Button,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  Spinner,
  Text,
  tokens,
} from '@fluentui/react-components';

import { InvoiceSubmissionWizard } from '../InvoiceSubmission';
import type { InvoiceCorrectionTarget, InvoiceSubmissionStatusView } from '../InvoiceSubmission';
import type { IDataService, INavigationService } from '../../types/serviceInterfaces';
import type { AssociationResult } from '../AssociateToStep/types';

import { BlockedSubmissionPanel } from './BlockedSubmissionPanel';
import {
  OVERRIDDEN_REASON_CODE,
  correctionPrefillErrorMessage,
  correctionTargetFromPrefill,
  createInternalInvoiceSubmission,
  createInvoiceFirmLookup,
  createInvoiceRecordLookup,
  isBlockedStatus,
  resolveInitialInvoiceRecord,
} from './internalInvoiceSubmission';
import type { InternalInvoiceSubmission } from './internalInvoiceSubmission';

// ---------------------------------------------------------------------------
// Props
// ---------------------------------------------------------------------------

export interface ICreateInvoiceWizardProps {
  /** Whether the wizard dialog is open. */
  open: boolean;
  /** Called when the wizard is closed/cancelled, and on Done. */
  onClose: () => void;
  /** IDataService: Dataverse reads for the record picker. The wizard writes nothing to Dataverse. */
  dataService: IDataService;
  /** When true, hides the title bar (Dataverse modal provides chrome). */
  embedded?: boolean;
  /** MSAL-backed authenticated fetch function for the BFF routes. Required: without it the wizard says it is unavailable. */
  authenticatedFetch?: typeof fetch;
  /** BFF API base URL. Required, like `authenticatedFetch`. */
  bffBaseUrl?: string;
  /**
   * Optional pre-filled record (a matter, project or work assignment the wizard was launched from). The Record step starts with it
   * chosen, unless `lockAssociation` is also `true`.
   */
  initialAssociation?: AssociationResult;
  /**
   * When `true` and `initialAssociation` names a core record, only that record is offered (a launch from a record form or a visual).
   * Defaults to `false`.
   */
  lockAssociation?: boolean;
  /**
   * ebilling-r1 def071, def073: the host's navigation service. With it the Record step is ONLY a "Choose a record" button that picks a
   * matter, project or work assignment with the Dataverse lookup (the record list is not read), and "Add a law firm…" chooses the firm
   * with the same side-pane lookup over the law firms. A host passes it only when its frame can actually open a lookup (the in-app host
   * checks `Xrm.Utility.lookupObjects`; this component never touches Xrm, ADR-012). Absent: the Record step is the list, and the firm is
   * chosen from the search list. The Record step is not used by a locked or corrected launch; the firm lookup is.
   */
  navigationService?: INavigationService;
  /** The app-shell `--sprk-ui-scale` (the in-app host passes it), forwarded to the wizard's modal when not embedded. */
  uiScale?: number;
  /**
   * ebilling-r1 095f-2e2b: the invoice this submission REPLACES (a corrected invoice, launched from Invoice Review). The wizard reads the
   * invoice's correction prefill (the firm invoice number, record and firm are the invoice's own), asks for a required note, and posts
   * a Correction. Absent: the wizard is exactly the new-invoice wizard (`initialAssociation` / `lockAssociation` apply only then). When it
   * is not a GUID, or the server says the invoice cannot be corrected, the wizard shows the plain reason and a Close button instead.
   */
  correctionInvoiceId?: string;
}

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

type CorrectionState =
  | { kind: 'loading' }
  | { kind: 'refused'; message: string; canRetry: boolean }
  | { kind: 'ready'; target: InvoiceCorrectionTarget };

interface ICorrectionHostProps {
  open: boolean;
  embedded?: boolean;
  invoiceId: string;
  client: InternalInvoiceSubmission;
  onClose: () => void;
  renderReport: (status: InvoiceSubmissionStatusView) => React.ReactNode;
  renderAccepted: (status: InvoiceSubmissionStatusView) => React.ReactNode;
}

/**
 * The corrected-invoice launch: reads the correction prefill, then mounts the shared wizard with `correction`. Its own component so the
 * new-invoice path above keeps its hooks and markup exactly.
 */
const CorrectionHost: React.FC<ICorrectionHostProps> = ({
  open,
  embedded,
  invoiceId,
  client,
  onClose,
  renderReport,
  renderAccepted,
}) => {
  const [state, setState] = React.useState<CorrectionState>({ kind: 'loading' });
  const [attempt, setAttempt] = React.useState(0);

  React.useEffect(() => {
    if (!GUID.test(invoiceId)) {
      setState({
        kind: 'refused',
        message: 'The invoice to correct could not be identified. Close this and open it again from the invoice.',
        canRetry: false,
      });
      return undefined;
    }
    let cancelled = false;
    setState({ kind: 'loading' });
    client
      .loadCorrectionPrefill(invoiceId)
      .then(prefill => {
        if (cancelled) return;
        const launch = correctionTargetFromPrefill(prefill);
        setState(
          launch.ok
            ? { kind: 'ready', target: launch.target }
            : { kind: 'refused', message: launch.message, canRetry: false }
        );
      })
      .catch(err => {
        if (!cancelled) setState({ kind: 'refused', message: correctionPrefillErrorMessage(err), canRetry: true });
      });
    return () => {
      cancelled = true;
    };
  }, [client, invoiceId, attempt]);

  // The invoice's own record is the only record: the host answers the wizard's record check with it, no read.
  const target = state.kind === 'ready' ? state.target : null;
  const loadRecords = React.useCallback(async () => ({ records: target ? [target.record] : [] }), [target]);

  if (!open) return null;
  if (state.kind === 'loading') return <Spinner size="small" label="Reading the invoice" />;
  if (state.kind === 'refused') {
    return (
      <MessageBar intent="warning" role="alert" data-testid="correction-refused">
        <MessageBarBody>{state.message}</MessageBarBody>
        <MessageBarActions>
          {state.canRetry && (
            <Button size="small" onClick={() => setAttempt(n => n + 1)}>
              Try again
            </Button>
          )}
          <Button size="small" onClick={onClose}>
            Close
          </Button>
        </MessageBarActions>
      </MessageBar>
    );
  }
  return (
    <InvoiceSubmissionWizard
      open={open}
      embedded={embedded}
      // Embedded = a code page under the platform dialog (navigateTo target 2), which draws its own title bar and close button: the
      // wizard draws none (ISS-061; the same as Create Matter, CreateRecordWizard `hideTitle={embedded}`). The Console modal is not embedded.
      hideTitle={embedded}
      title="Submit corrected invoice"
      onClose={onClose}
      correction={state.target}
      loadRecords={loadRecords}
      submit={client.submit}
      getStatus={client.getStatus}
      renderReport={renderReport}
      keepPolling={keepPollingWhileHeld}
      renderAccepted={renderAccepted}
      processingNote={INTERNAL_PROCESSING_NOTE}
      processingCloseLabel={INTERNAL_PROCESSING_CLOSE_LABEL}
      firmChoiceIntro={INTERNAL_FIRM_CHOICE_INTRO}
      firmChoiceNotice={INTERNAL_FIRM_CHOICE_NOTICE}
    />
  );
};

// The status poll keeps going after a terminal answer only for a held submission, which Override / Return can still move.
const keepPollingWhileHeld = (status: InvoiceSubmissionStatusView): boolean => isBlockedStatus(status);

// ISS-062 (owner 2026-11-30, "close early + notify"): processing takes up to a minute or more, and the user need not watch it. Closing
// the wizard does not stop it, and the BFF tells the internal submitter how it ended in the app's notification bell (task 095b,
// SubmissionOutcomeNotifier; Accepted, refused, held or failed, with a link). So while it processes, the button reads "Close" and the
// caption says so; once a result is read the button reads "Done" as before.
export const INTERNAL_PROCESSING_NOTE =
  "You can close this now. Processing continues, and you'll get a notification in the app (the bell) when it finishes.";
export const INTERNAL_PROCESSING_CLOSE_LABEL = 'Close';

// Owner 2026-11-30: the firm step said "Your account belongs to more than one firm", the firm portal's words. Here the firms listed are
// the ones linked to the chosen record (D-106), so the internal host says that.
export const INTERNAL_FIRM_CHOICE_INTRO =
  'This record has more than one law firm. Pick the one that issued this invoice.';
export const INTERNAL_FIRM_CHOICE_NOTICE =
  'The record you chose has more than one law firm. Choose the firm this invoice is from.';

// ---------------------------------------------------------------------------
// CreateInvoiceWizard
// ---------------------------------------------------------------------------

const CreateInvoiceWizard: React.FC<ICreateInvoiceWizardProps> = ({
  open,
  onClose,
  dataService,
  embedded,
  authenticatedFetch: authFetch,
  bffBaseUrl,
  initialAssociation,
  lockAssociation,
  navigationService,
  uiScale,
  correctionInvoiceId,
}) => {
  const initialRecord = React.useMemo(() => resolveInitialInvoiceRecord(initialAssociation), [initialAssociation]);

  // def071: the Dataverse record lookup, only when the host gave a navigation service (undefined otherwise: the list is the only way).
  const lookupRecord = React.useMemo(() => createInvoiceRecordLookup(navigationService), [navigationService]);

  // def073: the same side-pane lookup for "Add a law firm…" (over the law firms). Undefined without a navigation service: the panel keeps its search list.
  const lookupFirm = React.useMemo(
    () => createInvoiceFirmLookup(navigationService, dataService),
    [navigationService, dataService]
  );

  // One adapter per mount: it keeps the firms it has read for a record. Rebuilt only when the transport or the launch changes.
  const client = React.useMemo(
    () =>
      authFetch && bffBaseUrl
        ? createInternalInvoiceSubmission({
            fetch: authFetch,
            baseUrl: bffBaseUrl,
            dataService,
            initialRecord,
            lockRecord: lockAssociation === true,
          })
        : null,
    [authFetch, bffBaseUrl, dataService, initialRecord, lockAssociation]
  );

  const recordFirms = React.useMemo(
    () => (client ? (lookupFirm ? { ...client.recordFirms, lookupFirm } : client.recordFirms) : undefined),
    [client, lookupFirm]
  );

  const renderReport = React.useCallback(
    (status: InvoiceSubmissionStatusView) =>
      client ? <BlockedSubmissionPanel submissionId={status.submissionId} client={client} /> : null,
    [client]
  );

  const renderAccepted = React.useCallback(
    (status: InvoiceSubmissionStatusView) =>
      status.outcomeReasonCode === OVERRIDDEN_REASON_CODE ? (
        <Text size={200} style={{ color: tokens.colorNeutralForeground3 }} data-testid="invoice-accepted-overridden">
          Accepted (overridden). The override and its reason are recorded in the Decision Record.
        </Text>
      ) : null,
    []
  );

  if (!client) {
    return open ? (
      <MessageBar intent="error" role="alert">
        <MessageBarBody>
          Invoice submission is not available: the connection to the service is not configured.
        </MessageBarBody>
      </MessageBar>
    ) : null;
  }

  if (correctionInvoiceId !== undefined) {
    return (
      <CorrectionHost
        open={open}
        embedded={embedded}
        invoiceId={correctionInvoiceId}
        client={client}
        onClose={onClose}
        renderReport={renderReport}
        renderAccepted={renderAccepted}
      />
    );
  }

  return (
    <InvoiceSubmissionWizard
      open={open}
      embedded={embedded}
      hideTitle={embedded}
      uiScale={uiScale}
      title="Create New Invoice"
      onClose={onClose}
      // A launch from a record (lockAssociation) fixes the record: no Record step, the user cannot pick another (owner UAT 2026-11-28).
      initialRecord={initialRecord}
      lockedRecord={lockAssociation === true ? initialRecord : undefined}
      lookupRecord={lookupRecord}
      loadRecords={client.loadRecords}
      loadFirms={client.loadFirms}
      // DEF-072: a record with no firm says so before the upload, and the user can add a law firm there (internal host only).
      recordFirms={recordFirms}
      submit={client.submit}
      getStatus={client.getStatus}
      renderReport={renderReport}
      keepPolling={keepPollingWhileHeld}
      renderAccepted={renderAccepted}
      processingNote={INTERNAL_PROCESSING_NOTE}
      processingCloseLabel={INTERNAL_PROCESSING_CLOSE_LABEL}
      firmChoiceIntro={INTERNAL_FIRM_CHOICE_INTRO}
      firmChoiceNotice={INTERNAL_FIRM_CHOICE_NOTICE}
    />
  );
};

export default CreateInvoiceWizard;
export { CreateInvoiceWizard };
