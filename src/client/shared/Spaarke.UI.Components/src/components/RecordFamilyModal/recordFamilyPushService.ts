/**
 * recordFamilyPushService — the client side of `POST /api/v1/field-mappings/push`
 * (field-mapping-server-write-path-r1 task 040, spec FR-34 / FR-35).
 *
 * One request shape serves the three steps of an action: a PREVIEW (`preview: true`, nothing is written), and the APPLY
 * (the same request without `preview`, with `childIds` = exactly the children the person saw in the preview). The server
 * re-derives the children as the caller and re-checks everything; the ids sent here are a confirmation, never an authority.
 *
 * The fetch is injected (ADR-028: the host passes `authenticatedFetch`, never a token). It may THROW on a non-2xx
 * (`@spaarke/auth`'s fetch) or RETURN a failed response (the external SPA, the Office add-ins): both reach the caller as a
 * rejection. The cause is never shown (ADR-019); the panel renders {@link PUSH_FAILED_TEXT}.
 */

import { cleanGuid } from '../../utils/guid';
import type { ResponseFetchFn } from '../../utils/fetchTypes';
import { isApiError, problemOf } from '../../utils/thrownFetchError';
import type { IFamilySelection } from './recordFamilyService';

/** The BFF route (`FieldMappingEndpoints`). */
export const PUSH_PATH = '/api/v1/field-mappings/push';

/** ADR-019: fixed, actionable text; the cause is never rendered. */
export const PUSH_FAILED_TEXT = 'The update could not be completed. Close this window and try again.';

/** The record a push copies FROM. */
export interface IPushSource {
  /** Logical name, e.g. `sprk_matter`. */
  table: string;
  id: string;
}

/** What is sent. `childIds` is the confirmation; `includeAssignedTo` is the opt-in for the Assigned-To fields. */
export interface IPushRequest {
  sourceEntity: string;
  sourceRecordId: string;
  targetEntity: string;
  preview?: boolean;
  includeAssignedTo?: boolean;
  childIds?: string[];
}

/** One value a preview says would change. `flags` are the Assigned-To policies the change meets. */
export interface IPushPreviewChange {
  recordId: string;
  name: string | null;
  column: string;
  from: string | null;
  to: string | null;
  /** `secure` (a suggestion, no access written), `restricted` (no contact grant), `limited` (no organization grant). */
  flags: string[];
}

/**
 * A child the push refused or could not update; `error` is the server's fixed text. `reasonCode` is set only for the
 * mapping-source rule's codes (task 022 fix round 4), on the apply and on the preview.
 */
export interface IPushError {
  recordId: string;
  error: string;
  reasonCode?: string;
}

/**
 * Task 022 fix round 4 (the mapping-source rule): values copied from a secure source are written only into a record owned by
 * that source's isolation owner. A child that is not is not written (`FieldMappingPushSourceGate.NotIsolatedReasonCode`).
 */
export const SECURE_SOURCE_NOT_ISOLATED_REASON_CODE = 'field_mapping.push.secure_source_not_isolated';

/**
 * Whether the source's access allows copying (secure, or task 022c Restricted), or the child's owner or Access Permission,
 * could not be checked: the child is not written.
 */
export const SECURE_SOURCE_UNDETERMINED_REASON_CODE = 'field_mapping.push.secure_source_undetermined';

/**
 * A push from a secure (or, task 022c, Restricted) source never changes what a child is filed under: a child whose pushed
 * values would change its filing is not written at all (`FieldMappingPushSourceGate.RefileNotAllowedReasonCode`).
 */
export const SECURE_SOURCE_REFILE_NOT_ALLOWED_REASON_CODE = 'field_mapping.push.secure_source_refile_not_allowed';

/**
 * Task 022c (the Restricted-source rule): values copied from a source whose access is Restricted are written only into a record
 * that is Restricted. A child that is not is not written (`FieldMappingPushSourceGate.RestrictedSourceNotRestrictedReasonCode`).
 */
export const RESTRICTED_SOURCE_NOT_RESTRICTED_REASON_CODE = 'field_mapping.push.restricted_source_not_restricted';

