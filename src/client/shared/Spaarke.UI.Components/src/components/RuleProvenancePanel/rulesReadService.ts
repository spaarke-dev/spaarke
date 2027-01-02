/**
 * rulesReadService - the read routes of the docketing rules engine that the timeline and the provenance panel use, as one injected
 * client (spaarke-rules-engine-r1 task 601, FR-20, FR-27, FR-37; the routes are tasks 419 and 420):
 *
 *   GET /api/rules/tasks/{id}/provenance                           200 TaskProvenanceResponse
 *   GET /api/rules/rights/{id}/timeline?includeProjected=true|false 200 RightTimelineResponse
 *   GET /api/rules/families/{id}/timeline?includeProjected=...      200 FamilyTimelineResponse
 *   GET /api/rules/actions/{id}/left-out-reason?rightId=&ruleKey=&memberKey=   200 LeftOutReasonResponse (task 408b-2)
 *
 * The client never decides access: the BFF reads every right, family and Task AS THE CALLER, and a record the caller may not read is
 * the same 404 as one that does not exist (uac-r2: an inaccessible record is absent everywhere). This module sends the request and
 * turns the answer into one of two shapes. It never throws:
 *   - `{ ok: true, value }` when the server answered 200 with the contract's shape;
 *   - `{ ok: false, status, errorCode, message }` otherwise, where `message` is a fixed plain sentence chosen from the status and the
 *     problem's `errorCode` / `reasonCode`, never the server's own `detail` (ADR-015).
 * The reason of a left-out Task is the exception: it has no failure of its own, every one is `cannotBeShown`.
 *
 * Both fetch shapes are handled (`utils/fetchTypes.ts`, `utils/thrownFetchError.ts`): `@spaarke/auth`'s `authenticatedFetch` THROWS
 * an `ApiError` / `AuthError`, a returning fetch gives a non-2xx `Response`. ADR-012 / ADR-028: the fetch is injected. ADR-015: the
 * log carries ids, the status and the codes only.
 */

import type { ResponseFetchFn } from '../../utils/fetchTypes';
import { isApiError, isAuthFailure, problemOf } from '../../utils/thrownFetchError';

// -------------------------------------------------------------------------------------------------------------------------------
// Contracts (the server's records, camelCase on the wire)
// -------------------------------------------------------------------------------------------------------------------------------

/**
 * The assurance label every R1 rule carries. The server's `Spaarke.Rules.Explanation.AssuranceText.NotVerified`, mirrored here
 * (ASCII hyphen, not a dash); `__tests__/rulesReadService.test.ts` reads the C# constant and fails when the two drift.
 */
export const RULE_ASSURANCE_NOT_VERIFIED = 'draft - not counsel-verified';

/** `ProvenanceStamp`: what the engine wrote on the Task when it created it. */
export interface RuleProvenanceStamp {
  ruleKey: string;
  ruleVersion: number;
  releaseId: string;
  contentHash?: string | null;
  engineVersion?: string | null;
  calendarVersion?: string | null;
  sourceActionId?: string | null;
  runId?: string | null;
}

/** `ProvenanceSource`: one authority the rule cites. */
export interface RuleProvenanceSource {
  authorityCode: string;
  edition?: string | null;
  locator: string;
  quote?: string | null;
  url?: string | null;
}

/** `TaskProvenanceResponse`. `source` is `engine` for an engine Task; `manual`, `system`, `workflow`, `external`, `migration` or `unknown` otherwise. */
export interface RuleTaskProvenance {
  taskId: string;
  source: string;
  stamp?: RuleProvenanceStamp | null;
  assuranceTier?: string | null;
  assuranceLabel?: string | null;
  effectiveFrom?: string | null;
  effectiveTo?: string | null;
  sources: RuleProvenanceSource[];
  explanation?: string | null;
}

/** `TimelineEntry`: a recorded Action or Task (`source: 'Actual'`) or an item the rules would create (`source: 'Projected'`). */
export interface RuleTimelineEntry {
  source: 'Actual' | 'Projected' | string;
  /** `Action`, `Task` or `Event` (actual); `Task` or `RenewalPeriod` (projected). */
  kind: string;
  /** The event's status (actual); `Projected` (projected). */
  status: string;
  rightId: string;
  date?: string | null;
  eventId?: string | null;
  typeCode?: string | null;
  name?: string | null;
  ruleKey?: string | null;
  ruleVersion?: number | null;
  memberKey?: string | null;
  baseDate?: string | null;
  dueDate?: string | null;
  finalDueDate?: string | null;
  completedDate?: string | null;
  /** A renewal period's completion Action only: that its outcome was corrected afterwards, or that this could not be checked. */
  correction?: RuleTimelineCaveat | null;
  /** `Computed` or `Estimated` (projected only). */
  dateBasis?: string | null;
  /** The projected item as the projection serialized it (projected only). */
  projected?: Record<string, unknown> | null;
}

