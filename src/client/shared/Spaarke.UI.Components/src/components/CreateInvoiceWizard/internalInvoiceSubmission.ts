/**
 * internalInvoiceSubmission.ts — the internal host of the shared InvoiceSubmission wizard (ebilling-r1 task 052).
 *
 * The internal CreateInvoiceWizard no longer creates anything itself (ADR-002 / FR-17 / D-19): it submits the PDF to the BFF's
 * internal routes (task 044) and shows the server's answer. This module is the transport adapter between those routes and the
 * three callbacks `InvoiceSubmissionWizard` takes (task 051), plus the two calls of the blocked-submission panel (task 105):
 *
 *   POST /api/finance/{matters|projects|workassignments}/{id}/invoice-submissions?firmId=   (multipart; 202 {submissionId, ...})
 *   GET  /api/finance/invoice-submissions/{id}                                              (status view)
 *   GET  /api/finance/core-records/{Matter|Project|WorkAssignment}/{id}/firms               (the active firms linked to the record)
 *   GET  /api/finance/submissions/{id}/blocked                                              (state, findings, canOverride, canReturn)
 *   POST /api/finance/submissions/{id}/override | /return                                   ({ reason })
 *   GET  /api/finance/firms?search=&page=&pageSize=                                         (DEF-072: the law firms a record can be given)
 *   POST /api/finance/core-records/{Matter|Project|WorkAssignment}/{id}/firms               (DEF-072: { add } ONLY, never remove)
 *
 * The two DEF-072 routes are ebilling 095g's (`projects/ebilling-r1/notes/095g-assign-firm.md`, "Contract for word-add-in-r1 (as
 * built)"), used exactly as the Outlook add-in uses them (`invoiceSubmissionService.ts` `listLawFirms` / `addFirmToRecord`): the server
 * makes every decision about the add; this adapter only ever sends `{ add }` and words the answer.
 *
 * Reads of the records the user may choose are Dataverse reads through the injected `IDataService` (the same reads the pickers of
 * the other wizards make); no write to Dataverse is made from here. The server decides everything that matters: the firm link
 * (D-106), authorization, the override privilege (`canOverride`), the reason, the invoice state. A refusal is shown by its code and
 * nothing changes on the client (FR-19).
 *
 * The injected fetch may THROW an `ApiError` (what `@spaarke/auth`'s `authenticatedFetch` does for every non-2xx answer) or RETURN a
 * non-2xx `Response`; both are handled (`utils/thrownFetchError.ts`, `utils/fetchTypes.ts`).
 *
 * ADR-012: no `@spaarke/auth` import; the host injects the fetch and the base URL.
 */
import type { IDataService, INavigationService } from '../../types/serviceInterfaces';
import type { ResponseFetchFn } from '../../utils/fetchTypes';
import { isApiError, problemOf } from '../../utils/thrownFetchError';
import { cleanGuid } from '../../utils/guid';
// No answer, or a 5xx with no sentence: the write may have happened, and the same add again is safe (one sentence, shared with the panel).
import {
  RECORD_FIRM_ADD_UNCONFIRMED_MESSAGE,
  RECORD_FIRMS_READ_FAILED_MESSAGE,
} from '../InvoiceSubmission/RecordFirmAddPanel';
import {
  CORRECTION_NOT_ALLOWED_ERROR_CODE,
  CORRECTION_UNAVAILABLE_ERROR_CODE,
  FIRM_REQUIRED_ERROR_CODE,
  InvoiceSubmissionError,
  invoiceSubmissionErrorMessage,
  isEbillingDisabledError,
  type InvoiceCorrectionTarget,
  type InvoiceCoreRecordKind,
  type InvoiceCoreRecordList,
  type InvoiceCoreRecordOption,
  type InvoiceFirmOption,
  type InvoiceLawFirmPage,
  type InvoiceRecordFirmAddOutcome,
  type InvoiceRecordFirms,
  type InvoiceRecordQuery,
  type InvoiceSubmissionAccepted,
  type InvoiceSubmissionInput,
  type InvoiceSubmissionStatusView,
} from '../InvoiceSubmission';

// ---------------------------------------------------------------------------
// Constants
// ---------------------------------------------------------------------------

/** The submission's `outcomeReasonCode` while it is held for Override / Return (task 105, D-101). */
export const BLOCKED_REASON_CODE = 'ebilling.submission.blocked';
/** Rejected after a Return to firm. */
export const RETURNED_REASON_CODE = 'ebilling.submission.returned';
/** Accepted after an Override. */
export const OVERRIDDEN_REASON_CODE = 'ebilling.submission.overridden';

/** A record has no firm linked to it, so no invoice can be submitted for it (client-side wording only; the server would answer `firm_invalid`). */
export const NO_FIRM_LINKED_ERROR_CODE = 'ebilling.submission.no_firm_linked';

/** The longest reason the server accepts (`SubmissionOverrideService`). */
export const MAX_DECISION_REASON_LENGTH = 2000;

/** Rows asked of each record source. A source that returns this many is flagged as possibly cut off. */
export const RECORD_PAGE_SIZE = 200;

const FINANCE = '/api/finance';

/** The three core-record kinds: Dataverse entity, route segment, firms-route type name and the columns read for the picker. */
export const CORE_KINDS: Readonly<
  Record<
    InvoiceCoreRecordKind,
    { entity: string; segment: string; routeType: string; id: string; name: string; number: string }
  >
> = {
  matter: {
    entity: 'sprk_matter',
    segment: 'matters',
    routeType: 'Matter',
    id: 'sprk_matterid',
    name: 'sprk_mattername',
    number: 'sprk_matternumber',
  },
  project: {
    entity: 'sprk_project',
    segment: 'projects',
    routeType: 'Project',
    id: 'sprk_projectid',
    name: 'sprk_projectname',
    number: 'sprk_projectnumber',
  },
  workassignment: {
    entity: 'sprk_workassignment',
    segment: 'workassignments',
    routeType: 'WorkAssignment',
    id: 'sprk_workassignmentid',
    name: 'sprk_name',
    number: 'sprk_workassignmentnumber',
  },
};

