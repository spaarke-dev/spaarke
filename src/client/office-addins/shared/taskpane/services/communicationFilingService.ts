import { authenticatedJsonFetch } from '@shared/services/authenticatedJsonFetch';
import { cleanGuid } from '@spaarke/ui-components/guid';
import { describeFetchFailure } from '../utils/errorMessages';

/**
 * communicationFilingService.ts — `PATCH /api/communications/{id}/filing` for the Outlook Change / Clear dialog
 * (spaarkeai-word-add-in-r1 task 157b; design 144 §3.7, owner 2026-12-04).
 *
 * The route re-files the email's Communication (C); the server's mirror moves C's email documents (the .eml, its
 * attachments, the documents saved under it) with it (tasks 154/156). The pane never writes a document here. The server
 * decides access (Write on C, AppendTo on the target, F3 to leave a secure record); this client only sends the body and
 * reads the answer. It never throws — callers switch on the outcome.
 *
 * Bodies (the route accepts only `sprk_regarding…` columns and their `@odata.bind`):
 * - **Change (move)** — the shape `EmailDocumentFilingMirrorRoutesTests.FileUnderMatter` pins:
 *   `{ "sprk_Regarding{Type}@odata.bind": "/{set}({id})" }`; no ADR-024 pair column is sent: the server's update planner
 *   keeps the pair in step with the lookup it repeated (OwnedChildWrite.PlanRegardingPairAsync rule 4). A move to a
 *   record of ANOTHER type also nulls the current record's lookup (`"sprk_Regarding{OldType}@odata.bind": null`), so C
 *   ends filed to the picked record only ("re-filing means moving", owner Q8), and sends the new pair id
 *   (`sprk_regardingrecordid`) with NO type: the planner fills the type from the catalog (rule 5, task 157).
 * - **Clear** — every filing of C (fix round 1): the four typed lookups and the five ADR-024 pair fields the review
 *   panel's clear sends (`ConnectionsWriteHandler.clearPrimaryRegarding`), all null; pinned server-side by
 *   `CommunicationFullClearFilingPatchTests`. The dialog confirms C (status-only) first (fix round 1, D-R2).
 *
 * Answers: 204 → ok; 200 `{ documentsLeftBehind: N }` → ok with N (C moved; N documents the caller cannot change stayed
 * where they were); 403 → refused with the server's ProblemDetails `detail`; 409 with `reasonCode = refile_unfinished` →
 * unfinished; anything else (or no response) → error with a readable message.
 */

/** The 409 reason code of a re-file whose email documents did not all follow (task 154). */
export const REFILE_UNFINISHED_REASON_CODE = 'refile_unfinished';

/** Shown on a 403 whose body carries no `detail` (never expected from the BFF, which always explains a refusal). */
export const FILING_REFUSED_FALLBACK =
  "You don't have permission to change where this email is filed. Nothing was changed.";

/** A record C is, or will be, filed to: its Dataverse logical name and id. */
export interface FilingRecordRef {
  /** Dataverse logical name, e.g. `sprk_matter` (`ResolvedRelatedRecord.entityType`, `EntitySearchResult.logicalName`). */
  entityType: string;
  id: string;
}

/** The record types the identity answer reports C filed to (`ResolveDerivedRelatedRecordAsync`), and their lookups. */
const LOOKUP_BY_LOGICAL_NAME: Readonly<Record<string, { navigation: string; entitySet: string }>> = {
  sprk_matter: { navigation: 'sprk_RegardingMatter', entitySet: 'sprk_matters' },
  sprk_project: { navigation: 'sprk_RegardingProject', entitySet: 'sprk_projects' },
  sprk_invoice: { navigation: 'sprk_RegardingInvoice', entitySet: 'sprk_invoices' },
  sprk_workassignment: { navigation: 'sprk_RegardingWorkAssignment', entitySet: 'sprk_workassignments' },
};

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;

/** The canonical id (ADR-044), or `null` when the value is not a GUID — nothing is sent for it. */
function guidOf(value: string): string | null {
  const id = cleanGuid(value);
  return GUID.test(id) ? id : null;
}