/**
 * The per-record wording of each mapping-source code (never a generic error), the same text the server sends
 * (`FieldMappingPushSourceGate.MessageFor`). Each code skips the record whole: no field is copied to it.
 */
const SOURCE_RULE_TEXT: Readonly<Record<string, string>> = {
  [SECURE_SOURCE_NOT_ISOLATED_REASON_CODE]: 'No fields were copied to this record because the source record is secure.',
  [SECURE_SOURCE_UNDETERMINED_REASON_CODE]:
    "No fields were copied to this record because it could not be checked whether the source record's access allows copying. Try again later.",
  [SECURE_SOURCE_REFILE_NOT_ALLOWED_REASON_CODE]:
    "No fields were copied to this record because its filing can't be changed by a push from a secure or Restricted record.",
  [RESTRICTED_SOURCE_NOT_RESTRICTED_REASON_CODE]:
    "No fields were copied to this record because the source record's access is Restricted and this record's is not.",
};

/** True when the entry is a child the mapping-source rule kept the push from writing. */
export function isSourceRuleSkip(error: IPushError): boolean {
  return error.reasonCode !== undefined && Object.prototype.hasOwnProperty.call(SOURCE_RULE_TEXT, error.reasonCode);
}

/** The text shown for one child the push did not update: the mapping-source code's wording, else the server's fixed text. */
export function pushErrorText(error: IPushError): string {
  return isSourceRuleSkip(error) ? SOURCE_RULE_TEXT[error.reasonCode as string] : error.error;
}

/**
 * The preview's lines for the children the mapping-source rule keeps the push from writing, one per code; empty when there
 * are none. Those children are not listed with values and will not be updated.
 */
export function sourceRuleSkipText(errors: readonly IPushError[]): string[] {
  const lines: string[] = [];
  const notIsolated = errors.filter(e => e.reasonCode === SECURE_SOURCE_NOT_ISOLATED_REASON_CODE).length;
  const undetermined = errors.filter(e => e.reasonCode === SECURE_SOURCE_UNDETERMINED_REASON_CODE).length;
  const refile = errors.filter(e => e.reasonCode === SECURE_SOURCE_REFILE_NOT_ALLOWED_REASON_CODE).length;
  const restricted = errors.filter(e => e.reasonCode === RESTRICTED_SOURCE_NOT_RESTRICTED_REASON_CODE).length;
  const records = (count: number) => (count === 1 ? '1 record' : `${count} records`);
  if (refile > 0) {
    lines.push(
      `${records(refile)} will not be updated because ${refile === 1 ? 'its' : 'their'} filing can't be changed by a push from a secure or Restricted record.`
    );
  }
  if (notIsolated > 0) {
    lines.push(`${records(notIsolated)} will not be updated because the source record is secure.`);
  }
  if (restricted > 0) {
    lines.push(
      `${records(restricted)} will not be updated because the source record's access is Restricted and ${restricted === 1 ? 'its' : 'their'} access is not.`
    );
  }
  if (undetermined > 0) {
    lines.push(
      `${records(undetermined)} will not be updated because it could not be checked whether the source record's access allows copying. Try again later.`
    );
  }
  return lines;
}

/**
 * DI-060 (task 080): the stable code on a `fieldResults[]` entry the push skipped because the target child is an email document
 * and the rule is aimed at one of its record links (`EmailDocumentMappingTargets.ReasonCode`). The server carries it inside the
 * entry's `errorMessage` (in parentheses); the entry's `targetField` is the column and `recordId` the child.
 */
export const EMAIL_DOCUMENT_LINK_NOT_MAPPED_REASON_CODE = 'field_mapping.email_document_link_not_mapped';

/** One child whose email-document link column the push left unmapped (a `fieldResults[]` entry reduced to what the panel uses). */
export interface IEmailDocumentLinkSkip {
  recordId: string;
  /** The target column (the entry's `targetField`), never a value. */
  column: string;
}

/**
 * DI-060: the preview's fixed line for the email-document link skips, built from the structured entries only (the server's
 * `warnings` text is never shown). Says how many children had a link column left unmapped, and which columns; empty when there
 * are none. A child counts once however many of its columns were skipped; a column is listed once.
 */