const KIND_ORDER: readonly InvoiceCoreRecordKind[] = ['matter', 'project', 'workassignment'];

/** The organization table, and the column that holds its type (a lookup to the type table below). The firm list's own source. */
export const LAW_FIRM_ORGANIZATION = { entity: 'sprk_organization', typeColumn: 'sprk_organizationtype' } as const;

/** The Law Firm type row, found by its stable code (never by id or name): `LawFirmOrganizationType` on the server (EB-D-234). */
export const LAW_FIRM_TYPE = {
  entity: 'sprk_organizationtype_ref',
  id: 'sprk_organizationtype_refid',
  code: 'sprk_organizationtypecode',
  codeValue: 'LAWFIRM',
} as const;

// ---------------------------------------------------------------------------
// Pure helpers (exported for unit testing)
// ---------------------------------------------------------------------------

/** The association a host launches the wizard with (the shape `useWizardPageBootstrap` provides). */
export interface IInitialInvoiceAssociation {
  entityType: string;
  recordId: string;
  recordName: string;
}

/**
 * The core record an `initialAssociation` names, or undefined when it names something an invoice cannot be submitted against
 * (an invoice is submitted against a matter, a project or a work assignment: the core-record set).
 */
export function resolveInitialInvoiceRecord(
  association: IInitialInvoiceAssociation | undefined
): InvoiceCoreRecordOption | undefined {
  if (!association?.recordId) return undefined;
  const kind = KIND_ORDER.find(k => CORE_KINDS[k].entity === association.entityType);
  if (!kind) return undefined;
  return { kind, recordId: stripBraces(association.recordId), name: association.recordName || association.recordId };
}

const stripBraces = (id: string): string => id.replace(/[{}]/g, '').toLowerCase();

/**
 * The record lookup of the Record step (ebilling-r1 def071): the host's Dataverse lookup (side pane) over the three core tables, one
 * record, resolved as the picker's option. Cancelling the lookup resolves `null`; a row of another table (which the lookup cannot
 * return for these `entityTypes`) is treated as no choice. The number is not known from a lookup (the label is the name).
 *
 * Returns `undefined` when the host gave no navigation service (one that cannot open a lookup passes none): the Record step then keeps
 * the list only, exactly as without a lookup.
 */
export function createInvoiceRecordLookup(
  navigationService: INavigationService | undefined
): (() => Promise<InvoiceCoreRecordOption | null>) | undefined {
  if (!navigationService) return undefined;
  const entityTypes = KIND_ORDER.map(k => CORE_KINDS[k].entity);
  return async () => {
    const results = await navigationService.openLookup({
      entityType: entityTypes[0],
      entityTypes,
      allowMultiSelect: false,
    });
    if (results.length === 0) return null;
    const picked = results[0];
    if (!picked.id) return null;
    const kind = KIND_ORDER.find(k => CORE_KINDS[k].entity === picked.entityType);
    if (!kind) return null;
    return { kind, recordId: stripBraces(picked.id), name: picked.name || picked.id };
  };
}

/**
 * The law-firm lookup of "Add a law firm…" (ebilling-r1 def073): the host's Dataverse lookup (side pane) over the law firms, one firm,
 * resolved as the panel's option. Cancelling the lookup resolves `null`.
 *
 * THE FILTER IS THE SERVER'S (`GET /api/finance/firms`, `CoreRecordFirmAssignmentService.ListAsync`): `sprk_organization` rows that are
 * active (`statecode = 0`) and whose `sprk_organizationtype` is the ONE active `sprk_organizationtype_ref` row with
 * `sprk_organizationtypecode = 'LAWFIRM'` (EB-D-234). A lookup `filters` entry is a FetchXML `<filter>` (no link-entity), so the type row's
 * id is read once through `dataService` and written into the condition: the same criteria, with the id resolved per environment as the
 * server resolves it. No row, or more than one, is the server's own fail-closed state (503): the lookup then does not open, it throws, and
 * the panel says so with Retry. The server's add route still decides every add (inactive, not a law firm, No Access, rights).
 *
 * Returns `undefined` when the host gave no navigation service (one that cannot open a lookup passes none): the panel then keeps the
 * search list, exactly as without a lookup.
 */
export function createInvoiceFirmLookup(
  navigationService: INavigationService | undefined,
  dataService: Pick<IDataService, 'retrieveMultipleRecords'>
): (() => Promise<InvoiceFirmOption | null>) | undefined {
  if (!navigationService) return undefined;
  let lawFirmTypeId: string | null = null;

  async function resolveLawFirmTypeId(): Promise<string> {
    if (lawFirmTypeId) return lawFirmTypeId;
    const result = await dataService.retrieveMultipleRecords(
      LAW_FIRM_TYPE.entity,
      `?$select=${LAW_FIRM_TYPE.id}&$filter=${LAW_FIRM_TYPE.code} eq '${LAW_FIRM_TYPE.codeValue}' and statecode eq 0&$top=2`
    );
    const ids = result.entities.map(row => row[LAW_FIRM_TYPE.id]).filter((id): id is string => typeof id === 'string');
    if (ids.length !== 1) throw new Error('The Law Firm organization type is not set up exactly once.');
    lawFirmTypeId = stripBraces(ids[0]);
    return lawFirmTypeId;
  }

  return async () => {
    const typeId = await resolveLawFirmTypeId();
    const results = await navigationService.openLookup({
      entityType: LAW_FIRM_ORGANIZATION.entity,
      allowMultiSelect: false,
      // The recent-records list need not apply `filters`: without this a recently viewed client organization could be offered.
      disableMru: true,
      filters: [
        {
          entityLogicalName: LAW_FIRM_ORGANIZATION.entity,
          filterXml:
            `<filter type="and"><condition attribute="statecode" operator="eq" value="0" />` +
            `<condition attribute="${LAW_FIRM_ORGANIZATION.typeColumn}" operator="eq" value="${typeId}" /></filter>`,
        },
      ],
    });
    if (results.length === 0) return null;
    const picked = results[0];
    if (!picked.id || picked.entityType !== LAW_FIRM_ORGANIZATION.entity) return null;
    return { firmId: stripBraces(picked.id), name: picked.name || picked.id };
  };
}

