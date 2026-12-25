/**
 * Event side pane — child-record creates and the event's re-file go through the BFF.
 *
 * unified-access-control-r2 task 147 r1 (owner round 28 item 1, "E1 = A1, the existing G5 pattern"). A to-do or memo
 * created in the browser through `Xrm.WebApi` is owned by the user, in the user's own business unit — one regarding an
 * event of a secure project would be readable by everyone in that unit. The owner is a server invariant (ADR-002 WP-1):
 *
 * - creates go to `POST /api/v1/child-records/{table}` — the BFF checks the caller's rights and creates the row owned by
 *   the team the ownership rule names (the Secure Record Owners team under a secure record);
 * - a change to what the event is FILED under (its `sprk_regarding…` lookups and regarding fields), or to its type, goes
 *   to `PATCH /api/v1/events/{id}/filing` — the caller's own update, with the owner re-derived and assigned (round 28:
 *   "re-files go through the existing families"; round 36 and rules-engine task 405ag: that route takes only the filing
 *   and the two type columns — every other field stays the caller's own Xrm.WebApi update).
 *
 * The pane did not bootstrap MSAL before; it does so lazily, on the first such write (`@spaarke/auth`'s
 * `ensureAuthFromRuntimeConfig`).
 */

import { authenticatedFetch, ensureAuthFromRuntimeConfig } from '@spaarke/auth';
import { createChildRecordViaBff, updateChildRecordViaBff } from '@spaarke/ui-components';

/** Creates a child record (to-do, memo) through the BFF (G5) and returns its id. Rejects with the server's message. */
export async function createChildThroughBff(table: string, payload: Record<string, unknown>): Promise<string> {
  const bffBaseUrl = await ensureAuthFromRuntimeConfig();
  return createChildRecordViaBff(authenticatedFetch, bffBaseUrl, table, payload);
}

/**
 * The message a failed child create shows (task 147 r1c, owner round 28 item 1: "refusals show the ProblemDetails
 * message"): the BFF's own words when it answered, else a plain fallback. Nothing was created either way.
 */
export function childCreateFailure(err: unknown, noun: string): string {
  return err instanceof Error && err.message ? err.message : `The ${noun} could not be created. Nothing was saved.`;
}

/** Re-files the event (its filing keys — see `isFilingKey` — and type keys only) through the BFF. Rejects with the server's message. */
export async function refileEventThroughBff(eventId: string, payload: Record<string, unknown>): Promise<void> {
  const bffBaseUrl = await ensureAuthFromRuntimeConfig();
  await updateChildRecordViaBff(authenticatedFetch, bffBaseUrl, 'sprk_event', eventId, payload);
}
