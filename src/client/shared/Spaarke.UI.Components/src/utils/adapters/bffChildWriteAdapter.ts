/**
 * BFF child-record writes — the ONE client seam through which every product writer creates or re-files a CHILD record
 * (to-do, event, memo, invoice, report card, analysis, document; re-files of communications too).
 *
 * unified-access-control-r2 task 147 r1 (owner round 28 item 1, "E1 = A1, the existing G5 pattern"). A browser create
 * through `Xrm.WebApi` runs as the user, so Dataverse makes the USER the owner, in the user's own business unit: a child
 * of a secure project would be readable by everyone in that unit. The owner is a SERVER invariant (ADR-002 WP-1/WP-3),
 * so the writers send the SAME Web API payload they built to the BFF instead:
 *
 * - `POST /api/v1/child-records/{table}` — the BFF checks AS THE CALLER that they could create the row (privilege,
 *   AppendTo on every record it binds, no owner or field-secured column), then the application creates it owned by the
 *   team the ownership rule names (the Secure Record Owners team under a secure record) and records the caller as its
 *   creator person.
 * - Re-files — the caller's own update, with the owner re-derived and assigned: `PATCH /api/v1/child-records/{table}/{id}`
 *   for a to-do, memo, invoice, report card or analysis; `PATCH /api/v1/events/{id}/filing` for an event;
 *   `PATCH /api/communications/{id}/filing` for a communication (round 28: re-files go through their families). The two
 *   family routes take ONLY the filing — the `sprk_regarding…` lookups and the ADR-024 resolver fields (owner round 36);
 *   every other column of an event or a communication stays the caller's own `Xrm.WebApi` update
 *   ({@link splitFilingPayload}).
 *
 * The client never sets the owner and never shares a child (WP-2). A refusal is surfaced with the server's
 * ProblemDetails message ({@link ChildRecordWriteError}); nothing is left user-owned.
 *
 * @see src/server/api/Sprk.Bff.Api/Api/ChildRecordEndpoints.cs
 */

import type { IDataService } from '../../types/serviceInterfaces';
import type { ResponseFetchFn } from '../fetchTypes';
import { resolveRecordType, type IPolymorphicWebApi } from '../../services/PolymorphicResolverService';
import { isApiError, problemOf } from '../thrownFetchError';

/**
 * The tables a browser writer creates through the BFF (task 147's census). Lower-case logical names.
 * `sprk_workassignment` (spaarke-ontology-platform-r1 task 046, D-21; unified-access-control-r2's answer D-113) is a ROOT,
 * not a child, created through the same route: the server decides its owner and, under a secure matter or project, creates
 * it secure.
 * `sprk_matter` and `sprk_project` (field-mapping-server-write-path-r1 task 020, spec FR-15) are ROOTS created through the
 * same route: the server decides the owner, applies field mapping (fill-only) and, for a project filed under a secure
 * record, creates it secure. The Matter and Project wizards move onto it in tasks 021 and 022.
 * Pinned to the server's `ChildRecordEndpoints.CreateTables` by `ChildRecordCreateTablesAgreementTests` (the server also
 * creates ribbon-only tables this client set does not hold).
 * ebilling-r1 task 096b (EB-D-201): `sprk_invoice` is not a create table; invoices are created only by submission (the Create
 * Invoice wizard and the Outlook Submit Invoice). Re-filing an invoice is unchanged (`REFILE_ROUTES`).
 */
export const BFF_CHILD_CREATE_TABLES: ReadonlySet<string> = new Set([
  'sprk_todo',
  'sprk_event',
  'sprk_memo',
  'sprk_reportcard',
  'sprk_analysis',
  'sprk_document',
  'sprk_workassignment',
  'sprk_matter',
  'sprk_project',
  // spaarke-ip-module-r1 task 042: the IP create wizard posts the right through the same route (FR-07: the BFF writes, the
  // wizard previews). Only `sprk_ipright`: the other IP data tables stay server-only until a wizard of theirs needs them.
  'sprk_ipright',
]);

/**
 * The record a create copies its mapped fields from (task 020, spec FR-03), when it is not the record the new row is
 * filed under. The server resolves it and reads it AS THE CALLER: one the caller cannot read gives no mapped values and a
 * warning, never an error. Sent as the query parameters `mappingSourceEntity` and `mappingSourceId`; the body stays the
 * caller's own Web API payload.
 */
