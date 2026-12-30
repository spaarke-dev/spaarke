/**
 * CommunicationConnections — the BFF re-file of v1.7.0 (unified-access-control-r2 task 147 r1, owner round 28 item 1).
 *
 * A communication's regarding writes (file under a record, unlink, clear the primary) move it into or out of a record,
 * so its owner follows: they go to the communications family's `PATCH /api/communications/{id}/filing` — the caller's
 * own update, the owner re-derived and assigned (F3 on a move out of a secure record). The override reason stays on
 * `context.webAPI` (a plain column of the communication). v1.8.0 (spaarkeai-word-add-in-r1 task 158 part 3c, owner
 * ruling 2): the association status goes through the same route, alone — Resolved files the email's documents with it.
 * No status is written through `context.webAPI`.
 *
 * MSAL is bootstrapped lazily through `@spaarke/auth`'s `ensureAuthFromRuntimeConfig` (config from the Dataverse
 * environment variables) on the first re-file. A failed bootstrap is not cached, so the next re-file tries again.
 */

import { authenticatedFetch, ensureAuthFromRuntimeConfig } from '@spaarke/auth';
import {
  bffAssociationStatus,
  bffRefile,
  type IAssociationStatusChange,
} from '@spaarke/communication-components/logic/connections';

/**
 * Re-files the host communication through the BFF. Rejects with the server's message (nothing written). Task 158 fix
 * round 1 (finding 4e): resolves with the count of the email's documents the change left behind, when the BFF gave one.
 */
export async function refileThroughBff(
  hostEntity: string,
  hostRecordId: string,
  payload: Record<string, unknown>
): Promise<IAssociationStatusChange> {
  const bffBaseUrl = await ensureAuthFromRuntimeConfig();
  return bffRefile(authenticatedFetch, bffBaseUrl)(hostEntity, hostRecordId, payload);
}

/**
 * Task 158 part 3c: changes the host communication's association status ALONE through the BFF's filing route (the same
 * fetch as {@link refileThroughBff}). Resolves with the count of the email's documents the caller could not change;
 * rejects with the server's message (nothing written).
 */
export async function associationStatusThroughBff(
  hostEntity: string,
  hostRecordId: string,
  status: number | null
): Promise<IAssociationStatusChange> {
  const bffBaseUrl = await ensureAuthFromRuntimeConfig();
  return bffAssociationStatus(authenticatedFetch, bffBaseUrl)(hostEntity, hostRecordId, status);
}
