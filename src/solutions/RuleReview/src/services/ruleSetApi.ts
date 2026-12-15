/**
 * Rule set API client (ebilling-r1 task 077, FR-28): every call the Rule Review page makes to the BFF routes under
 * `/api/finance/rulesets` (task 076), through `authenticatedFetch` (ADR-028). The page does not create or draft a rule set: a rule
 * set is created with its Procedure (081, 089) and drafted from a Procedure Version's file (116).
 *
 * The page never writes Dataverse policy rows itself (ADR-002, DATA-ACCESS-DECISION-CRITERIA): authorization (admin only,
 * D-76), validation, the domain filter and the version rules all live in the server. This module only carries the calls and
 * turns every failure into one {@link ApiFailure} shape.
 *
 * `authenticatedFetch` THROWS on any non-2xx (`ApiError`, with the parsed ProblemDetails) and on an exhausted 401
 * (`AuthError`); it never returns a failed response, so every outcome is decided in the `catch` below, through the
 * `@spaarke/auth` guards (`isApiError`, `problemOf`, `isAuthFailure`).
 */

import { isApiError, isAuthFailure, problemOf, type AuthenticatedFetchFn } from '@spaarke/auth';

// ─────────────────────────────────────────────────────────────────────────────
// Wire types (076's JSON, camelCase)
// ─────────────────────────────────────────────────────────────────────────────

export type RuleSetScope = 'ClientDefault' | 'Firm';
export type ProposalState = 'Proposed' | 'Accepted' | 'Rejected';
export type Consequence = 'Reject' | 'Flag' | 'SuggestAdjustment';

export interface RuleSetSummary {
  id: string;
  name: string;
  /** `Draft`, `Published` or `Retired`. */
  status: string;
  /** `ClientDefault`, `Firm` or `Unassigned`. */
  scope: string;
  firmId: string | null;
  visibleToFirms: boolean;
  /** `yyyy-MM-dd` or null. */
  effectiveFrom: string | null;
  effectiveTo: string | null;
  ruleCount: number;
}

export interface NotConvertedClause {
  text: string;
  location?: string | null;
  reason: string;
}

export interface ProposalView {
  policyId: string;
  policyCode: string;
  name: string;
  state: ProposalState | string;
  inForce: boolean;
  hasPublishedVersion: boolean;
  versionId: string;
  versionNumber: number;
  ruleType: string | null;
  ruleBody: Record<string, unknown> | null;
  messageTemplate: string | null;
  shortHeadline: string | null;
  consequence: string | null;
  descriptionText: string | null;
  descriptionFormal: string | null;
  descriptionRefusal: string | null;
  clauseQuote: string | null;
  clauseLocation: string | null;
  validationErrors: string[];
  /**
   * The version token of the rule as it was READ with this content. Accept and Reject send it back so a decision is never taken on
   * content the admin was not shown (076 re-check K3). Null in the response to a write: reload the rule set to decide.
   */
  rowVersion: string | null;
  /**
   * Why an admin rejected the draft (D-113): set only while `state` is `Rejected`, otherwise null. Admin-only: the BFF never sends it to a
   * firm, and the page only ever shows it on the draft detail.
   */
  rejectionReason: string | null;
  /**
   * The text a firm sees when this rule rejects its invoice (130e-1, DEF-060), as stored on the working version; null when there is none.
   * Never carries a rule name (the server refuses one). A Duplicate rule never has one.
   */
  firmDescription: string | null;
}

/**
 * ISS-076 (#4301, owner option A of task 196): the rule set writes the caller may make, as `GET /api/finance/rulesets/{id}` reports them,
 * one flag per write route family, each computed by the server from that route's own authorization. A hint for the page only: the write
 * routes still decide.
 */
export interface RuleSetPermissions {
  /** PATCH a rule (the edit controls). */
  canEditRule: boolean;
  /** Accept and Reject. */
  canDecideRule: boolean;
  canPublish: boolean;
  /** Save assignment. */
  canAssign: boolean;
  /** The "visible to firms" switch. */
  canSetVisibility: boolean;
}

