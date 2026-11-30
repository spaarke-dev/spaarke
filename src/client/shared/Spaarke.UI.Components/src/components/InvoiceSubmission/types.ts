/**
 * InvoiceSubmission types (ebilling-r1 task 051, FR-18 / FR-19).
 *
 * The wizard is host-agnostic (ADR-012): it never imports SPA auth, Xrm or a BFF URL. The host (the external SPA
 * today, the internal CreateInvoiceWizard rewire in task 052) injects three data callbacks and adapts its own
 * transport errors to {@link InvoiceSubmissionError}. Shapes mirror the BFF contract in
 * projects/ebilling-r1/notes/044-submission-operation.md section 2.
 */

/** The core record kinds an invoice is submitted against (the BFF routes: matters, projects, workassignments). */
export type InvoiceCoreRecordKind = 'matter' | 'project' | 'workassignment';

/** One choosable core record in the Record step. */
export interface InvoiceCoreRecordOption {
  kind: InvoiceCoreRecordKind;
  /** The record GUID. */
  recordId: string;
  /** Display name. */
  name: string;
  /** Human-readable number or reference, when the record has one. */
  number?: string | null;
}

/**
 * What `loadRecords` resolves with. `truncated` is true when the list is a prefix of the accessible records (a row cap
 * was reached, so a record may be missing and the search box cannot find it). `partial` is true when a source could not be
 * read at all, so the records of that source are missing (a retry may fix it). The Record step says which.
 */
export interface InvoiceCoreRecordList {
  records: InvoiceCoreRecordOption[];
  truncated?: boolean;
  partial?: boolean;
}

/**
 * What the wizard asks `loadRecords` for. `firmId` is set when the firm of the invoice is known (the one firm of a
 * single-firm caller, or the one chosen in the "Choose firm" step): the host lists only the records linked to that firm
 * (D-106), because the server refuses a firm that is not linked to the record. Absent when the firms are unknown.
 */
export interface InvoiceRecordQuery {
  firmId?: string;
}

/** One firm the user can submit for (a row of the "Choose firm" step). */
export interface InvoiceFirmOption {
  /** The firm's organization GUID: the value a host sends as `firmId`. */
  firmId: string;
  /** Display name. */
  name: string;
}

/**
 * What the wizard hands the host's `submit` callback. The server decides authorization and, for a single-firm caller,
 * the firm itself (so none is named); `firmId` is set only when the user chose one in the "Choose firm" step.
 */
export interface InvoiceSubmissionInput {
  record: InvoiceCoreRecordOption;
  file: File;
  /** Required (D-91); already trimmed and non-empty. */
  firmInvoiceNumber: string;
  /** Optional; trimmed, undefined when blank. */
  poNumber?: string;
  /**
   * The firm the user picked in the "Choose firm" step, which exists only for a caller with more than one firm. Absent
   * for everyone else. The server still checks it is one of the caller's own firms (403 otherwise).
   */
  firmId?: string;
  /**
   * Set only for a corrected invoice (ebilling-r1 095f-2e2b): the invoice this submission replaces and why. The host sends
   * `mode=Correction`, `invoiceId` and `correctionNote`. Absent for a new invoice, which sends none of the three.
   */
  correction?: InvoiceSubmissionCorrectionInput;
}

/** The correction part of {@link InvoiceSubmissionInput}. */
export interface InvoiceSubmissionCorrectionInput {
  /** The invoice being replaced. */
  invoiceId: string;
  /** Why the invoice is corrected: required, already trimmed and non-empty. */
  note: string;
}

/**
 * The invoice a corrected submission replaces, as the host read it (the correction prefill of the BFF). The wizard prefills the firm
 * invoice number from it, fixes the record and the firm to it, asks for the note, and hands `invoiceId` and the note to `submit`.
 */
