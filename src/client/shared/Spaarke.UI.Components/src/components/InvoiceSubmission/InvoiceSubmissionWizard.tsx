/**
 * InvoiceSubmissionWizard — the shared "submit an invoice PDF" wizard (ebilling-r1 task 051, FR-18 / FR-19).
 *
 * One component for every entry point: the external SPA page (task 051) and the internal CreateInvoiceWizard rewire
 * (task 052) inject the same three callbacks and get the same flow. It composes the shared `WizardShell`,
 * `FileUploadZone` / `UploadedFileList` and `StatusBadge`; it holds no SPA auth, Xrm or BFF URL (ADR-012).
 *
 * Steps:
 *   0. Firm    — ONLY when `loadFirms` resolves with more than one firm: a required choice of which firm the invoice is
 *                from; the choice goes to `submit` as `firmId`. With one firm (or none, or no `loadFirms`) there is no
 *                step and no `firmId` is sent: the server uses the caller's single firm itself.
 *                When the server answers `firm_required` although no step was shown (the firm list was unknown or stale),
 *                the wizard asks `loadFirms` again and inserts the step, keeping the file and the details.
 *   1. Record  — choose an accessible core record (matter / project / work assignment), from `loadRecords`. The host is
 *                asked for the records linked to the invoice's firm (D-106: the one firm, or the chosen one), and again
 *                when the choice changes. A capped or partly failed read is said on screen, not hidden.
 *              With `lookupRecord` (a host that can open a Dataverse lookup) the step is ONLY a "Choose a record" button (the lookup)
 *              and the chosen record (def073): the list is neither read nor shown, so `loadRecords` is not called. Without it (the
 *              external SPA) the step is the searchable list.
 *              With `lockedRecord` (the host fixed the record) there is NO Record step: the host's `loadRecords` is still
 *              asked for the firm's records, and the first step after the firm step shows a check instead of the upload
 *              until the locked record is among a complete list (see {@link InvoiceSubmissionWizardProps.lockedRecord}).
 *   2. File    — one PDF. Type and size are checked here only as a convenience; the server is the authority.
 *                With `recordFirms` (DEF-072, the internal host) the step first checks that the chosen record has a firm; a record
 *                with none says so here, before the upload, and offers "Add a law firm…" (see {@link InvoiceSubmissionWizardProps.recordFirms}).
 *   3. Details — the firm invoice number (REQUIRED, D-91) and an optional PO number. Finish submits.
 *   4. Processing then Result — the success screen mounts {@link InvoiceSubmissionOutcome}, which polls `getStatus`
 *      and shows Accepted (tracking number), Rejected (reason + the host's report slot) or Failed (retry guidance). The
 *      screen's title and icon follow the same poll (iss048): "Invoice received" until a terminal status, then
 *      accepted / rejected / not processed (see InvoiceSubmissionResultHeading).
 *
 * A corrected invoice (`correction`, ebilling-r1 095f-2e2b): the same flow, replacing an invoice that is In Review. The host reads the
 * invoice's correction prefill and passes it as `correction`; the record and the firm are the invoice's own, so there is no Record step
 * and no firm step (`loadFirms` is not called), the firm invoice number is prefilled and read-only, and the Details step asks for a
 * required note. `submit` receives `correction: { invoiceId, note }` and the firm. Without `correction` nothing here changes.
 *
 * The client never creates a submission or invoice itself and never decides authorization (ADR-002 / FR-17): a
 * refusal from `submit` is shown by its error code and the wizard stays where it is.
 *
 * Phone width: `WizardShell` draws a fixed-width step list beside the content. The `compact` styles below hide it
 * under 600px (each step carries its own "Step n of N" caption), so a host should mount with `embedded` there.
 *
 * ADR-021: Fluent v9 tokens only, no hard-coded colour. Dark mode follows the host's FluentProvider.
 */
import * as React from 'react';
import {
  Button,
  Field,
  Input,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  Radio,
  RadioGroup,
  Spinner,
  Text,
  Textarea,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { WizardShell } from '../Wizard/WizardShell';
import type { IWizardStepConfig, IWizardSuccessConfig } from '../Wizard/wizardShellTypes';
import { FileUploadZone, UploadedFileList } from '../FileUpload';
import type { IFileValidationError, IUploadedFile } from '../FileUpload/fileUploadTypes';
import { InvoiceSubmissionOutcome } from './InvoiceSubmissionOutcome';
import {
  RECORD_FIRM_ADD_UNCONFIRMED_MESSAGE,
  RECORD_FIRMS_READ_FAILED_MESSAGE as RECORD_FIRMS_READ_FAILED,
  RecordFirmAddPanel,
} from './RecordFirmAddPanel';
import {
  createStatusStore,
  InvoiceResultCloseButton,
  InvoiceResultIcon,
  InvoiceResultTitle,
} from './InvoiceSubmissionResultHeading';
import { invoiceSubmissionErrorMessage } from './messages';
import { correctionNoteCounterText, correctionNoteProblem, correctionNoteToSend } from './correctionNote';
import { FIRM_REQUIRED_ERROR_CODE, InvoiceSubmissionError } from './types';
import { thinScrollbarStyle } from '../../theme/scrollbar';
import type {
  InvoiceCoreRecordKind,
  InvoiceCorrectionTarget,
  InvoiceCoreRecordOption,
  InvoiceFirmOption,
  InvoiceRecordFirmAddOutcome,
  InvoiceRecordFirms,
  InvoiceSubmissionAccepted,
  InvoiceSubmissionCallbacks,
  InvoiceSubmissionRecordRef,
  InvoiceSubmissionStatusView,
} from './types';

/** The server's configured limit defaults to 25 MB (EbillingOptions.MaxSubmissionFileSizeMb); a convenience only. */
export const DEFAULT_MAX_INVOICE_FILE_BYTES = 25 * 1024 * 1024;

/** The longest firm invoice number the server accepts (tracking-number column). */
const FIRM_INVOICE_NUMBER_MAX = 89;
/** The longest PO number the server accepts. */
const PO_NUMBER_MAX = 100;

/** Shown on the "Choose firm" step when the server's `firm_required` brought it in after the first firm list said there was none to choose. */
const FIRM_CHOICE_NOTICE = 'Your account belongs to more than one firm. Choose the firm this invoice is from.';
/** The sentence under the "Choose firm" heading. The firm portal's words: the firms are the caller's own. */
const FIRM_CHOICE_INTRO = 'Your account belongs to more than one firm. Pick the one that issued this invoice.';

/** Shown (with a locked record) when the firm's COMPLETE record list does not include the locked record. Fixed text. */
export const LOCKED_RECORD_MISSING_MESSAGE = "This record can't take invoices for the selected firm.";

/** DEF-072: shown in place of the upload when the chosen record has no firm (with `recordFirms`). Fixed text. */
export const NO_FIRM_ON_RECORD_MESSAGE =
  'No law firm is assigned to this record. An invoice can only be submitted from a firm assigned to the record.';
/** DEF-072: the 200 with a pending access pass (095g's own sentence). */
export const RECORD_FIRM_ACCESS_PENDING_MESSAGE = 'Saved. Spaarke is still updating who can see this record.';

const KIND_LABEL: Readonly<Record<InvoiceCoreRecordKind, string>> = {
  matter: 'Matter',
  project: 'Project',
  workassignment: 'Work assignment',
};

const useStyles = makeStyles({
  // Under 600px the step list beside the content takes the whole screen: hide it (each step shows its own caption).
  compact: {
    height: '100%',
    '@media (max-width: 600px)': {
      '& nav[aria-label="Wizard steps"]': {
        display: 'none',
      },
    },
  },
  stepContent: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalM,
    minWidth: 0,
  },
  caption: {
    color: tokens.colorNeutralForeground3,
  },
  noteCount: {
    color: tokens.colorNeutralForeground3,
  },
  // The locked-record gate's persistent container: it keeps keyboard focus when Retry's button is replaced by the checking text.
  lockedGate: {
    outlineStyle: 'none',
  },
  lookupRow: {
    display: 'flex',
    alignItems: 'center',
    flexWrap: 'wrap',
    columnGap: tokens.spacingHorizontalM,
    rowGap: tokens.spacingVerticalXS,
  },
  // A long list scrolls down only, with the canonical thin scrollbar (ADR-051). Owner 2026-11-30: a two-firm list showed a scrollbar.
  // The padding keeps a focused option's outline inside the box, so it no longer counts as overflow; the list never scrolls sideways
  // (long names wrap, recordLabel).
  recordList: {
    maxHeight: '260px',
    overflowY: 'auto',
    overflowX: 'hidden',
    ...thinScrollbarStyle,
    paddingTop: tokens.spacingVerticalXXS,
    paddingBottom: tokens.spacingVerticalXXS,
    paddingLeft: tokens.spacingHorizontalXS,
    paddingRight: tokens.spacingHorizontalXS,
  },
  recordLabel: {
    overflowWrap: 'anywhere',
  },
  summary: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalXS,
    paddingTop: tokens.spacingVerticalS,
    paddingBottom: tokens.spacingVerticalS,
    paddingLeft: tokens.spacingHorizontalM,
    paddingRight: tokens.spacingHorizontalM,
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    overflowWrap: 'anywhere',
  },
});