export interface IBffMappingSource {
  /** The source table's logical name (e.g. `sprk_matter`). */
  entity: string;
  /** The source record's id. */
  id: string;
}

/** Options of a BFF create. */
export interface IBffCreateOptions {
  /** The explicit mapping source; omit it to let the server infer the source from what the row is filed under. */
  mappingSource?: IBffMappingSource;
  /**
   * Task 049 fix round 2: the record is created secure from creation (`secure=true`; a project or a work assignment
   * only — the server answers 400 for any other table). The server first asks the caller's own Write and Share rights,
   * as provisioning does.
   */
  secure?: boolean;
}

/** The create route's query string: the mapping source when the caller named one, and the secure intent; else nothing. */
function createQuery(options?: IBffCreateOptions): string {
  const parts: string[] = [];
  const source = options?.mappingSource;
  if (source) {
    parts.push(
      `mappingSourceEntity=${encodeURIComponent(source.entity.trim().toLowerCase())}`,
      `mappingSourceId=${encodeURIComponent(cleanId(source.id))}`
    );
  }
  if (options?.secure === true) parts.push('secure=true');
  return parts.length === 0 ? '' : `?${parts.join('&')}`;
}

/** The BFF re-file route for each table a browser writer re-files (one route per table). */
const REFILE_ROUTES: Readonly<Record<string, (id: string) => string>> = {
  sprk_todo: id => `/api/v1/child-records/sprk_todo/${id}`,
  sprk_memo: id => `/api/v1/child-records/sprk_memo/${id}`,
  sprk_invoice: id => `/api/v1/child-records/sprk_invoice/${id}`,
  sprk_reportcard: id => `/api/v1/child-records/sprk_reportcard/${id}`,
  sprk_analysis: id => `/api/v1/child-records/sprk_analysis/${id}`,
  sprk_event: id => `/api/v1/events/${id}/filing`,
  sprk_communication: id => `/api/communications/${id}/filing`,
};

/**
 * The tables whose BFF re-file route takes ONLY the filing (owner round 36): the event's and the communication's family
 * routes. Lower-case logical names.
 */
export const FILING_ONLY_REFILE_TABLES: ReadonlySet<string> = new Set(['sprk_event', 'sprk_communication']);

/**
 * True when a Web API payload key is part of a row's FILING: a `sprk_regarding…` lookup (its `@odata.bind`) or one of the
 * ADR-024 resolver fields (`sprk_regardingrecordtype`/`…id`/`…name`/`…url`/`…number`). Navigation properties carry the
 * schema-name casing (`sprk_RegardingMatter@odata.bind`), so the comparison ignores case. The server applies the same
 * rule (`ChildRecordEndpoints.IsFilingColumn`).
 */
export function isFilingKey(key: string): boolean {
  const name = (key ?? '').endsWith('@odata.bind') ? key.slice(0, -'@odata.bind'.length) : (key ?? '');
  const lower = name.toLowerCase();
  return lower.startsWith('sprk_regarding') && lower.length > 'sprk_regarding'.length;
}

/** Splits a Web API payload into its filing keys ({@link isFilingKey}) and everything else. */
export function splitFilingPayload(payload: Record<string, unknown>): {
  filing: Record<string, unknown>;
  rest: Record<string, unknown>;
} {
  const filing: Record<string, unknown> = {};
  const rest: Record<string, unknown> = {};
  for (const [key, value] of Object.entries(payload ?? {})) {
    (isFilingKey(key) ? filing : rest)[key] = value;
  }
  return { filing, rest };
}

/**
 * Every CHILD table whose owner follows what it is filed under — the server's ownership parents
 * (`RecordOwnershipResolver.OwnershipParentEntities`) minus the roots (project, matter, work assignment, service
 * request, and the IP family from spaarke-ip-module-r1 task 030). Task 147 r1c: a host control that re-files a row of one of these tables must go through the BFF; one with no
 * BFF re-file route is REFUSED rather than written through `Xrm.WebApi` (its owner would not follow the move). Pinned to
 * the C# list by `Spaarke.ArchTests.SecureChildNewCommandAgreementTests`.
 */
