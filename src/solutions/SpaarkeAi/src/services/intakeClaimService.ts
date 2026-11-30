/**
 * intakeClaimService.ts (SpaarkeAi) - the ONE function that claims an intake request for the caller, plus the two
 * providers that put it in front of the Decide-lane user (spaarke-intake-pipeline-r1 task 019, FR-11).
 *
 * `claimIntakeRequest` calls `POST /api/v1/intake/requests/{requestId}/claim`. Two surfaces use it and neither
 * restates it: the Decision wizard's optional pre-decision step (`intakePreDecisionProvider`, passed to
 * `DecisionWizardHost`) and the Worklist row's optional callback (`intakeRowActionProvider`, for a host that mounts
 * the Worklist and passes `rowAction`). The shared library holds no fetch and no route (ADR-012); this file holds both.
 *
 * Route outcomes (the BFF's IntakeEndpoints): 200 `{ requestId, claimed: true }` (idempotent for the same caller);
 * 401 sign-in; 403 INTAKE_FORBIDDEN; 404 INTAKE_RUN_NOT_FOUND; 409 INTAKE_ALREADY_CLAIMED / INTAKE_RUN_WRONG_STATE;
 * 503 INTAKE_DISABLED / INTAKE_UNAVAILABLE. `authenticatedFetch` THROWS on a non-2xx (ApiError) and on a sign-in
 * failure (AuthError), so every outcome but 200 is handled in the `catch`, with the `@spaarke/auth` guards.
 *
 * Standards:
 *   - ADR-028: BFF calls through `authenticatedFetch`; no token snapshots.
 *   - ADR-015: logs carry the request id, status and reason code only - never a reason, a note or request content.
 *   - ADR-002: the claim is the BFF's write; nothing here writes Dataverse.
 */

import type { DecisionPreDecision, DecisionPreDecisionProvider, WorklistRowAction, WorklistRowActionProvider } from '@spaarke/ui-components';
import { buildBffApiUrl, isApiError, isAuthFailure, problemOf } from '@spaarke/auth';

// ---------------------------------------------------------------------------
// Types
// ---------------------------------------------------------------------------

/** The outcome shape the shared-library seams take: never throws, always a sentence the user can read. */
export interface IntakeClaimResult {
  ok: boolean;
  message: string;
}

/** The auth surface the claim needs. Passed in so this file stays pure-TS testable. */
export interface IntakeClaimDeps {
  bffBaseUrl: string;
  authenticatedFetch: (url: string, init?: RequestInit) => Promise<Response>;
}

// ---------------------------------------------------------------------------
// Messages (the wording the task fixes)
// ---------------------------------------------------------------------------

export const CLAIM_SUCCESS_MESSAGE = 'You have claimed this request.';
export const CLAIM_FORBIDDEN_MESSAGE = "Only the request's owning team can claim it.";
export const CLAIM_NOT_FOUND_MESSAGE = 'This request no longer needs a decision.';
export const CLAIM_ALREADY_CLAIMED_MESSAGE = 'Someone else has claimed this request.';
export const CLAIM_WRONG_STATE_MESSAGE = 'This request is no longer waiting for approval or triage.';
export const CLAIM_DISABLED_MESSAGE = 'Intake approval is switched off right now.';
export const CLAIM_SIGN_IN_MESSAGE = 'Your sign-in has expired. Sign in again and retry.';
export const CLAIM_UNAVAILABLE_MESSAGE = 'The request could not be claimed right now. Try again.';

/** The Worklist work type the intake policies carry (`sprk_worktype` 100000006). */
const INTAKE_WORK_TYPE = 'reviewIntake';
/** The core record type of an intake request (the Service Request). */
const INTAKE_RECORD_TYPE = 'sprk_servicerequest';

// ---------------------------------------------------------------------------
// claimIntakeRequest
// ---------------------------------------------------------------------------