export function emailDocumentLinkSkipText(skips: readonly IEmailDocumentLinkSkip[]): string[] {
  if (skips.length === 0) return [];
  const children = new Set(skips.map(s => s.recordId.toLowerCase())).size;
  const columns: string[] = [];
  for (const { column } of skips) {
    if (!columns.some(c => c.toLowerCase() === column.toLowerCase())) columns.push(column);
  }
  columns.sort((a, b) => a.localeCompare(b));
  const who = children === 1 ? '1 email document has' : `${children} email documents have`;
  const fields =
    columns.length === 1 ? 'a link field that this update does not' : 'link fields that this update does not';
  return [`${who} ${fields} change, because an email document's links follow its email: ${columns.join(', ')}.`];
}

/** The response, reduced to what the panel uses. Absent counts read as zero. */
export interface IPushResponse {
  success: boolean;
  /** True for a preview: nothing was written. */
  preview: boolean;
  updatedCount: number;
  failedCount: number;
  /** Candidate children left out because the caller lacks Write on them (preview). */
  skippedNoWriteCount: number;
  /** More children exist than one push handles, so a preview list is partial. */
  truncated: boolean;
  /**
   * Rules the profile has that a push does not apply (not Copy, not Manual Refresh, or, task 032b-1, a display copy such as an
   * invoice's attorney columns, which only the create sets). Carried on the preview and the apply.
   */
  skippedRuleCount: number;
  /**
   * #2181: the target columns of the Copy rules the push skipped because their Sync Mode is One-time (copied at create only),
   * a structured list (the server's warning text is never shown). Carried on the preview and the apply; an empty list when absent.
   */
  oneTimeRuleColumns: string[];
  /**
   * DI-060: the children whose email-document link column a rule was skipped for (`fieldResults[]` entries with the code
   * {@link EMAIL_DOCUMENT_LINK_NOT_MAPPED_REASON_CODE}); an empty list when absent. Carried on the preview and the apply.
   */
  emailDocumentLinkSkips: IEmailDocumentLinkSkip[];
  changes: IPushPreviewChange[];
  errors: IPushError[];
  /** Preview: ticked ids the server will not update (not children of the source for this person). */
  refusedChildIds: string[];
  /**
   * DI-045 (#2098), apply: the children the server stopped before because the request ran out of its time budget. None of them
   * was written; sending them again as `childIds` continues the push ({@link pushFieldMappingsInRounds}). Empty when every child
   * was attempted. The counts above are over the attempted children only.
   */
  notAttemptedChildIds: string[];
}

/** The stable code on the push route's 404 when no profile maps the (source, target) pair (`FieldMappingEndpoints.ProfileMissingReasonCode`). */
export const PROFILE_MISSING_REASON_CODE = 'field_mapping_profile_missing';

/**
 * The stable code on the push route's 400 when a rule to apply targets a message column of a communication: only Spaarke's message
 * services write those (`RecordTableRules.MessageServicesOnlyReasonCode`).
 */
export const MESSAGE_SERVICES_ONLY_REASON_CODE = 'record_write.message_services_only';

/** The line shown for a push refused with {@link MESSAGE_SERVICES_ONLY_REASON_CODE}, on the preview and after the apply. */
export const MESSAGES_NOT_UPDATED_TEXT = "Messages can't be updated here.";

/**
 * A push the server answered with a non-2xx status (a fetch that RETURNS failures). The server's text is never read or shown;
 * only the stable `reasonCode` of a 400 or a 404 is carried, so a refusal of one table can be told from a failed request.
 */
export class PushRequestError extends Error {
  constructor(
    public readonly status: number,
    /** The problem body's `reasonCode`, read for a 400 or a 404 only; `undefined` when the body had none or was not JSON. */
    public readonly reasonCode?: string
  ) {
    super(`The push request failed (${status}).`);
    this.name = 'PushRequestError';
  }
}

/**
 * True when the server refused a push because no Filing edge joins the source to that table (409): the records of that
 * table cannot be pushed to. Reached from either fetch shape: a returned 409 ({@link PushRequestError}) or a thrown `ApiError`.
 */