export const OWNERSHIP_CHILD_TABLES: ReadonlySet<string> = new Set([
  'sprk_agreement',
  'sprk_analysis',
  'sprk_billingevent',
  'sprk_budget',
  'sprk_budgetrevision',
  'sprk_communication',
  'sprk_document',
  'sprk_event',
  'sprk_invoice',
  // spaarke-ip-module-r1 task 030: a right is filed under its family (RecordOwnershipResolver.OwnershipParentEntities).
  'sprk_ipright',
  'sprk_kpiassessment',
  'sprk_memo',
  'sprk_policy',
  'sprk_procedureassignment',
  'sprk_reportcard',
  'sprk_ruleset',
  'sprk_spendsignal',
  'sprk_spendsnapshot',
  'sprk_todo',
]);

/** True when `table` is a child whose owner follows what it is filed under (see {@link OWNERSHIP_CHILD_TABLES}). */
export function isOwnershipChildTable(table: string): boolean {
  return OWNERSHIP_CHILD_TABLES.has((table ?? '').toLowerCase());
}

/** True when `table` is created through the BFF. */
export function isBffChildCreateTable(table: string): boolean {
  return BFF_CHILD_CREATE_TABLES.has((table ?? '').toLowerCase());
}

/** True when `table` is re-filed (updated) through the BFF. */
export function isBffChildRefileTable(table: string): boolean {
  return Object.prototype.hasOwnProperty.call(REFILE_ROUTES, (table ?? '').toLowerCase());
}

/**
 * A refusal or failure of a BFF child-record write, carrying the server's message (ProblemDetails `detail`) so the
 * writer's existing error surface shows it verbatim.
 */
export class ChildRecordWriteError extends Error {
  /** The HTTP status the BFF answered with. */
  readonly status: number;
  /** The stable `reasonCode` from the ProblemDetails, when there is one. */
  readonly reasonCode?: string;

  constructor(message: string, status: number, reasonCode?: string) {
    super(message);
    this.name = 'ChildRecordWriteError';
    this.status = status;
    this.reasonCode = reasonCode;
  }
}

function cleanId(id: string): string {
  return (id ?? '').replace(/[{}]/g, '').toLowerCase();
}

function joinUrl(bffBaseUrl: string, path: string): string {
  return `${(bffBaseUrl ?? '').replace(/\/+$/, '')}${path}`;
}

async function failureOf(response: Response, fallback: string): Promise<ChildRecordWriteError> {
  let detail: string | undefined;
  let reasonCode: string | undefined;
  try {
    const text = await response.text();
    if (text) {
      try {
        const problem = JSON.parse(text) as Record<string, unknown>;
        detail =
          (typeof problem['detail'] === 'string' && (problem['detail'] as string)) ||
          (typeof problem['title'] === 'string' && (problem['title'] as string)) ||
          undefined;
        const code = problem['reasonCode'] ?? problem['errorCode'];
        reasonCode = typeof code === 'string' ? code : undefined;
      } catch {
        detail = text;
      }
    }
  } catch {
    // An unreadable body: the status alone.
  }
  return new ChildRecordWriteError(detail ?? `${fallback} (HTTP ${response.status}).`, response.status, reasonCode);
}

/**
 * Creates a child record through the BFF (G5). `payload` is the Dataverse Web API payload the writer would have passed to
 * `Xrm.WebApi.createRecord` (column values and `@odata.bind` lookups). Resolves to the new record's id; rejects with a
 * {@link ChildRecordWriteError} carrying the server's message — nothing was created. `options.mappingSource` names the
 * record to copy mapped fields from ({@link IBffMappingSource}); it adds nothing to `payload`.
 */
export async function createChildRecordViaBff(
  authenticatedFetch: ResponseFetchFn,
  bffBaseUrl: string,
  table: string,
  payload: Record<string, unknown>,
  options?: IBffCreateOptions
): Promise<string> {
  return (await createRecordViaBffWithWarnings(authenticatedFetch, bffBaseUrl, table, payload, options)).id;
}

/**
 * {@link createChildRecordViaBff}, also returning the server's non-fatal `warnings` (ontology task 046: a work assignment
 * created secure whose securing is not yet complete). Same contract otherwise: rejects with a {@link ChildRecordWriteError}
 * carrying the server's message — nothing was created. Task 020: a field-mapping warning (a source that could not be
 * read or determined, a mapped value that was not written) arrives in `warnings` too.
 */