/** Every flag false: what the page uses when it knows nothing better (missing, garbled, loading, failed, a billing-admin 403). */
export const NO_PERMISSIONS: Readonly<RuleSetPermissions> = Object.freeze({
  canEditRule: false,
  canDecideRule: false,
  canPublish: false,
  canAssign: false,
  canSetVisibility: false,
});

/** The server's `permissions`, read strictly: a flag is true only when it is exactly `true`; anything missing or garbled is false. */
export function parsePermissions(value: unknown): RuleSetPermissions {
  const raw = typeof value === 'object' && value !== null ? (value as Record<string, unknown>) : {};
  return {
    canEditRule: raw.canEditRule === true,
    canDecideRule: raw.canDecideRule === true,
    canPublish: raw.canPublish === true,
    canAssign: raw.canAssign === true,
    canSetVisibility: raw.canSetVisibility === true,
  };
}

export interface RuleSetDetail {
  ruleSet: RuleSetSummary;
  /** Null until a drafting run has finished; `[]` for a run that left nothing out; a raw string if the stored list was not JSON. */
  notConverted: NotConvertedClause[] | string | null;
  proposals: ProposalView[];
  /** The caller's write flags on this rule set ({@link parsePermissions} of the server's answer; all false when it sent none). */
  permissions: RuleSetPermissions;
}

export interface ProposalEdited {
  proposal: ProposalView;
  createdNewVersion: boolean;
}

export interface PublishedRuleVersion {
  policyId: string;
  versionId: string;
  versionNumber: number;
  supersededVersionId: string | null;
}

export interface RuleSetPublished {
  ruleSetId: string;
  status: string;
  effectiveDate: string;
  published: PublishedRuleVersion[];
  notPublishedProposed: number;
  notPublishedRejected: number;
  clauseQuotesVisibleToFirms: boolean;
  clauseVisibilityNotice: string;
}

/** The members of an edit the page can send. A member left out is left as it is. */
export interface RuleEdit {
  ruleBody?: Record<string, unknown>;
  messageTemplate?: string;
  shortHeadline?: string;
  consequence?: Consequence;
  clauseReference?: string;
  clauseLocation?: string;
  /**
   * The firm description (130e-2). Sent ONLY when the admin changed it: the new text as typed (the server trims it), or `""` to clear it.
   * Left out when untouched, so it is never null by accident (`firmDescriptionToSend`).
   */
  firmDescription?: string;
}

// ─────────────────────────────────────────────────────────────────────────────
// Failures
// ─────────────────────────────────────────────────────────────────────────────

/** One problem with one field of one rule (400 `errors`). */
export interface FieldError {
  policyId: string | null;
  rule: string | null;
  field: string;
  message: string;
  reason: string | null;
}

/** Everything the page needs of a failed call, whatever raised it. */
export interface ApiFailure {
  /** HTTP status; 0 when no response arrived (network, or a token that could not be acquired). */
  status: number;
  /** The stable `errorCode` of ProblemDetails (ADR-019), when there is one. */
  errorCode: string | null;
  /** `reasonCode` of a 403 (`sdap.access.deny.insufficient_privilege`). */
  reasonCode: string | null;
  title: string | null;
  detail: string | null;
  errors: FieldError[];
  /** True when sign-in failed (an exhausted 401 or no token). */
  signInFailed: boolean;
}

export type ApiResult<T> = { ok: true; value: T } | { ok: false; failure: ApiFailure };

/** The longest rejection reason the server accepts (D-113; the column's maximum). */
export const MAX_REJECTION_REASON = 2000;

export const CODE_CONCURRENT_EDIT = 'ruleset.concurrent_edit';
export const CODE_EBILLING_DISABLED = 'ebilling.disabled';

export const isForbidden = (f: ApiFailure): boolean => f.status === 403;

/** `reasonCode` of the billing-admin gate's 403: the caller does not hold the billing administrator right. */
export const REASON_INSUFFICIENT_PRIVILEGE = 'sdap.access.deny.insufficient_privilege';

/**
 * The 403 that means "you are not a billing administrator". Any other 403 (a Procedure's `insufficient_rights`, a `system_failure`)
 * is a refusal of that one call only: it says nothing about the caller's billing-admin right (uac-r2 re-check round 3, F1).
 */
