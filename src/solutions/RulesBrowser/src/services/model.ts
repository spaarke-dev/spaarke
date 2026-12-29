/**
 * Rules browser vocabulary and wording (spaarke-rules-engine-r1 task 606, FR-39).
 *
 * The server sends codes (`PATENT`, `DeadlineFamily`, `PROSECUTION`); this file turns the ones the page knows into words and leaves every
 * other code as the server wrote it (never invented, never hidden). Wording for failures is fixed here and never taken from the server's
 * `detail` (ADR-015). User wording: the outcome name the owner retired (2026-12-12) is not used anywhere on this page.
 */

import type { ApiFailure } from '../../../_ebilling-shared/apiFailure';

const IP_TYPE_LABELS: Readonly<Record<string, string>> = {
  PATENT: 'Patent',
  UTILITY_MODEL: 'Utility model',
  DESIGN: 'Design',
  TRADEMARK: 'Trademark',
};

const RULE_TYPE_LABELS: Readonly<Record<string, string>> = {
  DeadlineFamily: 'Deadline family',
  Watch: 'Watch',
  CycleSchedule: 'Cycle schedule',
  FieldDerivation: 'Field derivation',
  Notice: 'Notice',
};

const STAGE_LABELS: Readonly<Record<string, string>> = {
  FILING: 'Filing',
  PROSECUTION: 'Prosecution',
  GRANT: 'Grant',
  MAINTENANCE: 'Maintenance',
  APPEALS: 'Appeals',
  FORMALITIES: 'Formalities',
};

/** The stage facet's value for rules that have no stage. */
export const STAGE_UNSET = 'unset';

const has = (table: Readonly<Record<string, string>>, key: string): boolean => Object.prototype.hasOwnProperty.call(table, key);

export const ipTypeLabel = (code: string): string => (has(IP_TYPE_LABELS, code) ? IP_TYPE_LABELS[code] : code);

export const ruleTypeLabel = (code: string): string => (has(RULE_TYPE_LABELS, code) ? RULE_TYPE_LABELS[code] : code);

export function stageLabel(code: string): string {
  if (code.toLowerCase() === STAGE_UNSET || code === '') return 'No stage';
  return has(STAGE_LABELS, code) ? STAGE_LABELS[code] : code;
}

/** `ANY` is a rule that applies to every office. */
export const jurisdictionLabel = (code: string): string => (code === 'ANY' ? 'Any office' : code);

/** A list of codes as one line of words (`Patent, Design`). */
export const joinLabels = (codes: readonly string[], label: (code: string) => string): string => codes.map(label).join(', ');

// -------------------------------------------------------------------------------------------------------------------------------
// Failure wording
// -------------------------------------------------------------------------------------------------------------------------------

export const NO_ACCESS_TITLE = 'Docketing administrator access needed';
export const NO_ACCESS_BODY =
  'You need docketing administrator access to browse the rules. Ask your administrator to give you access, then reload this page.';

export const SIGN_IN_MESSAGE = 'Your sign-in has expired. Sign in again and retry.';
export const NO_ANSWER_MESSAGE = 'The server could not be reached. Check your connection and try again.';
export const TRY_AGAIN_MESSAGE = 'This could not be shown right now. Try again.';

/** A 403 from any read of this page: the caller is not a docketing administrator. A state, not an error. */
export const isNoAccess = (failure: ApiFailure): boolean => failure.status === 403;

/** Plain sentence per documented `errorCode` (tasks 606a and 419). Keys are the server's stable codes. */
const CODE_MESSAGES: Readonly<Record<string, string>> = {
  'rules.release.none_applied': 'No rules release has been applied yet, so there are no rules to browse.',
  'rules.release.not_found': 'That rules release is no longer available. Reload the page.',
  'rules.rule.not_found': "That rule version isn't in this release. Pick another from the list.",
  'rules.rules.query_invalid': 'These filters are not valid. Change them and try again.',
  'rules.release.store_unavailable': 'The rules release cannot be read right now. Try again.',
  'rules.release.unknown_marker': 'The rules release has a rule this version of the server cannot evaluate, so none of its rules are in use.',
  'rules.rule.explanation_failed': "This rule can't be shown in plain English right now.",
  'rules.report.too_large': 'The Task counts cover too many Tasks to show for this rule.',
  'rules.report.unavailable': 'The Task counts cannot be read right now. Try again.',
};

/** The sentence to show for a failed read. Never the server's own `detail`. */
export function failureMessage(failure: ApiFailure): string {
  if (failure.signInFailed) return SIGN_IN_MESSAGE;
  if (failure.status === 0) return NO_ANSWER_MESSAGE;
  const own = failure.errorCode !== null && has(CODE_MESSAGES, failure.errorCode) ? CODE_MESSAGES[failure.errorCode] : null;
  if (own !== null) return own;
  return TRY_AGAIN_MESSAGE;
}

// -------------------------------------------------------------------------------------------------------------------------------
// Dates
// -------------------------------------------------------------------------------------------------------------------------------

const MONTHS = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];

/** `2027-03-12` as `12 Mar 2027`, the way the explanations write dates. Anything that is not a plain day is shown as it came. No time zone is involved. */
export function formatDay(day: string): string {
  const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(day);
  if (!m) return day;
  const month = Number(m[2]);
  if (month < 1 || month > 12) return day;
  return `${Number(m[3])} ${MONTHS[month - 1]} ${m[1]}`;
}

/** The window a rule version applies in: `From 1 Jan 1900` or `1 Jan 1900 to 31 Dec 2030`. */
export function effectiveText(from: string, to: string | null): string {
  return to ? `${formatDay(from)} to ${formatDay(to)}` : `From ${formatDay(from)}`;
}