export async function createRecordViaBffWithWarnings(
  authenticatedFetch: ResponseFetchFn,
  bffBaseUrl: string,
  table: string,
  payload: Record<string, unknown>,
  options?: IBffCreateOptions
): Promise<{ id: string; warnings: string[] }> {
  const entity = (table ?? '').toLowerCase();
  if (!isBffChildCreateTable(entity)) {
    throw new ChildRecordWriteError(`'${table}' records are not created through the BFF child-record route.`, 0);
  }

  const response = await authenticatedFetch(
    joinUrl(bffBaseUrl, `/api/v1/child-records/${entity}${createQuery(options)}`),
    {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload ?? {}),
    }
  );
  if (!response.ok) {
    throw await failureOf(response, 'The record could not be created');
  }

  const body = (await response.json().catch(() => ({}))) as Record<string, unknown>;
  const id = body['id'];
  if (typeof id !== 'string' || !id) {
    throw new ChildRecordWriteError('The BFF did not return the new record id.', response.status);
  }
  const serverWarnings = body['warnings'];
  const warnings = Array.isArray(serverWarnings)
    ? serverWarnings.filter((w): w is string => typeof w === 'string' && w.length > 0)
    : [];
  return { id: cleanId(id), warnings };
}

/**
 * Updates (re-files) a child record through the BFF: the caller's own update, with the owner re-derived when it changes
 * what the row is filed under. Rejects with a {@link ChildRecordWriteError} carrying the server's message and
 * `reasonCode` — nothing was written — whether the injected fetch returns the non-2xx or throws it as an `ApiError`.
 * For a {@link FILING_ONLY_REFILE_TABLES} table, `payload` must name only the filing (the server answers 400 otherwise);
 * {@link withBffChildWrites} splits a mixed update for its callers.
 */
export async function updateChildRecordViaBff(
  authenticatedFetch: ResponseFetchFn,
  bffBaseUrl: string,
  table: string,
  id: string,
  payload: Record<string, unknown>
): Promise<ICommunicationStatusChange> {
  const response = await patchThroughRefileRoute(authenticatedFetch, bffBaseUrl, table, id, payload);
  // Task 158 fix round 1 (finding 4e): a communication's filing change that left some of the email's documents behind
  // answers 200 with the count; every other success is a 204, which says nothing about them.
  return { documentsLeftBehind: response.status === 200 ? await leftBehindOf(response) : null };
}

/**
 * spaarkeai-word-add-in-r1 task 158 part 3c: what the BFF answers for a communication's association status change.
 * `documentsLeftBehind` is the number of the email's documents the caller may not change, which therefore stayed where
 * they were (0 when every one followed, or when nothing moved); `null` only when the answer did not say.
 */
export interface ICommunicationStatusChange {
  documentsLeftBehind: number | null;
  /**
   * Task 158 fix round 1 (finding 2): the change WAS saved, but some of the email's documents are not filed with it yet
   * (409 {@link REFILE_UNFINISHED_CODE}); the server's alignment pass finishes them. Absent on every other answer.
   */
  documentsStillFiling?: true;
}

/**
 * The BFF's reason code for "the communication's change was saved, but some of its email documents are not filed with it
 * yet" (409). Not a refusal: the change stands.
 */
export const REFILE_UNFINISHED_CODE = 'refile_unfinished';

/**
 * Whether `err` is the BFF's 409 {@link REFILE_UNFINISHED_CODE} (the change was saved), not a refusal. Read by shape (its
 * `status` and `reasonCode`, as {@link ChildRecordWriteError} carries them), so a bundle holding two copies of this module
 * still answers it.
 */
export function isRefileUnfinished(err: unknown): boolean {
  if (typeof err !== 'object' || err === null) return false;
  const { status, reasonCode } = err as { status?: unknown; reasonCode?: unknown };
  return status === 409 && reasonCode === REFILE_UNFINISHED_CODE;
}

