/**
 * docketClosingService - the closure routes of the docketing rules engine, as one injected client
 * (spaarke-rules-engine-r1 task 602, FR-19; the routes are task 409's `Api/Rules/RulesClosuresEndpoints.cs`).
 *
 *   POST /api/rules/tasks/{taskId}/close     { outcome, rightId, completedDate?, leaveOut? }   200 TaskCloseResponse
 *   POST /api/rules/tasks/{taskId}/close/preview   { outcome, rightId, completedDate? }   200 TaskChoicePreview (writes nothing)
 *   POST /api/rules/tasks/close-bulk         { items: [{ taskId, outcome, rightId, completedDate? }] }   200 TaskBulkCloseResponse
 *   POST /api/rules/tasks/{taskId}/confirm   { rightId, version? }                   200 TaskConfirmResponse
 *
 * The client never decides access or whether a close is allowed: the BFF does (the caller's Write on each Task, the Task type's
 * outcomes, decision and mandatory members). This module sends the request and turns the answer into one of two shapes. It never throws:
 *   - `{ ok: true, value }` when the server answered 200;
 *   - `{ ok: false, status, errorCode, message }` for everything else, where `message` is one of the fixed plain sentences below,
 *     chosen from the status and the problem's `errorCode` / `reasonCode`, never the server's own `detail` (ADR-015: it may name a record).
 *     The code decides before the reason, except where a reason has a sentence of its own for that code (`REASONS_OF_CODE`).
 *     One code differs, `rules.closure.right_link_mismatch`: the server words it per case, so its `detail` is shown when it sent one.
 *
 * A failure reaches here two ways and both are handled (`utils/thrownFetchError.ts`): the injected `@spaarke/auth` fetch THROWS an
 * `ApiError` (or an `AuthError` once its 401 retries are spent), and a fetch that returns failures RETURNS a non-2xx `Response`.
 *
 * ADR-012 / ADR-028: the fetch is injected; this package holds no token and no host. ADR-015: the log carries ids, the status and the
 * code only; the reasons for Tasks left out are in the request's body and nowhere else. User wording: the outcome `Missed` is never shown; the person reads "Date passed" (`outcomeLabel`).
 */

import { formatDateOnly, parseDueDate } from '../../utils/dateLocal';
import type { ResponseFetchFn } from '../../utils/fetchTypes';
import { isApiError, isAuthFailure, problemOf } from '../../utils/thrownFetchError';
import { DOOR_WORDS, REASON_MISSING } from '../DocketTaskChoice/DocketTaskChoice';
import { isDocketTaskPreview, type DocketLeaveOut, type DocketTaskPreview } from '../DocketTaskChoice/taskChoiceModel';

// -------------------------------------------------------------------------------------------------------------------------------
// Contracts (the server's records, camelCase on the wire)
// -------------------------------------------------------------------------------------------------------------------------------

/** What the Task's completion Action is doing: `Enqueued`, `AlreadyRecorded` or `NothingToRecord` (the server's words). */
export type DocketCompletionState = string;

/** `TaskCloseResponse`. */
export interface DocketCloseResult {
  taskId: string;
  outcome: string;
  /** The status the Task is in (`Completed` or `Closed`). */
  status: string;
  siblingsClosed: number;
  siblingsAwaitingConfirmation: number;
  completion: DocketCompletionState;
  completionActionId?: string | null;
  /** True when the Task was already closed with this outcome: nothing was written. */
  repeated: boolean;
  siblingsNotClosed?: number;
  siblingsNotClosedCode?: string | null;
  /** True when the renewal was already recorded as paid, so its payment was left as it is. Absent otherwise. */
  renewalAlreadyPaid?: boolean;
  /** True when the Task was closed although the renewal record of its period needs correcting, so the period is still open. Absent otherwise. */
  renewalRecordNeedsCorrection?: boolean;
}

/** `TaskConfirmResponse`. */
export interface DocketConfirmResult {
  taskId: string;
  confirmationState: string;
  /** True when the item was already confirmed: nothing was written and nothing was created twice. */
  repeated: boolean;
  /** Set (with a code) when the Task was confirmed but blank assignee slots were not filled because of a fault. */
  assigneesNotFilled?: string | null;
  /** A code when the Task was confirmed although what it was planned from has changed, or could not be checked (`messageForConfirmNote`). */
  note?: string | null;
}

/** One Task of a bulk close. */
export interface DocketBulkItem {
  taskId: string;
  outcome: string;
  rightId: string;
  completedDate?: string;
}

/** `TaskBulkCloseItemResult.result`. */
export type DocketBulkItemOutcome = 'succeeded' | 'forbidden' | 'notFound' | 'failed';

/** One item's answer in a bulk close. */
export interface DocketBulkItemResult {
  taskId: string | null;
  result: DocketBulkItemOutcome;
  status: number;
  errorCode?: string | null;
  /** Why, beside the code of a `failed` item, as the single close's `reasonCode`. */
  reasonCode?: string | null;
  close?: DocketCloseResult | null;
}

/** `TaskBulkCloseResponse`. */
export interface DocketBulkResult {
  items: DocketBulkItemResult[];
  succeeded: number;
  failed: number;
}