const recordKey = (record: Pick<InvoiceCoreRecordOption, 'kind' | 'recordId'>): string =>
  `${record.kind}:${record.recordId.toLowerCase()}`;

/** The submission is held for a decision: Rejected with the blocked code (the one state Override / Return act on). */
export function isBlockedStatus(status: Pick<InvoiceSubmissionStatusView, 'status' | 'outcomeReasonCode'>): boolean {
  return status.status === 'Rejected' && status.outcomeReasonCode === BLOCKED_REASON_CODE;
}

// ---------------------------------------------------------------------------
// Errors
// ---------------------------------------------------------------------------

/** What the server's ProblemDetails (a thrown `ApiError` body or a returned response body) says, as the screen's error type. */
function fromProblem(
  status: number | undefined,
  problem: Record<string, unknown> | null,
  correction = false
): InvoiceSubmissionError {
  let detail = typeof problem?.detail === 'string' && problem.detail.trim() ? problem.detail : undefined;
  let errorCode = typeof problem?.errorCode === 'string' && problem.errorCode ? problem.errorCode : undefined;
  // The `reason` extension of a 409 `correction_not_allowed` (why the intake refused the correction).
  const reason = typeof problem?.reason === 'string' && problem.reason ? problem.reason : undefined;
  if (correction) {
    // A correction's field errors (`errors.mode` / `invoiceId` / `correctionNote`) arrive as a ValidationProblem with no `detail`: show
    // the server's own first field sentence, never the generic 400 text.
    if (!detail && status === 400) detail = firstFieldError(problem);
    // The uniform 404 of an invoice the caller cannot write (or that is gone) carries a `reasonCode`, no `errorCode`: whatever it carries,
    // a 404 here is "not available to you, or gone", and gets the correction's own words.
    // The 404's own `detail` is the server's generic "not found" sentence, which would win over the correction's words: drop it here.
    if (status === 404) {
      errorCode = CORRECTION_UNAVAILABLE_ERROR_CODE;
      detail = undefined;
    }
  }
  return new InvoiceSubmissionError({ statusCode: status, errorCode, detail, reason });
}

/** The first sentence of a ValidationProblem's `errors` (`{ field: [sentence, ...] }`), or undefined. */
function firstFieldError(problem: Record<string, unknown> | null): string | undefined {
  const errors = problem?.errors;
  if (typeof errors !== 'object' || errors === null) return undefined;
  for (const messages of Object.values(errors as Record<string, unknown>)) {
    if (Array.isArray(messages)) {
      const first = messages.find((m): m is string => typeof m === 'string' && m.trim().length > 0);
      if (first) return first;
    }
  }
  return undefined;
}

/** A thrown failure of the injected fetch as the screen's error type. No answer at all (a network failure) carries no status. */
export function toInvoiceSubmissionError(err: unknown, correction = false): InvoiceSubmissionError {
  if (err instanceof InvoiceSubmissionError) return err;
  if (isApiError(err)) return fromProblem(err.status, problemOf(err), correction);
  return new InvoiceSubmissionError({ message: err instanceof Error ? err.message : undefined });
}

async function errorFromResponse(response: Response, correction = false): Promise<InvoiceSubmissionError> {
  // A body that is not ProblemDetails JSON leaves the status alone to speak.
  const body: unknown = await response.json().catch(() => null);
  const problem = typeof body === 'object' && body !== null ? (body as Record<string, unknown>) : null;
  return fromProblem(response.status, problem, correction);
}

// ---------------------------------------------------------------------------
// Blocked-submission contract (task 105)
// ---------------------------------------------------------------------------

/** `BlockedSubmissionStates` of the server: what the read says the submission is. */
export type BlockedSubmissionState = 'Blocked' | 'Overridden' | 'Returned' | 'NotBlocked';

/** One finding of the stored evaluation (the fields the panel shows). */
export interface BlockedFinding {
  index: number;
  ruleType?: string | null;
  policyCode?: string | null;
  clause?: string | null;
  clauseLocation?: string | null;
  subject?: string | null;
  line?: number | null;
  reasonCode?: string | null;
  detailWithheld?: boolean;
  consequence?: string | null;
  /** True for a finding that made the rejection rule reject. */
  blocking: boolean;
  heldBecause?: string | null;
  overridden?: boolean;
}

/** Who decided, when and why (internal reviewers only). */
export interface BlockedDecisionStamp {
  recordId: string;
  bySystemUserId: string;
  on: string;
  reason: string;
}

/** The `GET /api/finance/submissions/{id}/blocked` body. `canOverride` / `canReturn` are the server's own answer: the client reads no role. */
export interface BlockedSubmissionView {
  submissionId: string;
  invoiceId?: string | null;
  trackingNumber?: string | null;
  firmInvoiceNumber?: string | null;
  status?: string | null;
  outcomeReasonCode?: string | null;
  state: BlockedSubmissionState | string;
  canOverride: boolean;
  canReturn: boolean;
  findings: BlockedFinding[];
  override?: BlockedDecisionStamp | null;
  return?: BlockedDecisionStamp | null;
}

export type BlockedDecisionVerb = 'override' | 'return';

/** The 200 body of an override or a return. */
export interface BlockedDecisionResponse {
  submissionId: string;
  invoiceId?: string | null;
  outcome: string;
  recordId?: string | null;
  alreadyDecided: boolean;
}