export const isBillingAdminRefusal = (f: ApiFailure): boolean => f.status === 403 && f.reasonCode === REASON_INSUFFICIENT_PRIVILEGE;

/** What the page knows of the caller's right: decided by the server's answers, never guessed. */
export type PageAccess = 'unknown' | 'readOnly';

/** The page's access after a failed call: read-only only on the billing-admin refusal; any other failure leaves it as it was. */
export const accessAfterFailure = (prev: PageAccess, f: ApiFailure): PageAccess => (isBillingAdminRefusal(f) ? 'readOnly' : prev);

/**
 * The write controls the page shows for the open rule set (ISS-076): exactly its server flags; none while it is not known (loading, a failed
 * read, a reload that failed) and none after a billing-admin 403 (the backstop). A successful list grants nothing.
 */
export function writeControls(access: PageAccess, permissions: RuleSetPermissions | null | undefined): RuleSetPermissions {
  if (access === 'readOnly' || !permissions) return { ...NO_PERMISSIONS };
  return parsePermissions(permissions);
}

/**
 * The flags the page trusts for the open rule set (ISS-076): the last read's `permissions`, or null (none known) before the first read
 * has arrived and after a failed read (what is shown is then from before, so its flags are not trusted). A reload in flight keeps the
 * previous flags.
 */
export const effectivePermissions = (
  detail: { permissions: RuleSetPermissions } | null | undefined,
  readFailed: boolean
): RuleSetPermissions | null => (detail && !readFailed ? detail.permissions : null);

/** The rule set header shows Publish only when the server's `canPublish` flag is true and the rule set is not retired. */
export const publishButtonShown = (controls: RuleSetPermissions, retired: boolean): boolean => controls.canPublish === true && !retired;

/** The page's access after a successful list: unchanged. A list that merely succeeded grants nothing (ISS-076); the rule set's flags do. */
export const accessAfterList = (prev: PageAccess): PageAccess => prev;

export const hasAnyWrite = (p: RuleSetPermissions): boolean => Object.values(p).some(v => v === true);

/**
 * Which read-only banner the page shows: `notAdmin` after a billing-admin 403; `noRights` when the open rule set's flags (known) are all
 * false; none otherwise (no rule set open, or its flags not known yet). The rule set read itself requires the billing-admin right, so a
 * caller who reaches it with every flag false is one whose permission checks faulted: the `noRights` banner says the permissions could
 * not be checked, not that the caller lacks them.
 */
export function readOnlyBanner(access: PageAccess, openPermissions: RuleSetPermissions | null): 'notAdmin' | 'noRights' | null {
  if (access === 'readOnly') return 'notAdmin';
  return openPermissions && !hasAnyWrite(openPermissions) ? 'noRights' : null;
}
export const isEbillingDisabled = (f: ApiFailure): boolean => f.errorCode === CODE_EBILLING_DISABLED;
/** The rule changed after the page showed it (or the set was edited / published meanwhile): reload and look again. */
export const isStale = (f: ApiFailure): boolean => f.status === 409 && f.errorCode === CODE_CONCURRENT_EDIT;

function str(value: unknown): string | null {
  return typeof value === 'string' && value.length > 0 ? value : null;
}

function fieldErrors(value: unknown): FieldError[] {
  if (!Array.isArray(value)) return [];
  return value
    .filter((e): e is Record<string, unknown> => typeof e === 'object' && e !== null)
    .map(e => ({
      policyId: str(e.policyId),
      rule: str(e.rule),
      field: str(e.field) ?? '',
      message: str(e.message) ?? '',
      reason: str(e.reason),
    }));
}

/** Turn whatever `authenticatedFetch` threw into an {@link ApiFailure}. Exported for the tests. */
export function toFailure(err: unknown): ApiFailure {
  if (isApiError(err)) {
    const p = problemOf(err);
    return {
      status: err.status,
      errorCode: str(p?.errorCode),
      reasonCode: str(p?.reasonCode),
      title: str(p?.title),
      detail: str(p?.detail) ?? str(err.message),
      errors: fieldErrors(p?.errors),
      signInFailed: isAuthFailure(err),
    };
  }
  const signIn = isAuthFailure(err);
  return {
    status: 0,
    errorCode: null,
    reasonCode: null,
    title: signIn ? 'Sign-in failed' : 'The request could not be sent',
    detail: err instanceof Error ? err.message : null,
    errors: [],
    signInFailed: signIn,
  };
}