/** What a close would bring is asked for with the outcome and the date of that close. */
export interface DocketClosePreviewRequest {
  taskId: string;
  outcome: string;
  /** The right the Task is about; the server confirms it is the Task's own and its source Action's. */
  rightId: string;
  /** `yyyy-MM-dd`; today in the caller's time zone when absent. A renewal Task closed as Completed needs it (`completed_date_required`). */
  completedDate?: string;
}

export interface DocketCloseRequest extends DocketClosePreviewRequest {
  /** The Tasks of the preview that are not created. Without any, the request does not mention them. Refused for a Task that is closed. */
  leaveOut?: readonly DocketLeaveOut[];
}

export interface DocketConfirmRequest {
  itemId: string;
  rightId: string;
  /** The item's row version (`versionnumber`, its digits) from the read the person is looking at. A renewal item needs it. */
  version?: string;
}

/** A failed call: the status (null when no answer arrived), the stable code when the server gave one, and the plain sentence to show. */
export interface DocketFailure {
  ok: false;
  status: number | null;
  errorCode: string | null;
  message: string;
  /** 409 `rules.renewal.item_updated`: the item's row version now. */
  currentVersion?: string;
  /** 409 `rules.renewal.item_updated`: the dates the item has now (`yyyy-MM-dd`), those there are. */
  dueDate?: string;
  finalDueDate?: string;
  baseDate?: string;
  /** 409 `rules.renewal.period_task_exists` / `period_task_unproven`: the Task the period has, when the server named it. */
  periodTaskId?: string;
  periodTaskName?: string;
}

export type DocketCall<T> = { ok: true; value: T } | DocketFailure;

/** The injected closing client the closing components take. */
export interface DocketClosingService {
  close(request: DocketCloseRequest): Promise<DocketCall<DocketCloseResult>>;
  previewClose(request: DocketClosePreviewRequest): Promise<DocketCall<DocketTaskPreview>>;
  closeBulk(items: readonly DocketBulkItem[]): Promise<DocketCall<DocketBulkResult>>;
  confirm(request: DocketConfirmRequest): Promise<DocketCall<DocketConfirmResult>>;
}

// -------------------------------------------------------------------------------------------------------------------------------
// User wording
// -------------------------------------------------------------------------------------------------------------------------------

/** The wire name of the outcome a Task type can be closed with, to the words a person reads. `Missed` is never shown (owner 2026-12-12). */
const OUTCOME_LABELS: Readonly<Record<string, string>> = {
  completed: 'Completed',
  extended: 'Extended',
  waived: 'Waived',
  abandoned: 'Abandoned',
  missed: 'Date passed',
  notapplicable: 'Not applicable',
};

/** Words for an outcome code. An outcome this build does not know is shown as the server named it (never a number, never invented). */
export function outcomeLabel(outcome: string): string {
  return OUTCOME_LABELS[outcome.replace(/[\s_-]/g, '').toLowerCase()] ?? outcome;
}

export const SIGN_IN_MESSAGE = 'Your sign-in has expired. Sign in again and retry.';
export const NO_ANSWER_MESSAGE = 'The server could not be reached. Check your connection and try again.';
export const TRY_AGAIN_MESSAGE = 'This could not be done right now. Try again.';
/** The item is not at the version the person looked at; the answer carries its version and dates now. */
export const RENEWAL_ITEM_UPDATED = 'rules.renewal.item_updated';
/** The renewal period already has this Task. */
export const RENEWAL_PERIOD_TASK_EXISTS = 'rules.renewal.period_task_exists';
const RENEWAL_PERIOD_TASK_UNPROVEN = 'rules.renewal.period_task_unproven';
const LEAVE_OUT_NOT_ACCEPTED = 'rules.closure.leave_out_not_accepted';
const RIGHT_NOT_WRITABLE = 'rules.closure.right_not_writable';
const LEAVE_OUT_NOT_AS_PLANNED = 'rules.closure.leave_out_not_as_planned';
const LEAVE_OUT_TOO_LATE = 'rules.closure.leave_out_too_late';
const LEAVE_OUT_ALREADY_CLOSED = 'rules.closure.leave_out_already_closed';
const LEAVE_OUT_UNAVAILABLE = 'rules.closure.leave_out_unavailable';
const NOT_AVAILABLE_MESSAGE =
  "This item isn't available to you. It may have been removed, or you may not have access to it.";

/** The Task is closed, whatever its outcome was. */
export const TASK_CLOSED_MESSAGE = 'This Task was already closed, so this selection changed nothing.';
/** The Tasks that would come can't be shown, checked or kept now. */
export const CLOSE_TASKS_UNAVAILABLE_MESSAGE = "The Tasks can't be shown now. Nothing was closed. Try again.";
const INCOMPLETE_REQUEST_MESSAGE = 'This request is incomplete. Reload the page and try again.';
const NO_LEAVE_OUT_MESSAGE = "You can't leave out Tasks when closing this Task. Nothing was closed.";