/**
 * spaarkeai-word-add-in-r1 task 158 part 3c (owner ruling 2): changes a communication's association status ALONE through
 * its filing route, `PATCH /api/communications/{id}/filing` with the body `{ "sprk_associationstatus": status }` (a defined
 * option value, or `null`). The server makes it the caller's own update; Resolved files the email's documents with the
 * communication, and the 200 body counts those the caller could not change ({@link ICommunicationStatusChange}). Task 158
 * fix round 1 (finding 2): a 409 {@link REFILE_UNFINISHED_CODE} is no refusal — the status was saved and some of the
 * email's documents are still being filed — so it resolves with `documentsStillFiling`. Rejects with a
 * {@link ChildRecordWriteError} carrying the server's message and `reasonCode` — nothing was written — on a refusal (400,
 * 403, 404, or any other 409), whether the injected fetch returns the non-2xx or throws it as an `ApiError`.
 */
export async function changeCommunicationStatusViaBff(
  authenticatedFetch: ResponseFetchFn,
  bffBaseUrl: string,
  communicationId: string,
  status: number | null
): Promise<ICommunicationStatusChange> {
  let response: Response;
  try {
    response = await patchThroughRefileRoute(authenticatedFetch, bffBaseUrl, 'sprk_communication', communicationId, {
      sprk_associationstatus: status,
    });
  } catch (err) {
    if (isRefileUnfinished(err)) return { documentsLeftBehind: null, documentsStillFiling: true };
    throw err;
  }
  return { documentsLeftBehind: await leftBehindOf(response) };
}

/** The `documentsLeftBehind` count of a 200 body; `null` when the body does not say. */
async function leftBehindOf(response: Response): Promise<number | null> {
  const body = (await response.json().catch(() => null)) as Record<string, unknown> | null;
  const left = body?.['documentsLeftBehind'];
  return typeof left === 'number' && Number.isInteger(left) && left >= 0 ? left : null;
}

/** The one PATCH of a BFF re-file route ({@link REFILE_ROUTES}): the 2xx response, or the refusal as a {@link ChildRecordWriteError}. */
async function patchThroughRefileRoute(
  authenticatedFetch: ResponseFetchFn,
  bffBaseUrl: string,
  table: string,
  id: string,
  payload: Record<string, unknown>
): Promise<Response> {
  const route = REFILE_ROUTES[(table ?? '').toLowerCase()];
  if (!route) {
    throw new ChildRecordWriteError(`'${table}' records are not re-filed through the BFF.`, 0);
  }

  let response: Response;
  try {
    response = await authenticatedFetch(joinUrl(bffBaseUrl, route(cleanId(id))), {
      method: 'PATCH',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload ?? {}),
    });
  } catch (err) {
    // Ontology task 234 (F2-1): the fetch every Dataverse host injects (@spaarke/auth) THROWS an ApiError for a non-2xx
    // instead of returning it. Answer it as the ChildRecordWriteError a returned non-2xx gives, so callers read one
    // shape (reasonCode, status). Anything else (AuthError, a network failure) is rethrown unchanged.
    if (isApiError(err)) {
      throw new ChildRecordWriteError(err.message, err.status, reasonCodeOf(problemOf(err)));
    }
    throw err;
  }
  if (!response.ok) {
    throw await failureOf(response, 'The record could not be updated');
  }
  return response;
}

/**
 * Files a project under a matter (unified-access-control-r2 task 195, #2352): sets the project's ADR-024 regarding pair
 * (`sprk_regardingrecordid` + `sprk_regardingrecordtype`) to the matter through the BFF —
 * `PATCH /api/v1/child-records/sprk_project/{projectId}` with a filing-only body. The pair is the project's one filing
 * root; the Project ↔ Matter N:N (`sprk_Project_Matter_nn`) is an association and confers nothing, so a writer that links
 * the two calls this after writing the N:N. The pair is field-secured so that only the BFF writes it: the client never
 * writes it through `Xrm.WebApi`.
 *
 * `recordTypes` reads the ADR-024 record-type catalog (`sprk_recordtype_ref`) for the matter's record-type id — the
 * wizard's own data service.
 *
 * The server is the judge of a re-file: a project already filed under a DIFFERENT matter is moved only with
 * `options.move` (`?move=true`, sent only when the user chose to move it). Without it the server answers 409
 * {@link PROJECT_ALREADY_FILED_CODE} and writes nothing — resolved here as `'already-filed'` (the project stays where it
 * is; the caller says so, it is not an error).
 *
 * Resolves `'filed'` when the server answered 2xx (204, including "already filed there"); rejects with the server's words
 * otherwise ({@link ChildRecordWriteError}, or the error the host's fetch throws) — the caller shows them as a warning.
 */
