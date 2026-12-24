/**
 * Invoice Review API client (ebilling-r1 task 110): every BFF call the page makes, through `authenticatedFetch` (ADR-028).
 *
 *   Task 100  GET  /api/finance/invoices/{invoiceId}/review                         the read model (header, totals, lines, findings, boxes)
 *             POST /api/finance/invoices/{invoiceId}/lines/{lineId}/decision        Accept / Reduce / Disallow one line
 *             POST /api/finance/invoices/{invoiceId}/lines/decisions                one action and reason on several lines (bulk, by rule)
 *             POST /api/finance/invoices/{invoiceId}/lines/accept-clean             Accept all Clean lines
 *   Task 101  POST /api/finance/invoices/{invoiceId}/lines/{lineId}/corrections     correct or confirm one line value
 *             POST /api/finance/invoices/{invoiceId}/header/corrections             correct or confirm one header value
 *             GET  /api/finance/invoices/{invoiceId}/corrections                    the invoice's correction rows, newest first
 *   Task 092  GET  /api/finance/files/{fileId}/content                              the invoice PDF bytes (the read model's invoicePdfFileId)
 *   Task 102  adjustment lines and the stored totals arrive in the read model; adding one is 111's approve wizard.
 *   Task 164  POST /api/finance/invoices/{invoiceId}/lines                                  Add line: a reviewer adds a Fee or Expense line the firm did not bill
 *   Task 095d-3  GET /api/finance/core-records/{entityType}/{entityId}/firms   the firms linked to the invoice's core record (contract section 8)
 *             POST /api/finance/invoices/{invoiceId}/firm                         Set firm: give an invoice that has none its firm (tracking number, rules re-run)
 *
 * Task 095f-2ui: `decideLine`, `decideLines`, `correctLine` and `correctHeader` (a correct and a confirm) take an optional `note`; a blank or
 * whitespace-only note is left out of the request, never sent as null or "". `acceptClean` never takes one.
 *
 * The page decides nothing the server owns (ADR-002, I-1): it never computes a total, a status or who may decide. Every outcome is the
 * server's answer. `authenticatedFetch` THROWS on any non-2xx (`ApiError` with the parsed ProblemDetails) and on an exhausted 401
 * (`AuthError`); every outcome is decided in the `catch` through the `@spaarke/auth` guards. Mirrors
 * `src/solutions/InvoiceFiles/src/services/invoiceFilesApi.ts`.
 */

import { isApiError, isAuthFailure, problemOf, type AuthenticatedFetchFn } from '@spaarke/auth';
import { noteMember } from './noteModel';

// ─────────────────────────────────────────────────────────────────────────────
// Wire types (the BFF's JSON, camelCase): InvoiceReviewReadService.cs, InvoiceLineDecisionService.cs, InvoiceCorrectionService.cs
// ─────────────────────────────────────────────────────────────────────────────

export type Severity = 'Info' | 'Warning' | 'Critical';
export type LineStatus = 'Pending' | 'Clean' | 'Flagged' | 'Accepted' | 'Reduced' | 'Disallowed';
export type LineType = 'Fee' | 'Expense' | 'Adjustment';

export interface ReviewRef {
  id: string;
  name: string | null;
}

export interface ReviewCoreRecord {
  /** `matter`, `project` or `workAssignment`. */
  type: string;
  id: string;
  name: string | null;
}

export interface ReviewHeader {
  invoiceId: string;
  name: string | null;
  firmInvoiceNumber: string | null;
  trackingNumber: string | null;
  firm: ReviewRef | null;
  coreRecord: ReviewCoreRecord | null;
  /** ISO date (yyyy-mm-dd). */
  invoiceDate: string | null;
  periodStart: string | null;
  periodEnd: string | null;
  /** Lifecycle status name: `InReview`, `Approved`, `SentToAp`, `Paid`, `Rejected`, `ReturnedToFirm`, `Cancelled`, `Unknown`. */
  status: string;
  statusCode: number;
  /** A blocked internal submission awaiting Override / Return (D-101). The blocked state itself is task 111's. */
  held: boolean;
}

export interface ReviewTotals {
  billed: number | null;
  fees: number | null;
  expenses: number | null;
  lineAdjustments: number | null;
  invoiceAdjustments: number | null;
  approved: number | null;
}

export interface ReviewFlags {
  canRead: boolean;
  /** Write on the invoice (D-77) and the invoice is In Review. Advisory; the decide routes check again. */
  canDecide: boolean;
}

export interface ReviewTimekeeper {
  id: string;
  name: string | null;
  classification: number | null;
}

export interface ReviewCode {
  asBilled: string | null;
  code: string | null;
  firmCode: string | null;
  mismatch: boolean;
  /** The UTBMS description of `code` in the code set the line was coded with; absent or null when not known. */
  description?: string | null;
  /** The same for `firmCode`. */
  firmDescription?: string | null;
}