export interface InvoiceCorrectionTarget {
  /** The invoice being replaced. */
  invoiceId: string;
  /** Its firm invoice number: a correction keeps it (the server refuses another). */
  firmInvoiceNumber: string;
  /** Its one core record: the correction is for this record only. */
  record: InvoiceCoreRecordOption;
  /** Its firm: the correction keeps the firm (the server refuses another), so there is no firm step. */
  firmId: string;
  /** The firm's display name, for the summary. */
  firmName?: string;
  /** The tracking number of the invoice's own submission, when it has one. */
  trackingNumber?: string | null;
}

/**
 * A received invoice that is on hold for its billing terms (ebilling-r1 082c). `message` is the server's own fixed
 * sentence, shown as written (one copy of the wording, the server's); `code` is the stable reason code, which this UI
 * never branches on (tests only).
 */
export interface InvoiceSubmissionWarning {
  code: string;
  message: string;
}

/** The 202 body of the submit route. */
export interface InvoiceSubmissionAccepted {
  submissionId: string;
  jobId?: string | null;
  /** Never null from the BFF today (D-87 / D-91); tolerated as null so a host adapter cannot break the screen. */
  trackingNumber: string | null;
  statusUrl?: string | null;
  /**
   * ebilling-r1 082c-3: the PROVISIONAL warning of the server's advisory pre-check (today no billing terms are set up
   * for the record). Absent on a 202 without one (an older server, an internal route, or terms in force). The result
   * screen shows it as a quiet note under Processing and drops it when the terminal status arrives: the status view's
   * own {@link InvoiceSubmissionStatusView.warning} (or none) is then authoritative.
   */
  warning?: InvoiceSubmissionWarning | null;
}

/** The server-side lifecycle of a submission. `Received` and `Processing` both read as "Processing" to the user. */
export type InvoiceSubmissionStatusName = 'Received' | 'Processing' | 'Accepted' | 'Rejected' | 'Failed';

/** The status view both GET routes return (the fields this UI reads). */
export interface InvoiceSubmissionStatusView {
  submissionId: string;
  trackingNumber?: string | null;
  firmInvoiceNumber?: string | null;
  poNumber?: string | null;
  /** Null when the stored value is unknown to the BFF. */
  status: string | null;
  /** The stable reason code of a terminal outcome, when the job set one. */
  outcomeReasonCode?: string | null;
  receivedOn?: string | null;
  /**
   * ebilling-r1 082c-2 / 082c-3: an Accepted invoice that is held for review for its billing terms. Absent when the
   * invoice is not held. When present, the Accepted screen shows ONE warning bar (the server's `message`) in place of
   * the green Accepted bar.
   */
  warning?: InvoiceSubmissionWarning | null;
  /**
   * ebilling-r1 iss052: the invoice of an Accepted submission, sent only by the external single read and only when the caller may see
   * that invoice. Absent for every other status, a hidden invoice, the internal route and the list. The result screen offers
   * "Open invoice" only when this is a GUID, the status is Accepted and the host passed `onOpenInvoice`.
   */
  invoiceId?: string | null;
  /** The core record the submission is filed against, as the BFF sends it; absent or null when the row names none. */
  coreRecord?: InvoiceSubmissionStatusCoreRecord | null;
}

/**
 * The status view's `coreRecord` on the wire. The BFF writes `kind` as its enum's number (0 matter, 1 project, 2 work assignment);
 * a name (`'matter'`, `'Project'`, `'workassignment'`, ...) is read too. Read it through {@link invoiceSubmissionRecordOf}.
 */
export interface InvoiceSubmissionStatusCoreRecord {
  kind: number | string;
  recordId: string;
}

/** The core record a result screen offers to open (`onOpenRecord`): a known kind and a GUID. */
export interface InvoiceSubmissionRecordRef {
  kind: InvoiceCoreRecordKind;
  recordId: string;
}

const GUID_PATTERN = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** True for a GUID string (the wire is untrusted: anything else is not offered as a link). */
export function isInvoiceSubmissionGuid(value: unknown): value is string {
  return typeof value === 'string' && GUID_PATTERN.test(value);
}

const KIND_BY_NUMBER: readonly InvoiceCoreRecordKind[] = ['matter', 'project', 'workassignment'];