export interface InvoiceSubmissionWizardProps extends InvoiceSubmissionCallbacks {
  /** Whether the wizard is shown. Default true. */
  open?: boolean;
  /**
   * Full-page layout with no modal envelope (see `WizardShell.embedded`). Use it for a page, and on phones: the
   * modal preset is a fraction of the viewport width.
   */
  embedded?: boolean;
  /**
   * With `embedded`: hide the shell's own title bar and close button, for a host that supplies its own header and close
   * (the SPA mounts the wizard inside a `SprkModal` and wires that modal's close to `onClose`). Ignored when not embedded.
   * Default false.
   */
  hideTitle?: boolean;
  /** Optional (def071): the app-shell `--sprk-ui-scale`, forwarded to the shell's modal when not embedded (the in-app host passes it). */
  uiScale?: number;
  /** Wizard title. Default "Submit invoice". */
  title?: string;
  /** Called on Cancel, the close button, and Done on the result screen. */
  onClose: () => void;
  /**
   * Called once the server has accepted the submission (the 202), before the result screen shows. A host that wants
   * leaving and returning to resume the same submission records the id here (the SPA puts it in the URL).
   */
  onSubmitted?: (accepted: InvoiceSubmissionAccepted) => void;
  /** The host's slot for a Rejected submission's report. Absent: a placeholder (task 134 supplies the real one). */
  renderReport?: (status: InvoiceSubmissionStatusView) => React.ReactNode;
  /** Client-side size check in bytes (a convenience; the server's 413 is authoritative). Default 25 MB. */
  maxFileSizeBytes?: number;
  /** Milliseconds between status reads while processing. Default 2000. */
  pollIntervalMs?: number;
  /** Label of the button on the result screen. Default "Done". */
  doneLabel?: string;
  /**
   * ISS-062: the label of that same button while the submission is still processing. Default `doneLabel`. The internal host says
   * "Close": the user need not wait, processing continues and the submitter is notified when it ends.
   */
  processingCloseLabel?: string;
  /** ISS-062: the caption under "Processing" on the result screen; passed to `InvoiceSubmissionOutcome.processingNote`. */
  processingNote?: string;
  /**
   * The sentence under the "Choose firm" heading. Default: the firm portal's "Your account belongs to more than one firm…". The internal
   * host says the firms are the record's (owner 2026-11-30: the portal's words were wrong for an internal user).
   */
  firmChoiceIntro?: string;
  /** The warning on the "Choose firm" step when the server's `firm_required` brought the step in. Default: the firm portal's words. */
  firmChoiceNotice?: string;
  /**
   * Optional (task 052): a record to start the Record step with already chosen (the internal wizard, launched from a
   * record). It stays chosen while the host's `loadRecords` still offers it; otherwise it is dropped like any other choice.
   */
  initialRecord?: InvoiceCoreRecordOption;
  /**
   * Optional: the record this invoice is for, fixed by the host (a host that opens the wizard from a record). Same
   * option type and identity as {@link initialRecord}: `kind` + `recordId` (the id compared without regard to case).
   *
   * ABSENT: the wizard behaves exactly as before. PRESENT:
   * - there is no Record step and no record picker anywhere; the submit callback always receives this record;
   * - `loadRecords` still decides whether the record can take an invoice: the wizard asks for the firm's records
   *   (per firm, as before) and the locked record must be among them. When the firm's list is COMPLETE (neither
   *   `truncated` nor `partial`) and lacks it, the wizard says "This record can't take invoices for the selected firm."
   *   and `submit` is never called. When the read failed, or the list is truncated or partial and lacks the record, the
   *   wizard cannot tell, so it shows the read message with Retry (Back and Cancel stay in the footer) instead;
   * - the check runs again on every firm change (a message is cleared and an older firm's list never counts);
   * - the captions count the steps without the Record step: "Step n of 2", or "Step n of 3" with the firm step.
   *
   * If both `lockedRecord` and `initialRecord` are given, `lockedRecord` wins and `initialRecord` is ignored.
   */
  lockedRecord?: InvoiceCoreRecordOption;
  /**
   * Optional (ebilling-r1 def071, def073): opens the host's record lookup (a Dataverse lookup side pane) and resolves with the record the
   * user chose, or `null` when the user cancelled. ABSENT: the Record step is the searchable list (the external SPA has no Xrm and
   * passes none). PRESENT, with no `lockedRecord` or `correction`: the Record step is ONLY a "Choose a record" button and the chosen
   * record, and `loadRecords` is not called (a list does not scale to thousands of records). A cancel keeps the previous selection; a
   * rejection shows a message with Retry. A record looked up under one firm is dropped when another firm is chosen. The server still
   * decides whether the record can take the invoice and is linked to the firm.
   */
  lookupRecord?: () => Promise<InvoiceCoreRecordOption | null>;
  /**
   * Optional (ebilling-r1 095f-2e2b): submit a CORRECTED invoice, replacing the invoice this names. The host has read the invoice's
   * correction prefill; the wizard does not read it. ABSENT: the wizard behaves exactly as before. PRESENT:
   * - the record is the invoice's own (`correction.record`) and is fixed, as with `lockedRecord`: no Record step, same check against
   *   `loadRecords`. If `lockedRecord` is also given it names the record instead (it wins, as it wins over `initialRecord`); the
   *   server still refuses a record that is not the invoice's own (409 `different_core_record`);
   * - the firm is `correction.firmId`, never chosen: `loadFirms` is not called, so there is no firm step, and `submit` receives
   *   `firmId`;
   * - the firm invoice number starts as `correction.firmInvoiceNumber` and cannot be edited (the server refuses another);
   * - the Details step has a required Note (why the invoice is corrected), at most 2,000 characters; Submit stays off without one;
   * - `submit` receives `correction: { invoiceId, note }`; a second Submit while one is in flight joins that request (it does not send another), so one
   *   click sequence sends exactly one Correction (two Corrections of one invoice can both be received; the second then fails at commit).
   * `hideTitle`, `embedded` and the close guard behave as without it.
   * Pass it when the wizard mounts; changing it later is not supported (the initial number and the steps are fixed at mount).
   */
  correction?: InvoiceCorrectionTarget;
  /**
   * Optional (ebilling-r1 DEF-072, owner option b; uac-r2 APPROVED 2026-11-28 with four conditions): the host's seam for a record with
   * no firm. An internal host only; the external SPA passes none. ABSENT: the wizard behaves exactly as before. PRESENT (and no
   * `correction`, whose firm is the invoice's own):
   * - once a record is chosen (the locked one once its check passed), the wizard reads the record's firms (`loadRecordFirms`) and
   *   shows the upload only when the record has one. While it reads, a spinner; a failed read shows its message with Retry;
   * - a record with NO firm shows "No law firm is assigned to this record…" in place of the upload, with "Add a law firm…" (offered
   *   only then, never to add a second firm). That opens a search over `listLawFirms`; choosing a firm shows the access statement, and
   *   "Add firm" sends the one add (`addFirm`, body `{ add }` only). Nothing is sent before that press;
   * - after the add the wizard shows the server's `notice` as returned (nothing about access when it is null), and for a pending access
   *   pass "Saved. Spaarke is still updating who can see this record." with Retry (the same add again); it continues to the upload either
   *   way. Without `firms` in the answer it reads them again;
   * - a refusal shows its sentence in the search and keeps the no-firm state; the submit still checks the firm (the server decides).
   */
  recordFirms?: InvoiceRecordFirms;
  /** Optional (task 052): passed to the result screen (`InvoiceSubmissionOutcome.keepPolling`). */
  keepPolling?: (status: InvoiceSubmissionStatusView) => boolean;
  /** Optional (task 052): passed to the result screen (`InvoiceSubmissionOutcome.renderAccepted`). */
  renderAccepted?: (status: InvoiceSubmissionStatusView) => React.ReactNode;
  /** Optional (iss052): passed to the result screen (`InvoiceSubmissionOutcome.onOpenInvoice`). Absent: no "Open invoice". */
  onOpenInvoice?: (invoiceId: string) => void;
  /** Optional (iss052): passed to the result screen (`InvoiceSubmissionOutcome.onOpenRecord`). Absent: no "Open {record}". */
  onOpenRecord?: (record: InvoiceSubmissionRecordRef) => void;
  /** Optional (iss052 fix round 1): passed to the result screen (`InvoiceSubmissionOutcome.showReasonCode`). Default true. */
  showReasonCode?: boolean;
}