export interface ReviewCodes {
  task: ReviewCode;
  activity: ReviewCode;
  expense: ReviewCode;
  confidence: number | null;
  codeSetNeedsReview: boolean;
  notCoded: boolean;
  refused: string[];
}

export interface ReviewBox {
  page: number | null;
  x: number;
  y: number;
  w: number;
  h: number;
}

export interface ReviewField {
  confidence: number | null;
  combined: number | null;
  lowConfidence: boolean;
  page: number | null;
  box: ReviewBox | null;
  repair: string | null;
}

export interface ReviewValueRead {
  name: string;
  value: string | null;
  field: string | null;
  confidence: number | null;
  belowReliabilityThreshold: boolean;
}

export interface ReviewSuggestion {
  /** `Reduce` (amount = what to take off the line) or `Disallow` (amount = the line amount). */
  kind: string;
  amount: number | null;
}

export interface ReviewFinding {
  ruleType: string;
  policyCode: string;
  policyId: string | null;
  policyVersionId: string | null;
  clause: string | null;
  clauseLocation: string | null;
  reasonCode: string;
  /** Only the primary reason of a group carries the stored sentence (D-123); the screen words the others from the code. */
  message: string | null;
  severity: Severity | null;
  consequence: string | null;
  rejects: boolean;
  heldBecause: string | null;
  detailWithheld: boolean;
  overridden: boolean;
  suggestedAdjustment: ReviewSuggestion | null;
  valuesRead: ReviewValueRead[];
}

/** EB-D-175 / EB-D-176 / EB-D-101 review F2: why a line is Flagged when no policy finding says so. */
export interface ReviewLineFinding {
  /** `coding.not_returned`, `line.no_description`, `rules.not_checked`. */
  code: string;
  message: string | null;
}

export interface ReviewLine {
  id: string;
  sequence: number;
  type: LineType | string;
  date: string | null;
  timekeeperAsBilled: string | null;
  /** The roster entry the name matched; null = not matched (the unmatched mark). */
  timekeeper: ReviewTimekeeper | null;
  /** Hours (fee) or quantity (expense). */
  quantity: number | null;
  rate: number | null;
  approvedRate: number | null;
  amount: number;
  narrative: string | null;
  codes: ReviewCodes;
  status: LineStatus | string;
  /** The server's display label (Pending reads Processing, F-1). */
  statusLabel: string;
  approvedAmount: number | null;
  reason: string | null;
  reviewedBy: ReviewRef | null;
  reviewedOn: string | null;
  /** Policy findings only. */
  findingCount: number;
  highestSeverity: Severity | null;
  findings: ReviewFinding[];
  fields: Record<string, ReviewField>;
  lineFindings: ReviewLineFinding[];
  /** EB-D-193: a reviewer added this line through Add line; the firm did not bill it. False for every intake line. */
  reviewerAdded: boolean;
}

export interface ReviewDecisionRecord {
  recordId: string;
  number: string | null;
  actionCode: string | null;
  subject: string;
  lineId: string | null;
  recordClass: string | null;
  outcome: string | null;
  decidedOn: string | null;
  decidedBy: ReviewRef | null;
  reason: string | null;
  /** ISS-034 iss034d (EB-D-257): who completed a blocked Override or Return that someone else recorded. Absent otherwise. */
  completedBy?: { name: string } | null;
}

/** ebilling-r1 task 113: the server's states for the read-time Procedure-change banner (`ProcedureChangeBanner`). */
export type ProcedureChangeState = 'Changed' | 'NotChanged' | 'NotYetChecked' | 'CouldNotBeChecked';

/** ebilling-r1 task 113: whether the Procedures that apply to the invoice changed since it was judged. `text` is omitted for NotChanged. */
export interface ProcedureChange {
  state: ProcedureChangeState | string;
  text?: string | null;
}

export interface InvoiceReview {
  header: ReviewHeader;
  totals: ReviewTotals;
  lines: ReviewLine[];
  invoiceFindings: ReviewFinding[];
  submission: unknown;
  decisionHistory: ReviewDecisionRecord[];
  lineCounts: Record<string, number>;
  flags: ReviewFlags;
  invoicePdfFileId: string | null;
  /**
   * ebilling-r1 task 113 (113b renders it). Absent when the server does not judge it: the caller is not internal, the invoice is decided,
   * it has no firm, or no evaluation ran.
   */
  procedureChange?: ProcedureChange | null;
}

export interface DecidedLine {
  lineId: string;
  status: string;
  approvedAmount: number;
  reason: string | null;
  reviewedOn: string;
  alreadyRecorded: boolean;
}

export interface LineDecisionResponse {
  decisionId: string;
  lines: DecidedLine[];
  totals: ReviewTotals | null;
}