/** `TimelineProjectionView`: the projection's bounds, next steps and diagnostics (each as the projection wrote it). */
export interface RuleTimelineProjection {
  schemaVersion: string;
  asOf: string;
  horizonEnd: string;
  maxSteps: number;
  stepsTaken: number;
  stepLimitReached: boolean;
  release?: string | null;
  engineVersion: string;
  calendarVersions: string[];
  nextSteps: unknown;
  diagnostics: unknown;
}

/** `TimelineDiagnostic`: a caveat of a projected timeline, or of one entry (`correction`). */
export interface RuleTimelineCaveat {
  code: string;
  message: string;
}

/** `TimelineLeftOutTask`: a Task a person left out when recording an Action. It is no entry, and in no count. */
export interface RuleTimelineLeftOutTask {
  actionId: string;
  ruleKey: string;
  ruleVersion: number;
  memberKey: string;
  typeCode?: string | null;
  /** The due date the rules give now. */
  date: string;
  /** The due date the person saw. */
  seenDate: string;
  leftOutBy: string;
  /** Absent when the name could not be read. */
  leftOutByName?: string | null;
  /** When, in UTC. */
  leftOutAt: string;
  hasReason: boolean;
}

/** One left-out Task, as the reason route asks for it. */
export interface RuleLeftOutTaskKey {
  actionId: string;
  /** The right whose timeline lists the Task. */
  rightId: string;
  ruleKey: string;
  memberKey: string;
}

/** Why a Task was left out. `cannotBeShown` is every other answer too: refused, not found, failed or not reached. */
export type RuleLeftOutReason = { state: 'shown'; reason: string } | { state: 'none' } | { state: 'cannotBeShown' };

/** `RightTimelineResponse`. */
export interface RuleRightTimeline {
  rightId: string;
  asOf: string;
  includeProjected: boolean;
  entries: RuleTimelineEntry[];
  suppressedProjected: number;
  projection?: RuleTimelineProjection | null;
  diagnostics: RuleTimelineCaveat[];
  /** Absent when there are none for this reader. */
  leftOutByPerson?: RuleTimelineLeftOutTask[] | null;
}

/** `FamilyTimelineMember`. */
export interface RuleFamilyTimelineMember {
  rightId: string;
  suppressedProjected: number;
  projection?: RuleTimelineProjection | null;
  /** As `RuleRightTimeline.leftOutByPerson`, for this member. */
  leftOutByPerson?: RuleTimelineLeftOutTask[] | null;
}

/** `FamilyTimelineResponse`. */
export interface RuleFamilyTimeline {
  familyId: string;
  asOf: string;
  includeProjected: boolean;
  members: RuleFamilyTimelineMember[];
  entries: RuleTimelineEntry[];
  diagnostics: RuleTimelineCaveat[];
}

/** A failed call: the status (null when no answer arrived), the stable code when the server gave one, and the plain sentence to show. */
export interface RulesReadFailure {
  ok: false;
  status: number | null;
  errorCode: string | null;
  message: string;
}

export type RulesReadCall<T> = { ok: true; value: T } | RulesReadFailure;

/** The injected read client. */
export interface RulesReadService {
  getTaskProvenance(taskId: string): Promise<RulesReadCall<RuleTaskProvenance>>;
  getRightTimeline(rightId: string, includeProjected: boolean): Promise<RulesReadCall<RuleRightTimeline>>;
  getFamilyTimeline(familyId: string, includeProjected: boolean): Promise<RulesReadCall<RuleFamilyTimeline>>;
  /** Why one Task was left out. Read only when a person asks for it; the answer is kept nowhere here. */
  getLeftOutReason(task: RuleLeftOutTaskKey): Promise<RuleLeftOutReason>;
}

// -------------------------------------------------------------------------------------------------------------------------------
// User wording
// -------------------------------------------------------------------------------------------------------------------------------

/** The family timeline's stable code while no IP family source exists in the environment (task 420: the family route is a 503 until then). */
export const FAMILY_UNAVAILABLE_CODE = 'rules.timeline.family_unavailable';

export const NOT_AVAILABLE_MESSAGE =
  "This isn't available to you. It may have been removed, or you may not have access to it.";
export const FAMILY_NOT_AVAILABLE_YET_MESSAGE = 'The family timeline is not available yet in this environment.';