export function isNoFilingEdgeRefusal(err: unknown): boolean {
  return (err instanceof PushRequestError && err.status === 409) || isApiError(err, 409);
}

/**
 * True when the server answered 404 with the `field_mapping_profile_missing` code: no profile maps the source to that table,
 * so it is reported for that table only. A 404 WITHOUT the code (the source was not found) is not this: it fails the whole
 * preview. Reached from either fetch shape: a returned 404 ({@link PushRequestError}) or a thrown `ApiError`.
 */
export function isNoProfileRefusal(err: unknown): boolean {
  if (err instanceof PushRequestError) return err.status === 404 && err.reasonCode === PROFILE_MISSING_REASON_CODE;
  return isApiError(err, 404) && problemOf(err)?.reasonCode === PROFILE_MISSING_REASON_CODE;
}

/**
 * True when the server answered 400 with the `record_write.message_services_only` code: the push would change a message itself, so
 * it is reported for that table only. Any other 400 is not this. Reached from either fetch shape: a returned 400
 * ({@link PushRequestError}) or a thrown `ApiError`.
 */
export function isMessageServicesOnlyRefusal(err: unknown): boolean {
  if (err instanceof PushRequestError)
    return err.status === 400 && err.reasonCode === MESSAGE_SERVICES_ONLY_REASON_CODE;
  return isApiError(err, 400) && problemOf(err)?.reasonCode === MESSAGE_SERVICES_ONLY_REASON_CODE;
}

/** The `reasonCode` of a failed response's problem body, or `undefined` (no body, not JSON, not a string). Never throws. */
async function readReasonCode(res: { json?: () => Promise<unknown> }): Promise<string | undefined> {
  try {
    const body = await res.json?.();
    const code = typeof body === 'object' && body !== null ? (body as { reasonCode?: unknown }).reasonCode : undefined;
    return typeof code === 'string' ? code : undefined;
  } catch {
    return undefined;
  }
}

/** The request body for one target table. Ids are canonicalized (ADR-044). The server always uses the Filing family. */
export function buildPushRequest(
  source: IPushSource,
  targetEntity: string,
  options: { preview: boolean; includeAssignedTo: boolean; childIds?: readonly string[] }
): IPushRequest {
  const request: IPushRequest = {
    sourceEntity: source.table,
    sourceRecordId: cleanGuid(source.id),
    targetEntity,
    preview: options.preview,
    includeAssignedTo: options.includeAssignedTo,
  };
  if (options.childIds) request.childIds = options.childIds.map(cleanGuid);
  return request;
}

/** The ticked rows grouped by table, ids de-duplicated, in first-seen order. One push is made per table. */
export function groupRowsByTable(rows: readonly IFamilySelection[]): Array<{ table: string; ids: string[] }> {
  const groups = new Map<string, string[]>();
  for (const row of rows) {
    const ids = groups.get(row.table) ?? [];
    const id = cleanGuid(row.id);
    if (!ids.includes(id)) ids.push(id);
    groups.set(row.table, ids);
  }
  return [...groups].map(([table, ids]) => ({ table, ids }));
}

const text = (v: unknown): string | null => (typeof v === 'string' ? v : null);
const count = (v: unknown): number => (typeof v === 'number' && Number.isFinite(v) && v > 0 ? Math.floor(v) : 0);

function asChange(raw: unknown): IPushPreviewChange {
  if (typeof raw !== 'object' || raw === null) throw new Error('The push response has a change that is not an object.');
  const r = raw as Record<string, unknown>;
  const recordId = text(r.recordId);
  const column = text(r.column);
  if (!recordId || !column) throw new Error('The push response has a change without a record or column.');
  return {
    recordId,
    name: text(r.name),
    column,
    from: text(r.from),
    to: text(r.to),
    flags: Array.isArray(r.flags) ? r.flags.filter((f): f is string => typeof f === 'string') : [],
  };
}