export interface Correction {
  id: string;
  lineId: string | null;
  field: string;
  aiValue: string | null;
  finalValue: string | null;
  /** `Corrected`, `Confirmed individually`, `Accepted in bulk` ... */
  outcome: string;
  isLabel: boolean;
  aiConfidence: number | null;
  reviewedOn?: string | null;
}

export interface CorrectionResponse {
  correction: Correction;
  alreadyApplied: boolean;
}

// ─────────────────────────────────────────────────────────────────────────────
// Requests
// ─────────────────────────────────────────────────────────────────────────────

export type DecisionAction = 'accept' | 'reduce' | 'disallow';

export interface SingleDecision {
  /** The client's id; only makes a repeat idempotent. Reuse it to repeat a 503 incomplete. */
  decisionId: string;
  action: DecisionAction;
  reason: string | null;
  /** Reduce only: the approved amount (between 0 and the billed amount; the server checks). */
  approvedAmount: number | null;
  /** Task 095f-2ui: the optional note on the line's Decision Record. Blank or whitespace-only is left out of the request, never sent as null or "". */
  note?: string;
}

export interface MultiDecision {
  decisionId: string;
  action: DecisionAction;
  reason: string | null;
  lines: Array<{ lineId: string; approvedAmount: number | null }>;
  /** Task 095f-2ui: one note, saved on every selected line's own record. Blank is left out of the request. */
  note?: string;
}

export interface CorrectionRequest {
  field: string;
  value: string | null;
  confirm: boolean;
  /** Task 095f-2ui: the optional note on the correction row (a correct and a confirm both take one). Blank is left out of the request. */
  note?: string;
}

/** Body of Add line (task 164, AddLineRequest). No total, status, owner or person: the server takes the decider from the caller's token. */
/** A firm linked to a core record (contract section 8: `GET core-records/{type}/{id}/firms`). */
export interface ReviewFirm {
  firmId: string;
  name: string;
}

/**
 * 200 body of Set firm (InvoiceApprovalEndpoints.cs `AssignFirmResponse`): `assigned` (this call applied it) or `alreadyAssigned` (a repeat), the
 * new and the previous tracking number, and `rulesRerun` (`pending` until the queued re-run commits, then `completed`).
 */
export interface AssignFirmResponse {
  outcome: string;
  decisionId: string | null;
  trackingNumber: string | null;
  previousTrackingNumber: string | null;
  rulesRerun: string | null;
}

export interface AddLineRequest {
  /** The client's id for this add; one per opened form, kept across a retry or Repeat (the server derives the line id from it). */
  requestId: string;
  costType: 'fee' | 'expense';
  /** yyyy-mm-dd. */
  date: string | null;
  /** Fee only. */
  timekeeper: string | null;
  /** Fee only. */
  hours: number | null;
  /** Fee only. */
  rate: number | null;
  /** A Fee gives hours and rate, or an amount; an Expense gives an amount. */
  amount: number | null;
  /** Fee only. */
  taskCode: string | null;
  /** Fee only. */
  activityCode: string | null;
  /** Expense only. */
  expenseCode: string | null;
  description: string | null;
  reason: string | null;
}

/** 200 body of Add line. `alreadyApplied`: the same request had already added the line. */
export interface AddLineResponse {
  requestId: string;
  lineId: string;
  decisionId: string;
  status: string | null;
  alreadyApplied: boolean;
  totals: ReviewTotals | null;
}

// ─────────────────────────────────────────────────────────────────────────────
// Failures
// ─────────────────────────────────────────────────────────────────────────────

/** Everything the page needs of a failed call, whatever raised it. */
export interface ApiFailure {
  /** HTTP status; 0 when no response arrived (network, or a token that could not be acquired). */
  status: number;
  /** The stable `errorCode` of ProblemDetails (ADR-019), when there is one. */
  errorCode: string | null;
  detail: string | null;
  /** True when sign-in failed (an exhausted 401 or no token). */
  signInFailed: boolean;
  /** `failedStep` of a 503 incomplete (the change was saved; repeat the same request to finish). */
  failedStep: string | null;
  /**
   * `committedLineIds` of a 503 incomplete decision: the lines already written. Accept all Clean cannot be repeated through its own route
   * (the lines left Clean), so its repeat goes through the multi-line route with these ids (InvoiceLineDecisionService.cs).
   */
  committedLineIds: string[];
}

export type ApiResult<T> = { ok: true; value: T } | { ok: false; failure: ApiFailure };

export const CODE_EBILLING_DISABLED = 'ebilling.disabled';
export const CODE_DECISION_INCOMPLETE = 'ebilling.decision.incomplete';
export const CODE_CORRECTION_INCOMPLETE = 'ebilling.correction.incomplete';
/** 409: the invoice needs its firm first (EB-D-185), so the line decision was refused and nothing was written. */
export const CODE_LINE_DECISION_FIRM_MISSING = 'ebilling.line_decision.firm_missing';