/** Everything a timeline says about the Tasks a person left out. The wording is in this one place. */
export const RULE_LEFT_OUT_TEXT = {
  heading: 'Tasks left out',
  leftOut: (name: string | null, date: string): string =>
    name ? `Left out by ${name} on ${date}` : `Left out on ${date}`,
  noReason: 'No reason given.',
  showReason: 'Show reason',
  hideReason: 'Hide reason',
  reading: 'Reading...',
  reason: (text: string): string => `Reason: ${text}`,
  cannotBeShown: "The reason can't be shown now.",
} as const;

const SIGN_IN_MESSAGE = 'Your sign-in has expired. Sign in again and retry.';
const NO_ANSWER_MESSAGE = 'The server could not be reached. Check your connection and try again.';
const TRY_AGAIN_MESSAGE = 'This could not be read right now. Try again.';

/** Plain sentence per documented `errorCode` of the timeline and provenance routes. Keys are the server's stable codes. */
const CODE_MESSAGES: Readonly<Record<string, string>> = {
  'rules.timeline.not_found': NOT_AVAILABLE_MESSAGE,
  'rules.timeline.user_context_required': SIGN_IN_MESSAGE,
  'rules.timeline.events_forbidden': NOT_AVAILABLE_MESSAGE,
  'rules.timeline.actual_unavailable': 'The recorded Actions and Tasks could not be read right now. Try again.',
  'rules.timeline.actual_too_large': 'This right has more Actions and Tasks than one timeline shows.',
  'rules.timeline.facts_contract_version': 'The timeline cannot be shown in this environment right now.',
  'rules.timeline.family_unreadable': "This right's family could not be read right now. Try again.",
  'rules.timeline.release_unavailable':
    'No set of rules is in use right now, so the timeline cannot be shown. Try again later.',
  'rules.timeline.settings_unavailable':
    'The docketing settings cannot be read right now, so the timeline cannot be shown. Try again later.',
  [FAMILY_UNAVAILABLE_CODE]: FAMILY_NOT_AVAILABLE_YET_MESSAGE,
  'rules.timeline.family_too_large':
    'This family has more members than one timeline shows. Open the timeline of one right instead.',
  'rules.timeline.engine_fault':
    'The projected items could not be worked out. Turn off projected items to see the recorded ones.',
  'rules.timeline.not_configured': 'The timeline is not switched on in this environment.',
  'rules.timeline.left_out_task_invalid': RULE_LEFT_OUT_TEXT.cannotBeShown,
  'rules.timeline.left_out_unavailable': RULE_LEFT_OUT_TEXT.cannotBeShown,
  'rules.provenance.release_missing': 'The rule that created this Task cannot be shown.',
  'rules.provenance.hash_mismatch': 'The rule that created this Task cannot be shown.',
  'rules.provenance.stamp_invalid': 'The rule that created this Task cannot be shown.',
  'rules.provenance.explanation_failed': 'The rule that created this Task cannot be shown.',
  'rules.provenance.release_unavailable': "The rule's release cannot be read right now. Try again.",
};

/** The sentence for a failed answer: the code first, then the status. A 403 and a 404 are one sentence: neither tells what exists. */
export function messageForRulesRead(status: number | null, errorCode: string | null): string {
  if (errorCode !== null && Object.prototype.hasOwnProperty.call(CODE_MESSAGES, errorCode))
    return CODE_MESSAGES[errorCode];
  switch (status) {
    case null:
      return NO_ANSWER_MESSAGE;
    case 401:
      return SIGN_IN_MESSAGE;
    case 403:
    case 404:
      return NOT_AVAILABLE_MESSAGE;
    default:
      return TRY_AGAIN_MESSAGE;
  }
}

// -------------------------------------------------------------------------------------------------------------------------------
// The client
// -------------------------------------------------------------------------------------------------------------------------------

const asString = (value: unknown): string | null => (typeof value === 'string' && value.length > 0 ? value : null);
const isRecord = (json: unknown): json is Record<string, unknown> => typeof json === 'object' && json !== null;

function failure(
  label: string,
  id: string,
  status: number | null,
  body: Record<string, unknown> | null
): RulesReadFailure {
  const errorCode = asString(body?.errorCode);
  const reasonCode = asString(body?.reasonCode);
  // ADR-015: ids, the status and the codes only.
  console.warn(`[${label}] refused`, { id, status, errorCode, reasonCode });
  const code = errorCode ?? reasonCode;
  return { ok: false, status, errorCode: code, message: messageForRulesRead(status, errorCode) };
}