function asError(raw: unknown): IPushError {
  if (typeof raw !== 'object' || raw === null) throw new Error('The push response has an error that is not an object.');
  const r = raw as Record<string, unknown>;
  const recordId = text(r.recordId);
  if (!recordId) throw new Error('The push response has an error without a record.');
  const reasonCode = text(r.reasonCode);
  return reasonCode ? { recordId, error: text(r.error) ?? '', reasonCode } : { recordId, error: text(r.error) ?? '' };
}

/** `FieldMappingStatus.Skipped`: the `status` the server sets on a skipped `fieldResults[]` entry. */
const FIELD_RESULT_SKIPPED = 'Skipped';

/**
 * The email-document link skips among `fieldResults`: a Skipped entry with a child, a column and the code in its parenthesised form
 * (as the server writes it). Other entries, and prose that merely mentions the code, are ignored.
 */
function asEmailDocumentLinkSkips(raw: unknown): IEmailDocumentLinkSkip[] {
  if (!Array.isArray(raw)) return [];
  const skips: IEmailDocumentLinkSkip[] = [];
  for (const entry of raw) {
    if (typeof entry !== 'object' || entry === null) continue;
    const r = entry as Record<string, unknown>;
    const recordId = text(r.recordId);
    const column = text(r.targetField)?.trim();
    const message = text(r.errorMessage);
    if (r.status !== FIELD_RESULT_SKIPPED || !recordId || !column) continue;
    if (!message?.includes(`(${EMAIL_DOCUMENT_LINK_NOT_MAPPED_REASON_CODE})`)) continue;
    skips.push({ recordId, column });
  }
  return skips;
}

/** Reads the body. It is untrusted server JSON: a body that is not the documented shape is an error, never an empty result. */
export function parsePushResponse(body: unknown): IPushResponse {
  if (typeof body !== 'object' || body === null) throw new Error('The push response was not in the expected shape.');
  const b = body as Record<string, unknown>;
  return {
    success: b.success === true,
    preview: b.preview === true,
    updatedCount: count(b.updatedCount),
    failedCount: count(b.failedCount),
    skippedNoWriteCount: count(b.skippedNoWriteCount),
    truncated: b.truncated === true,
    skippedRuleCount: count(b.skippedRuleCount),
    oneTimeRuleColumns: Array.isArray(b.oneTimeRuleColumns)
      ? b.oneTimeRuleColumns.filter((c): c is string => typeof c === 'string' && c.trim().length > 0)
      : [],
    emailDocumentLinkSkips: asEmailDocumentLinkSkips(b.fieldResults),
    changes: Array.isArray(b.changes) ? b.changes.map(asChange) : [],
    errors: Array.isArray(b.errors) ? b.errors.map(asError) : [],
    refusedChildIds: Array.isArray(b.refusedChildIds)
      ? b.refusedChildIds.filter((id): id is string => typeof id === 'string')
      : [],
    notAttemptedChildIds: Array.isArray(b.notAttemptedChildIds)
      ? b.notAttemptedChildIds.filter((id): id is string => typeof id === 'string')
      : [],
  };
}

/** Sends one push request. Rejects on any failure (4xx, 5xx, network, malformed body); the caller shows {@link PUSH_FAILED_TEXT}. */
export async function pushFieldMappings(fetchFn: ResponseFetchFn, request: IPushRequest): Promise<IPushResponse> {
  const res = await fetchFn(PUSH_PATH, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(request),
  });
  if (!res.ok) {
    const carriesCode = res.status === 400 || res.status === 404;
    throw new PushRequestError(res.status, carriesCode ? await readReasonCode(res) : undefined);
  }
  return parsePushResponse(await res.json());
}

/** DI-045 (#2098): the most requests one apply makes for one table: the first, and at most nine continuations. */
export const MAX_PUSH_ROUNDS = 10;

/** The combined result of an apply that may have taken several requests. */
export interface IPushRoundsResult extends IPushResponse {
  /**
   * Children never pushed: the ones left when the continuation stopped (no progress, {@link MAX_PUSH_ROUNDS} reached, a later
   * request failed, or the request carried no `childIds` and so was not continued). Zero when every child was attempted.
   * Pushing again continues with them.
   */
  notPushedCount: number;
  /**
   * True when a later request (round 2 or after) failed, so the children left were not stopped by the time budget: whether
   * they were written is not known to this client. False for the no-progress and round-cap stops, and when no request failed.
   */
  continuationFailed: boolean;
}