/** The status view's core record as a known kind and a GUID; null when it is absent or not understood. */
export function invoiceSubmissionRecordOf(
  view: Pick<InvoiceSubmissionStatusView, 'coreRecord'> | null | undefined
): InvoiceSubmissionRecordRef | null {
  const core = view?.coreRecord;
  if (!core || typeof core !== 'object' || !isInvoiceSubmissionGuid(core.recordId)) return null;
  let kind: InvoiceCoreRecordKind | undefined;
  if (typeof core.kind === 'number') {
    kind = Number.isInteger(core.kind) ? KIND_BY_NUMBER[core.kind] : undefined;
  } else if (typeof core.kind === 'string') {
    const name = core.kind.toLowerCase();
    kind = KIND_BY_NUMBER.find(k => k === name);
  }
  return kind ? { kind, recordId: core.recordId } : null;
}

/** The invoice the result screen may offer to open: an Accepted view's GUID `invoiceId`; null otherwise. */
export function invoiceSubmissionInvoiceIdOf(view: InvoiceSubmissionStatusView | null | undefined): string | null {
  return view?.status === 'Accepted' && isInvoiceSubmissionGuid(view.invoiceId) ? view.invoiceId : null;
}

/** One page of the active law firms a record can be given (ebilling-r1 DEF-072, 095g `GET /api/finance/firms`). */
export interface InvoiceLawFirmPage {
  items: InvoiceFirmOption[];
  /** True only when the server said there is another page. */
  hasMore: boolean;
}

/**
 * What one add of a firm to a record came to (ebilling-r1 DEF-072, 095g `POST .../core-records/{type}/{id}/firms` with `{ add }`).
 * - `added`: the 200 (a repeat, the firm already there, is one too). `firms` is the record's firms after the write, `null` when the
 *   server could not read them back. `notice` is the server's own sentence about access, shown as returned; `null` says nothing.
 *   `accessState: 'pending'`: the firm is assigned but the access pass did not finish; sending the same add again finishes it.
 * - `refused`: the sentence to show. `firmsMayHaveChanged`: the refusal says the record's firms changed meanwhile, so read them again.
 */
export type InvoiceRecordFirmAddOutcome =
  | {
      kind: 'added';
      firms: InvoiceFirmOption[] | null;
      accessState: 'applied' | 'pending';
      notice: string | null;
    }
  | { kind: 'refused'; message: string; firmsMayHaveChanged: boolean };

/**
 * ebilling-r1 DEF-072: the host's seam for a record with no firm. An internal host only (the external SPA passes none, and the
 * server's uniform 404 refuses an external caller anyway). The server decides every add; the wizard only ever sends an add.
 */
export interface InvoiceRecordFirms {
  /** The active firms assigned to the record, read fresh (§8 GET). Rejects with an Error whose message is the sentence to show. */
  loadRecordFirms: (record: InvoiceCoreRecordOption) => Promise<InvoiceFirmOption[]>;
  /** One page of the law firms a record can be given. Rejects with an Error whose message is the sentence to show. */
  listLawFirms: (args: { search?: string; page: number }) => Promise<InvoiceLawFirmPage>;
  /** Adds the firm to the record (the body is exactly `{ add }`). Never rejects: a failure is a `refused` outcome. */
  addFirm: (record: InvoiceCoreRecordOption, firmId: string) => Promise<InvoiceRecordFirmAddOutcome>;
  /**
   * Optional (ebilling-r1 def073): opens the host's law-firm lookup (a Dataverse lookup side pane over the law firms) and resolves with
   * the firm the user chose, or `null` when the user cancelled. PRESENT: "Add a law firm…" shows a "Choose a law firm" button in place of
   * the search list, and `listLawFirms` is not called. ABSENT (a host with no Xrm): the in-panel search list. The server's add route
   * still decides what may be added, so the lookup is a convenience and never a rule.
   */
  lookupFirm?: () => Promise<InvoiceFirmOption | null>;
}