/** One line for a failure: the server's detail, with its stable code, as the page shows it. */
export function describeFailure(f: ApiFailure): string {
  const text = f.detail ?? f.title ?? (f.status ? `The server answered ${f.status}.` : 'The request failed.');
  return f.errorCode ? `${text} (${f.errorCode})` : text;
}

// ─────────────────────────────────────────────────────────────────────────────
// Client
// ─────────────────────────────────────────────────────────────────────────────

export interface RuleSetApi {
  list(): Promise<ApiResult<RuleSetSummary[]>>;
  get(ruleSetId: string): Promise<ApiResult<RuleSetDetail>>;
  edit(ruleSetId: string, policyId: string, edit: RuleEdit): Promise<ApiResult<ProposalEdited>>;
  /** `rowVersion` is the token the page was shown for this rule ({@link ProposalView.rowVersion}). */
  accept(ruleSetId: string, policyId: string, rowVersion: string): Promise<ApiResult<ProposalView>>;
  /** `reason` is required (D-113): the trimmed text, 1 to {@link MAX_REJECTION_REASON} characters; the server answers 400 otherwise. */
  reject(ruleSetId: string, policyId: string, rowVersion: string, reason: string): Promise<ApiResult<ProposalView>>;
  publish(ruleSetId: string, effectiveDate: string): Promise<ApiResult<RuleSetPublished>>;
  assign(ruleSetId: string, scope: RuleSetScope, firmId: string | null): Promise<ApiResult<RuleSetSummary>>;
  setVisibility(ruleSetId: string, visibleToFirms: boolean): Promise<ApiResult<RuleSetSummary>>;
}

const ROUTE = '/api/finance/rulesets';

export function createRuleSetApi(fetchFn: AuthenticatedFetchFn, bffBaseUrl: string): RuleSetApi {
  const base = `${bffBaseUrl.replace(/\/+$/, '')}${ROUTE}`;
  const enc = encodeURIComponent;

  async function call<T>(url: string, init?: RequestInit): Promise<ApiResult<T>> {
    try {
      const res = await fetchFn(url, init);
      return { ok: true, value: (await res.json()) as T };
    } catch (err) {
      return { ok: false, failure: toFailure(err) };
    }
  }

  const json = (method: string, body: unknown): RequestInit => ({
    method,
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(body),
  });

  return {
    list: () => call<RuleSetSummary[]>(base),
    get: async id => {
      const result = await call<RuleSetDetail>(`${base}/${enc(id)}`);
      return result.ok ? { ok: true, value: { ...result.value, permissions: parsePermissions((result.value as Partial<RuleSetDetail> | null)?.permissions) } } : result;
    },

    edit: (id, policyId, edit) =>
      call<ProposalEdited>(`${base}/${enc(id)}/proposals/${enc(policyId)}`, json('PATCH', edit)),

    accept: (id, policyId, rowVersion) =>
      call<ProposalView>(`${base}/${enc(id)}/proposals/${enc(policyId)}/accept`, json('POST', { rowVersion })),
    reject: (id, policyId, rowVersion, reason) =>
      call<ProposalView>(`${base}/${enc(id)}/proposals/${enc(policyId)}/reject`, json('POST', { rowVersion, reason })),

    publish: (id, effectiveDate) => call<RuleSetPublished>(`${base}/${enc(id)}/publish`, json('POST', { effectiveDate })),

    assign: (id, scope, firmId) =>
      call<RuleSetSummary>(`${base}/${enc(id)}/assignment`, json('PUT', { scope, firmId: scope === 'Firm' ? firmId : null })),

    setVisibility: (id, visibleToFirms) =>
      call<RuleSetSummary>(`${base}/${enc(id)}/visibility`, json('PUT', { visibleToFirms })),
  };
}