function lookupOf(entityType: string): { navigation: string; entitySet: string } | undefined {
  return LOOKUP_BY_LOGICAL_NAME[entityType.trim().toLowerCase()];
}

/** The move body, or `null` when the target is not a record C can be filed to (or its id is not a GUID). */
export function buildMoveBody(
  target: FilingRecordRef,
  current: FilingRecordRef | null
): Record<string, string | null> | null {
  const lookup = lookupOf(target.entityType);
  const id = guidOf(target.id);
  if (!lookup || !id) {
    return null;
  }
  const body: Record<string, string | null> = { [`${lookup.navigation}@odata.bind`]: `/${lookup.entitySet}(${id})` };
  const old = current ? lookupOf(current.entityType) : undefined;
  // Task 157 rule 5 (owner 2026-12-15 "Server fills the type"): a move to another type nulls the old lookup and sends the
  // new pair id with NO type; the server's update planner fills the type from the catalog (rule 5). Same type: the bind
  // alone, the pair follows it (rule 4).
  if (old && old.navigation !== lookup.navigation) {
    body[`${old.navigation}@odata.bind`] = null;
    body.sprk_regardingrecordid = id;
  }
  return body;
}

/**
 * The clear body, or `null` when the current record is not one C can be filed to.
 *
 * Task 157 fix round 1 (finding 5): Clear removes EVERY filing of C, not only the record the identity answer names (C can
 * be filed to a matter AND a project; the answer names the first). So it nulls all four typed lookups (the navigation
 * names of `sprk_communication`, docs/data-model/sprk_communication.md) and the five ADR-024 pair fields the review panel's
 * clear sends (`ConnectionsWriteHandler.clearPrimaryRegarding`). The server accepts nulls on lookups that are already
 * empty: `CommunicationFullClearFilingPatchTests` sends exactly this body.
 */
export function buildClearBody(current: FilingRecordRef): Record<string, null> | null {
  if (!lookupOf(current.entityType)) {
    return null;
  }
  const body: Record<string, null> = {};
  for (const { navigation } of Object.values(LOOKUP_BY_LOGICAL_NAME)) {
    body[`${navigation}@odata.bind`] = null;
  }
  body.sprk_regardingrecordid = null;
  body.sprk_regardingrecordname = null;
  body.sprk_regardingrecordnumber = null;
  body.sprk_regardingrecordurl = null;
  body['sprk_RegardingRecordType@odata.bind'] = null;
  return body;
}

/**
 * `sprk_associationstatus` = Resolved — the value the shared Communication components send
 * (`ASSOCIATION_STATUS_RESOLVED` in `EmailConnectionsReview.helpers.tsx`, through `changeCommunicationStatusViaBff`).
 */
export const ASSOCIATION_STATUS_RESOLVED = 100000000;

/**
 * Task 157c (157-brief, decision after 157b — "Change confirms the email"): the status-only body sent to the same route
 * after a successful Change. The user's pick is a human confirmation (task 140), and only a Resolved email's documents
 * follow it (task 158). Clear never sends it.
 */
export function buildConfirmBody(): Record<string, number> {
  return { sprk_associationstatus: ASSOCIATION_STATUS_RESOLVED };
}

/** What a filing PATCH came to. Never thrown. */
export type CommunicationFilingOutcome =
  | { ok: true; documentsLeftBehind: number }
  | { ok: false; reason: 'refused'; detail: string }
  | { ok: false; reason: 'unfinished' }
  | { ok: false; reason: 'error'; message: string };

export interface CommunicationFilingRequest {
  apiBaseUrl: string;
  getAccessToken: () => Promise<string>;
  /** C's id (`communicationId` on the identity answer). */
  communicationId: string;
}

async function readJson(res: Response): Promise<Record<string, unknown> | null> {
  try {
    const body: unknown = await res.json();
    return body !== null && typeof body === 'object' ? (body as Record<string, unknown>) : null;
  } catch {
    return null;
  }
}