/** Adds one round's result to the running total. Per-push counts (skipped rules) are not summed: every round reports the same. */
function addRound(total: IPushResponse, round: IPushResponse): IPushResponse {
  const oneTimeRuleColumns = [...total.oneTimeRuleColumns];
  for (const column of round.oneTimeRuleColumns) {
    if (!oneTimeRuleColumns.some(c => c.toLowerCase() === column.toLowerCase())) oneTimeRuleColumns.push(column);
  }
  const emailDocumentLinkSkips = [...total.emailDocumentLinkSkips];
  for (const skip of round.emailDocumentLinkSkips) {
    const same = (s: IEmailDocumentLinkSkip) =>
      s.recordId.toLowerCase() === skip.recordId.toLowerCase() && s.column.toLowerCase() === skip.column.toLowerCase();
    if (!emailDocumentLinkSkips.some(same)) emailDocumentLinkSkips.push(skip);
  }
  const updatedCount = total.updatedCount + round.updatedCount;
  return {
    success: updatedCount > 0 || (total.success && round.success),
    preview: total.preview,
    updatedCount,
    failedCount: total.failedCount + round.failedCount,
    skippedNoWriteCount: total.skippedNoWriteCount + round.skippedNoWriteCount,
    truncated: total.truncated || round.truncated,
    skippedRuleCount: Math.max(total.skippedRuleCount, round.skippedRuleCount),
    oneTimeRuleColumns,
    emailDocumentLinkSkips,
    changes: [...total.changes, ...round.changes],
    errors: [...total.errors, ...round.errors],
    refusedChildIds: [...total.refusedChildIds, ...round.refusedChildIds],
    notAttemptedChildIds: round.notAttemptedChildIds,
  };
}

/**
 * DI-045 (#2098): an apply, continued until the server has attempted every child. The server stops starting children once a
 * request has used its time budget and returns the rest as `notAttemptedChildIds`; this sends the same request again with
 * `childIds` = exactly those, and adds each round's counts, errors, field skips and refused ids into one result.
 *
 * It stops, and reports the children left as {@link IPushRoundsResult.notPushedCount}, when a round leaves as many children
 * as it was sent (no progress), after {@link MAX_PUSH_ROUNDS} requests, or when a later request fails (what the earlier rounds
 * wrote is kept; {@link IPushRoundsResult.continuationFailed} is then true). A failure of the FIRST request rejects, as
 * {@link pushFieldMappings} does. A preview is never continued.
 *
 * It continues only a request that carried `childIds` (a family-mode push). Sending `childIds` to a request that had none would
 * switch the server to family mode and its different child discovery, so a request without them is sent once and the children
 * the server did not start are reported as not pushed.
 *
 * @param onProgress Called before each continuation with the children done so far and the total of the first request.
 */
export async function pushFieldMappingsInRounds(
  fetchFn: ResponseFetchFn,
  request: IPushRequest,
  onProgress?: (done: number, total: number) => void
): Promise<IPushRoundsResult> {
  const total = request.childIds?.length ?? 0;
  let combined = await pushFieldMappings(fetchFn, request);
  let rounds = 1;
  let continuationFailed = false;
  const continuable = (request.childIds?.length ?? 0) > 0;
  while (continuable && !request.preview && combined.notAttemptedChildIds.length > 0 && rounds < MAX_PUSH_ROUNDS) {
    const sent = combined.notAttemptedChildIds;
    if (total > 0) onProgress?.(Math.max(0, total - sent.length), total);
    let round: IPushResponse;
    try {
      round = await pushFieldMappings(fetchFn, { ...request, childIds: sent });
    } catch (error) {
      console.warn('[recordFamilyPushService] a continuation request failed', error);
      continuationFailed = true;
      break;
    }
    rounds++;
    combined = addRound(combined, round);
    if (round.notAttemptedChildIds.length >= sent.length) break; // no progress
  }
  return { ...combined, notPushedCount: combined.notAttemptedChildIds.length, continuationFailed };
}