async function get<T>(
  fetchFn: ResponseFetchFn,
  label: string,
  id: string,
  address: string,
  accept: (json: unknown) => T | null
): Promise<RulesReadCall<T>> {
  let response: Response;
  try {
    response = await fetchFn(address, { method: 'GET', headers: { Accept: 'application/json' } });
  } catch (err) {
    if (isApiError(err)) return failure(label, id, err.status, problemOf(err));
    if (isAuthFailure(err)) return failure(label, id, 401, null);
    return failure(label, id, null, null);
  }

  let json: unknown = null;
  try {
    json = await response.json();
  } catch {
    json = null;
  }

  if (!response.ok) return failure(label, id, response.status, isRecord(json) ? json : null);

  // A 200 that is not the contract's shape is never shown as an answer.
  const value = accept(json);
  if (value === null) return failure(label, id, response.status, null);
  return { ok: true, value };
}

/**
 * The reason of a left-out Task. Every failure is the one answer `cannotBeShown`, without a log line.
 */
async function getReason(fetchFn: ResponseFetchFn, address: string): Promise<RuleLeftOutReason> {
  try {
    const response = await fetchFn(address, { method: 'GET', headers: { Accept: 'application/json' } });
    const json: unknown = response.ok ? await response.json() : null;
    if (isRecord(json) && json.state === 'none') return { state: 'none' };
    const reason = isRecord(json) && json.state === 'shown' ? asString(json.reason) : null;
    return reason === null ? { state: 'cannotBeShown' } : { state: 'shown', reason };
  } catch {
    return { state: 'cannotBeShown' };
  }
}

function acceptProvenance(json: unknown): RuleTaskProvenance | null {
  if (!isRecord(json) || typeof json.taskId !== 'string' || typeof json.source !== 'string') return null;
  if (json.source === 'engine' && !isRecord(json.stamp)) return null;
  return {
    ...(json as unknown as RuleTaskProvenance),
    sources: Array.isArray(json.sources) ? (json.sources as RuleProvenanceSource[]) : [],
  };
}

function acceptEntries(json: Record<string, unknown>): boolean {
  return (
    Array.isArray(json.entries) &&
    (json.entries as unknown[]).every(e => isRecord(e) && typeof e.source === 'string' && typeof e.rightId === 'string')
  );
}

function acceptRight(json: unknown): RuleRightTimeline | null {
  if (!isRecord(json) || typeof json.rightId !== 'string' || !acceptEntries(json)) return null;
  return {
    ...(json as unknown as RuleRightTimeline),
    diagnostics: Array.isArray(json.diagnostics) ? (json.diagnostics as RuleTimelineCaveat[]) : [],
  };
}

function acceptFamily(json: unknown): RuleFamilyTimeline | null {
  if (!isRecord(json) || typeof json.familyId !== 'string' || !acceptEntries(json) || !Array.isArray(json.members))
    return null;
  return {
    ...(json as unknown as RuleFamilyTimeline),
    diagnostics: Array.isArray(json.diagnostics) ? (json.diagnostics as RuleTimelineCaveat[]) : [],
  };
}

/** Builds the read client over an injected fetch (`@spaarke/auth`'s `authenticatedFetch`, or any fetch that returns failures). */
export function createRulesReadService(options: {
  fetch: ResponseFetchFn;
  /** The BFF base URL, with or without a trailing slash. */
  baseUrl: string;
}): RulesReadService {
  const { fetch: fetchFn, baseUrl } = options;
  const base = `${baseUrl.replace(/\/+$/, '')}/api/rules`;
  return {
    getTaskProvenance: taskId =>
      get(
        fetchFn,
        'rulesRead.provenance',
        taskId,
        `${base}/tasks/${encodeURIComponent(taskId)}/provenance`,
        acceptProvenance
      ),
    getRightTimeline: (rightId, includeProjected) =>
      get(
        fetchFn,
        'rulesRead.rightTimeline',
        rightId,
        `${base}/rights/${encodeURIComponent(rightId)}/timeline?includeProjected=${includeProjected ? 'true' : 'false'}`,
        acceptRight
      ),
    getFamilyTimeline: (familyId, includeProjected) =>
      get(
        fetchFn,
        'rulesRead.familyTimeline',
        familyId,
        `${base}/families/${encodeURIComponent(familyId)}/timeline?includeProjected=${includeProjected ? 'true' : 'false'}`,
        acceptFamily
      ),
    getLeftOutReason: ({ actionId, rightId, ruleKey, memberKey }) =>
      getReason(
        fetchFn,
        `${base}/actions/${encodeURIComponent(actionId)}/left-out-reason?rightId=${encodeURIComponent(rightId)}` +
          `&ruleKey=${encodeURIComponent(ruleKey)}&memberKey=${encodeURIComponent(memberKey)}`
      ),
  };
}