/** The data callbacks a host provides (`loadFirms` is optional). */
export interface InvoiceSubmissionCallbacks {
  /**
   * The accessible core records the user may choose from. Called again when the firm changes; `query.firmId` (when set)
   * asks for the records linked to that firm only.
   */
  loadRecords: (query: InvoiceRecordQuery) => Promise<InvoiceCoreRecordList>;
  /**
   * The firms the signed-in user belongs to; `null` means UNKNOWN (an older server, eBilling off, a failed read), which
   * is not "no firm". The wizard adds a required "Choose firm" step only when this resolves with MORE THAN ONE firm;
   * with none, one, null or a rejection there is no step and no `firmId` is sent (the server picks a single firm itself).
   * When the server then answers `firm_required` (it could not pick), the wizard calls this again and, if the caller now
   * has several firms, inserts the step. A host with no firm concept omits it.
   */
  loadFirms?: () => Promise<InvoiceFirmOption[] | null>;
  /** Submits the invoice. Rejects with {@link InvoiceSubmissionError} (or any Error) on a refusal. */
  submit: (input: InvoiceSubmissionInput) => Promise<InvoiceSubmissionAccepted>;
  /** Reads one submission's current status from the server. */
  getStatus: (submissionId: string) => Promise<InvoiceSubmissionStatusView>;
}

/**
 * A refusal from the host's transport, in the shape the screen needs. The host adapts its own error type (the SPA's
 * `ApiError` carrying a ProblemDetails body) to this; the screen never sees a transport type.
 */
export class InvoiceSubmissionError extends Error {
  /** HTTP status of the refusal, when it came from the server. Absent for a network failure. */
  readonly statusCode?: number;
  /** The ProblemDetails `errorCode` extension (for example `ebilling.submission.not_pdf`). */
  readonly errorCode?: string;
  /** The ProblemDetails `detail`: the server's own user-facing sentence. */
  readonly detail?: string;
  /** The ProblemDetails `reason` extension: a 409 `correction_not_allowed` says why (`invoice_status`, `different_firm`, ...). */
  readonly reason?: string;

  constructor(init: { message?: string; statusCode?: number; errorCode?: string; detail?: string; reason?: string }) {
    super(init.message ?? init.detail ?? 'The invoice submission request failed.');
    this.name = 'InvoiceSubmissionError';
    this.statusCode = init.statusCode;
    this.errorCode = init.errorCode;
    this.detail = init.detail;
    if (init.reason !== undefined) this.reason = init.reason;
  }
}

/** The `errorCode` of a feature-off answer (503). A host hides its submit entry on this code only. */
export const EBILLING_DISABLED_ERROR_CODE = 'ebilling.disabled';

/** The `errorCode` of "the caller has several firms and none was named" (400). The wizard answers it by asking for the firms again. */
export const FIRM_REQUIRED_ERROR_CODE = 'ebilling.submission.firm_required';

/** The `errorCode` of a Correction with no note (400). The wizard holds Submit off without a note; this is the server's backstop. */
export const CORRECTION_NOTE_REQUIRED_ERROR_CODE = 'ebilling.submission.correction_note_required';

/** The `errorCode` of a Correction the intake refuses (409); the `reason` extension says why. Nothing was saved. */
export const CORRECTION_NOT_ALLOWED_ERROR_CODE = 'ebilling.submission.correction_not_allowed';

/**
 * Client-side wording only (as `NO_FIRM_LINKED_ERROR_CODE` of the internal host): the server answers a Correction of an invoice the caller
 * cannot write, or that does not exist, with one uniform 404 that carries no `errorCode`. The internal host gives that answer this code so
 * the screen says what happened to the correction, not "that submission was not found".
 */
export const CORRECTION_UNAVAILABLE_ERROR_CODE = 'ebilling.submission.correction_unavailable';

/** True for the 503 `ebilling.disabled` answer, and for nothing else (an outage 503 carries another code). */
export function isEbillingDisabledError(err: unknown): boolean {
  return (
    err instanceof InvoiceSubmissionError && err.statusCode === 503 && err.errorCode === EBILLING_DISABLED_ERROR_CODE
  );
}

/** Statuses after which the server will not change the answer. */
export function isTerminalStatus(status: string | null | undefined): boolean {
  return status === 'Accepted' || status === 'Rejected' || status === 'Failed';
}