/** Stable codes of task 105 the panel words itself (the server's own `detail` wins when it wrote one). */
const DECISION_MESSAGE_BY_CODE: Readonly<Record<string, string>> = {
  'ebilling.override.not_permitted':
    'You do not hold the eBilling Override privilege, so this invoice cannot be overridden. Nothing was changed.',
  'ebilling.reason_required': 'Enter a reason.',
  'ebilling.reason_too_long': `The reason is too long (at most ${MAX_DECISION_REASON_LENGTH} characters).`,
  'ebilling.blocked.unavailable':
    'The decision could not be completed right now. Nothing was lost; try the same action again.',
  'ebilling.blocked.record_unavailable':
    'The decision could not be recorded right now. Nothing was changed; try again shortly.',
  'ebilling.blocked.in_progress': 'Another decision on this invoice is in progress. Try again in a moment.',
  'ebilling.blocked.concurrent_change':
    'This submission changed while you were deciding. Reload it and check its state.',
  'ebilling.blocked.already_overridden': 'This submission was already accepted by an override.',
  'ebilling.blocked.already_returned': 'This submission was already returned to the firm.',
};

const DECISION_MESSAGE_BY_STATUS: Readonly<Record<number, string>> = {
  401: 'Your sign-in is no longer valid. Reload the page to sign in again.',
  403: 'You are not allowed to decide this submission. Nothing was changed.',
  404: 'That submission was not found, or you do not have access to it.',
  409: 'The submission cannot be decided in its current state. Nothing was changed.',
};

/** The message the screen shows for a refused Override or Return (or a failed read of the held submission). */
export function blockedDecisionErrorMessage(err: unknown): string {
  if (err instanceof InvoiceSubmissionError) {
    const detail = err.detail?.trim();
    if (detail) return detail;
    if (err.errorCode && DECISION_MESSAGE_BY_CODE[err.errorCode]) return DECISION_MESSAGE_BY_CODE[err.errorCode];
    if (err.statusCode !== undefined) {
      if (DECISION_MESSAGE_BY_STATUS[err.statusCode]) return DECISION_MESSAGE_BY_STATUS[err.statusCode];
      if (err.statusCode >= 500) return 'The service is unavailable right now. Try again shortly.';
    }
  }
  return 'The request could not be completed, so it is not known whether the decision was recorded. Reload the submission to check it.';
}

// ---------------------------------------------------------------------------
// A firm for a record with none (DEF-072, 095g routes)
// ---------------------------------------------------------------------------

/** The page size the law-firm list asks for (the route allows 1-50), and the search bound (characters). */
export const LAW_FIRM_PAGE_SIZE = 25;
export const LAW_FIRM_SEARCH_MAX = 100;

/**
 * uac-r2 condition 4: ONE sentence for every 404 of the add (an unknown record, an unknown firm, no Read or Write or Append on the
 * record, no Read or AppendTo on the firm). It names neither the record nor the firm as the cause.
 */
export const RECORD_FIRM_ADD_DENIED_MESSAGE =
  "You can't add this firm to this record. Ask someone who can edit the record.";
/** A 400, a 4xx code this build does not know, or an id that is not a GUID (nothing sent): nothing was changed. */
export const RECORD_FIRM_ADD_GENERIC_MESSAGE = "Spaarke couldn't add the firm right now. Nothing was changed.";
/** The list's uniform 404 (no Read on organizations): not about a record or a firm. */
export const LAW_FIRM_LIST_DENIED_MESSAGE = "You can't list law firms in Spaarke.";
export const LAW_FIRM_LIST_GENERIC_MESSAGE = "Spaarke couldn't list the law firms right now. Try again.";
const RECORD_FIRMS_READ_MESSAGE = RECORD_FIRMS_READ_FAILED_MESSAGE;
/** The record has a firm now (added meanwhile, elsewhere): the add is offered only for a record with none, so nothing is sent. */
export const RECORD_FIRM_ADD_HAS_FIRM_MESSAGE =
  'A law firm was assigned to this record meanwhile, so nothing was added. Check the firms on this record.';
const RECORD_FIRMS_CHANGED_MESSAGE = 'The firms on this record changed. Check them and try again.';

/**
 * 095g's sentences by `errorCode ?? reasonCode` (never `detail`), as the add-in words them. The 404 is not here: every 404 gets
 * {@link RECORD_FIRM_ADD_DENIED_MESSAGE} whatever it carries. `slots_full` and `firm_already_assigned` can come only from a change made
 * meanwhile (the add is offered for a record with no firm), so they read the firms again.
 */
const RECORD_FIRM_ADD_MESSAGES: Readonly<Record<string, { message: string; firmsMayHaveChanged?: true }>> = {
  'ebilling.firm_assign.record_restricted': {
    message: 'This record is Restricted to internal users, so no firm can be given access to it.',
  },
  'ebilling.firm_assign.record_secure': {
    message:
      'This record is secure, so assigning a firm would give it no access. Use Manage Access to add named people.',
  },
  'ebilling.firm_assign.record_limited': {
    message:
      'This record is limited, so assigning a firm would give it no access. Use Manage Access to add named people.',
  },
  'ebilling.firm_assign.firm_inactive': { message: 'This firm is inactive. Choose another firm.' },
  'ebilling.firm_assign.not_a_law_firm': { message: 'This organization is not a law firm. Choose a law firm.' },
  'ebilling.firm_assign.firm_no_access': { message: "This firm can't be given access to this record." },
  'ebilling.firm_assign.slots_full': {
    message: 'Two firms are already assigned to this record. Check them on the record.',
    firmsMayHaveChanged: true,
  },
  'ebilling.firm_assign.firm_already_assigned': {
    message: 'That firm is already assigned to this record.',
    firmsMayHaveChanged: true,
  },
  'ebilling.firm_assign.record_changed': { message: RECORD_FIRMS_CHANGED_MESSAGE, firmsMayHaveChanged: true },
  // The wizard never sends `remove`, so this cannot happen; if it does, the record changed.
  'ebilling.firm_assign.revoke_confirmation_required': {
    message: RECORD_FIRMS_CHANGED_MESSAGE,
    firmsMayHaveChanged: true,
  },
  'ebilling.submission.record_unavailable': { message: "Spaarke couldn't do this right now. Try again." },
  'ebilling.disabled': { message: 'Invoice submission is turned off in Spaarke.' },
};