/** Add line refusals (task 164; InvoiceLineAddService AddLineCodes, which reuses some line-decision codes). */
export const CODE_ADD_LINE_INVALID = 'ebilling.line_add.invalid';
export const CODE_ADD_LINE_AMOUNT_MISMATCH = 'ebilling.line_add.amount_mismatch';
export const CODE_ADD_LINE_CODE_NOT_ALLOWED = 'ebilling.line_add.code_not_allowed';
export const CODE_ADD_LINE_CODE_SET_UNAVAILABLE = 'ebilling.line_add.code_set_unavailable';
export const CODE_ADD_LINE_PROCEDURE_GAP = 'ebilling.line_add.procedure_gap';
export const CODE_ADD_LINE_ID_REUSED = 'ebilling.line_add.id_reused';
export const CODE_ADD_LINE_CHANGED = 'ebilling.line_add.changed';
export const CODE_ADD_LINE_FIRM_MISSING = 'ebilling.line_add.firm_missing';
export const CODE_REASON_REQUIRED = 'ebilling.line.reason_required';
export const CODE_REASON_TOO_LONG = 'ebilling.line.reason_too_long';
export const CODE_NOT_IN_REVIEW = 'ebilling.invoice.not_in_review';
export const CODE_CORRECTIONS_PENDING = 'ebilling.line.corrections_pending';
export const CODE_TOTALS_REFUSED = 'ebilling.invoice.totals_refused';
export const CODE_BUSY = 'ebilling.invoice.busy';
export const CODE_OWNER_UNRESOLVED = 'ebilling.decision.owner_unresolved';

function str(value: unknown): string | null {
  return typeof value === 'string' && value.length > 0 ? value : null;
}

function ids(value: unknown): string[] {
  return Array.isArray(value) ? value.filter((v): v is string => typeof v === 'string' && v.length > 0) : [];
}

/** Turn whatever `authenticatedFetch` threw into an {@link ApiFailure}. Exported for the tests. */
export function toFailure(err: unknown): ApiFailure {
  if (isApiError(err)) {
    const p = problemOf(err) as Record<string, unknown> | null;
    return {
      status: err.status,
      // ProblemDetailsHelper.Forbidden puts the stable code of a 403 under `reasonCode`; every other refusal uses `errorCode`.
      errorCode: str(p?.errorCode) ?? str(p?.reasonCode),
      // Only the server's own ProblemDetails detail is shown; the error's message is transport text ("HTTP 409").
      detail: str(p?.detail),
      signInFailed: isAuthFailure(err),
      failedStep: str(p?.failedStep),
      committedLineIds: ids(p?.committedLineIds),
    };
  }
  // Not a server answer (the browser's "Failed to fetch", a body that was not JSON): the raw text is for the console, never for the user,
  // so the status-0 sentence of the message helpers shows.
  if (err instanceof Error && !isAuthFailure(err)) console.warn('[InvoiceReview] A request failed without a server answer:', err.message);
  return {
    status: 0,
    errorCode: null,
    detail: null,
    signInFailed: isAuthFailure(err),
    failedStep: null,
    committedLineIds: [],
  };
}

/** True when the change was saved but a later step did not finish: the same request, repeated, completes it. */
export function isIncomplete(f: ApiFailure): boolean {
  return f.errorCode === CODE_DECISION_INCOMPLETE || f.errorCode === CODE_CORRECTION_INCOMPLETE;
}

/**
 * True when a write was refused because the invoice needs its firm first (EB-D-185, 409 `ebilling.line_decision.firm_missing`). Nothing was
 * written and the invoice has not changed, so Reload would help nothing: the server's sentence is shown and the form keeps what was typed.
 */
export function isFirmFirst(f: ApiFailure): boolean {
  return f.status === 409 && f.errorCode === CODE_LINE_DECISION_FIRM_MISSING;
}

/**
 * Set firm: no answer at all (status 0) is one fixed sentence that does not claim nothing changed (the server may have committed before the
 * answer was lost; the page re-reads the review, and sending the same firm again is safe: `alreadyAssigned`). A 403 without a detail is about
 * the chosen firm. Any other failure is the shared write-failure sentence (the server's detail first).
 */
export function setFirmFailureMessage(f: ApiFailure): string {
  if (f.status === 0 && !f.signInFailed) return 'The firm could not be confirmed. Check the invoice header; if no firm is shown, try again.';
  if (f.status === 403 && !f.detail && !f.signInFailed) return 'You do not have permission to use this firm. Choose another firm.';
  return writeFailureMessage(f);
}

/**
 * The sentence for a failed read of the firms linked to the core record. An empty list is never this (it is the 200 `[]`): a failure must not
 * say "no firm is linked" when the page could not ask.
 */