function messageFor(err: unknown): { message: string; status: number | null; reasonCode: string | null } {
  if (isAuthFailure(err)) {
    return { message: CLAIM_SIGN_IN_MESSAGE, status: 401, reasonCode: null };
  }
  if (isApiError(err)) {
    const status = (err as { status: number }).status;
    const reason = problemOf(err)?.reasonCode;
    const reasonCode = typeof reason === 'string' ? reason : null;
    if (status === 403) return { message: CLAIM_FORBIDDEN_MESSAGE, status, reasonCode };
    if (status === 404) return { message: CLAIM_NOT_FOUND_MESSAGE, status, reasonCode };
    if (status === 409) {
      if (reasonCode === 'INTAKE_ALREADY_CLAIMED') return { message: CLAIM_ALREADY_CLAIMED_MESSAGE, status, reasonCode };
      if (reasonCode === 'INTAKE_RUN_WRONG_STATE') return { message: CLAIM_WRONG_STATE_MESSAGE, status, reasonCode };
      return { message: CLAIM_UNAVAILABLE_MESSAGE, status, reasonCode };
    }
    if (status === 503 && reasonCode === 'INTAKE_DISABLED') return { message: CLAIM_DISABLED_MESSAGE, status, reasonCode };
    return { message: CLAIM_UNAVAILABLE_MESSAGE, status, reasonCode };
  }
  return { message: CLAIM_UNAVAILABLE_MESSAGE, status: null, reasonCode: null };
}

/**
 * Claims the intake request for the signed-in caller. Never throws: a success and every failure come back as
 * `{ ok, message }` so the wizard and the Worklist row show the sentence as it is.
 */
export async function claimIntakeRequest(requestId: string, deps: IntakeClaimDeps): Promise<IntakeClaimResult> {
  const url = buildBffApiUrl(deps.bffBaseUrl, `/api/v1/intake/requests/${encodeURIComponent(requestId)}/claim`);
  try {
    await deps.authenticatedFetch(url, { method: 'POST' });
    return { ok: true, message: CLAIM_SUCCESS_MESSAGE };
  } catch (err) {
    const { message, status, reasonCode } = messageFor(err);
    // ADR-015: the id, the status and the reason code only.
    console.warn('[intakeClaim] claim refused', { requestId, status, reasonCode });
    return { ok: false, message };
  }
}

// ---------------------------------------------------------------------------
// Which items are intake items
// ---------------------------------------------------------------------------

/**
 * True for an intake Work Item: a Decide-lane Signal on a Service Request whose policy carries the intake work type.
 * Anything else (an invoice, a budget inquiry, a Do item, a Not filed item) is not claimable here.
 */
export function isIntakeItem(item: {
  row: { lane: string; workType?: string | null };
  core: { recordType: string; recordId: string } | null;
}): boolean {
  return (
    item.row.lane === 'Decide' &&
    item.row.workType === INTAKE_WORK_TYPE &&
    item.core !== null &&
    item.core.recordType === INTAKE_RECORD_TYPE &&
    item.core.recordId.length > 0
  );
}

// ---------------------------------------------------------------------------
// Providers
// ---------------------------------------------------------------------------

/** The wizard's optional pre-decision step: Claim, for an intake item only; nothing for every other item. */
export function intakePreDecisionProvider(deps: IntakeClaimDeps): DecisionPreDecisionProvider {
  return (item): DecisionPreDecision | null => {
    if (!isIntakeItem(item) || !item.core) return null;
    const requestId = item.core.recordId;
    return {
      label: 'Claim',
      prompt: 'Claim this request to decide it. Claiming tells your team you are handling it.',
      run: () => claimIntakeRequest(requestId, deps),
    };
  };
}

/** The Worklist row's optional action: Claim, on an intake row only. For a host that mounts the Worklist. */
export function intakeRowActionProvider(deps: IntakeClaimDeps): WorklistRowActionProvider {
  return (item, core): WorklistRowAction | null => {
    if (!isIntakeItem({ row: item, core })) return null;
    const requestId = core!.recordId;
    return { label: 'Claim', run: () => claimIntakeRequest(requestId, deps) };
  };
}