/** A non-blank string field of a ProblemDetails-like body. */
function textOf(body: Record<string, unknown> | null, field: 'detail' | 'title'): string | null {
  const value = body?.[field];
  return typeof value === 'string' && value.trim() ? value : null;
}

/** Sends one filing body and maps the answer. */
export async function patchCommunicationFiling(
  request: CommunicationFilingRequest,
  body: Record<string, string | number | null>
): Promise<CommunicationFilingOutcome> {
  const { apiBaseUrl, getAccessToken, communicationId } = request;
  const id = guidOf(communicationId);
  if (!id) {
    return { ok: false, reason: 'error', message: "This email's Spaarke record could not be identified." };
  }
  if (!apiBaseUrl) {
    return { ok: false, reason: 'error', message: "The pane isn't fully configured. Reload and try again." };
  }

  let res: Response;
  try {
    const token = await getAccessToken();
    res = await authenticatedJsonFetch(
      `${apiBaseUrl}/api/communications/${encodeURIComponent(id)}/filing`,
      { method: 'PATCH', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) },
      token,
      { getRetryToken: getAccessToken }
    );
  } catch {
    return {
      ok: false,
      reason: 'error',
      message: "Couldn't reach Spaarke to change the filing. Check your connection and try again.",
    };
  }

  if (res.status === 204) {
    return { ok: true, documentsLeftBehind: 0 };
  }
  if (res.ok) {
    const left = (await readJson(res))?.documentsLeftBehind;
    return { ok: true, documentsLeftBehind: typeof left === 'number' && left > 0 ? left : 0 };
  }
  if (res.status === 403) {
    return { ok: false, reason: 'refused', detail: textOf(await readJson(res), 'detail') ?? FILING_REFUSED_FALLBACK };
  }
  if (res.status === 409) {
    const problem = await readJson(res);
    if (problem?.reasonCode === REFILE_UNFINISHED_REASON_CODE) {
      return { ok: false, reason: 'unfinished' };
    }
    return {
      ok: false,
      reason: 'error',
      message:
        textOf(problem, 'detail') ?? textOf(problem, 'title') ?? `The request could not be completed (status 409).`,
    };
  }
  return { ok: false, reason: 'error', message: (await describeFetchFailure(res)).message };
}

/** Change: move C (and its email documents) to `target`. */
export function changeCommunicationFiling(
  request: CommunicationFilingRequest,
  target: FilingRecordRef,
  current: FilingRecordRef | null
): Promise<CommunicationFilingOutcome> {
  const body = buildMoveBody(target, current);
  if (!body) {
    return Promise.resolve({
      ok: false,
      reason: 'error',
      message: "This kind of record can't be used to file an email.",
    });
  }
  return patchCommunicationFiling(request, body);
}

/** Task 157c: confirm C (status Resolved) after a successful Change — the same route, the status-only body. */
export function confirmCommunicationFiling(request: CommunicationFilingRequest): Promise<CommunicationFilingOutcome> {
  return patchCommunicationFiling(request, buildConfirmBody());
}

/**
 * Task 157 fix round 2b: put C's association status back to `prior` (`null` = no status) — the same route, a status-only
 * body (the review panel Undo's retry shape; the route accepts a defined value or null). Sent by the dialog only when a
 * Clear failed after its confirm was saved.
 */
export function restoreCommunicationStatus(
  request: CommunicationFilingRequest,
  prior: number | null
): Promise<CommunicationFilingOutcome> {
  return patchCommunicationFiling(request, { sprk_associationstatus: prior });
}

/** Clear: unfile C (and its email documents) from `current`. */
export function clearCommunicationFiling(
  request: CommunicationFilingRequest,
  current: FilingRecordRef
): Promise<CommunicationFilingOutcome> {
  const body = buildClearBody(current);
  if (!body) {
    return Promise.resolve({
      ok: false,
      reason: 'error',
      message: "This email's filing can't be cleared here.",
    });
  }
  return patchCommunicationFiling(request, body);
}