export function firmsFailureMessage(f: ApiFailure): string {
  if (f.signInFailed) return 'Sign-in could not be verified for this session. Retry, or reload the page.';
  if (f.status === 404) return "This record isn't available to you: it may not exist, or you can't open it.";
  if (f.status === 503) return "The firms for this record couldn't be listed right now. Retry in a moment.";
  if (f.status === 0) return "The firms for this record couldn't be loaded. Check your connection and retry.";
  return "The firms for this record couldn't be loaded. Retry in a moment.";
}

/**
 * A 403 whose rights check the server could not make (#4351): nothing is known about the reviewer's rights, so the page never turns read-only
 * on it and never says they lack a permission. `toFailure` puts the server's `reasonCode` in `errorCode`.
 */
export const isRightsUnanswered = (f: ApiFailure): boolean => f.status === 403 && f.errorCode === 'sdap.access.error.system_failure';

/** The page-level sentence for a failed read of the review. */
export function loadFailureMessage(f: ApiFailure): string {
  if (f.signInFailed) return 'Sign-in could not be verified for this session. Retry, or reload the page.';
  if (f.errorCode === CODE_EBILLING_DISABLED) return 'eBilling is not enabled in this environment.';
  if (isRightsUnanswered(f)) return 'Your access to this invoice could not be checked. Retry in a moment.';
  if (f.status === 403) return 'You do not have access to this invoice.';
  if (f.status === 404) return 'This invoice could not be found, or you do not have access to it.';
  if (f.status === 503) return 'The invoice is temporarily unavailable. Retry in a moment.';
  if (f.status === 0) return 'The invoice could not be loaded. Check your connection and retry.';
  return 'The invoice could not be loaded. Retry in a moment.';
}

/**
 * The sentence shown for a refused write. The server's `detail` is its own explanation (ProblemDetails, ADR-019) and is shown as is,
 * with the stable code beside it; a missing detail falls back to a fixed sentence per status.
 */
export function writeFailureMessage(f: ApiFailure): string {
  if (f.signInFailed) return 'Sign-in could not be verified for this session. Retry, or reload the page.';
  if (f.errorCode === CODE_EBILLING_DISABLED) return 'eBilling is not enabled in this environment.';
  if (isIncomplete(f)) {
    return `${f.detail ?? 'The change was saved, but a later step did not finish.'} Repeat it to finish.`;
  }
  if (f.detail) return f.detail;
  if (f.status === 403) return 'You do not have permission to change this invoice.';
  if (f.status === 404) return 'This invoice or line could not be found.';
  if (f.status === 409) return 'The invoice changed or cannot be changed now. Reload and try again.';
  if (f.status === 0) return 'The change could not be sent. Check your connection and retry.';
  return 'The change could not be made. Try again in a moment.';
}

/**
 * Add line (task 164): the 409 refusals that leave the form open with what the reviewer typed. `runWrite` consults this ONLY for a 409
 * (any other non-403, non-incomplete refusal - a 400, status 0, another 5xx - already stays in the form there). Nothing was written for any
 * of these, so the same request id is safe to send again. The 409 `id_reused` and `not_in_review` belong to the page (Reload), and so do
 * every 403 and every 503 incomplete.
 */
export function staysInAddLineForm(f: ApiFailure): boolean {
  if (f.status !== 409) return false;
  return (
    f.errorCode === CODE_ADD_LINE_FIRM_MISSING ||
    f.errorCode === CODE_ADD_LINE_CODE_SET_UNAVAILABLE ||
    f.errorCode === CODE_ADD_LINE_PROCEDURE_GAP ||
    f.errorCode === CODE_ADD_LINE_CHANGED ||
    f.errorCode === CODE_CORRECTIONS_PENDING ||
    f.errorCode === CODE_TOTALS_REFUSED ||
    f.errorCode === CODE_BUSY
  );
}

const CODE_LINE_PENDING = 'ebilling.line.pending';
const CODE_CORRECTION_CODE_SET_UNAVAILABLE = 'ebilling.correction.code_set_unavailable';
const CODE_CORRECTION_EXTRACTION_UNAVAILABLE = 'ebilling.correction.extraction_unavailable';

/**
 * Task 095f-2ui (review round 1): a 409 that a dialog with a typed reason and note (the bulk decision, a correction, Confirm as read) keeps
 * open with the server's sentence, because sending the same form again can succeed once the cause passes: another change to the invoice is in
 * progress (`busy`), a line is still processing (`line.pending`), the totals check refused (the form can be changed), the code set or the
 * extraction is unavailable for now, or a `*.concurrent_change`.
 *
 * Every other 409 says the form cannot be fixed from inside the dialog: the dialog closes and the page offers Reload, and the typed reason and
 * note wait in the page for the next opening of the same dialog. That is the invoice or line no longer being what the form was about
 * (`not_in_review`, `line.not_decidable`, `line.changed`, `invoice.changed`, `correction.line_not_correctable`, `correction.no_provenance`,
 * `correction.procedure_gap`, `correction.too_large`), and, from review round 2, the two whose cause lies OUTSIDE the form: corrections are
 * pending on another line (`line.corrections_pending`: they must be repeated first) and the invoice has no firm
 * (`correction.firm_missing`: the firm is added elsewhere). Any code not listed closes the dialog too.
 */
