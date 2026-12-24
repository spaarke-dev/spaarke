/**
 * docketClosingService - the three closure routes of the docketing rules engine, as one injected client
 * (spaarke-rules-engine-r1 task 602, FR-19; the routes are task 409's `Api/Rules/RulesClosuresEndpoints.cs`).
 *
 *   POST /api/rules/tasks/{taskId}/close     { outcome, rightId, completedDate? }   200 TaskCloseResponse
 *   POST /api/rules/tasks/close-bulk         { items: [{ taskId, outcome, rightId, completedDate? }] }   200 TaskBulkCloseResponse
 *   POST /api/rules/tasks/{taskId}/confirm   { rightId }                             200 TaskConfirmResponse
 *
 * The client never decides access or whether a close is allowed: the BFF does (the caller's Write on each Task, the Task type's
 * outcomes, decision and mandatory members). This module sends the request and turns the answer into one of two shapes. It never throws:
 *   - `{ ok: true, value }` when the server answered 200;
 *   - `{ ok: false, status, errorCode, message }` for everything else, where `message` is one of the fixed plain sentences below,
 *     chosen from the status and the problem's `errorCode` / `reasonCode`, never the server's own `detail` (ADR-015: it may name a record).
 *
 * A failure reaches here two ways and both are handled (`utils/thrownFetchError.ts`): the injected `@spaarke/auth` fetch THROWS an
 * `ApiError` (or an `AuthError` once its 401 retries are spent), and a fetch that returns failures RETURNS a non-2xx `Response`.
 *
 * ADR-012 / ADR-028: the fetch is injected; this package holds no token and no host. ADR-015: the log carries ids, the status and the
 * code only. User wording: the outcome `Missed` is never shown; the person reads "Date passed" (`outcomeLabel`).
 */

import type { ResponseFetchFn } from '../../utils/fetchTypes';
import { isApiError, isAuthFailure, problemOf } from '../../utils/thrownFetchError';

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
  close?: DocketCloseResult | null;
}

/** `TaskBulkCloseResponse`. */
export interface DocketBulkResult {
  items: DocketBulkItemResult[];
  succeeded: number;
  failed: number;
}

export interface DocketCloseRequest {
  taskId: string;
  outcome: string;
  /** The right the Task is about; the server confirms it is the Task's own and its source Action's. */
  rightId: string;
  /** `yyyy-MM-dd`; today in the caller's time zone when absent. A renewal Task closed as Completed needs it (`completed_date_required`). */
  completedDate?: string;
}

export interface DocketConfirmRequest {
  itemId: string;
  rightId: string;
}

/** A failed call: the status (null when no answer arrived), the stable code when the server gave one, and the plain sentence to show. */
export interface DocketFailure {
  ok: false;
  status: number | null;
  errorCode: string | null;
  message: string;
}

export type DocketCall<T> = { ok: true; value: T } | DocketFailure;

/** The injected closing client the three components take. */
export interface DocketClosingService {
  close(request: DocketCloseRequest): Promise<DocketCall<DocketCloseResult>>;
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
const NOT_AVAILABLE_MESSAGE =
  "This item isn't available to you. It may have been removed, or you may not have access to it.";

/** Plain sentence per documented `errorCode` (the closure routes, task 409). Keys are the server's stable codes. */
const CODE_MESSAGES: Readonly<Record<string, string>> = {
  // Request shape
  'rules.closure.invalid_request': 'This request is incomplete. Reload the page and try again.',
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
  // What a quick close may not do
  'rules.closure.decision_member': 'This Task needs a decision. Open it in the decision flow instead.',
  'rules.closure.needs_confirm': 'This Task can be closed here only as Completed. Other outcomes need a confirmation.',
  'rules.closure.not_engine_task': "This item wasn't created by the rules engine, so it can't be closed here.",
  'rules.closure.no_source_action': "This item isn't linked to the record it came from, so it can't be closed here.",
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
};

/** Reason codes the route filters answer with on a 403 (the caller's access, never the engine's). */
const REASON_MESSAGES: Readonly<Record<string, string>> = {
  'sdap.access.deny.insufficient_rights': "You can see this item but you don't have permission to change it.",
  'sdap.access.deny.internal_callers_only': 'Only people inside your organisation can do this.',
  'sdap.access.error.system_failure': "Your permission to do this couldn't be checked, so it was not done. Try again.",
};

/** The sentence for a failed answer: the code first, then the status. Never the server's own text. */
export function messageForFailure(status: number | null, errorCode: string | null, reasonCode: string | null): string {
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

function failure(
  label: string,
  id: string | null,
  status: number | null,
  body: Record<string, unknown> | null
): DocketFailure {
  const errorCode = asString(body?.errorCode);
  const reasonCode = asString(body?.reasonCode);
  // ADR-015: ids, the status and the codes only.
  console.warn(`[${label}] refused`, { id, status, errorCode, reasonCode });
  return {
    ok: false,
    status,
    errorCode: errorCode ?? reasonCode,
    message: messageForFailure(status, errorCode, reasonCode),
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
    close: ({ taskId, outcome, rightId, completedDate }) =>
      post(
        fetchFn,
        'docketClosing.close',
        taskId,
        `${base}/${encodeURIComponent(taskId)}/close`,
        completedDate ? { outcome, rightId, completedDate } : { outcome, rightId },
        acceptClose
      ),
    closeBulk: items => post(fetchFn, 'docketClosing.closeBulk', null, `${base}/close-bulk`, { items }, acceptBulk),
    confirm: ({ itemId, rightId }) =>
      post(
        fetchFn,
        'docketClosing.confirm',
        itemId,
        `${base}/${encodeURIComponent(itemId)}/confirm`,
        { rightId },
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

/** Codes that say the Task was closed before, another way (another completion date, another outcome): nothing changed, and nothing to retry. */
const ALREADY_CLOSED: readonly string[] = ['rules.closure.completed_date_mismatch', 'rules.closure.already_closed'];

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
  if (item.result === 'succeeded') return { state: 'closed', retry: false };
  const code = item.errorCode ?? '';
  if (ALREADY_CLOSED.indexOf(code) >= 0) return { state: 'alreadyClosed', retry: false };
  if (NOT_CONFIRMED.indexOf(code) >= 0) return { state: 'unconfirmed', retry: true };
  return Object.prototype.hasOwnProperty.call(CLOSED_NOT_FINISHED, code)
    ? { state: 'unfinished', retry: CLOSED_NOT_FINISHED[code] }
    : { state: 'notClosed', retry: false };
}

/** The sentence for one failed item of a bulk close, from its stable code and status. */
export function messageForBulkItem(item: DocketBulkItemResult): string {
  const code = item.errorCode ?? null;
  // The route filters answer an item's `forbidden` with a reason code in `errorCode`; a service refusal uses an errorCode: try both.
  return messageForFailure(item.status, code, code);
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
