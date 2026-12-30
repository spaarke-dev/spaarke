/**
 * recentCallerContext — one `GET /api/v1/external/me` answer, shared for a short time (#4817).
 *
 * Every record window and the invoice list ask `/me` to decide which actions to OFFER. Opening a few records in a row
 * asked the same question each time, and each answer costs the BFF 25 to 36 Dataverse calls. The answer authorizes nothing:
 * the server re-checks every action, so an answer up to {@link CALLER_CONTEXT_REUSE_MS} old can only show or hide a button.
 *
 * Rules:
 *   - the age counts from when the read STARTED; an older answer is read again;
 *   - callers that arrive while the read is in flight share it; a failed read or an empty answer is never kept;
 *   - it is forgotten after every write (`bffApiCall`) and every 401 or 403 (all three request paths), on Refresh in a record window, when the active backend changes or
 *     is cleared, and with the page (a change of account reloads it).
 *     A read that was in flight at that moment is not handed to a later caller.
 *
 * Limits (agreed with unified-access-control-r2, 2026-12-29): in memory only, never in browser storage; it decides which
 * actions are offered, never which records or fields are asked for.
 *
 * An answer can be incomplete without failing (`firms: null` or a `null` action flag after a read the BFF could not finish).
 * It looks the same as "switched off", so it is kept too: reopening within the minute shows the same buttons, Refresh asks anew.
 *
 * Only `useCallerContext` reuses an answer. The sign-in gate always asks the server and leaves its answer here; the invoice
 * submission and `useExternalContext` ask the server themselves.
 *
 * No runtime imports: `bff-client.ts` and `backend-selection.ts` both call {@link forgetCallerContext}.
 */
import type { ExternalUserContextResponse } from './bff-client';

type Load = () => Promise<ExternalUserContextResponse>;

/** How long an answer is reused: long enough to open a few records in a row, short enough that new access shows soon. */
export const CALLER_CONTEXT_REUSE_MS = 60_000;

let recent: { startedAt: number; answer: Promise<ExternalUserContextResponse> } | null = null;

/** No body, or a body that says nothing about the caller. */
function isEmpty(answer: ExternalUserContextResponse | null | undefined): boolean {
  return !answer || Object.keys(answer).length === 0;
}

/** Ask the server now, whatever is kept, and keep this answer for {@link recentCallerContext}. */
export function freshCallerContext(load: Load): Promise<ExternalUserContextResponse> {
  const entry = { startedAt: Date.now(), answer: load() };
  recent = entry;
  const drop = (): void => {
    if (recent === entry) recent = null;
  };
  entry.answer.then(answer => {
    if (isEmpty(answer)) drop();
  }, drop);
  return entry.answer;
}

/** The kept answer when it is recent enough, otherwise a new read. */
export function recentCallerContext(load: Load): Promise<ExternalUserContextResponse> {
  const age = recent ? Date.now() - recent.startedAt : Infinity;
  // A negative age is a clock that was set back: the answer's real age is unknown, so it is read again.
  return recent && age >= 0 && age < CALLER_CONTEXT_REUSE_MS ? recent.answer : freshCallerContext(load);
}

/** Drop the kept answer: the next caller asks the server. */
export function forgetCallerContext(): void {
  recent = null;
}

/** A refused call can mean the caller's access changed: drop the kept answer. Returns the response as it came. */
export function forgetWhenRefused(response: Response): Response {
  if (response.status === 401 || response.status === 403) forgetCallerContext();
  return response;
}