export function staysInNoteDialog(f: ApiFailure): boolean {
  if (f.status !== 409 || f.errorCode === null) return false;
  return (
    f.errorCode === CODE_BUSY ||
    f.errorCode === CODE_LINE_PENDING ||
    f.errorCode === CODE_TOTALS_REFUSED ||
    f.errorCode === CODE_CORRECTION_CODE_SET_UNAVAILABLE ||
    f.errorCode === CODE_CORRECTION_EXTRACTION_UNAVAILABLE ||
    f.errorCode.endsWith('.concurrent_change')
  );
}

/**
 * True when a failed REPEAT (the page's Repeat after a 503 incomplete) says nothing final about the change: no answer at all (status 0, a
 * sign-in failure included), any other 5xx, a 403 whose rights check got no answer, or a 409 `busy` / `line_add.changed`. The earlier send already saved the change, so the reviewer
 * must still be able to Repeat the SAME request: the form is closed, and a reopened form would mint a new id and add a duplicate.
 */
export function isRetryableRepeatFailure(f: ApiFailure): boolean {
  if (isRightsUnanswered(f)) return true;
  if (f.status === 403 || isIncomplete(f)) return false;
  if (f.status === 0 || f.status >= 500) return true;
  return f.status === 409 && (f.errorCode === CODE_BUSY || f.errorCode === CODE_ADD_LINE_CHANGED);
}

/**
 * The sentence shown when a REPEAT fails. The earlier send was saved, so it never says "Nothing was changed". A retryable failure
 * (`isRetryableRepeatFailure`) gets its own sentence that points back to Repeat; any other refusal keeps its own sentence with that claim removed.
 */
export function repeatFailureMessage(f: ApiFailure, ordinary: string): string {
  if (isRetryableRepeatFailure(f)) {
    if (f.signInFailed) return 'Sign-in could not be verified for this session. Repeat it again, or reload the page.';
    if (f.status === 0) return 'No answer came back, so the repeat may not have finished. Repeat it again to finish; nothing is recorded twice.';
    if (f.status === 409 && f.errorCode === CODE_BUSY) {
      return 'Another change to this invoice is in progress. The earlier change was saved; Repeat in a moment to finish it.';
    }
    if (f.status === 409) return 'The invoice changed while the repeat was running. The earlier change was saved; Repeat to finish it.';
    return 'The repeat did not finish. The earlier change was saved; Repeat it again to finish (nothing is recorded twice).';
  }
  return ordinary.replace(/\s*Nothing was changed(?:; add it again)?\.?/g, '').trim();
}

/**
 * The sentence shown for a refused Add line. The server's code picks the words; a 400 that names the input (`invalid`, `amount_mismatch`,
 * `code_not_allowed`) shows the server's own detail, which says which one. Anything else falls back to the shared write-failure sentence.
 */
export function addLineFailureMessage(f: ApiFailure): string {
  if (f.signInFailed || isIncomplete(f)) return writeFailureMessage(f);
  switch (f.errorCode) {
    case CODE_ADD_LINE_INVALID:
    case CODE_ADD_LINE_AMOUNT_MISMATCH:
    case CODE_ADD_LINE_CODE_NOT_ALLOWED:
      return f.detail ?? 'A value on the form was not accepted. Check it and try again.';
    case CODE_REASON_REQUIRED:
      return 'A reason is required to add a line.';
    case CODE_REASON_TOO_LONG:
      return f.detail ?? 'The reason is too long. Shorten it and try again.';
    case CODE_ADD_LINE_FIRM_MISSING:
      return f.detail ?? 'This invoice needs its firm first. Add the firm, then add the line. Nothing was changed.';
    case CODE_NOT_IN_REVIEW:
      return 'This invoice is no longer in review, so a line cannot be added. Nothing was changed.';
    case CODE_ADD_LINE_CODE_SET_UNAVAILABLE:
      return 'The codes for this invoice could not be checked, so the line was not added. Nothing was changed.';
    case CODE_ADD_LINE_PROCEDURE_GAP:
      return 'Adding this line would leave a billing rule without the procedure it needs, so it was not added. Nothing was changed.';
    case CODE_CORRECTIONS_PENDING:
      // The server's detail names the corrections to repeat; the fixed sentence is only for a response with no detail.
      return f.detail ?? 'A correction on this invoice is still being applied. Try again in a moment. Nothing was changed.';
    case CODE_TOTALS_REFUSED:
      return 'The invoice totals would not allow this line, so it was not added. Nothing was changed.';
    case CODE_BUSY:
      return 'Another change to this invoice is in progress. Try again in a moment. Nothing was changed.';
    case CODE_ADD_LINE_CHANGED:
      return 'The invoice changed while the line was being added. Nothing was changed; add it again.';
    case CODE_ADD_LINE_ID_REUSED:
      return 'This form was already used to add a different line. Reload to see the invoice as it is now, then open Add line again.';
    case CODE_OWNER_UNRESOLVED:
      return 'The line could not be given an owner, so it was not added. Contact an administrator.';
    default:
      // A first send that got no answer: the line may or may not have been added, so do not say it was not sent.
      if (f.status === 0) {
        return 'No answer came back, so the line may already be added. Send it again from this form (it is never added twice), or reload first.';
      }
      return writeFailureMessage(f);
  }
}