export async function fileProjectUnderMatter(
  authenticatedFetch: ResponseFetchFn | undefined,
  bffBaseUrl: string | undefined,
  recordTypes: IPolymorphicWebApi,
  projectId: string,
  matterId: string,
  options: { move?: boolean } = {}
): Promise<ProjectFilingResult> {
  if (!authenticatedFetch || typeof bffBaseUrl !== 'string') {
    throw new ChildRecordWriteError(
      'The project was not filed under the matter: this screen is not connected to the Spaarke service, which must save it.',
      0,
      'child_record.bff_not_configured'
    );
  }

  const matterType = await resolveRecordType(recordTypes, 'sprk_matter');
  if (!matterType?.id) {
    throw new ChildRecordWriteError(
      'The project was not filed under the matter: the matter record type could not be read.',
      0
    );
  }

  const query = options.move === true ? '?move=true' : '';
  let response: Response;
  try {
    response = await authenticatedFetch(
      joinUrl(bffBaseUrl, `/api/v1/child-records/sprk_project/${cleanId(projectId)}${query}`),
      {
        method: 'PATCH',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          sprk_regardingrecordid: cleanId(matterId),
          'sprk_regardingrecordtype@odata.bind': `/sprk_recordtype_refs(${cleanId(matterType.id)})`,
        }),
      }
    );
  } catch (err) {
    // The host's fetch throws ApiError for a non-2xx: "already filed elsewhere" is an answer, not a failure.
    if (isApiError(err, 409) && reasonCodeOf(problemOf(err)) === PROJECT_ALREADY_FILED_CODE) return 'already-filed';
    throw err;
  }
  if (!response.ok) {
    const failure = await failureOf(response, 'The project could not be filed under the matter');
    if (failure.status === 409 && failure.reasonCode === PROJECT_ALREADY_FILED_CODE) return 'already-filed';
    throw failure;
  }
  return 'filed';
}

/**
 * Links an existing project and an existing matter — the Project ↔ Matter N:N (`sprk_Project_Matter_nn`) — through the BFF,
 * as the caller: `PUT /api/v1/child-records/sprk_project/{projectId}/matters/{matterId}` (spaarkeai-mcp-bff-api-r3 task 028,
 * FR-16; owner 2026-12-13, ADR-002 path C). The wizards wrote this `$ref` to Dataverse from the browser; no Create wizard writes
 * Dataverse directly now. The server checks Read + Append on both the project and the matter before it writes; a pair
 * that is already linked answers 204 (idempotent). The link confers nothing: {@link fileProjectUnderMatter} files the project.
 *
 * Resolves when the server answered 2xx; rejects with the server's words otherwise ({@link ChildRecordWriteError}, whether the
 * injected fetch returns the non-2xx or throws it as an `ApiError`) — the caller shows them in its association warning. With no
 * `authenticatedFetch` / `bffBaseUrl` nothing is sent (never an unauthenticated request) and it rejects.
 */
export async function linkProjectToMatter(
  authenticatedFetch: ResponseFetchFn | undefined,
  bffBaseUrl: string | undefined,
  projectId: string,
  matterId: string
): Promise<void> {
  if (!authenticatedFetch || typeof bffBaseUrl !== 'string') {
    throw new ChildRecordWriteError(
      'this screen is not connected to the Spaarke service, which must save the link.',
      0,
      'child_record.bff_not_configured'
    );
  }

  let response: Response;
  try {
    response = await authenticatedFetch(
      joinUrl(bffBaseUrl, `/api/v1/child-records/sprk_project/${cleanId(projectId)}/matters/${cleanId(matterId)}`),
      { method: 'PUT' }
    );
  } catch (err) {
    if (isApiError(err)) {
      throw new ChildRecordWriteError(err.message, err.status, reasonCodeOf(problemOf(err)));
    }
    throw err;
  }
  if (!response.ok) {
    throw await failureOf(response, 'The project and the matter could not be linked');
  }
}

/** The server's code for "the project is already filed under another matter and no move was asked" (409, nothing written). */
export const PROJECT_ALREADY_FILED_CODE = 'project_filing.already_filed';

/** {@link fileProjectUnderMatter}'s answer: filed under the matter, or left under the other matter it is filed under. */
export type ProjectFilingResult = 'filed' | 'already-filed';