/**
 * PDF only. FileUploadZone decides by extension (`acceptedExtensions: ['.pdf']`), so a .docx or .txt is already refused
 * there. This validator closes the remaining gap: a file NAMED .pdf whose declared MIME type is something else.
 * A convenience only; the server checks the declared type and the %PDF- header.
 */
function pdfOnly(file: File): string | null {
  const isPdfName = /\.pdf$/i.test(file.name);
  const isPdfType = file.type === '' || file.type === 'application/pdf';
  return isPdfName && isPdfType ? null : 'File type not supported. Only a PDF can be submitted.';
}

const PDF_VALIDATION = (maxFileSizeBytes: number) => ({
  acceptedExtensions: ['.pdf'],
  inputAccept: '.pdf,application/pdf',
  maxFileSizeBytes,
  customValidator: pdfOnly,
});

function formatBytes(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

function recordLabel(record: InvoiceCoreRecordOption): string {
  const number = record.number?.trim();
  return number && number !== record.name ? `${record.name} (${number})` : record.name;
}

const recordKey = (record: InvoiceCoreRecordOption): string => `${record.kind}:${record.recordId}`;
/** The locked record's identity: kind + id, the id compared without regard to case (a GUID has no case). */
const lockedKey = (record: InvoiceCoreRecordOption): string => `${record.kind}:${record.recordId.toLowerCase()}`;

export const InvoiceSubmissionWizard: React.FC<InvoiceSubmissionWizardProps> = ({
  open = true,
  embedded = false,
  hideTitle = false,
  uiScale,
  title = 'Submit invoice',
  onClose,
  onSubmitted,
  renderReport,
  maxFileSizeBytes = DEFAULT_MAX_INVOICE_FILE_BYTES,
  pollIntervalMs,
  doneLabel = 'Done',
  processingCloseLabel,
  processingNote,
  firmChoiceIntro = FIRM_CHOICE_INTRO,
  firmChoiceNotice = FIRM_CHOICE_NOTICE,
  initialRecord,
  lockedRecord: lockedRecordProp,
  lookupRecord,
  correction,
  recordFirms,
  keepPolling,
  renderAccepted,
  onOpenInvoice,
  onOpenRecord,
  showReasonCode,
  loadRecords,
  loadFirms: loadFirmsProp,
  submit,
  getStatus,
}) => {
  const styles = useStyles();
  // A correction fixes the record to the invoice's own (the host's `lockedRecord` still wins) and never asks for the firm.
  const lockedRecord = lockedRecordProp ?? correction?.record;
  const loadFirms = correction ? undefined : loadFirmsProp;
  // def073: with a host lookup the Record step is the lookup alone: no list is read or shown. A locked record has no Record step, and
  // its check reads the records, so it never takes this branch.
  const lookupOnly = lookupRecord !== undefined && !lockedRecord;

  // ── Firm step (only for a caller with more than one firm) ───────────────
  // WizardShell fixes its step list when it mounts, so the shell is not mounted until the firm list is known: the step
  // either exists from the first frame or never does. A failed load means "no step" (the server answers `firm_required`
  // for a multi-firm caller it cannot resolve, and that message is shown on submit).
  const [firms, setFirms] = React.useState<InvoiceFirmOption[] | null>(loadFirms ? null : []);
  const [firmId, setFirmId] = React.useState('');
  // Bumped to ask the host for the firms again (K1: the server answered `firm_required`, so the first answer was wrong or unknown).
  const [firmsReload, setFirmsReload] = React.useState(0);
  // The message to show on the first step after a `firm_required` reload: the server's own words when the reload finds no choice to make.
  const firmRequiredMessage = React.useRef<string | null>(null);
  // Shown at the top of the first step (a refusal the wizard answered by changing its steps, not by staying on Details).
  const [notice, setNotice] = React.useState<string | null>(null);

  const loadFirmsRef = React.useRef(loadFirms);
  loadFirmsRef.current = loadFirms;
  // Read inside the firm-load effect without making the host's text a reason to reload the firms.
  const firmChoiceNoticeRef = React.useRef(firmChoiceNotice);
  firmChoiceNoticeRef.current = firmChoiceNotice;
  const hasLoadFirms = loadFirms !== undefined;

  React.useEffect(() => {
    const load = loadFirmsRef.current;
    if (!open || !load) return;
    let cancelled = false;
    const settle = (result: InvoiceFirmOption[]) => {
      if (cancelled) return;
      const pending = firmRequiredMessage.current;
      if (pending !== null) {
        firmRequiredMessage.current = null;
        setNotice(result.length > 1 ? firmChoiceNoticeRef.current : pending);
      }
      setFirms(result);
    };
    // `null` is "unknown", which is not "no firm": it leaves no step, and the server's `firm_required` can still bring the step in.
    load()
      .then(result => settle(result ?? []))
      .catch(() => settle([]));
    return () => {
      cancelled = true;
    };
  }, [open, hasLoadFirms, firmsReload]);

  const needsFirmStep = (firms?.length ?? 0) > 1;
  const chosenFirm = needsFirmStep ? (firms?.find(f => f.firmId === firmId) ?? null) : null;
  // A locked record removes the Record step, so the steps after it count from one less.
  const totalSteps = (needsFirmStep ? 1 : 0) + (lockedRecord ? 2 : 3);
  // `n` is the step's number among the steps after the firm step, counted as if the Record step existed (Record 1, File 2, Details 3).
  const stepCaption = (n: number): string =>
    `Step ${(needsFirmStep ? 1 : 0) + (lockedRecord ? n - 1 : n)} of ${totalSteps}`;

  // ── Record step ─────────────────────────────────────────────────────────
  // The records are those linked to the invoice's firm (D-106): the chosen firm, or the one firm of a single-firm caller.
  // With several firms none is known until one is chosen, so nothing is loaded before that; with the firms unknown the host is
  // asked without a firm and the server still checks the link on submit.
  const [records, setRecords] = React.useState<InvoiceCoreRecordOption[] | null>(null);
  const [recordsTruncated, setRecordsTruncated] = React.useState(false);
  const [recordsPartial, setRecordsPartial] = React.useState(false);
  const [recordsError, setRecordsError] = React.useState<string | null>(null);
  const [recordFilter, setRecordFilter] = React.useState('');
  const [selected, setSelected] = React.useState<InvoiceCoreRecordOption | null>(initialRecord ?? null);
  // def071: a record chosen through `lookupRecord` (and the firm it was chosen under) stays selected when the list is read again and
  // does not offer it: the list is only a first page, the lookup reaches the rest. Cleared when the user picks from the list.
  const lookedUpRef = React.useRef<{ key: string; firmKey: string } | null>(null);
  const [lookingUp, setLookingUp] = React.useState(false);
  const [lookupError, setLookupError] = React.useState<string | null>(null);
  // Which firm the current `records` / `recordsError` answer was for ('' = no firm). Only the locked-record check reads it: a
  // list or error that belongs to another firm is never counted (it is "still loading").
  const [recordsFirmKey, setRecordsFirmKey] = React.useState<string | null>(null);
  // Bumped by the locked-record Retry button to ask the host for the records again.
  const [recordsReload, setRecordsReload] = React.useState(0);
  // The container the locked-record gate renders in: always mounted in locked mode, so focus has somewhere to stay when the
  // Retry button it was on is replaced by the "Checking this record" text.
  const lockedGateRef = React.useRef<HTMLDivElement | null>(null);
  // The Record step's twin of the locked gate's container: the list read's failure / partial messages and their Retry.
  const recordsReadRef = React.useRef<HTMLDivElement | null>(null);

  const loadRecordsRef = React.useRef(loadRecords);
  loadRecordsRef.current = loadRecords;
  const firmsKnown = firms !== null;
  const recordFirmId = needsFirmStep
    ? chosenFirm?.firmId
    : correction
      ? correction.firmId
      : firms?.length === 1
        ? firms[0].firmId
        : undefined;

  React.useEffect(() => {
    if (!open || !firmsKnown) return;
    setRecords(null);
    setRecordsError(null);
    if (needsFirmStep && !recordFirmId) return;
    const firmKey = recordFirmId ?? '';
    if (lookupOnly) {
      // No list to read. A record looked up under another firm is dropped (the firm changed); any other choice stays: the server decides.
      const looked = lookedUpRef.current;
      setSelected(prev =>
        prev && looked && looked.key === recordKey(prev) && looked.firmKey !== '' && looked.firmKey !== firmKey
          ? null
          : prev
      );
      return;
    }
    let cancelled = false;
    loadRecordsRef
      .current(recordFirmId ? { firmId: recordFirmId } : {})
      .then(result => {
        if (cancelled) return;
        setRecords(result.records);
        setRecordsTruncated(result.truncated === true);
        setRecordsPartial(result.partial === true);
        // A record picked under another firm (or no firm) that is not offered now is dropped.
        const looked = lookedUpRef.current;
        setSelected(prev => {
          if (!prev) return null;
          if (result.records.some(r => recordKey(r) === recordKey(prev))) return prev;
          // A record the user looked up under this firm is kept although the list does not offer it. One looked up before any firm
          // was known (firmKey '': the adapter reads a record's firms only on submit) is kept too: the firms the wizard then
          // loads, and the firm step it shows after `firm_required`, are that record's own.
          return looked && looked.key === recordKey(prev) && (looked.firmKey === '' || looked.firmKey === firmKey)
            ? prev
            : null;
        });
        setRecordsFirmKey(firmKey);
      })
      .catch(err => {
        if (cancelled) return;
        setRecordsError(invoiceSubmissionErrorMessage(err));
        setRecordsFirmKey(firmKey);
      });
    return () => {
      cancelled = true;
    };
  }, [open, firmsKnown, needsFirmStep, recordFirmId, recordsReload, lookupOnly]);

  // ── Locked record (the host fixed the record: no Record step) ───────────
  // The check is derived, never stored. `recordsFirmKey` (the firm the held answer was read for) is DEFENCE IN DEPTH: the
  // records effect already clears the held answer when the firm changes, so no test can tell its guard in `answerIsCurrent`
  // from that reset (a mutation removing it is unobservable). It stays so a later change to the effect cannot let an older
  // firm's list count.
  //   loading     — the firm is not chosen yet, or its records have not arrived;
  //   ok          — the firm's list offers the locked record (kind + id), complete or not;
  //   missing     — a COMPLETE list (neither truncated nor partial) lacks it: the record cannot take invoices for this firm;
  //   unreadable  — the read threw, or the list is truncated / partial and lacks it: it is unknown, so not "missing".
  type LockedCheck = 'loading' | 'ok' | 'missing' | 'unreadable';
  let lockedCheck: LockedCheck | null = null;
  if (lockedRecord) {
    const answerIsCurrent = firmsKnown && !(needsFirmStep && !recordFirmId) && recordsFirmKey === (recordFirmId ?? '');
    if (!answerIsCurrent) lockedCheck = 'loading';
    else if (recordsError) lockedCheck = 'unreadable';
    else if (records === null) lockedCheck = 'loading';
    else if (records.some(r => lockedKey(r) === lockedKey(lockedRecord))) lockedCheck = 'ok';
    else lockedCheck = recordsTruncated || recordsPartial ? 'unreadable' : 'missing';
  }
  // The record a submit carries: the locked one once the check passed (it wins over `initialRecord` and any pick), else the pick.
  const chosenRecord: InvoiceCoreRecordOption | null = lockedRecord
    ? lockedCheck === 'ok'
      ? lockedRecord
      : null
    : selected;

  // ── Firm on the record (DEF-072: only with `recordFirms`, never for a correction) ──
  // The chosen record's firms are read before the upload, so a record with no firm is said before the file and the details, not at
  // submit. A new record shows the check; a read again of the same record (after an add, or a refusal that says the firms changed)
  // keeps what is shown until the answer. `firmGate` holds the answer for one record (`key`); another record's answer never counts.
  type FirmGateState = 'loading' | 'has' | 'none' | 'error';
  const recordFirmsRef = React.useRef(recordFirms);
  recordFirmsRef.current = recordFirms;
  const gateRecord = recordFirms && !correction ? chosenRecord : null;
  const gateKey = gateRecord ? lockedKey(gateRecord) : null;
  const gateRecordRef = React.useRef(gateRecord);
  gateRecordRef.current = gateRecord;
  const [firmGate, setFirmGate] = React.useState<{ key: string; state: FirmGateState; message?: string } | null>(null);
  const [firmGateReload, setFirmGateReload] = React.useState(0);
  // The record whose "Add a law firm" search is open (null: closed).
  const [addOpenKey, setAddOpenKey] = React.useState<string | null>(null);
  // The answer of the add for one record: the server's notice, and whether its access pass is still pending (Retry sends the same add).
  const [added, setAdded] = React.useState<{
    key: string;
    firm: InvoiceFirmOption;
    notice: string | null;
    pending: boolean;
    retrying: boolean;
    retryRefusal: string | null;
  } | null>(null);
  const retryingAddRef = React.useRef(false);
  // The record whose add is waiting for its answer (null: none). The add belongs to the wizard, not to the panel: Back unmounts the
  // panel, and the answer must still count (the panel shown again stays locked until it arrives).
  const [addInFlightKey, setAddInFlightKey] = React.useState<string | null>(null);
  const addInFlightRef = React.useRef<string | null>(null);
  const gateKeyRef = React.useRef(gateKey);
  gateKeyRef.current = gateKey;
  // Bumped by every read of the firms and by every applied add: an older read's answer never overwrites a newer state.
  const gateSeqRef = React.useRef(0);
  // Always mounted while the check applies: focus stays inside the step when the button the user pressed is replaced.
  const firmGateRef = React.useRef<HTMLDivElement | null>(null);
  // Cancel in the panel gives focus back to "Add a law firm…", once that button is rendered again.
  const addOpenButtonRef = React.useRef<HTMLButtonElement | null>(null);
  const [focusAddOpen, setFocusAddOpen] = React.useState(false);
  React.useEffect(() => {
    if (!focusAddOpen) return;
    setFocusAddOpen(false);
    (addOpenButtonRef.current ?? firmGateRef.current)?.focus();
  }, [focusAddOpen]);

  React.useEffect(() => {
    const seam = recordFirmsRef.current;
    const record = gateRecordRef.current;
    if (!open || !seam || !gateKey || !record) return undefined;
    let cancelled = false;
    const seq = ++gateSeqRef.current;
    setFirmGate(prev =>
      prev && prev.key === gateKey && (prev.state === 'has' || prev.state === 'none')
        ? prev
        : { key: gateKey, state: 'loading' }
    );
    seam
      .loadRecordFirms(record)
      .then(firms => {
        if (cancelled || seq !== gateSeqRef.current) return;
        setFirmGate({ key: gateKey, state: firms.length > 0 ? 'has' : 'none' });
        if (firms.length > 0) setAddOpenKey(null);
      })
      .catch(err => {
        if (cancelled || seq !== gateSeqRef.current) return;
        setFirmGate({
          key: gateKey,
          state: 'error',
          message: err instanceof Error && err.message ? err.message : RECORD_FIRMS_READ_FAILED,
        });
      });
    return () => {
      cancelled = true;
    };
  }, [open, gateKey, firmGateReload]);

  const firmGateState: FirmGateState | null =
    gateKey === null ? null : firmGate && firmGate.key === gateKey ? firmGate.state : 'loading';
  // The upload, the details and the submit wait for a record that has a firm (no check without `recordFirms`).
  const firmGateOk = firmGateState === null || firmGateState === 'has';
  const addedHere = added && added.key === gateKey ? added : null;

  // A 200 for the record `key`. When the user has moved to another record meanwhile, only the notice is kept for `key`: its firms are
  // read again when it is chosen again (a new record always reads).
  const applyFirmAdded = (
    key: string,
    outcome: Extract<InvoiceRecordFirmAddOutcome, { kind: 'added' }>,
    firm: InvoiceFirmOption
  ): void => {
    setAdded({
      key,
      firm,
      notice: outcome.notice,
      pending: outcome.accessState === 'pending',
      retrying: false,
      retryRefusal: null,
    });
    setAddOpenKey(prev => (prev === key ? null : prev));
    if (gateKeyRef.current !== key) return;
    firmGateRef.current?.focus();
    // Any read still on its way was sent before this write: its answer no longer counts.
    gateSeqRef.current += 1;
    if (outcome.firms === null || outcome.firms.length === 0) {
      // The server could not read the firms back after the write (or read none): read them again, and show the check meanwhile.
      setFirmGate({ key, state: 'loading' });
      setFirmGateReload(n => n + 1);
    } else {
      setFirmGate({ key, state: 'has' });
    }
  };

  // The panel's "Add firm": sent and applied here, so an answer that arrives after Back (the panel unmounted) still counts.
  const sendRecordFirmAdd = async (firm: InvoiceFirmOption): Promise<InvoiceRecordFirmAddOutcome> => {
    const seam = recordFirmsRef.current;
    const record = gateRecordRef.current;
    const key = gateKeyRef.current;
    if (!seam || !record || !key || addInFlightRef.current !== null) {
      return { kind: 'refused', message: RECORD_FIRM_ADD_UNCONFIRMED_MESSAGE, firmsMayHaveChanged: true };
    }
    addInFlightRef.current = key;
    setAddInFlightKey(key);
    let outcome: InvoiceRecordFirmAddOutcome;
    try {
      outcome = await seam.addFirm(record, firm.firmId);
    } catch {
      // The seam never rejects; if a host's does, the add may have happened.
      outcome = { kind: 'refused', message: RECORD_FIRM_ADD_UNCONFIRMED_MESSAGE, firmsMayHaveChanged: true };
    } finally {
      addInFlightRef.current = null;
      setAddInFlightKey(null);
    }
    if (outcome.kind === 'added') applyFirmAdded(key, outcome, firm);
    else if (outcome.firmsMayHaveChanged && gateKeyRef.current === key) setFirmGateReload(n => n + 1);
    return outcome;
  };

  // A pending access pass: the same add again finishes it (uac-r2 condition 3). The wizard has continued already.
  const retryPendingAdd = async (): Promise<void> => {
    const seam = recordFirmsRef.current;
    const record = gateRecordRef.current;
    const current = addedHere;
    if (!seam || !record || !current || retryingAddRef.current) return;
    retryingAddRef.current = true;
    firmGateRef.current?.focus();
    setAdded({ ...current, retrying: true, retryRefusal: null });
    let outcome: InvoiceRecordFirmAddOutcome;
    try {
      outcome = await seam.addFirm(record, current.firm.firmId);
    } catch {
      // The seam never rejects; if a host's does, the add may have happened.
      outcome = { kind: 'refused', message: RECORD_FIRM_ADD_UNCONFIRMED_MESSAGE, firmsMayHaveChanged: true };
    } finally {
      retryingAddRef.current = false;
    }
    setAdded(prev => {
      if (!prev || prev.key !== current.key) return prev;
      return outcome.kind === 'added'
        ? {
            ...prev,
            notice: outcome.notice,
            pending: outcome.accessState === 'pending',
            retrying: false,
            retryRefusal: null,
          }
        : { ...prev, retrying: false, retryRefusal: outcome.message };
    });
  };

  const visibleRecords = React.useMemo(() => {
    const needle = recordFilter.trim().toLowerCase();
    if (!records) return [];
    if (!needle) return records;
    return records.filter(r => `${r.name} ${r.number ?? ''} ${KIND_LABEL[r.kind]}`.toLowerCase().includes(needle));
  }, [records, recordFilter]);

  // The host's record lookup (def071). A cancel (null) keeps the previous selection; a rejection says so and keeps the list.
  const lookupRecordRef = React.useRef(lookupRecord);
  lookupRecordRef.current = lookupRecord;
  const handleLookupRecord = React.useCallback(async (): Promise<void> => {
    const lookup = lookupRecordRef.current;
    if (!lookup) return;
    setLookingUp(true);
    setLookupError(null);
    try {
      const chosen = await lookup();
      if (chosen) {
        lookedUpRef.current = { key: recordKey(chosen), firmKey: recordFirmId ?? '' };
        setSelected(chosen);
      }
    } catch {
      setLookupError('The record lookup could not be opened. Try again.');
    } finally {
      setLookingUp(false);
    }
  }, [recordFirmId]);

  // ── File step ───────────────────────────────────────────────────────────
  const [file, setFile] = React.useState<IUploadedFile | null>(null);
  const [fileNotices, setFileNotices] = React.useState<IFileValidationError[]>([]);

  const handleFilesAccepted = React.useCallback((files: IUploadedFile[]) => {
    if (files.length === 0) return;
    const [first, ...rest] = files;
    setFile(first);
    setFileNotices(
      rest.map(extra => ({
        fileName: extra.name,
        reason: 'Only one PDF can be submitted at a time. This file was not used.',
      }))
    );
  }, []);

  const handleFileErrors = React.useCallback((errors: IFileValidationError[]) => setFileNotices(errors), []);

  const handleRemoveFile = React.useCallback(() => {
    setFile(null);
    setFileNotices([]);
  }, []);

  // ── Details step ────────────────────────────────────────────────────────
  // A correction keeps the number of the invoice it replaces (read-only below).
  const [firmInvoiceNumber, setFirmInvoiceNumber] = React.useState(correction?.firmInvoiceNumber ?? '');
  const [poNumber, setPoNumber] = React.useState('');
  const firmInvoiceNumberTrimmed = firmInvoiceNumber.trim();
  // The correction note (required for a correction; the box exists only then).
  const [correctionNote, setCorrectionNote] = React.useState('');
  const correctionNoteTrimmed = correctionNoteToSend(correctionNote);
  const noteProblem = correction ? correctionNoteProblem(correctionNote) : null;

  // ── Finish: submit, then mount the Processing / Result screen ───────────
  // True while the submit request is in flight. WizardShell's own close (its title-bar x) is ignored then, so a refusal that
  // is about to be shown is not lost to a close; the success screen's Done keeps the raw `onClose`.
  const submittingRef = React.useRef(false);
  const handleShellClose = React.useCallback((): void => {
    if (!submittingRef.current) onClose();
  }, [onClose]);
  const finishOnce = React.useCallback(async (): Promise<IWizardSuccessConfig | void> => {
    if (!chosenRecord || !file || !firmInvoiceNumberTrimmed) return;
    // A caller with several firms must have chosen one: never submit without it (the server would answer firm_required).
    if (needsFirmStep && !chosenFirm) return;
    // A correction needs its note (the Submit button is off without one; this is the same rule where the request is made).
    if (correction && noteProblem !== null) return;
    // DEF-072: never submit for a record whose firm check has not passed (the Submit button is off then; this is the same rule here).
    if (!firmGateOk) return;

    setNotice(null);
    let accepted: InvoiceSubmissionAccepted;
    submittingRef.current = true;
    try {
      accepted = await submit({
        record: chosenRecord,
        file: file.file,
        firmInvoiceNumber: firmInvoiceNumberTrimmed,
        poNumber: poNumber.trim() || undefined,
        ...(chosenFirm ? { firmId: chosenFirm.firmId } : correction ? { firmId: correction.firmId } : {}),
        ...(correction ? { correction: { invoiceId: correction.invoiceId, note: correctionNoteTrimmed } } : {}),
      });
    } catch (err) {
      const message = invoiceSubmissionErrorMessage(err);
      if (err instanceof InvoiceSubmissionError && err.errorCode === FIRM_REQUIRED_ERROR_CODE && loadFirmsRef.current) {
        // K1: the server says the caller has several firms although the first answer showed none to choose (unknown, or stale).
        // Ask again; with several firms the shell is rebuilt with the "Choose firm" step first and the file and details are kept.
        firmRequiredMessage.current = message;
        setFirms(null);
        setFirmsReload(n => n + 1);
      }
      // WizardShell shows a thrown message above the step and stays on it: the flow does not advance.
      throw new Error(message);
    } finally {
      submittingRef.current = false;
    }
    onSubmitted?.(accepted);

    // iss048: the title and icon follow the polled status. One store per submission; the outcome (the only poller) feeds it.
    const statusStore = createStatusStore();
    return {
      icon: <InvoiceResultIcon store={statusStore} />,
      title: <InvoiceResultTitle store={statusStore} />,
      body: (
        <InvoiceSubmissionOutcome
          onStatusChange={statusStore.set}
          submissionId={accepted.submissionId}
          trackingNumber={accepted.trackingNumber}
          submittedWarning={accepted.warning}
          getStatus={getStatus}
          pollIntervalMs={pollIntervalMs}
          processingNote={processingNote}
          renderReport={renderReport}
          keepPolling={keepPolling}
          renderAccepted={renderAccepted}
          onOpenInvoice={onOpenInvoice}
          onOpenRecord={onOpenRecord}
          showReasonCode={showReasonCode}
        />
      ),
      actions: (
        <InvoiceResultCloseButton
          store={statusStore}
          label={doneLabel}
          processingLabel={processingCloseLabel ?? doneLabel}
          onClick={onClose}
        />
      ),
    };
  }, [
    chosenRecord,
    file,
    firmInvoiceNumberTrimmed,
    poNumber,
    needsFirmStep,
    chosenFirm,
    correction,
    correctionNoteTrimmed,
    noteProblem,
    firmGateOk,
    submit,
    onSubmitted,
    getStatus,
    pollIntervalMs,
    renderReport,
    keepPolling,
    renderAccepted,
    onOpenInvoice,
    onOpenRecord,
    showReasonCode,
    onClose,
    doneLabel,
    processingCloseLabel,
    processingNote,
  ]);

  // A correction sends one request at a time: a second Submit while one is in flight (a double click, a key repeat that lands before
  // the shell has re-rendered its button) JOINS the request in flight and gets its answer, so one click sequence sends exactly one
  // Correction. Two Corrections of one invoice can both be received (095f-2e2a K2: the second fails at commit, after the user saw
  // "received"). A new invoice is not guarded: `correction` absent leaves the call exactly as it was.
  const inFlightFinish = React.useRef<Promise<IWizardSuccessConfig | void> | null>(null);
  const handleFinish = React.useCallback((): Promise<IWizardSuccessConfig | void> => {
    if (!correction) return finishOnce();
    if (inFlightFinish.current) return inFlightFinish.current;
    const run = finishOnce();
    inFlightFinish.current = run;
    const release = () => {
      if (inFlightFinish.current === run) inFlightFinish.current = null;
    };
    run.then(release, release);
    return run;
  }, [correction, finishOnce]);

  // ── Steps ───────────────────────────────────────────────────────────────
  const firmStep: IWizardStepConfig = {
    id: 'firm',
    label: 'Firm',
    renderContent: () => (
      <div className={styles.stepContent}>
        <Text size={200} className={styles.caption}>
          {`Step 1 of ${totalSteps}`}
        </Text>
        <Text size={400} weight="semibold">
          Choose the firm this invoice is from
        </Text>
        {notice && (
          <MessageBar intent="warning" role="alert">
            <MessageBarBody>{notice}</MessageBarBody>
          </MessageBar>
        )}
        <Text size={300}>{firmChoiceIntro}</Text>
        <div className={styles.recordList}>
          <RadioGroup
            aria-label="Firms"
            value={firmId}
            onChange={(_e, data) => {
              setFirmId(data.value);
              setNotice(null);
            }}
          >
            {(firms ?? []).map(firm => (
              <Radio
                key={firm.firmId}
                value={firm.firmId}
                label={<span className={styles.recordLabel}>{firm.name}</span>}
              />
            ))}
          </RadioGroup>
        </div>
      </div>
    ),
    canAdvance: () => chosenFirm !== null,
  };

  // The Record step's Retry for a failed or partial list read: reads the list again (the records effect), as the locked gate's does.
  const recordsRetry = (
    <MessageBarActions>
      <Button
        size="small"
        onClick={() => {
          recordsReadRef.current?.focus();
          setRecordsReload(n => n + 1);
        }}
        data-testid="records-read-retry"
      >
        Retry
      </Button>
    </MessageBarActions>
  );

  const recordStep: IWizardStepConfig = {
    id: 'record',
    label: 'Record',
    renderContent: () => (
      <div className={styles.stepContent}>
        <Text size={200} className={styles.caption}>
          {stepCaption(1)}
        </Text>
        <Text size={400} weight="semibold">
          Choose the record this invoice is for
        </Text>

        {lookupOnly && (
          <div className={styles.lookupRow}>
            <Button
              appearance="secondary"
              onClick={() => void handleLookupRecord()}
              disabled={lookingUp}
              data-testid="choose-record-button"
            >
              Choose a record
            </Button>
            {selected && (
              <Text size={300} className={styles.recordLabel} data-testid="selected-record">
                {`Selected: ${recordLabel(selected)} · ${KIND_LABEL[selected.kind]}`}
              </Text>
            )}
          </div>
        )}
        {lookupError && (
          <MessageBar intent="warning" role="alert" data-testid="record-lookup-error">
            <MessageBarBody>{lookupError}</MessageBarBody>
            <MessageBarActions>
              <Button
                size="small"
                disabled={lookingUp}
                onClick={() => void handleLookupRecord()}
                data-testid="record-lookup-retry"
              >
                Retry
              </Button>
            </MessageBarActions>
          </MessageBar>
        )}

        {notice && !needsFirmStep && (
          <MessageBar intent="warning" role="alert">
            <MessageBarBody>{notice}</MessageBarBody>
          </MessageBar>
        )}
        {/* def073: the list below is the fallback of a host with no record lookup (the external SPA); a lookup host never reads or shows it. */}
        {/* The read's state lives in one always-mounted container, so focus stays in the step when Retry is replaced by the spinner. */}
        <div ref={recordsReadRef} tabIndex={-1} data-testid="records-read-state">
          {!lookupOnly && recordsError && (
            <MessageBar intent="error" role="alert" data-testid="records-read-failed">
              <MessageBarBody>{recordsError}</MessageBarBody>
              {recordsRetry}
            </MessageBar>
          )}
          {!lookupOnly && !recordsError && records === null && <Spinner size="small" label="Loading your records" />}
          {records !== null && recordsPartial && (
            <MessageBar intent="warning" data-testid="records-partial">
              <MessageBarBody>
                Some of your records could not be loaded, so this list is incomplete. Try again in a moment.
              </MessageBarBody>
              {recordsRetry}
            </MessageBar>
          )}
        </div>
        {records !== null && recordsTruncated && (
          <MessageBar intent="warning" data-testid="records-truncated">
            <MessageBarBody>
              Only the first part of your list is shown, and the search box searches only those records. If the record
              you need is missing, contact your administrator.
            </MessageBarBody>
          </MessageBar>
        )}
        {records !== null && records.length === 0 && (
          <MessageBar intent="info">
            <MessageBarBody>
              {recordFirmId
                ? 'No record that you can submit an invoice against is linked to this firm.'
                : 'You do not have a record to submit an invoice against.'}
            </MessageBarBody>
          </MessageBar>
        )}
        {records !== null && records.length > 0 && (
          <>
            <Field label="Find a record">
              <Input value={recordFilter} onChange={(_e, data) => setRecordFilter(data.value)} />
            </Field>
            <div className={styles.recordList}>
              <RadioGroup
                aria-label="Records"
                value={selected ? recordKey(selected) : ''}
                onChange={(_e, data) => {
                  lookedUpRef.current = null;
                  setSelected(records.find(r => recordKey(r) === data.value) ?? null);
                }}
              >
                {visibleRecords.map(record => (
                  <Radio
                    key={recordKey(record)}
                    value={recordKey(record)}
                    label={
                      <span
                        className={styles.recordLabel}
                      >{`${recordLabel(record)} · ${KIND_LABEL[record.kind]}`}</span>
                    }
                  />
                ))}
              </RadioGroup>
              {visibleRecords.length === 0 && <Text size={200}>No record matches that search.</Text>}
            </div>
          </>
        )}
      </div>
    ),
    canAdvance: () => selected !== null,
  };

  // With a locked record the check above is shown here, on the first step after the firm step, in place of the upload: the
  // user can go Back to another firm (when there is a firm step) or Cancel, and nothing is submitted until the record passes.
  const renderLockedGate = (): React.ReactNode => {
    if (lockedCheck === 'loading') return <Spinner size="small" label="Checking this record" />;
    if (lockedCheck === 'missing') {
      return (
        <MessageBar intent="warning" role="alert" data-testid="locked-record-missing">
          <MessageBarBody>{LOCKED_RECORD_MISSING_MESSAGE}</MessageBarBody>
        </MessageBar>
      );
    }
    // 'unreadable': today's read messages (the failure text, or the partial / truncated note), with a Retry.
    const retry = (
      <MessageBarActions>
        <Button
          size="small"
          onClick={() => {
            lockedGateRef.current?.focus();
            setRecordsReload(n => n + 1);
          }}
        >
          Retry
        </Button>
      </MessageBarActions>
    );
    if (recordsError) {
      return (
        <MessageBar intent="error" role="alert" data-testid="locked-record-read-failed">
          <MessageBarBody>{recordsError}</MessageBarBody>
          {retry}
        </MessageBar>
      );
    }
    if (recordsPartial) {
      return (
        <MessageBar intent="warning" role="alert" data-testid="records-partial">
          <MessageBarBody>
            Some of your records could not be loaded, so this list is incomplete. Try again in a moment.
          </MessageBarBody>
          {retry}
        </MessageBar>
      );
    }
    return (
      <MessageBar intent="warning" role="alert" data-testid="records-truncated">
        <MessageBarBody>
          Only the first part of your list could be read, so this record could not be checked. Try again, or contact
          your administrator.
        </MessageBarBody>
        {retry}
      </MessageBar>
    );
  };

  // DEF-072: the firm check of the chosen record, shown above the upload (and in its place until the record has a firm).
  const renderFirmGate = (): React.ReactNode => {
    const seam = recordFirms;
    const record = gateRecord;
    if (!seam || !record || !gateKey || firmGateState === null) return null;
    // After an add, only the server's own words about access (uac-r2 condition 3), in EVERY state: a read of the firms that fails after
    // the add must not hide that the add happened, or the pending pass's Retry. Nothing when there was no add here.
    const addedBlock = addedHere ? (
      <>
        {addedHere.notice && (
          <MessageBar intent="success" data-testid="record-firm-added-notice">
            <MessageBarBody>{addedHere.notice}</MessageBarBody>
          </MessageBar>
        )}
        {addedHere.pending && (
          <MessageBar intent="warning" data-testid="record-firm-access-pending">
            <MessageBarBody>{RECORD_FIRM_ACCESS_PENDING_MESSAGE}</MessageBarBody>
            <MessageBarActions>
              <Button
                size="small"
                disabled={addedHere.retrying}
                onClick={() => void retryPendingAdd()}
                data-testid="record-firm-access-retry"
              >
                Retry
              </Button>
            </MessageBarActions>
          </MessageBar>
        )}
        {addedHere.retryRefusal && (
          <MessageBar intent="error" role="alert" data-testid="record-firm-retry-refusal">
            <MessageBarBody>{addedHere.retryRefusal}</MessageBarBody>
          </MessageBar>
        )}
      </>
    ) : null;
    let stateBlock: React.ReactNode = null;
    if (firmGateState === 'loading') {
      stateBlock = <Spinner size="small" label="Checking the firms on this record" />;
    } else if (firmGateState === 'error') {
      stateBlock = (
        <MessageBar intent="error" role="alert" data-testid="record-firms-read-failed">
          <MessageBarBody>{firmGate?.message ?? RECORD_FIRMS_READ_FAILED}</MessageBarBody>
          <MessageBarActions>
            <Button
              size="small"
              onClick={() => {
                firmGateRef.current?.focus();
                setFirmGate({ key: gateKey, state: 'loading' });
                setFirmGateReload(n => n + 1);
              }}
            >
              Retry
            </Button>
          </MessageBarActions>
        </MessageBar>
      );
    } else if (firmGateState === 'none') {
      // uac-r2 condition 1: the add is offered only here, for a record with no firm (the adapter checks again right before it sends).
      stateBlock = (
        <>
          <MessageBar intent="warning" role="alert" data-testid="record-no-firm">
            <MessageBarBody>{NO_FIRM_ON_RECORD_MESSAGE}</MessageBarBody>
            {addOpenKey !== gateKey && (
              <MessageBarActions>
                <Button
                  size="small"
                  ref={addOpenButtonRef}
                  onClick={() => setAddOpenKey(gateKey)}
                  data-testid="record-firm-add-open"
                >
                  Add a law firm…
                </Button>
              </MessageBarActions>
            )}
          </MessageBar>
          {addOpenKey === gateKey && (
            <RecordFirmAddPanel
              key={gateKey}
              recordLabel={recordLabel(record)}
              listLawFirms={seam.listLawFirms}
              lookupFirm={seam.lookupFirm}
              addFirm={sendRecordFirmAdd}
              busy={addInFlightKey === gateKey}
              onCancel={() => {
                firmGateRef.current?.focus();
                setAddOpenKey(null);
                setFocusAddOpen(true);
              }}
            />
          )}
        </>
      );
    }
    return (
      <>
        {addedBlock}
        {stateBlock}
      </>
    );
  };

  const fileStep: IWizardStepConfig = {
    id: 'file',
    label: 'File',
    renderContent: () => (
      <div className={styles.stepContent}>
        <Text size={200} className={styles.caption}>
          {stepCaption(2)}
        </Text>
        {/* With a locked record there is no Record step to carry a refusal's notice (firm_required with no choice to make). */}
        {lockedRecord && notice && !needsFirmStep && (
          <MessageBar intent="warning" role="alert" data-testid="locked-record-notice">
            <MessageBarBody>{notice}</MessageBarBody>
          </MessageBar>
        )}
        {lockedRecord && (
          <div ref={lockedGateRef} tabIndex={-1} className={styles.lockedGate} data-testid="locked-record-gate">
            {lockedCheck !== null && lockedCheck !== 'ok' ? renderLockedGate() : null}
          </div>
        )}
        {gateKey !== null && (
          <div ref={firmGateRef} tabIndex={-1} className={styles.lockedGate} data-testid="record-firm-gate">
            {renderFirmGate()}
          </div>
        )}
        {(lockedCheck === null || lockedCheck === 'ok') && firmGateOk && (
          <>
            <Text size={400} weight="semibold">
              Upload the invoice PDF
            </Text>
            <Text size={300}>Drag a PDF here or browse (one file, up to {formatBytes(maxFileSizeBytes)}).</Text>
            <FileUploadZone
              onFilesAccepted={handleFilesAccepted}
              onValidationErrors={handleFileErrors}
              validationConfig={PDF_VALIDATION(maxFileSizeBytes)}
            />
            {fileNotices.map((notice, i) => (
              <MessageBar key={i} intent="warning">
                <MessageBarBody>
                  {notice.fileName}: {notice.reason}
                </MessageBarBody>
              </MessageBar>
            ))}
            {file && <UploadedFileList files={[file]} onRemove={handleRemoveFile} />}
          </>
        )}
      </div>
    ),
    canAdvance: () => file !== null && (lockedCheck === null || lockedCheck === 'ok') && firmGateOk,
  };

  const steps: IWizardStepConfig[] = [
    ...(needsFirmStep ? [firmStep] : []),
    ...(lockedRecord ? [] : [recordStep]),
    fileStep,
    {
      id: 'details',
      label: 'Details',
      renderContent: () => (
        <div className={styles.stepContent}>
          <Text size={200} className={styles.caption}>
            {stepCaption(3)}
          </Text>
          <Text size={400} weight="semibold">
            Invoice details
          </Text>
          <Field
            label="Firm invoice number"
            required
            hint={
              correction
                ? 'A corrected invoice keeps the number of the invoice it replaces.'
                : 'The number on the invoice as your firm issued it.'
            }
          >
            <Input
              value={firmInvoiceNumber}
              maxLength={FIRM_INVOICE_NUMBER_MAX}
              readOnly={correction !== undefined}
              onChange={(_e, data) => setFirmInvoiceNumber(data.value)}
            />
          </Field>
          <Field label="PO number (optional)">
            <Input value={poNumber} maxLength={PO_NUMBER_MAX} onChange={(_e, data) => setPoNumber(data.value)} />
          </Field>
          {correction && (
            <div data-testid="correction-note-field">
              {/* No maxLength (ISS-027): a browser cuts a paste without a word. The box counts and says when the note is too long. */}
              <Field
                label="Note"
                required
                hint="Why this invoice is corrected. Recorded with the replacement."
                validationState={correctionNote !== '' && noteProblem ? 'error' : 'none'}
                validationMessage={correctionNote !== '' ? (noteProblem ?? undefined) : undefined}
              >
                <Textarea
                  value={correctionNote}
                  onChange={(_e, data) => setCorrectionNote(data.value)}
                  resize="vertical"
                  rows={3}
                  aria-label="Correction note"
                  data-testid="correction-note"
                />
              </Field>
              <Text size={200} className={styles.noteCount} data-testid="correction-note-count">
                {correctionNoteCounterText(correctionNote)}
              </Text>
            </div>
          )}
          <div className={styles.summary}>
            <Text size={200} weight="semibold">
              Summary
            </Text>
            {correction && <Text size={200}>Replaces invoice: {correction.firmInvoiceNumber}</Text>}
            {chosenFirm && <Text size={200}>Firm: {chosenFirm.name}</Text>}
            {!chosenFirm && correction?.firmName && <Text size={200}>Firm: {correction.firmName}</Text>}
            <Text size={200}>
              Record: {chosenRecord ? `${recordLabel(chosenRecord)} (${KIND_LABEL[chosenRecord.kind]})` : '-'}
            </Text>
            <Text size={200}>File: {file ? `${file.name} (${formatBytes(file.sizeBytes)})` : '-'}</Text>
          </div>
        </div>
      ),
      canAdvance: () =>
        chosenRecord !== null &&
        file !== null &&
        firmInvoiceNumberTrimmed.length > 0 &&
        (!needsFirmStep || chosenFirm !== null) &&
        (correction === undefined || noteProblem === null) &&
        firmGateOk,
    },
  ];

  // The shell fixes its steps at mount: wait for the firm list (see above).
  // Embedded there is no modal to keep: a bare spinner stands in until the list is known.
  if (firms === null && embedded) {
    return open ? (
      <div className={styles.compact}>
        <Spinner size="small" label="Loading" />
      </div>
    ) : null;
  }

  // In a modal the shell stays mounted while the list is read (the first read, and the read after `firm_required`): a bare spinner
  // would show outside the modal frame, and unmounting the shell would close and reopen the dialog and lose its focus. It holds a
  // single "Loading" step, and `resetKey` rebuilds it in place with the real steps once the list is known.
  const loadingSteps: IWizardStepConfig[] = [
    {
      id: 'loading',
      label: 'Loading',
      renderContent: () => (
        <div className={styles.stepContent}>
          <Spinner size="small" label="Loading" />
        </div>
      ),
      canAdvance: () => false,
    },
  ];

  return (
    <div className={styles.compact}>
      <WizardShell
        open={open}
        embedded={embedded}
        hideTitle={hideTitle}
        uiScale={uiScale}
        title={title}
        steps={firms === null ? loadingSteps : steps}
        resetKey={firms === null ? 'loading' : `ready-${firmsReload}`}
        onClose={handleShellClose}
        onFinish={handleFinish}
        finishLabel="Submit invoice"
        finishingLabel="Submitting..."
      />
    </div>
  );
};

InvoiceSubmissionWizard.displayName = 'InvoiceSubmissionWizard';