// ─────────────────────────────────────────────────────────────────────────────
// Client
// ─────────────────────────────────────────────────────────────────────────────

export interface InvoiceReviewApi {
  getReview(invoiceId: string): Promise<ApiResult<InvoiceReview>>;
  decideLine(invoiceId: string, lineId: string, decision: SingleDecision): Promise<ApiResult<LineDecisionResponse>>;
  decideLines(invoiceId: string, decision: MultiDecision): Promise<ApiResult<LineDecisionResponse>>;
  acceptClean(invoiceId: string, decisionId: string): Promise<ApiResult<LineDecisionResponse>>;
  correctLine(invoiceId: string, lineId: string, request: CorrectionRequest): Promise<ApiResult<CorrectionResponse>>;
  correctHeader(invoiceId: string, request: CorrectionRequest): Promise<ApiResult<CorrectionResponse>>;
  listCorrections(invoiceId: string): Promise<ApiResult<Correction[]>>;
  /** Task 164: add a Fee or Expense line the firm did not bill. Send the same `requestId` again on a retry. */
  addLine(invoiceId: string, request: AddLineRequest): Promise<ApiResult<AddLineResponse>>;
  /**
   * Task 095d-3: the firms linked to a core record (`entityType` as the read model names it: matter, project, workAssignment). An empty list
   * is the server's own answer (200 `[]`); every failure is a failure.
   */
  listFirms(entityType: string, entityId: string): Promise<ApiResult<ReviewFirm[]>>;
  /** Task 095d-3: Set firm on an invoice that has none. The server refuses a firm change on an invoice that has one (409). */
  setFirm(invoiceId: string, firmId: string): Promise<ApiResult<AssignFirmResponse>>;
  /** The invoice PDF bytes. */
  fetchFile(fileId: string): Promise<ApiResult<ArrayBuffer>>;
}

function trimBase(bffBaseUrl: string): string {
  return bffBaseUrl.replace(/\/+$/, '');
}

function id(value: string): string {
  return encodeURIComponent(value.toLowerCase());
}

/** Route builders. `bffBaseUrl` is the BFF host without `/api` (runtime config). Exported for the tests. */
export const routes = {
  review: (base: string, invoiceId: string) => `${trimBase(base)}/api/finance/invoices/${id(invoiceId)}/review`,
  decideLine: (base: string, invoiceId: string, lineId: string) =>
    `${trimBase(base)}/api/finance/invoices/${id(invoiceId)}/lines/${id(lineId)}/decision`,
  decideLines: (base: string, invoiceId: string) => `${trimBase(base)}/api/finance/invoices/${id(invoiceId)}/lines/decisions`,
  acceptClean: (base: string, invoiceId: string) => `${trimBase(base)}/api/finance/invoices/${id(invoiceId)}/lines/accept-clean`,
  correctLine: (base: string, invoiceId: string, lineId: string) =>
    `${trimBase(base)}/api/finance/invoices/${id(invoiceId)}/lines/${id(lineId)}/corrections`,
  correctHeader: (base: string, invoiceId: string) => `${trimBase(base)}/api/finance/invoices/${id(invoiceId)}/header/corrections`,
  addLine: (base: string, invoiceId: string) => `${trimBase(base)}/api/finance/invoices/${id(invoiceId)}/lines`,
  coreRecordFirms: (base: string, entityType: string, entityId: string) =>
    `${trimBase(base)}/api/finance/core-records/${encodeURIComponent(entityType)}/${id(entityId)}/firms`,
  assignFirm: (base: string, invoiceId: string) => `${trimBase(base)}/api/finance/invoices/${id(invoiceId)}/firm`,
  corrections: (base: string, invoiceId: string) => `${trimBase(base)}/api/finance/invoices/${id(invoiceId)}/corrections`,
  fileContent: (base: string, fileId: string) => `${trimBase(base)}/api/finance/files/${id(fileId)}/content`,
};

const unexpected = (what: string): ApiFailure => ({
  status: 200,
  errorCode: null,
  detail: `The server answered with an unexpected ${what}.`,
  signInFailed: false,
  failedStep: null,
  committedLineIds: [],
});

function isReview(body: unknown): body is InvoiceReview {
  const b = body as InvoiceReview | null;
  return !!b && typeof b === 'object' && !!b.header && !!b.totals && Array.isArray(b.lines) && !!b.flags;
}

