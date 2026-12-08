/**
 * claimSignal - the ONE Claim call, used by the Worklist service and the Decision wizard service alike
 * (spaarke-intake-pipeline-r1 task 025; owner decision 2026-11-30: Claim is server-described).
 *
 *   POST /api/v1/signals/{signalId}/claim     no body; 200 { signalId, claim: { state: 'mine' } }
 *
 * Never throws: every outcome comes back as `{ ok: true }` or `{ ok: false, message }`. The message is one of the fixed sentences below,
 * chosen from the status and the problem's `reasonCode`, never the server's own detail (it may name a record).
 *
 * A failure reaches here two ways and both are handled (`thrownFetchError.ts`): the injected `@spaarke/auth` fetch THROWS an
 * `ApiError` (or an `AuthError` once its 401 retries are spent), and a fetch that returns failures RETURNS a non-2xx `Response`.
 *
 * ADR-012: the fetch is injected; this package holds no token and no host. ADR-015: the log carries the id, the status and the
 * reason code only.
 */

import type { ResponseFetchFn } from './fetchTypes';
import { isApiError, isAuthFailure, problemOf } from './thrownFetchError';

export type SignalClaimResult = { ok: true } | { ok: false; message: string };

export const CLAIM_SIGN_IN_MESSAGE = 'Your sign-in has expired. Sign in again and retry.';
// 403 and 404 name no cause: the server's 403 covers team membership AND a caller with no single linked contact, and its uniform 404
// covers a gone item AND one the caller can read but not change (uac-r2 pin 1: the status cannot say which).
export const CLAIM_FORBIDDEN_MESSAGE = "You can't claim this item.";
export const CLAIM_NOT_FOUND_MESSAGE = "This item isn't available for you to claim.";
export const CLAIM_ALREADY_CLAIMED_MESSAGE = 'Someone else has claimed this item.';
export const CLAIM_WRONG_STATE_MESSAGE = 'This item is no longer waiting for a decision.';
export const CLAIM_DISABLED_MESSAGE = 'Claiming this item is switched off right now.';
export const CLAIM_UNAVAILABLE_MESSAGE = 'The item could not be claimed right now. Try again.';

function messageFor(status: number | null, reasonCode: string | null): string {
  if (status === 401) return CLAIM_SIGN_IN_MESSAGE;
  if (status === 403) return CLAIM_FORBIDDEN_MESSAGE;
  if (status === 404) return CLAIM_NOT_FOUND_MESSAGE;
  if (status === 409) {
    return reasonCode === 'INTAKE_ALREADY_CLAIMED' ? CLAIM_ALREADY_CLAIMED_MESSAGE : CLAIM_WRONG_STATE_MESSAGE;
  }
  if (status === 503 && reasonCode === 'INTAKE_DISABLED') return CLAIM_DISABLED_MESSAGE;
  return CLAIM_UNAVAILABLE_MESSAGE;
}

function refused(signalId: string, status: number | null, reasonCode: string | null): SignalClaimResult {
  // ADR-015: the id, the status and the reason code only.
  console.warn('[claimSignal] claim refused', { signalId, status, reasonCode });
  return { ok: false, message: messageFor(status, reasonCode) };
}

const reasonOf = (problem: Record<string, unknown> | null): string | null =>
  typeof problem?.reasonCode === 'string' ? problem.reasonCode : null;

/** Claims the Signal's work item for the signed-in caller. */
export async function claimSignal(options: {
  fetch: ResponseFetchFn;
  /** The BFF base URL, with or without a trailing slash. */
  baseUrl: string;
  signalId: string;
}): Promise<SignalClaimResult> {
  const { fetch, baseUrl, signalId } = options;
  const address = `${baseUrl.replace(/\/+$/, '')}/api/v1/signals/${encodeURIComponent(signalId)}/claim`;
  let response: Response;
  try {
    response = await fetch(address, { method: 'POST', headers: { Accept: 'application/json' } });
  } catch (err) {
    if (isApiError(err)) return refused(signalId, err.status, reasonOf(problemOf(err)));
    // An exhausted sign-in is told apart from a network failure: the person's next step differs.
    if (isAuthFailure(err)) return refused(signalId, 401, null);
    return refused(signalId, null, null);
  }
  if (response.ok) return { ok: true };
  let reasonCode: string | null = null;
  try {
    const body: unknown = await response.json();
    reasonCode = typeof body === 'object' && body !== null ? reasonOf(body as Record<string, unknown>) : null;
  } catch {
    reasonCode = null;
  }
  return refused(signalId, response.status, reasonCode);
}