/** What a failed answer carries: its status and `errorCode ?? reasonCode`. */
interface FailedAnswer {
  status: number | undefined;
  code: string | undefined;
}

const codeOf = (problem: Record<string, unknown> | null): string | undefined => {
  const errorCode = problem?.errorCode;
  if (typeof errorCode === 'string' && errorCode) return errorCode;
  const reasonCode = problem?.reasonCode;
  return typeof reasonCode === 'string' && reasonCode ? reasonCode : undefined;
};

/** The sentence for a refused or failed add (uac-r2 condition 4: one text for every 404). */
export function recordFirmAddRefusal(failed: FailedAnswer): Extract<InvoiceRecordFirmAddOutcome, { kind: 'refused' }> {
  if (failed.status === 404) {
    return { kind: 'refused', message: RECORD_FIRM_ADD_DENIED_MESSAGE, firmsMayHaveChanged: false };
  }
  const entry =
    failed.code !== undefined && Object.prototype.hasOwnProperty.call(RECORD_FIRM_ADD_MESSAGES, failed.code)
      ? RECORD_FIRM_ADD_MESSAGES[failed.code]
      : undefined;
  if (entry)
    return { kind: 'refused', message: entry.message, firmsMayHaveChanged: entry.firmsMayHaveChanged === true };
  // No answer, or a 5xx with no sentence: the write may have happened, so the firms are read again. Only a 4xx can say nothing changed.
  const unconfirmed = failed.status === undefined || failed.status >= 500;
  return {
    kind: 'refused',
    message: unconfirmed ? RECORD_FIRM_ADD_UNCONFIRMED_MESSAGE : RECORD_FIRM_ADD_GENERIC_MESSAGE,
    firmsMayHaveChanged: unconfirmed,
  };
}

/** The sentence for a failed law-firm list (a search is not an add, so it never says "add the firm"). */
export function lawFirmListErrorMessage(failed: FailedAnswer): string {
  if (failed.status === 404) return LAW_FIRM_LIST_DENIED_MESSAGE;
  if (failed.code === 'ebilling.disabled') return RECORD_FIRM_ADD_MESSAGES['ebilling.disabled'].message;
  return LAW_FIRM_LIST_GENERIC_MESSAGE;
}

/**
 * The search as it goes on the wire: trimmed, at most {@link LAW_FIRM_SEARCH_MAX} code points, with any lone surrogate dropped (so
 * `encodeURIComponent` cannot throw). The add-in's `boundedSearch`, which this package cannot import.
 */
export function boundedLawFirmSearch(raw: string): string {
  const wellFormed = Array.from(raw.trim()).filter(ch => {
    const unit = ch.charCodeAt(0);
    return ch.length === 2 || unit < 0xd800 || unit > 0xdfff;
  });
  return wellFormed.slice(0, LAW_FIRM_SEARCH_MAX).join('').trim();
}

/** Firm rows (`{ firmId, name }`) read tolerantly: a row without a string id and name is dropped. */
function readFirmRows(value: unknown): InvoiceFirmOption[] {
  if (!Array.isArray(value)) return [];
  return value
    .filter(
      (row): row is { firmId: string; name: string } =>
        !!row && typeof row.firmId === 'string' && typeof row.name === 'string'
    )
    .map(row => ({ firmId: row.firmId, name: row.name }));
}

const GUID_SHAPE = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;

// ---------------------------------------------------------------------------
// The client
// ---------------------------------------------------------------------------

export interface InternalInvoiceSubmissionOptions {
  /** The injected fetch (`@spaarke/auth`'s `authenticatedFetch` in a Dataverse code page). */
  fetch: ResponseFetchFn;
  /** The BFF base URL, with or without a trailing slash. */
  baseUrl: string;
  /** Dataverse reads for the record picker. */
  dataService: IDataService;
  /** The record the wizard was launched from, when there is one. */
  initialRecord?: InvoiceCoreRecordOption;
  /** When true (and `initialRecord` is set) the picker offers only that record (a visual / form launch). */
  lockRecord?: boolean;
}

// ---------------------------------------------------------------------------
// Correction prefill (ebilling-r1 095f-2e2b)
// ---------------------------------------------------------------------------

/** The `GET /api/finance/invoices/{invoiceId}/correction-prefill` body (`CorrectionPrefillResponse`, camelCase). */
export interface CorrectionPrefill {
  invoiceId: string;
  /** The invoice's firm; null when it has none. */
  firm: { id: string; name: string } | null;
  /** `entityType` is `Matter`, `Project` or `WorkAssignment`. */
  coreRecord: { entityType: string; entityId: string; name: string };
  invoiceStatus: string | null;
  trackingNumber: string | null;
  /** The firm invoice number the invoice was submitted with. */
  firmInvoiceNumber: string;
  /** The intake's answer now. */
  canCorrect: boolean;
  /** When not `canCorrect`: `invoice_status`, `no_submission` or `submission_in_progress`; else null. */
  reason: string | null;
}

const isRecord = (v: unknown): v is Record<string, unknown> => typeof v === 'object' && v !== null;