function reasonCodeOf(problem: Record<string, unknown> | null): string | undefined {
  const code = problem?.['reasonCode'] ?? problem?.['errorCode'];
  return typeof code === 'string' ? code : undefined;
}

/**
 * An event's or a communication's update through the seam (owner round 36): the filing through its family route FIRST —
 * a refusal there writes nothing at all — then every other column as the caller's own update through `inner`.
 */
async function updateFilingThenRest(
  authenticatedFetch: ResponseFetchFn,
  bffBaseUrl: string,
  inner: IDataService,
  entityName: string,
  id: string,
  data: Record<string, unknown>
): Promise<void> {
  const { filing, rest } = splitFilingPayload(data);
  if (Object.keys(filing).length > 0) {
    await updateChildRecordViaBff(authenticatedFetch, bffBaseUrl, entityName, id, filing);
  }
  if (Object.keys(rest).length > 0) {
    await inner.updateRecord(entityName, id, rest);
  }
}

const BFF_CHILD_WRITES = Symbol.for('spaarke.bffChildWrites');

/** True when `service` already routes its child writes through the BFF (it was returned by {@link withBffChildWrites}). */
export function routesChildWritesThroughBff(service: IDataService | undefined): boolean {
  return !!service && (service as unknown as Record<symbol, unknown>)[BFF_CHILD_WRITES] === true;
}

/**
 * Decorates an {@link IDataService} so its CHILD-record writes go through the BFF: `createRecord` of a
 * {@link BFF_CHILD_CREATE_TABLES} table and `updateRecord` of a re-filed table. Reads, deletes and every other table pass
 * through to `inner` unchanged. The one seam the wizards and side panes route through.
 *
 * - Idempotent: a service this function already returned is returned as it is (so a follow-on writer that wraps the
 *   data service it was handed never loses the connection the host wired).
 * - `bffBaseUrl` may be `''`: hosts whose `authenticatedFetch` resolves relative `/api/...` paths (the Daily Briefing
 *   and SmartTodo convention) pass an empty base.
 * - Fail closed (ADR-003): with no `authenticatedFetch` (or no `bffBaseUrl` at all), a child write is REFUSED with a
 *   {@link ChildRecordWriteError} rather than sent to `inner` (`Xrm.WebApi`) — that would create the child owned by the
 *   user, the exposure this seam exists to close.
 */
export function withBffChildWrites(
  inner: IDataService,
  authenticatedFetch: ResponseFetchFn | undefined,
  bffBaseUrl: string | undefined
): IDataService {
  if (routesChildWritesThroughBff(inner)) {
    return inner;
  }

  const notConfigured = (table: string): Promise<never> =>
    Promise.reject(
      new ChildRecordWriteError(
        `The ${table} record was not saved: this screen is not connected to the Spaarke service, which must save it.`,
        0,
        'child_record.bff_not_configured'
      )
    );

  const configured = !!authenticatedFetch && typeof bffBaseUrl === 'string';
  const service: IDataService = {
    createRecord: (entityName, data) =>
      !isBffChildCreateTable(entityName)
        ? inner.createRecord(entityName, data)
        : configured
          ? createChildRecordViaBff(authenticatedFetch!, bffBaseUrl!, entityName, data)
          : notConfigured(entityName),
    retrieveRecord: (entityName, id, options) => inner.retrieveRecord(entityName, id, options),
    retrieveMultipleRecords: (entityName, options) => inner.retrieveMultipleRecords(entityName, options),
    updateRecord: (entityName, id, data) =>
      !isBffChildRefileTable(entityName)
        ? inner.updateRecord(entityName, id, data)
        : !configured
          ? notConfigured(entityName)
          : FILING_ONLY_REFILE_TABLES.has((entityName ?? '').toLowerCase())
            ? updateFilingThenRest(authenticatedFetch!, bffBaseUrl!, inner, entityName, id, data)
            : updateChildRecordViaBff(authenticatedFetch!, bffBaseUrl!, entityName, id, data).then(() => undefined),
    deleteRecord: (entityName, id) => inner.deleteRecord(entityName, id),
  };
  Object.defineProperty(service, BFF_CHILD_WRITES, { value: true, enumerable: false });
  return service;
}