/** Plain sentence per documented `errorCode` (the closure routes, task 409). Keys are the server's stable codes. */
const CODE_MESSAGES: Readonly<Record<string, string>> = {
  // Request shape
  'rules.closure.invalid_request': INCOMPLETE_REQUEST_MESSAGE,
  'rules.closure.invalid_outcome': 'That outcome is not one a Task can be closed with.',
  'rules.close.outcome_not_in_catalog': "This kind of Task can't be closed with that outcome. Pick another outcome.",
  'rules.close.task_type_not_in_catalog':
    "This kind of Task isn't in the rules now in use, so it can't be closed here.",
  'rules.closure.future_completion': "A completion date can't be in the future.",
  'rules.closure.completion_before_task': "A completion date can't be before the Task was created.",
  'rules.closure.completed_date_mismatch':
    'This Task is already closed, with another completion date. This attempt changed nothing.',
  'rules.closure.completed_date_required':
    'A renewal Task closed as Completed needs the date the renewal was paid. Enter the completion date and close it again.',
  'rules.closure.bulk_over_cap': 'Too many Tasks were selected for one bulk close. Select fewer and try again.',
  // Tasks left out at a close (task 408b-2)
  'rules.closure.leave_out_not_available': NO_LEAVE_OUT_MESSAGE,
  [LEAVE_OUT_NOT_ACCEPTED]: NO_LEAVE_OUT_MESSAGE,
  [RIGHT_NOT_WRITABLE]: NO_LEAVE_OUT_MESSAGE,
  'rules.closure.leave_out_owner_not_decided': NO_LEAVE_OUT_MESSAGE,
  [LEAVE_OUT_TOO_LATE]: 'The next Tasks were already created. Nothing was changed.',
  [LEAVE_OUT_NOT_AS_PLANNED]: DOOR_WORDS.closing.changed,
  [LEAVE_OUT_UNAVAILABLE]: CLOSE_TASKS_UNAVAILABLE_MESSAGE,
  'rules.closure.leave_out_reason_needed': REASON_MISSING,
  [LEAVE_OUT_ALREADY_CLOSED]: TASK_CLOSED_MESSAGE,
  'rules.closure.leave_out_invalid': INCOMPLETE_REQUEST_MESSAGE,
  'rules.closure.leave_out_duplicate': INCOMPLETE_REQUEST_MESSAGE,
  'rules.closure.leave_out_too_large': 'This is too long to store. Shorten the values.',
  // What a quick close may not do
  'rules.closure.decision_member': 'This Task needs a decision. Open it in the decision flow instead.',
  'rules.closure.needs_confirm': 'This Task can be closed here only as Completed. Other outcomes need a confirmation.',
  'rules.closure.not_engine_task': "This item wasn't created by the rules engine, so it can't be closed here.",
  // Of a close and of a confirmation alike (task 405ae)
  'rules.closure.no_source_action':
    "This item doesn't name the Action it came from, so it can't be closed or confirmed here. If its date still matters, record the Action again.",
  'rules.closure.source_action_deleted':
    "This task no longer names the Action it came from (deleted or removed). It can't be closed any more; someone who may delete records can delete it.",
  'rules.closure.no_task_type': "This Task has no type, so it can't be closed here.",
  'rules.closure.member_unknown': "How this Task closes isn't known, so it can't be closed here.",
  'rules.closure.block_mismatch': "How this Task closes isn't known, so it can't be closed here.",
  'rules.closure.stamp_mismatch':
    "This item couldn't be verified against the record it came from, so it can't be changed here. Ask an administrator to check it.",
  'rules.closure.block_plan_untrusted': "This Task's group couldn't be checked, so it can't be closed here.",
  'rules.closure.write_refused': "This item can't be changed right now.",
  // Access
  'rules.closure.sibling_not_writable':
    "Closing this Task also closes other Tasks in its group, and you can't change all of them.",
  'rules.closure.source_action_not_writable':
    'You need permission to change the Action this item came from. Ask someone who can change that Action.',
  'rules.closure.not_found': NOT_AVAILABLE_MESSAGE,
  // State
  'rules.closure.already_closed': 'This Task is already closed with another outcome.',
  'rules.closure.row_changed': 'This item changed while you were working on it. Reload it and try again.',
  'rules.closure.not_pending': 'This item is no longer waiting to be confirmed.',
  'rules.closure.not_confirmable': 'This item is waiting for a person to review it, so it is not confirmed here.',
  'rules.closure.plan_not_stored': "This item can't be confirmed because the plan that held it was not kept.",
  'rules.closure.plan_untrusted': "This item can't be confirmed because the plan that held it could not be checked.",
  'rules.closure.intent_not_in_plan':
    "This item can't be confirmed because it is no longer part of the plan that held it.",
  'rules.closure.synthetic_facts': "This item came from sample data and can't be confirmed.",
  'rules.closure.fact_source_unknown': "This item's source could not be verified, so it can't be confirmed.",
  // Renewal Tasks (task 405b): closing one as Completed records the renewal as paid
  'rules.closure.renewal_decision_required':
    "A renewal Task can't be closed as Abandoned here. Record the decision not to renew instead.",
  'rules.closure.renewal_state_unavailable':
    "The renewal couldn't be checked right now, so nothing was closed. Try again.",
  'rules.closure.renewal_missing':
    "There is no renewal record for this Task's period, so nothing was closed. The renewal record needs correcting before this can be recorded as paid. Ask an administrator to check the renewal.",
  'rules.closure.renewal_untrusted':
    "The renewal record for this Task's period couldn't be verified, so nothing was closed. It needs correcting before this can be recorded as paid. Ask an administrator to check the renewal.",
  'rules.closure.renewal_already_paid':
    'The fee for this period is already recorded as paid, so this Task can only be closed as Completed.',
  'rules.closure.renewal_ended':
    "The renewal of this Task's period has ended without a payment, so nothing was closed. Close the Task with another outcome, or ask an administrator to check the renewal.",
  'rules.closure.renewal_not_recorded':
    "The Task was closed, but the renewal isn't recorded as paid yet. Close it again with the same outcome to retry.",
  // A renewal period that somebody stated was closed by mistake (task 405ad). Answered after the close too: `STATUSES_OF_CODE`.
  'rules.closure.closed_by_mistake':
    'This Task ends when the true outcome is recorded on the renewal. Record it there. Nothing was closed.',
  'rules.closure.renewal_mistake_stated':
    'Somebody stated that this renewal period was closed by mistake. Record the true outcome on the renewal first. Nothing was closed.',
  'rules.closure.finish_changed':
    "The Task may be closed, but its next steps aren't confirmed. Close it again with the same outcome to retry.",
  'rules.closure.renewal_refused':
    "The Task was closed, but the renewal wasn't recorded as paid. Ask an administrator to check the renewal.",
  'rules.closure.record_mismatch':
    "The Task is already closed, but the renewal isn't recorded as paid, because this doesn't match how the close was started. Ask the person who started it to close it again with the same outcome and date.",
  'rules.closure.record_missing':
    "The Task was completed somewhere else, so the renewal isn't recorded as paid. Ask an administrator to check the renewal.",
  'rules.closure.record_untrusted':
    "The record of this Task's close couldn't be verified, so this can't be finished here. Ask an administrator to check the renewal.",
  'rules.closure.closed_task_reopened':
    'This Task was closed before and then opened again. Ask an administrator to check it before it is closed again.',
  'rules.closure.closed_without_renewal_record':
    "This Task was closed without a renewal record, so its payment isn't recorded. Reopen it and close it again, or ask an administrator to check the renewal.",
  // Server side
  'rules.closure.close_unconfirmed':
    "We couldn't confirm that the task was closed. Try again; it won't be closed twice.",
  'rules.closure.completion_not_enqueued':
    "The Task was closed, but its next steps didn't start. Close it again with the same outcome to retry them.",
  'rules.closure.completion_refused':
    "The Task was closed, but its next steps can't be started from it. Closing it again won't help; check the Action it came from.",
  'rules.closure.right_unavailable':
    "The server can't tell which right this item is about, so nothing was changed. Trying again won't help; ask an administrator to check it.",
  'rules.closure.right_link_mismatch':
    "This item and the Action it came from don't agree on what they are about, so nothing was changed. Ask an administrator to check them.",
  'rules.closure.source_action_unproven':
    "The Action this item was raised by no longer names the Action it came from and couldn't be verified, so nothing was changed. Ask an administrator to check that Action.",
  'rules.closure.release_unavailable': 'No set of rules is in use right now, so this cannot be done. Try again later.',
  'rules.closure.not_configured': 'Closing Tasks is not switched on in this environment.',
  'rules.closure.unavailable': 'The server could not finish this right now. Try again.',
  // A held item of a renewal period (task 405n)
  'rules.renewal.version_required':
    "This item can't be confirmed from this view because it doesn't say which version you were looking at. Reload it and try again.",
  [RENEWAL_ITEM_UPDATED]:
    'This item was updated while you were looking at it. Check the new dates, then confirm again.',
  'rules.renewal.item_out_of_date':
    'This item is out of date: what it was planned from has changed, so nothing was written. The next calculation of the right replaces this item, or shows that its renewal period is no longer planned.',
  [RENEWAL_PERIOD_TASK_EXISTS]: 'This renewal period already has this Task, so nothing was written.',
  [RENEWAL_PERIOD_TASK_UNPROVEN]:
    'This renewal period has another item or Task whose rules marking could not be verified, so nothing was written. Ask an administrator to check it.',
  // Of a held date (task 405ad)
  'rules.renewal.outcome_cannot_tell':
    "It cannot be checked which outcome of the earlier renewal period holds, so nothing was written. Ask an administrator to check the renewal's records. Until then you can enter the date by hand.",
  'rules.renewal.source_action_deleted':
    'The Action this date follows from is not calculated any more, because the Action it came from was deleted. Nothing was written. You can enter the date by hand.',
  'rules.renewal.unavailable':
    'Whether this item is still up to date could not be checked now, so nothing was written. Try again.',
  // The refusal's sentence (task 405d). A run's review item with this code has the server's own words for a settled period.
  'rules.renewal.held_item_not_needed':
    'The right was reinstated after this renewal period, so this item is no longer needed. A fee that is still to be paid has its own Task. You can close this item.',
  // Of a review item, never of a refusal
  'rules.renewal.held_item_not_planned':
    'The renewal period this item was made for is not planned now. The item can be deleted: if the period is planned again, its Task is made again.',
};

