/**
 * CommunicationConnections — the BFF re-file of v1.7.0 (unified-access-control-r2 task 147 r1, owner round 28 item 1).
 *
 * A communication's regarding writes (file under a record, unlink, clear the primary) move it into or out of a record,
 * so its owner follows: they go to the communications family's `PATCH /api/communications/{id}/filing` — the caller's
 * own update, the owner re-derived and assigned (F3 on a move out of a secure record). The association status and the
 * override reason stay on `context.webAPI` (plain columns of the communication).
 *
 * MSAL is bootstrapped lazily through `@spaarke/auth`'s `ensureAuthFromRuntimeConfig` (config from the Dataverse
 * environment variables) on the first re-file. A failed bootstrap is not cached, so the next re-file tries again.
 */

import { authenticatedFetch, ensureAuthFromRuntimeConfig } from '@spaarke/auth';
import { bffRefile } from '@spaarke/communication-components/logic/connections';

/** Re-files the host communication through the BFF. Rejects with the server's message (nothing written). */
export async function refileThroughBff(
  hostEntity: string,
  hostRecordId: string,
  payload: Record<string, unknown>
): Promise<void> {
  const bffBaseUrl = await ensureAuthFromRuntimeConfig();
  await bffRefile(authenticatedFetch, bffBaseUrl)(hostEntity, hostRecordId, payload);
}