/** The prefill from a parsed body, or null when it is not one (a missing or wrongly typed member: never a partial answer). */
export function readCorrectionPrefill(body: unknown): CorrectionPrefill | null {
  if (!isRecord(body) || typeof body.invoiceId !== 'string' || typeof body.canCorrect !== 'boolean') return null;
  // The server always sends the firm invoice number (a non-null string on its DTO): a body without one is not this contract.
  if (typeof body.firmInvoiceNumber !== 'string') return null;
  const core = body.coreRecord;
  if (
    !isRecord(core) ||
    typeof core.entityType !== 'string' ||
    typeof core.entityId !== 'string' ||
    typeof core.name !== 'string'
  ) {
    return null;
  }
  let firm: CorrectionPrefill['firm'] = null;
  if (body.firm !== null && body.firm !== undefined) {
    if (!isRecord(body.firm) || typeof body.firm.id !== 'string' || typeof body.firm.name !== 'string') return null;
    firm = { id: body.firm.id, name: body.firm.name };
  }
  return {
    invoiceId: body.invoiceId,
    firm,
    coreRecord: { entityType: core.entityType, entityId: core.entityId, name: core.name },
    invoiceStatus: asString(body.invoiceStatus),
    trackingNumber: asString(body.trackingNumber),
    firmInvoiceNumber: body.firmInvoiceNumber,
    canCorrect: body.canCorrect,
    reason: asString(body.reason),
  };
}

/** What a correction launch comes to: the invoice to replace, or the plain sentence saying why it cannot be corrected here. */
export type CorrectionLaunch = { ok: true; target: InvoiceCorrectionTarget } | { ok: false; message: string };

const ROUTE_TYPE_TO_KIND: Readonly<Partial<Record<string, InvoiceCoreRecordKind>>> = {
  Matter: 'matter',
  Project: 'project',
  WorkAssignment: 'workassignment',
};

/**
 * The correction the wizard takes from a prefill. The server's answer decides: `canCorrect` false is shown with its reason, and an
 * invoice with no firm, no firm invoice number or a core record this wizard does not know cannot be offered to the wizard at all
 * (the internal route needs the firm named, and the number must be the invoice's own). The server still checks everything again on submit.
 */
export function correctionTargetFromPrefill(prefill: CorrectionPrefill): CorrectionLaunch {
  if (!prefill.canCorrect) {
    return {
      ok: false,
      message: invoiceSubmissionErrorMessage(
        new InvoiceSubmissionError({
          statusCode: 409,
          errorCode: CORRECTION_NOT_ALLOWED_ERROR_CODE,
          reason: prefill.reason ?? undefined,
        })
      ),
    };
  }
  const kind = ROUTE_TYPE_TO_KIND[prefill.coreRecord.entityType];
  if (!prefill.firm || !prefill.firmInvoiceNumber.trim() || !kind) {
    return {
      ok: false,
      message:
        'This invoice cannot be corrected from here: its firm, number or record is not on file. Nothing was saved.',
    };
  }
  return {
    ok: true,
    target: {
      invoiceId: prefill.invoiceId,
      firmInvoiceNumber: prefill.firmInvoiceNumber,
      record: { kind, recordId: stripBraces(prefill.coreRecord.entityId), name: prefill.coreRecord.name },
      firmId: prefill.firm.id,
      firmName: prefill.firm.name,
      trackingNumber: prefill.trackingNumber,
    },
  };
}

/** The sentence for a failed read of the prefill (the 404 and 503 of the route, or no answer at all). */
export function correctionPrefillErrorMessage(err: unknown): string {
  if (err instanceof InvoiceSubmissionError) {
    if (err.detail?.trim()) return err.detail;
    if (err.errorCode === CORRECTION_UNAVAILABLE_ERROR_CODE) return invoiceSubmissionErrorMessage(err);
    if (err.statusCode === 401) return invoiceSubmissionErrorMessage(err);
    if (err.statusCode === 403) return 'You do not have access to this invoice.';
    if (err.statusCode !== undefined && err.statusCode >= 500) {
      return 'This invoice could not be read right now. Try again shortly. Nothing was saved.';
    }
  }
  return 'This invoice could not be read, so it cannot be corrected. Try again shortly. Nothing was saved.';
}

export interface InternalInvoiceSubmission {
  /** Reads the correction prefill of an invoice (095f-2e2b). Rejects with {@link InvoiceSubmissionError}; see `correctionPrefillErrorMessage`. */
  loadCorrectionPrefill: (invoiceId: string) => Promise<CorrectionPrefill>;
  loadRecords: (query: InvoiceRecordQuery) => Promise<InvoiceCoreRecordList>;
  loadFirms: () => Promise<InvoiceFirmOption[] | null>;
  submit: (input: InvoiceSubmissionInput) => Promise<InvoiceSubmissionAccepted>;
  getStatus: (submissionId: string) => Promise<InvoiceSubmissionStatusView>;
  getBlocked: (submissionId: string) => Promise<BlockedSubmissionView>;
  decide: (verb: BlockedDecisionVerb, submissionId: string, reason: string) => Promise<BlockedDecisionResponse>;
  /** DEF-072: the wizard's seam for a record with no firm (internal host only). */
  recordFirms: InvoiceRecordFirms;
}

const asString = (value: unknown): string | null => (typeof value === 'string' ? value : null);