/**
 * Codes the server words per case (the Action was moved, or has no right any more): the problem's `detail` is shown when it
 * sent one, and the sentence in `CODE_MESSAGES` when it did not. A bulk row carries no `detail`.
 */
const SERVER_WORDED_CODES: readonly string[] = ['rules.closure.right_link_mismatch'];

/** The sentence beside a confirmation that went through, by its `note` code. */
const CONFIRM_NOTE_MESSAGES: Readonly<Record<string, string>> = {
  'rules.renewal.item_out_of_date':
    'This item was confirmed, but what it was planned from has changed. Check its dates.',
  'rules.renewal.unavailable':
    'This item was confirmed, but whether what it was planned from has changed could not be checked. Check its dates.',
};

/** The sentence for a confirmation's `note`, or null when there is none to show. The code itself is never shown. */
export function messageForConfirmNote(note: unknown): string | null {
  return typeof note === 'string' && Object.prototype.hasOwnProperty.call(CONFIRM_NOTE_MESSAGES, note)
    ? CONFIRM_NOTE_MESSAGES[note]
    : null;
}

/** Reason codes the route filters answer with on a 403 (the caller's access, never the engine's). */
const REASON_MESSAGES: Readonly<Record<string, string>> = {
  'sdap.access.deny.insufficient_rights': "You can see this item but you don't have permission to change it.",
  'sdap.access.deny.internal_callers_only': 'Only people inside your organisation can do this.',
  'sdap.access.error.system_failure': "Your permission to do this couldn't be checked, so it was not done. Try again.",
};

