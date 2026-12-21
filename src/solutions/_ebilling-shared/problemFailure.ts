/**
 * The wider failure shape of an e-billing page's BFF call: the four facts of `apiFailure.ts` plus the ProblemDetails `title`, the 403
 * `reasonCode` and the 400 per-field (per-rule) `errors` (#2866). One copy for the pages that show those: Rule Review (task 077) and
 * Procedures (task 196), which had identical copies of it.
 *
 * `authenticatedFetch` THROWS on any non-2xx (`ApiError`, with the parsed ProblemDetails) and on an exhausted 401 (`AuthError`); a page's
 * API client catches that and returns `{ ok: false, failure: toFailure(err) }`, so every outcome is decided in one place through the
 * `@spaarke/auth` guards (`isApiError`, `problemOf`, `isAuthFailure`).
 *
 * Each page keeps its own `describeFailure` (the one line it shows): Procedures falls back to the `reasonCode` when there is no
 * `errorCode`, Rule Review does not, and changing which text a user sees is a behaviour change.
 */

import { isApiError, isAuthFailure, problemOf } from '@spaarke/auth';

/** One problem with one field, or with one rule (400 `errors`). */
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
  /** `reasonCode` of a 403 (`sdap.access.deny.*`). */
  reasonCode: string | null;
  title: string | null;
  detail: string | null;
  errors: FieldError[];
  /** True when sign-in failed (an exhausted 401 or no token). */
  signInFailed: boolean;
}

export type ApiResult<T> = { ok: true; value: T } | { ok: false; failure: ApiFailure };

export const CODE_EBILLING_DISABLED = 'ebilling.disabled';

export const isEbillingDisabled = (f: ApiFailure): boolean => f.errorCode === CODE_EBILLING_DISABLED;

/** `reasonCode` of the billing-admin gate's 403: the caller does not hold the billing administrator right. */
export const REASON_INSUFFICIENT_PRIVILEGE = 'sdap.access.deny.insufficient_privilege';

/**
 * The 403 that means "you are not a billing administrator". Any other 403 (a Procedure's `insufficient_rights`, a `system_failure`) is a
 * refusal of that one call only: it says nothing about the caller's billing-admin right (uac-r2 re-check round 3, F1).
 */
export const isBillingAdminRefusal = (f: ApiFailure): boolean => f.status === 403 && f.reasonCode === REASON_INSUFFICIENT_PRIVILEGE;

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