export function createInternalInvoiceSubmission(options: InternalInvoiceSubmissionOptions): InternalInvoiceSubmission {
  const { dataService, initialRecord } = options;
  const lockedRecord = options.lockRecord && initialRecord ? initialRecord : undefined;
  const root = options.baseUrl.replace(/\/+$/, '');
  const doFetch = options.fetch;

  /** One BFF call: the parsed JSON body of a 2xx answer, or the screen's error for any failure (thrown or returned). */
  async function call<T>(path: string, init: RequestInit, correction = false): Promise<T> {
    let response: Response;
    try {
      response = await doFetch(`${root}${path}`, init);
    } catch (err) {
      throw toInvoiceSubmissionError(err, correction);
    }
    if (!response.ok) throw await errorFromResponse(response, correction);
    try {
      return (await response.json()) as T;
    } catch {
      throw new InvoiceSubmissionError({
        statusCode: response.status,
        message: 'The answer of the server could not be read.',
      });
    }
  }

  /**
   * One BFF call for the DEF-072 routes, which are worded by status and `errorCode ?? reasonCode`, never by `detail`. A thrown
   * `ApiError` and a returned non-2xx answer both come back as `failed`; no answer at all has no status.
   */
  async function rawCall(
    path: string,
    init: RequestInit
  ): Promise<{ ok: true; body: unknown } | { ok: false; failed: FailedAnswer }> {
    let response: Response;
    try {
      response = await doFetch(`${root}${path}`, init);
    } catch (err) {
      if (isApiError(err)) return { ok: false, failed: { status: err.status, code: codeOf(problemOf(err)) } };
      return { ok: false, failed: { status: undefined, code: undefined } };
    }
    const body: unknown = await response.json().catch(() => null);
    if (!response.ok) {
      return { ok: false, failed: { status: response.status, code: codeOf(isRecord(body) ? body : null) } };
    }
    return { ok: true, body };
  }

  // The firms linked to a record (D-106), by record, so the prefetch and the submit ask the server once.
  const firmsByRecord = new Map<string, InvoiceFirmOption[]>();
  // The record of the latest submit: if the server (this adapter) needs the user to choose a firm, the wizard asks `loadFirms` again.
  let lastSubmitted: InvoiceCoreRecordOption | undefined;

  async function firmsOf(record: InvoiceCoreRecordOption): Promise<InvoiceFirmOption[]> {
    const key = recordKey(record);
    const known = firmsByRecord.get(key);
    if (known) return known;
    const rows = await call<unknown>(
      `${FINANCE}/core-records/${CORE_KINDS[record.kind].routeType}/${encodeURIComponent(record.recordId)}/firms`,
      { method: 'GET', headers: { Accept: 'application/json' } }
    );
    if (!Array.isArray(rows)) {
      throw new InvoiceSubmissionError({ message: 'The answer of the server about the firms could not be read.' });
    }
    const firms = rows
      .filter(
        (row): row is { firmId: string; name: string } =>
          !!row && typeof row.firmId === 'string' && typeof row.name === 'string'
      )
      .map(row => ({ firmId: row.firmId, name: row.name }));
    firmsByRecord.set(key, firms);
    return firms;
  }

  async function readRecords(kind: InvoiceCoreRecordKind): Promise<InvoiceCoreRecordOption[]> {
    const spec = CORE_KINDS[kind];
    const query =
      `?$select=${spec.id},${spec.name},${spec.number}` +
      `&$filter=statecode eq 0&$orderby=${spec.number} asc&$top=${RECORD_PAGE_SIZE}`;
    const result = await dataService.retrieveMultipleRecords(spec.entity, query);
    return result.entities
      .filter(row => typeof row[spec.id] === 'string')
      .map(row => ({
        kind,
        recordId: stripBraces(String(row[spec.id])),
        name: asString(row[spec.name]) ?? asString(row[spec.number]) ?? '',
        number: asString(row[spec.number]),
      }));
  }

  return {
    async loadRecords(): Promise<InvoiceCoreRecordList> {
      // A locked launch offers only its record. No read, nothing to be partial.
      if (lockedRecord) return { records: [lockedRecord] };

      const reads = await Promise.allSettled(KIND_ORDER.map(readRecords));
      const fulfilled = reads.filter(
        (r): r is PromiseFulfilledResult<InvoiceCoreRecordOption[]> => r.status === 'fulfilled'
      );
      if (fulfilled.length === 0) {
        throw new InvoiceSubmissionError({ message: 'Your records could not be loaded. Try again in a moment.' });
      }
      const records = fulfilled.flatMap(r => r.value);
      // The record the wizard was launched from is always offered, even when it is not in the first page of its source.
      if (initialRecord && !records.some(r => recordKey(r) === recordKey(initialRecord)))
        records.unshift(initialRecord);
      return {
        records,
        partial: fulfilled.length < reads.length,
        truncated: fulfilled.some(r => r.value.length >= RECORD_PAGE_SIZE),
      };
    },

    async loadFirms(): Promise<InvoiceFirmOption[] | null> {
      // The firms depend on the record (D-106). Known up front only for a locked launch; otherwise they are resolved when the
      // user submits (`submit` asks the wizard to show its firm step when the record has several).
      const record = lockedRecord ?? lastSubmitted;
      if (!record) return null;
      return firmsOf(record);
    },

    async submit(input: InvoiceSubmissionInput): Promise<InvoiceSubmissionAccepted> {
      lastSubmitted = input.record;
      let firmId = input.firmId;
      if (!firmId) {
        // The internal route needs the firm named. The server never picks one: this adapter names the record's only firm, and with
        // several asks the wizard (through `firm_required`) to let the user choose.
        // Read fresh: a firm may have been added since the record was chosen, and the only firm read then would be named silently.
        firmsByRecord.delete(recordKey(input.record));
        const firms = await firmsOf(input.record);
        if (firms.length === 0) {
          throw new InvoiceSubmissionError({
            statusCode: 409,
            errorCode: NO_FIRM_LINKED_ERROR_CODE,
            detail:
              'No active firm is linked to this record, so an invoice cannot be submitted for it. Link the firm to the record and try again.',
          });
        }
        if (firms.length > 1) {
          throw new InvoiceSubmissionError({
            statusCode: 400,
            errorCode: FIRM_REQUIRED_ERROR_CODE,
            detail: 'More than one firm is linked to this record. Choose the firm this invoice is from.',
          });
        }
        firmId = firms[0].firmId;
      }

      const form = new FormData();
      form.append('file', input.file);
      form.append('firmInvoiceNumber', input.firmInvoiceNumber);
      if (input.poNumber) form.append('poNumber', input.poNumber);
      // A corrected invoice (095f-2e2b): the three Correction fields, each once. A new invoice sends none of them (the server refuses a
      // stray `invoiceId` or `correctionNote` on New).
      if (input.correction) {
        form.append('mode', 'Correction');
        form.append('invoiceId', input.correction.invoiceId);
        form.append('correctionNote', input.correction.note);
      }
      return call<InvoiceSubmissionAccepted>(
        `${FINANCE}/${CORE_KINDS[input.record.kind].segment}/${encodeURIComponent(input.record.recordId)}` +
          `/invoice-submissions?firmId=${encodeURIComponent(firmId)}`,
        { method: 'POST', headers: { Accept: 'application/json' }, body: form },
        input.correction !== undefined
      );
    },

    async loadCorrectionPrefill(invoiceId: string): Promise<CorrectionPrefill> {
      const body = await call<unknown>(
        `${FINANCE}/invoices/${encodeURIComponent(invoiceId)}/correction-prefill`,
        { method: 'GET', headers: { Accept: 'application/json' } },
        true
      );
      const prefill = readCorrectionPrefill(body);
      if (!prefill) {
        throw new InvoiceSubmissionError({ message: 'The answer of the server about this invoice could not be read.' });
      }
      return prefill;
    },

    getStatus: (submissionId: string) =>
      call<InvoiceSubmissionStatusView>(`${FINANCE}/invoice-submissions/${encodeURIComponent(submissionId)}`, {
        method: 'GET',
        headers: { Accept: 'application/json' },
      }),

    getBlocked: (submissionId: string) =>
      call<BlockedSubmissionView>(`${FINANCE}/submissions/${encodeURIComponent(submissionId)}/blocked`, {
        method: 'GET',
        headers: { Accept: 'application/json' },
      }),

    decide: (verb: BlockedDecisionVerb, submissionId: string, reason: string) =>
      call<BlockedDecisionResponse>(`${FINANCE}/submissions/${encodeURIComponent(submissionId)}/${verb}`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', Accept: 'application/json' },
        body: JSON.stringify({ reason }),
      }),

    recordFirms: {
      async loadRecordFirms(record: InvoiceCoreRecordOption): Promise<InvoiceFirmOption[]> {
        // Read fresh (an add, here or on the record, may have changed them); the submit then uses this answer.
        firmsByRecord.delete(recordKey(record));
        try {
          return await firmsOf(record);
        } catch (err) {
          // Turned off is not a passing fault: "Try again" would never help.
          throw new Error(
            isEbillingDisabledError(err) ? invoiceSubmissionErrorMessage(err) : RECORD_FIRMS_READ_MESSAGE
          );
        }
      },

      async listLawFirms(args: { search?: string; page: number }): Promise<InvoiceLawFirmPage> {
        const search = boundedLawFirmSearch(args.search ?? '');
        const query = [
          ...(search ? [`search=${encodeURIComponent(search)}`] : []),
          `page=${args.page}`,
          `pageSize=${LAW_FIRM_PAGE_SIZE}`,
        ].join('&');
        const answer = await rawCall(`${FINANCE}/firms?${query}`, {
          method: 'GET',
          headers: { Accept: 'application/json' },
        });
        if (!answer.ok) throw new Error(lawFirmListErrorMessage(answer.failed));
        // A 503 is never an empty list; neither is a body that is not a page.
        if (!isRecord(answer.body) || !Array.isArray(answer.body.items)) throw new Error(LAW_FIRM_LIST_GENERIC_MESSAGE);
        return { items: readFirmRows(answer.body.items), hasMore: answer.body.hasMore === true };
      },

      async addFirm(record: InvoiceCoreRecordOption, firmId: string): Promise<InvoiceRecordFirmAddOutcome> {
        const add = cleanGuid(firmId);
        const recordId = cleanGuid(record.recordId);
        // ADR-044: both ids bare-lowercase. One that is not a GUID is refused here and nothing is sent.
        if (!GUID_SHAPE.test(add) || !GUID_SHAPE.test(recordId)) {
          return { kind: 'refused', message: RECORD_FIRM_ADD_GENERIC_MESSAGE, firmsMayHaveChanged: false };
        }
        // uac-r2 condition 1, checked again right before the send: the add is only for a record with no firm. The same firm again is
        // allowed (Retry of a pending pass, or an add whose answer was lost); any other firm on the record refuses, and nothing is sent.
        // (A firm added between this read and the POST is not caught here; the server has no "no firm yet" check on this route.)
        // Read under the bare id the add is sent with; its cache entry is dropped again after the add.
        const target: InvoiceCoreRecordOption = { ...record, recordId };
        firmsByRecord.delete(recordKey(record));
        firmsByRecord.delete(recordKey(target));
        let current: InvoiceFirmOption[];
        try {
          current = await firmsOf(target);
        } catch {
          return { kind: 'refused', message: RECORD_FIRMS_READ_MESSAGE, firmsMayHaveChanged: true };
        }
        if (current.some(f => cleanGuid(f.firmId) !== add)) {
          return { kind: 'refused', message: RECORD_FIRM_ADD_HAS_FIRM_MESSAGE, firmsMayHaveChanged: true };
        }
        // The body is exactly `{ add }`: never `remove` or `confirmRevoke`, so this can never take a firm, or its access, away.
        const answer = await rawCall(
          `${FINANCE}/core-records/${CORE_KINDS[record.kind].routeType}/${encodeURIComponent(recordId)}/firms`,
          {
            method: 'POST',
            headers: { 'Content-Type': 'application/json', Accept: 'application/json' },
            body: JSON.stringify({ add }),
          }
        );
        // Whatever the answer, the firms read before may be out of date: the submit reads them again.
        firmsByRecord.delete(recordKey(record));
        firmsByRecord.delete(recordKey(target));
        if (!answer.ok) return recordFirmAddRefusal(answer.failed);
        // A 200 is read tolerantly: `firms` is null when the server could not read them back, `notice` is shown as returned.
        const body = isRecord(answer.body) ? answer.body : null;
        const access = body && isRecord(body.access) ? body.access : null;
        const notice = typeof body?.notice === 'string' && body.notice.trim() ? body.notice.trim() : null;
        const firms = body && Array.isArray(body.firms) ? readFirmRows(body.firms) : null;
        if (firms) firmsByRecord.set(recordKey(record), firms);
        return {
          kind: 'added',
          firms,
          accessState: access?.state === 'pending' ? 'pending' : 'applied',
          notice,
        };
      },
    },
  };
}