/** A reason that needs another sentence than its code has: by code, then by reason. */
const REASONS_OF_CODE: Readonly<Record<string, Readonly<Record<string, string>>>> = {
  'rules.closure.completion_refused': {
    'rules.completion.deleted_by_person':
      "The Task is closed. The Action that recorded its outcome was deleted by a person, so no next steps start from it. Closing it again won't help; create the Tasks that are still needed by hand.",
  },
};

/** A code that says something else with one status: 422 `renewal_mistake_stated` was found after the Task was closed. */
const STATUSES_OF_CODE: Readonly<Record<string, Readonly<Record<number, string>>>> = {
  'rules.closure.renewal_mistake_stated': {
    422: 'The Task was closed. Somebody stated that this renewal period was closed by mistake, so its next step was not planned. Record the true outcome on the renewal.',
  },
};

/** The sentence of a code that depends on the status, or null when the code has none for it. */
function sentenceOfStatus(status: number | null, code: string | null): string | null {
  if (status === null || code === null || !Object.prototype.hasOwnProperty.call(STATUSES_OF_CODE, code)) return null;
  return STATUSES_OF_CODE[code][status] ?? null;
}

/** The sentence for a failed answer: the reason or status of that code when it has its own, then the code, the reason and the status. Never the server's own text. */
export function messageForFailure(status: number | null, errorCode: string | null, reasonCode: string | null): string {
  const ofCode =
    errorCode !== null && Object.prototype.hasOwnProperty.call(REASONS_OF_CODE, errorCode)
      ? REASONS_OF_CODE[errorCode]
      : {};
  if (reasonCode !== null && Object.prototype.hasOwnProperty.call(ofCode, reasonCode)) return ofCode[reasonCode];
  const ofStatus = sentenceOfStatus(status, errorCode);
  if (ofStatus !== null) return ofStatus;
  if (errorCode !== null && Object.prototype.hasOwnProperty.call(CODE_MESSAGES, errorCode))
    return CODE_MESSAGES[errorCode];
  if (reasonCode !== null && Object.prototype.hasOwnProperty.call(REASON_MESSAGES, reasonCode))
    return REASON_MESSAGES[reasonCode];
  switch (status) {
    case null:
      return NO_ANSWER_MESSAGE;
    case 400:
      return 'This request was not accepted. Check it and try again.';
    case 401:
      return SIGN_IN_MESSAGE;
    case 403:
      return "You don't have permission to do this.";
    case 404:
      return NOT_AVAILABLE_MESSAGE;
    case 409:
      return 'This item changed while you were working on it. Reload it and try again.';
    case 422:
      return "This item can't be changed here.";
    case 503:
      return 'The server could not finish this right now. Try again.';
    default:
      return TRY_AGAIN_MESSAGE;
  }
}

// -------------------------------------------------------------------------------------------------------------------------------
// The client
// -------------------------------------------------------------------------------------------------------------------------------

const asString = (value: unknown): string | null => (typeof value === 'string' && value.length > 0 ? value : null);

type MemberReader = (value: unknown) => string | undefined;

const asText: MemberReader = value => asString(value) ?? undefined;

const asVersion: MemberReader = value => (typeof value === 'string' && /^\d+$/.test(value) ? value : undefined);

/** A `yyyy-MM-dd` that names a real day. */
const asDay: MemberReader = value => {
  if (typeof value !== 'string') return undefined;
  const day = parseDueDate(value);
  return day !== null && formatDateOnly(day) === value ? value : undefined;
};