export function createInvoiceReviewApi(fetchFn: AuthenticatedFetchFn, bffBaseUrl: string): InvoiceReviewApi {
  async function post<T>(url: string, body: unknown): Promise<ApiResult<T>> {
    try {
      const res = await fetchFn(url, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(body),
      });
      return { ok: true, value: (await res.json()) as T };
    } catch (err) {
      return { ok: false, failure: toFailure(err) };
    }
  }

  return {
    async getReview(invoiceId) {
      try {
        const res = await fetchFn(routes.review(bffBaseUrl, invoiceId), { method: 'GET' });
        const body = (await res.json()) as unknown;
        // A body that is not the read model is a failure, never an empty invoice.
        return isReview(body) ? { ok: true, value: body } : { ok: false, failure: unexpected('review body') };
      } catch (err) {
        return { ok: false, failure: toFailure(err) };
      }
    },

    decideLine(invoiceId, lineId, d) {
      return post(routes.decideLine(bffBaseUrl, invoiceId, lineId), {
        decisionId: d.decisionId,
        action: d.action,
        reason: d.reason,
        approvedAmount: d.approvedAmount,
        ...noteMember(d.note),
      });
    },

    decideLines(invoiceId, d) {
      return post(routes.decideLines(bffBaseUrl, invoiceId), {
        decisionId: d.decisionId,
        action: d.action,
        reason: d.reason,
        lines: d.lines,
        ...noteMember(d.note),
      });
    },

    // Accept all Clean carries no note, ever (095f-2d1: the lines it accepts are accepted in bulk and each record is written without one).
    acceptClean(invoiceId, decisionId) {
      return post(routes.acceptClean(bffBaseUrl, invoiceId), { decisionId });
    },

    correctLine(invoiceId, lineId, r) {
      return post(routes.correctLine(bffBaseUrl, invoiceId, lineId), { field: r.field, value: r.value, confirm: r.confirm, ...noteMember(r.note) });
    },

    correctHeader(invoiceId, r) {
      return post(routes.correctHeader(bffBaseUrl, invoiceId), { field: r.field, value: r.value, confirm: r.confirm, ...noteMember(r.note) });
    },

    addLine(invoiceId, r) {
      return post(routes.addLine(bffBaseUrl, invoiceId), {
        requestId: r.requestId,
        costType: r.costType,
        date: r.date,
        timekeeper: r.timekeeper,
        hours: r.hours,
        rate: r.rate,
        amount: r.amount,
        taskCode: r.taskCode,
        activityCode: r.activityCode,
        expenseCode: r.expenseCode,
        description: r.description,
        reason: r.reason,
      });
    },

    async listCorrections(invoiceId) {
      try {
        const res = await fetchFn(routes.corrections(bffBaseUrl, invoiceId), { method: 'GET' });
        const body = (await res.json()) as { corrections?: unknown } | null;
        return Array.isArray(body?.corrections)
          ? { ok: true, value: body!.corrections as Correction[] }
          : { ok: false, failure: unexpected('corrections body') };
      } catch (err) {
        return { ok: false, failure: toFailure(err) };
      }
    },

    async listFirms(entityType, entityId) {
      try {
        const res = await fetchFn(routes.coreRecordFirms(bffBaseUrl, entityType, entityId), { method: 'GET' });
        const body = (await res.json()) as unknown;
        if (!Array.isArray(body)) return { ok: false, failure: unexpected('firms body') };
        // A row without a string id and name is dropped, as the Office add-in reads it.
        const firms = body
          .filter((row): row is ReviewFirm => !!row && typeof row.firmId === 'string' && typeof row.name === 'string')
          .map(row => ({ firmId: row.firmId, name: row.name }));
        return { ok: true, value: firms };
      } catch (err) {
        return { ok: false, failure: toFailure(err) };
      }
    },

    // The field has no note: the request's `note` is null.
    setFirm(invoiceId, firmId) {
      return post(routes.assignFirm(bffBaseUrl, invoiceId), { firmId, note: null });
    },

    async fetchFile(fileId) {
      try {
        const res = await fetchFn(routes.fileContent(bffBaseUrl, fileId), { method: 'GET' });
        return { ok: true, value: await res.arrayBuffer() };
      } catch (err) {
        return { ok: false, failure: toFailure(err) };
      }
    },
  };
}

/** A new client decision id (crypto.randomUUID where available). */
export function newDecisionId(): string {
  const c = (globalThis as { crypto?: { randomUUID?: () => string } }).crypto;
  if (c?.randomUUID) return c.randomUUID();
  // Fallback for hosts without randomUUID: an RFC 4122 v4 shape from Math.random (idempotency only, not security).
  return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, ch => {
    const r = (Math.random() * 16) | 0;
    return (ch === 'x' ? r : (r & 0x3) | 0x8).toString(16);
  });
}