const PERIOD_TASK_MEMBERS = { periodTaskId: asText, periodTaskName: asText };

/** What a 409 carries beside its code, by code. */
const CONFLICT_MEMBERS: Readonly<Record<string, Readonly<Record<string, MemberReader>>>> = {
  [RENEWAL_ITEM_UPDATED]: { currentVersion: asVersion, dueDate: asDay, finalDueDate: asDay, baseDate: asDay },
  [RENEWAL_PERIOD_TASK_EXISTS]: PERIOD_TASK_MEMBERS,
  [RENEWAL_PERIOD_TASK_UNPROVEN]: PERIOD_TASK_MEMBERS,
};

/** The members of that answer that have their expected shape; any other is left out. */
function conflictMembers(
  status: number | null,
  errorCode: string | null,
  body: Record<string, unknown> | null
): Record<string, string> {
  const members: Record<string, string> = {};
  if (status !== 409 || body === null || errorCode === null) return members;
  if (!Object.prototype.hasOwnProperty.call(CONFLICT_MEMBERS, errorCode)) return members;
  for (const [name, read] of Object.entries(CONFLICT_MEMBERS[errorCode])) {
    const value = read(body[name]);
    if (value !== undefined) members[name] = value;
  }
  return members;
}

function failure(
  label: string,
  id: string | null,
  status: number | null,
  body: Record<string, unknown> | null
): DocketFailure {
  const errorCode = asString(body?.errorCode);
  const reasonCode = asString(body?.reasonCode);
  const serverSentence =
    errorCode !== null && SERVER_WORDED_CODES.indexOf(errorCode) >= 0 ? asString(body?.detail)?.trim() : undefined;
  // ADR-015: ids, the status and the codes only.
  console.warn(`[${label}] refused`, { id, status, errorCode, reasonCode });
  return {
    ok: false,
    status,
    errorCode: errorCode ?? reasonCode,
    message: serverSentence || messageForFailure(status, errorCode, reasonCode),
    ...conflictMembers(status, errorCode, body),
  };
}

async function post<T>(
  fetchFn: ResponseFetchFn,
  label: string,
  id: string | null,
  address: string,
  body: unknown,
  accept: (json: unknown) => T | null
): Promise<DocketCall<T>> {
  let response: Response;
  try {
    response = await fetchFn(address, {
      method: 'POST',
      headers: { Accept: 'application/json', 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
    });
  } catch (err) {
    if (isApiError(err)) return failure(label, id, err.status, problemOf(err));
    // An exhausted sign-in is told apart from a network failure: the person's next step differs.
    if (isAuthFailure(err)) return failure(label, id, 401, null);
    return failure(label, id, null, null);
  }

  let json: unknown = null;
  try {
    json = await response.json();
  } catch {
    json = null;
  }

  if (!response.ok) {
    return failure(
      label,
      id,
      response.status,
      typeof json === 'object' && json !== null ? (json as Record<string, unknown>) : null
    );
  }

  // A 200 that is not the contract's shape is never shown as a success.
  const value = accept(json);
  if (value === null) return failure(label, id, response.status, null);
  return { ok: true, value };
}

const isRecord = (json: unknown): json is Record<string, unknown> => typeof json === 'object' && json !== null;

function acceptClose(json: unknown): DocketCloseResult | null {
  if (
    !isRecord(json) ||
    typeof json.taskId !== 'string' ||
    typeof json.outcome !== 'string' ||
    typeof json.status !== 'string'
  )
    return null;
  return json as unknown as DocketCloseResult;
}

const acceptPreview = (json: unknown): DocketTaskPreview | null => (isDocketTaskPreview(json) ? json : null);

function acceptConfirm(json: unknown): DocketConfirmResult | null {
  if (!isRecord(json) || typeof json.taskId !== 'string') return null;
  return json as unknown as DocketConfirmResult;
}

function acceptBulk(json: unknown): DocketBulkResult | null {
  if (!isRecord(json) || !Array.isArray(json.items)) return null;
  return json as unknown as DocketBulkResult;
}

const pad = (n: number): string => (n < 10 ? `0${n}` : String(n));

/** The browser's today as `yyyy-MM-dd`: the upper bound of a completion date field (the server also refuses a later date). */
export function browserToday(): string {
  const now = new Date();
  return `${now.getFullYear()}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}`;
}

/** Builds the closing client over an injected fetch (`@spaarke/auth`'s `authenticatedFetch`, or any fetch that returns failures). */
export function createDocketClosingService(options: {
  fetch: ResponseFetchFn;
  /** The BFF base URL, with or without a trailing slash. */
  baseUrl: string;
}): DocketClosingService {
  const { fetch: fetchFn, baseUrl } = options;
  const base = `${baseUrl.replace(/\/+$/, '')}/api/rules/tasks`;
  return {
    close: ({ taskId, outcome, rightId, completedDate, leaveOut }) =>
      post(
        fetchFn,
        'docketClosing.close',
        taskId,
        `${base}/${encodeURIComponent(taskId)}/close`,
        {
          outcome,
          rightId,
          ...(completedDate ? { completedDate } : {}),
          ...(leaveOut && leaveOut.length > 0 ? { leaveOut } : {}),
        },
        acceptClose
      ),
    previewClose: ({ taskId, outcome, rightId, completedDate }) =>
      post(
        fetchFn,
        'docketClosing.previewClose',
        taskId,
        `${base}/${encodeURIComponent(taskId)}/close/preview`,
        { outcome, rightId, ...(completedDate ? { completedDate } : {}) },
        acceptPreview
      ),
    closeBulk: items => post(fetchFn, 'docketClosing.closeBulk', null, `${base}/close-bulk`, { items }, acceptBulk),
    confirm: ({ itemId, rightId, version }) =>
      post(
        fetchFn,
        'docketClosing.confirm',
        itemId,
        `${base}/${encodeURIComponent(itemId)}/confirm`,
        version ? { rightId, version } : { rightId },
        acceptConfirm
      ),
  };
}

/**
 * Codes that say the Task is closed although a step after the close is not done; `true` when closing it again retries that step.
 */
const CLOSED_NOT_FINISHED: Readonly<Record<string, boolean>> = {
  'rules.closure.renewal_not_recorded': true,
  'rules.closure.completion_not_enqueued': true,
  'rules.closure.renewal_refused': false,
  'rules.closure.completion_refused': false,
  'rules.closure.record_mismatch': false,
  'rules.closure.record_missing': false,
  'rules.closure.record_untrusted': false,
  'rules.closure.closed_without_renewal_record': false,
};

/**
 * Codes that say the Task was closed before, with another completion date or outcome, or whatever was to be left out now: nothing changed,
 * and nothing to retry.
 */
const ALREADY_CLOSED: readonly string[] = [
  'rules.closure.completed_date_mismatch',
  'rules.closure.already_closed',
  LEAVE_OUT_ALREADY_CLOSED,
];

/** Codes that say the Task may be closed, without saying that it is: closing it again finds out and finishes it. */
const NOT_CONFIRMED: readonly string[] = ['rules.closure.close_unconfirmed', 'rules.closure.finish_changed'];

/** Codes answered by naming a completion date, or another one. */
const DATE_CODES: readonly string[] = [
  'rules.closure.completed_date_required',
  'rules.closure.future_completion',
  'rules.closure.completion_before_task',
];

/** True when the refusal asks the person for a completion date. */
export function needsCompletionDate(errorCode: string | null | undefined): boolean {
  return errorCode != null && DATE_CODES.indexOf(errorCode) >= 0;
}

/** Of the server's own trouble, what another try does not change. */
const NO_USE_TO_RETRY: readonly string[] = ['rules.closure.right_unavailable', 'rules.closure.not_configured'];

const RELEASE_UNAVAILABLE = 'rules.closure.release_unavailable';
/** Signed out, too slow, too many requests: nothing about the Task. */
const PASSING_STATUSES: readonly number[] = [401, 408, 429];

/**
 * What a refused preview of a close is shown as: Tasks can't be left out here; the Tasks can't be read now; its own sentence, and it may go well
 * the next time (`later`) or with another date (`date`); or its own sentence for good.
 */
export function closePreviewFailure(
  failure: DocketFailure
): 'cannotLeaveOut' | 'unavailable' | 'later' | 'date' | 'other' {
  const { status, errorCode } = failure;
  if (errorCode === LEAVE_OUT_NOT_ACCEPTED || errorCode === RIGHT_NOT_WRITABLE) return 'cannotLeaveOut';
  if (needsCompletionDate(errorCode)) return 'date';
  if (errorCode === RELEASE_UNAVAILABLE || (status !== null && PASSING_STATUSES.indexOf(status) >= 0)) return 'later';
  if (errorCode !== null && NO_USE_TO_RETRY.indexOf(errorCode) >= 0) return 'other';
  // No answer, an answer that is not a preview, or the server's own trouble.
  return errorCode === LEAVE_OUT_UNAVAILABLE || status === null || status < 400 || status >= 500
    ? 'unavailable'
    : 'other';
}

/** True when nobody can say whether the Task was closed: the answer says so, or there was none. */
export function mayBeClosed({ status, errorCode }: DocketFailure): boolean {
  return (
    closeState(status, errorCode).state === 'unconfirmed' ||
    (errorCode === null && (status === null || status < 400 || status >= 500))
  );
}

const CLOSED_ANOTHER_WAY = 'rules.closure.already_closed';

/** True for the answer that the Task is closed, or, of a close, that another Task of its group was closed at the same time. */
export const saysAlreadyClosed = (failure: DocketFailure): boolean => failure.errorCode === CLOSED_ANOTHER_WAY;

/**
 * True when a close was refused because the Tasks that would come may be others now: they are then read again. After "already closed" that
 * read also says whether this Task is the closed one: it is refused then, and what was chosen stays when it is not.
 */
export const readsTasksAgain = (failure: DocketFailure): boolean =>
  failure.errorCode === LEAVE_OUT_NOT_AS_PLANNED ||
  failure.errorCode === LEAVE_OUT_TOO_LATE ||
  saysAlreadyClosed(failure);

/**
 * True when a failed close says that the Task IS closed, though a step after it may not be done. Closing it again finishes that step only
 * when the request leaves nothing out: a list for a closed Task is refused, and its next steps are not run.
 */
export function saysTaskIsClosed(failure: DocketFailure): boolean {
  if (saysAlreadyClosed(failure)) return false;
  const { state } = closeState(failure.status, failure.errorCode);
  return state === 'unfinished' || state === 'alreadyClosed';
}

/**
 * What one item of a bulk close came to. `unfinished`: the Task is closed, and a step after it (recording the renewal as paid, the next
 * Action) is not done; `alreadyClosed`: the Task was closed before with another completion date or outcome, and this attempt changed nothing;
 * `unconfirmed`: the Task may be closed, and that or its next steps could not be confirmed. `retry` says closing the same Task again with the
 * same outcome and date can finish it.
 */
export function bulkItemState(item: DocketBulkItemResult): {
  state: 'closed' | 'unfinished' | 'alreadyClosed' | 'unconfirmed' | 'notClosed';
  retry: boolean;
} {
  return item.result === 'succeeded'
    ? { state: 'closed', retry: false }
    : closeState(item.status, item.errorCode ?? null);
}

function closeState(
  status: number | null,
  errorCode: string | null
): { state: 'unfinished' | 'alreadyClosed' | 'unconfirmed' | 'notClosed'; retry: boolean } {
  const code = errorCode ?? '';
  if (ALREADY_CLOSED.indexOf(code) >= 0) return { state: 'alreadyClosed', retry: false };
  if (NOT_CONFIRMED.indexOf(code) >= 0) return { state: 'unconfirmed', retry: true };
  // The one code with a sentence for a status: the Task is closed then, and its next step is not planned.
  if (sentenceOfStatus(status, code) !== null) return { state: 'unfinished', retry: false };
  return Object.prototype.hasOwnProperty.call(CLOSED_NOT_FINISHED, code)
    ? { state: 'unfinished', retry: CLOSED_NOT_FINISHED[code] }
    : { state: 'notClosed', retry: false };
}

/** The sentence for one failed item of a bulk close, from its stable code, reason and status. */
export function messageForBulkItem(item: DocketBulkItemResult): string {
  const code = item.errorCode ?? null;
  // The route filters answer an item's `forbidden` with a reason code in `errorCode`; a service refusal uses an errorCode, with its reason beside it.
  return messageForFailure(item.status, code, item.reasonCode ?? code);
}

/**
 * Why related Tasks were not closed, by `siblingsNotClosedCode`. The code is the first reason that applies, so with several Tasks the sentence says only
 * what is true of at least one of them.
 */
const NOT_CLOSED_NOTES: Readonly<Record<string, { one: string; some: string }>> = {
  'rules.exec.seal_refused': {
    one: '1 related Task was left open because it could not be verified. Ask an administrator to check it.',
    some: 'At least one of them could not be verified. Ask an administrator to check them.',
  },
  'rules.closure.sibling_not_found': {
    one: '1 related Task was not closed because it is no longer in the group. It may have been deleted.',
    some: 'At least one of them is no longer in the group. It may have been deleted.',
  },
  'rules.closure.sibling_not_in_plan': {
    one: '1 related Task was left open because it was not planned in the same group.',
    some: 'At least one of them was not planned in the same group.',
  },
  'rules.closure.sibling_right_mismatch': {
    one: '1 related Task was left open because it could not be confirmed that it is about the same right.',
    some: 'For at least one of them it could not be confirmed that it is about the same right.',
  },
};

function notClosedNote(count: number, code: string): string {
  if (Object.prototype.hasOwnProperty.call(NOT_CLOSED_NOTES, code)) {
    const { one, some } = NOT_CLOSED_NOTES[code];
    return count === 1 ? one : `${count} related Tasks were not closed. ${some}`;
  }
  return count === 1
    ? '1 related Task was left open because it could not be checked.'
    : `${count} related Tasks were left open because they could not be checked.`;
}

/** Notes on a successful close a person should read (siblings, a retry), or an empty list. */
export function closeNotes(close: DocketCloseResult): string[] {
  const notes: string[] = [];
  if (close.repeated) notes.push('It was already closed with this outcome.');
  if (close.renewalAlreadyPaid)
    notes.push('The renewal was already recorded as paid, so its payment date was not changed.');
  if (close.renewalRecordNeedsCorrection)
    notes.push(
      'The renewal record for this period needs correcting, and the period is still open. Ask an administrator to check the renewal.'
    );
  if (close.siblingsClosed > 0) {
    notes.push(
      close.siblingsClosed === 1
        ? '1 related Task was closed with it.'
        : `${close.siblingsClosed} related Tasks were closed with it.`
    );
  }
  if (close.siblingsAwaitingConfirmation > 0) {
    notes.push(
      close.siblingsAwaitingConfirmation === 1
        ? '1 related Task was left open until it is confirmed.'
        : `${close.siblingsAwaitingConfirmation} related Tasks were left open until they are confirmed.`
    );
  }
  const notClosed = close.siblingsNotClosed ?? 0;
  if (notClosed > 0) notes.push(notClosedNote(notClosed, close.siblingsNotClosedCode ?? ''));
  return notes;
}
