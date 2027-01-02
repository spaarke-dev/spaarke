/**
 * ipRenewalActionsService.ts - the data side of the three commands on the IP Renewal form (spaarke-ip-module-r1, closing a renewal
 * period by hand, slice S9): "Close period", "Closed by mistake" and "Record true outcome". And the change of the decision on a period.
 *
 *   - `GET  /api/ip/renewals/{id}/close-period`       - what can be closed, and with which answers. Writes nothing.
 *   - `POST /api/ip/renewals/{id}/close-period`       - `{ outcome, reason, rowVersion }`.
 *   - `GET  /api/ip/renewals/{id}/closed-by-mistake`  - the statement in force, if there is one, and what can be recorded. Writes nothing.
 *   - `POST /api/ip/renewals/{id}/closed-by-mistake`  - `{ reason, rowVersion }`.
 *   - `POST /api/ip/renewals/{id}/true-outcome`       - `{ statementId, outcome, reason, rowVersion }`, with `paidOn` and `reference`
 *                                                       for the outcome Paid and for no other.
 *   - `POST /api/ip/admin/renewals/{id}/true-outcome` - the same body, for a statement that can't be used; IP administrators only.
 *   - `GET  /api/ip/renewals/{id}/decision`           - the decision now and what it can be changed to. Writes nothing.
 *   - `POST /api/ip/renewals/{id}/decision`           - `{ decision, rowVersion }`, with `reason` when one is given.
 *
 * What the person was shown is what is sent: the request states the row version of the preview, a string of digits that can be larger
 * than a JavaScript number holds, so it is never turned into one. The server knows the same request sent again and answers success
 * when the first one landed, so a request whose answer was lost is sent again unchanged ({@link IpRenewalAnswer} `unknown`).
 *
 * The person never reads the server's code. {@link renewalProblemText} has a text for every code of the routes; a test reads the codes
 * from the server's source and fails for one without a text.
 *
 * Pure rules and calls only; the state is in `useIpRenewalAction.ts`. Nothing here logs or writes through `Xrm.WebApi`.
 *
 * @see src/server/api/Sprk.Bff.Api/Services/Ip/IpRenewalByHand.cs, IpRenewalByHand.Close.cs, IpRenewalByHand.Mistake.cs,
 *   IpRenewalByHand.Decision.cs
 */
import type { ResponseFetchFn } from '../../utils/fetchTypes';
import { isAuthFailure } from '../../utils/thrownFetchError';
import { parseDueDate } from '../../utils/dateLocal';
import { isDateOnly } from '../CreateIpRightWizard/ipRightRules';
import {
  IpRightActionError,
  bareGuidOrEmpty,
  problemOfThrown,
  sendIpRequest,
  type IIpActionProblem,
} from './ipRightActionsService';

// ---------------------------------------------------------------------------
// The launch
// ---------------------------------------------------------------------------

export const IP_RENEWAL_ACTIONS = ['close', 'mistake', 'outcome', 'decision'] as const;
export type IpRenewalAction = (typeof IP_RENEWAL_ACTIONS)[number];

/** What the launch names. `renewalId` is `''` when it names none, or something that is not a GUID. */
export interface IIpRenewalLaunch {
  renewalId: string;
  action: IpRenewalAction;
}

/** The command of the renewal form that opened the page, or `null` when the page was opened for something else. */
export function readIpRenewalActionsLaunch(params: Record<string, string | undefined>): IIpRenewalLaunch | null {
  const action = IP_RENEWAL_ACTIONS.find(a => a === params['action']);
  return action ? { renewalId: bareGuidOrEmpty(params['renewalId']), action } : null;
}

// ---------------------------------------------------------------------------
// Outcomes
// ---------------------------------------------------------------------------

export const IP_RENEWAL_OUTCOME_LABELS = {
  PAID: 'Paid',
  PAID_OTHER_CHANNEL: 'Paid by another channel',
  NOT_PAYABLE: 'Not payable',
  ABANDONED: 'Abandoned',
} as const;
export type IpRenewalOutcome = keyof typeof IP_RENEWAL_OUTCOME_LABELS;

function isOutcome(value: unknown): value is IpRenewalOutcome {
  return typeof value === 'string' && Object.prototype.hasOwnProperty.call(IP_RENEWAL_OUTCOME_LABELS, value);
}

/** The decisions a person can choose. */
export const IP_RENEWAL_DECISION_LABELS = {
  PAY: 'Pay',
  HOLD: 'Hold',
  ABANDON: 'Do not pay',
} as const;
export type IpRenewalDecision = keyof typeof IP_RENEWAL_DECISION_LABELS;

/** What one command offers to choose from: results, or for `decision` the decisions. */
export type IpRenewalChoice = IpRenewalOutcome | IpRenewalDecision;
export const IP_RENEWAL_CHOICE_LABELS: Readonly<Record<IpRenewalChoice, string>> = {
  ...IP_RENEWAL_OUTCOME_LABELS,
  ...IP_RENEWAL_DECISION_LABELS,
};

function isDecision(value: unknown): value is IpRenewalDecision {
  return typeof value === 'string' && Object.prototype.hasOwnProperty.call(IP_RENEWAL_DECISION_LABELS, value);
}

/** Whether a period with this result can be reported as closed by mistake: the server takes that only for these two. */
export function canBeReported(outcome: IpRenewalChoice): boolean {
  return outcome === 'PAID_OTHER_CHANNEL' || outcome === 'NOT_PAYABLE';
}

/** How the period stands now, in words. */
export function renewalStateLabel(outcome: string): string {
  if (isOutcome(outcome)) return IP_RENEWAL_OUTCOME_LABELS[outcome];
  if (outcome === 'NONE') return 'Open';
  if (outcome === 'NOT_PAID') return 'Not paid';
  return outcome === 'ON_HOLD' ? 'On hold' : 'Another result';
}

// ---------------------------------------------------------------------------
// The texts
// ---------------------------------------------------------------------------

export interface IIpRenewalText {
  title: string;
  /** What did not happen, and what to do next. */
  body: string;
}

interface IText extends IIpRenewalText {
  /** The server's sentence is shown instead of `body`: it names a Task, a date or a way that is not known here. */
  detail?: true;
}

/** True before the server's record of the change and after it: the period itself is written last. */
const NOTHING = 'The period was not changed.';
/** After "busy" the record of the change exists already, and the same request finishes it. */
const FINISH = 'Wait a moment. Send the same request again to finish it.';
const ASK_ADMIN = 'Ask an administrator to look at it.';
const SOON = 'Try again in a few minutes.';

/**
 * One text for each code of the routes. "Not recorded" is said only where the server is certain of it; the three answers that leave it
 * open are in {@link LEAVES_IT_OPEN}, and their text is the dialog's.
 */
const TEXTS: Readonly<Record<string, IText>> = {
  ip_renewal_close_invalid: {
    title: 'The period was not closed',
    body: `${NOTHING} The server did not accept this answer. Close this dialog, reload the renewal and try again. If it happens again, tell an administrator.`,
  },
  ip_renewal_close_reason_required: {
    title: 'A reason is missing',
    body: `${NOTHING} Give a reason of 1 to 2000 characters, then try again.`,
  },
  ip_renewal_close_not_available: {
    title: 'This is not available now',
    body: `${NOTHING} Renewal periods can't be changed this way here at the moment. Ask an administrator when it will be available.`,
  },
  ip_renewal_access_not_checked: {
    title: 'Your access could not be checked',
    body: `${NOTHING} ${SOON}`,
  },
  ip_renewal_close_design_item: {
    title: "This renewal can't be closed by hand",
    body: `${NOTHING} It belongs to one design of the right, and such a renewal is not closed by hand. If it has to be closed, ask an administrator.`,
  },
  ip_renewal_close_no_due_date: {
    title: 'This renewal has no due date yet',
    body: `${NOTHING} Wait until its due date is set, then try again. If it stays empty, ask an administrator.`,
  },
  ip_renewal_task_close_in_progress: {
    title: 'A Task of this period is being closed',
    body: `${NOTHING} A close of this period was started and is not finished. Try again later.`,
    detail: true,
  },
  ip_renewal_tasks_unreadable: {
    title: 'The Tasks of this period could not be checked',
    body: `${NOTHING} ${SOON}`,
  },
  ip_renewal_already_closed: {
    title: 'This period is already closed',
    body: `${NOTHING} If its result is wrong, use "Closed by mistake" on the renewal.`,
  },
  ip_renewal_close_not_confirmed: {
    title: 'The change could not be confirmed',
    body: 'It may have been recorded. Send the same request again to find out: it is never recorded twice.',
  },
  ip_renewal_correction_invalid: {
    title: 'This was not recorded',
    body: `${NOTHING} The server did not accept these answers. Check the date and the reference of the payment, then try again.`,
  },
  ip_renewal_mistake_not_applicable: {
    title: 'There is no result to report as wrong',
    body: `${NOTHING} Only a period that is closed as paid by another channel or as not payable can be reported.`,
  },
  ip_renewal_mistake_already_stated: {
    title: 'The result of this period is already reported as wrong',
    body: `${NOTHING} Use "Record true outcome" on the renewal.`,
  },
  ip_renewal_mistake_not_stated: {
    title: 'This period is not reported as closed by mistake',
    body: `${NOTHING} If its result is wrong, use "Closed by mistake" on the renewal first.`,
  },
  ip_renewal_mistake_not_trusted: {
    title: "The report of this mistake can't be used",
    body: `${NOTHING} The period counts as not settled. Ask an IP administrator to record its true outcome.`,
  },
  ip_renewal_mistake_trusted: {
    title: 'The report of this mistake is in order',
    body: `${NOTHING} It needs no administrator: record the true outcome in the ordinary way.`,
  },
  ip_renewal_mistake_unreadable: {
    title: 'The state could not be read',
    body: `It is not known whether this period is reported as closed by mistake. ${SOON}`,
  },
  ip_renewal_abandon_later_period: {
    title: "This period can't be recorded as abandoned",
    body: `${NOTHING} The right has a later renewal period. Choose another outcome, or ask an administrator.`,
  },
  ip_renewal_true_outcome_recorded: {
    title: 'The true outcome of this period is already recorded',
    body: `${NOTHING} Reload the renewal to see it.`,
    detail: true,
  },
  ip_renewal_period_not_open: {
    title: "This period can't be changed now",
    body: `${NOTHING} The period is not open, or its right is closed. A closed right must be made active again first.`,
    detail: true,
  },
  ip_check_failed: {
    title: 'The change could not be checked or recorded',
    body: `The renewal was not changed. ${SOON}`,
  },
  ip_change_conflict: {
    title: 'The renewal changed in the meantime',
    body: `${NOTHING} It is read again below. Look at it, then try again.`,
  },
  ip_record_not_found: {
    title: 'The renewal was not found, or you may not use it',
    body: `${NOTHING} Ask someone who can edit the right for access.`,
  },
  'ip_renewal.busy': {
    title: 'Another change to the renewals of this right is running',
    body: `${NOTHING} ${FINISH}`,
  },
  'ip_renewal.lease_lost': {
    title: 'Another change to the renewals of this right is running',
    body: `${NOTHING} ${FINISH}`,
  },
  'ip_renewal.reinstatement_unavailable': {
    title: 'The state of the right could not be checked',
    body: `${NOTHING} Whether this right was reinstated could not be read. ${SOON}`,
  },
  'ip_renewal.reinstatement_not_trusted': {
    title: "The reinstatement of this right can't be used",
    body: `${NOTHING} ${ASK_ADMIN}`,
  },
  'ip_renewal.history_unreadable': {
    title: 'The renewals of this right do not fit together',
    body: `${NOTHING} Ask an administrator to look at them.`,
  },
  'ip_renewal.decision_record_invalid': {
    title: "The record of this change can't be used",
    body: `${NOTHING} ${ASK_ADMIN}`,
  },
  'ip_renewal.dates_do_not_fit': {
    title: 'The dates of this renewal do not fit together',
    body: `${NOTHING} Ask an administrator to look at them.`,
  },
  'ip_renewal.decision_unknown': {
    title: 'The decision on this period is not one that is known here',
    body: `${NOTHING} ${ASK_ADMIN}`,
  },
  'ip_renewal.record_of_earlier_row': {
    title: 'This renewal was deleted and created again in the meantime',
    body: `${NOTHING} Close this dialog, reload the renewal and look at it before you try again.`,
  },
  'ip_renewal.statement_answers_differ': {
    title: 'Two answers about the true outcome do not agree',
    body: `${NOTHING} Ask an administrator to look at them.`,
  },
  ip_administrator_required: {
    title: 'Only an IP administrator can do this',
    body: `${NOTHING} Ask an IP administrator to record the true outcome.`,
  },
  'sdap.access.deny.internal_callers_only': {
    title: 'Only internal users can do this',
    body: `${NOTHING} Ask the person who handles this right.`,
  },
  'sdap.access.error.system_failure': {
    title: 'Your access could not be checked',
    body: `${NOTHING} ${SOON}`,
  },
  ip_family_missing: {
    title: 'The family of this right could not be read or is missing',
    body: `${NOTHING} ${ASK_ADMIN}`,
  },
  ip_renewal_payment_under_way: {
    title: 'A payment for this period is under way',
    body: `${NOTHING} This page cannot stop the payment.`,
  },
  ip_renewal_decision_same: {
    title: 'The period already has this decision',
    body: NOTHING,
  },
  ip_renewal_decision_later_period: {
    title: 'This right has a later renewal period',
    body: NOTHING,
  },
};

/** Where the words of a close do not fit a change of the decision. */
const DECISION_TEXTS: Readonly<Record<string, IText>> = {
  ip_renewal_close_invalid: {
    title: 'The decision was not changed',
    body: 'The server did not accept this answer. Close this dialog, reload the renewal and try again. If it happens again, tell an administrator.',
  },
  ip_renewal_close_design_item: {
    title: "The decision on this renewal can't be changed here",
    body: `${NOTHING} It belongs to one design of the right, and the decision on such a renewal is not changed here. If it has to be changed, ask an administrator.`,
  },
  ip_renewal_mistake_already_stated: {
    title: 'The result of this period is already reported as wrong',
    body: `${NOTHING} Its decision can't be changed while that stands. Use "Record true outcome" on the renewal.`,
  },
  ip_check_failed: {
    title: 'The decision was not changed',
    body: SOON,
  },
  // Says nothing of whether this person's change took place.
  ip_change_conflict: {
    title: 'The period was changed in the meantime',
    body: 'Reload it to see its decision.',
  },
};

/** The codes with a text of their own. */
export const IP_RENEWAL_TEXT_CODES: readonly string[] = Object.keys(TEXTS);

function textOfCode(code: string | undefined, action?: IpRenewalAction): IText | undefined {
  if (code === undefined || !Object.prototype.hasOwnProperty.call(TEXTS, code)) return undefined;
  return action === 'decision' && Object.prototype.hasOwnProperty.call(DECISION_TEXTS, code)
    ? DECISION_TEXTS[code]
    : TEXTS[code];
}

/** The texts of an answer without a code of ours. */
function textOfStatus(status: number): IIpRenewalText {
  if (status === 401) {
    return {
      title: 'You are not signed in any more',
      body: `${NOTHING} Reload the page to sign in, then try again.`,
    };
  }
  if (status === 403) {
    return { title: 'You may not do this', body: `${NOTHING} Ask an administrator for access.` };
  }
  if (status === 404 || status === 405) return TEXTS['ip_renewal_close_not_available'];
  if (status === 429) return { title: 'Too many requests', body: `${NOTHING} Wait a minute, then try again.` };
  if (status === 0 || status === 408 || status >= 500) {
    return { title: 'The server gave no clear answer', body: `Check your connection. ${SOON}` };
  }
  return {
    title: 'The server did not accept this',
    body: `${NOTHING} Close this dialog, reload the renewal and try again. If it happens again, tell an administrator.`,
  };
}

/** To a person who sent it the administrator's way: there is no other administrator's way to point to. */
const NOT_TRUSTED_BY_ADMINISTRATOR: IIpRenewalText = {
  title: "The report of this mistake can't be used",
  body: `${NOTHING} The report does not fit the period as it is now, so its true outcome can't be recorded here. The period counts as not settled. Contact support: the records of this period have to be checked.`,
};

/** What the person reads for a failure: never a code, and the server's own sentence only where it says more. */
export function renewalProblemText(
  problem: Pick<IIpActionProblem, 'status' | 'code' | 'detail'>,
  asAdministrator = false,
  action?: IpRenewalAction
): IIpRenewalText {
  if (asAdministrator && problem.code === IP_RENEWAL_CODES.notTrusted) return NOT_TRUSTED_BY_ADMINISTRATOR;
  const text = textOfCode(problem.code, action);
  if (!text) return textOfStatus(problem.status);
  return { title: text.title, body: text.detail && problem.detail ? problem.detail : text.body };
}

/** The same for a refusal that is part of a preview. */
export function renewalRefusalText(refusal: IIpRenewalRefusal, action?: IpRenewalAction): IIpRenewalText {
  return renewalProblemText({ status: 409, code: refusal.code, detail: refusal.detail }, false, action);
}

// ---------------------------------------------------------------------------
// The previews
// ---------------------------------------------------------------------------

/** What stands in the way, as the change itself would answer it. */
export interface IIpRenewalRefusal {
  code: string;
  detail: string;
}

export interface IIpRenewalAnswer {
  /** The result, or for the command `decision` the decision. */
  outcome: IpRenewalChoice;
  /** `null`: it can be recorded now. */
  refusal: IIpRenewalRefusal | null;
  /** Only for a decision: whether this one needs a reason. Every other answer needs one. */
  reasonRequired?: boolean;
}

/** The decision a period has, as the preview of a change shows it. */
export interface IIpRenewalDecisionNow {
  /** The server's word: `UNDECIDED`, `PAY`, `HOLD`, `ABANDON`, or one that is not known here. */
  decision: string;
  decidedBy: 'PERSON' | 'INSTRUCTION' | null;
  /** The server's sentence about a standing instruction, or `null`. */
  instructionNotice: string | null;
}

export interface IIpStatedMistake {
  statementId: string;
  /** An instant, or `''`. */
  statedOn: string;
  /** False: only an IP administrator can record the true outcome. */
  trusted: boolean;
}

/** The period as one of the previews answers it, for one command. */
export interface IIpRenewalPeriodView {
  period: number;
  /** `yyyy-MM-dd`, or `''`. */
  dueDate: string;
  lastPayableDate: string;
  /** The server's word for the result; {@link renewalStateLabel} has the person's. */
  outcome: string;
  paidOn: string;
  /** Digits, as the server wrote them. */
  rowVersion: string;
  stated: IIpStatedMistake | null;
  answers: readonly IIpRenewalAnswer[];
  /** Why the command can't be used now; `null`: it can. */
  refusal: IIpRenewalRefusal | null;
  closesOpenTasks: boolean;
  /** What is said of a payment that is under way, or `null`. */
  paymentNotice: string | null;
  /** Only for the command `decision`. */
  decision: IIpRenewalDecisionNow | null;
}

/** Shown while a payment is under way and "Pay" can be chosen. */
export const IP_RENEWAL_PAY_UNDER_WAY =
  'A payment for this period is under way. Choosing Pay records you as the person who decided; the payment goes on.';

export const IP_RENEWAL_CODES = {
  notAvailable: 'ip_renewal_close_not_available',
  notStated: 'ip_renewal_mistake_not_stated',
  notTrusted: 'ip_renewal_mistake_not_trusted',
  unreadable: 'ip_renewal_mistake_unreadable',
  notConfirmed: 'ip_renewal_close_not_confirmed',
  conflict: 'ip_change_conflict',
} as const;

const NOT_AVAILABLE: IIpRenewalRefusal = { code: IP_RENEWAL_CODES.notAvailable, detail: '' };

function parseRefusal(value: unknown): IIpRenewalRefusal | null | undefined {
  if (value === null) return null;
  if (typeof value !== 'object') return undefined;
  const { code, detail } = value as Record<string, unknown>;
  return typeof code === 'string' ? { code, detail: typeof detail === 'string' ? detail : '' } : undefined;
}

function parseStated(value: unknown): IIpStatedMistake | null | undefined {
  if (value === null) return null;
  if (typeof value !== 'object') return undefined;
  const { statementId, statedOn, trusted } = value as Record<string, unknown>;
  if (!bareGuidOrEmpty(statementId) || typeof trusted !== 'boolean') return undefined;
  return { statementId: statementId as string, statedOn: typeof statedOn === 'string' ? statedOn : '', trusted };
}

function parseAnswers(
  value: unknown,
  refusalOf: (row: Record<string, unknown>) => IIpRenewalRefusal | null | undefined
) {
  if (!Array.isArray(value)) return null;
  const answers: IIpRenewalAnswer[] = [];
  for (const row of value as unknown[]) {
    if (typeof row !== 'object' || row === null) return null;
    const { outcome } = row as Record<string, unknown>;
    const refusal = refusalOf(row as Record<string, unknown>);
    if (refusal === undefined) return null;
    // An answer this page has no words for is not offered.
    if (isOutcome(outcome)) answers.push({ outcome, refusal });
  }
  return answers;
}

function parseDecisionAnswers(value: unknown): IIpRenewalAnswer[] | null {
  if (!Array.isArray(value)) return null;
  const answers: IIpRenewalAnswer[] = [];
  for (const row of value as unknown[]) {
    if (typeof row !== 'object' || row === null) return null;
    const { decision, reasonRequired, refusal: given } = row as Record<string, unknown>;
    const refusal = parseRefusal(given);
    if (refusal === undefined || typeof reasonRequired !== 'boolean') return null;
    // A decision this page has no words for is not offered.
    if (isDecision(decision)) answers.push({ outcome: decision, refusal, reasonRequired });
  }
  return answers;
}

const plainDate = (value: unknown): string => (typeof value === 'string' && isDateOnly(value) ? value : '');
const sentence = (value: unknown): string | null => (typeof value === 'string' && value !== '' ? value : null);

/** The answer's body as the view of a command, or `null` when it is not one. */
export function parseRenewalView(action: IpRenewalAction, body: unknown): IIpRenewalPeriodView | null {
  if (typeof body !== 'object' || body === null) return null;
  const b = body as Record<string, unknown>;
  if (typeof b.period !== 'number' || !Number.isInteger(b.period) || typeof b.outcome !== 'string') return null;
  if (typeof b.rowVersion !== 'string' || !/^\d+$/.test(b.rowVersion)) return null;
  const facts = {
    period: b.period,
    dueDate: plainDate(b.dueDate),
    lastPayableDate: plainDate(b.lastPayableDate),
    outcome: b.outcome,
    paidOn: plainDate(b.paidOn),
    rowVersion: b.rowVersion,
    paymentNotice: null,
    decision: null,
  };

  if (action === 'decision') {
    const refusal = parseRefusal(b.refusal);
    const answers = parseDecisionAnswers(b.answers);
    if (refusal === undefined || !answers) return null;
    if (typeof b.decision !== 'string' || typeof b.paymentUnderWay !== 'boolean') return null;
    const payOffered = refusal === null && answers.some(a => a.outcome === 'PAY' && a.refusal === null);
    return {
      ...facts,
      stated: null,
      answers,
      refusal,
      closesOpenTasks: false,
      paymentNotice: b.paymentUnderWay && payOffered ? IP_RENEWAL_PAY_UNDER_WAY : null,
      decision: {
        decision: b.decision,
        decidedBy: b.decidedBy === 'PERSON' || b.decidedBy === 'INSTRUCTION' ? b.decidedBy : null,
        instructionNotice: sentence(b.instructionNotice),
      },
    };
  }

  if (action === 'close') {
    const refusal = parseRefusal(b.refusal);
    const answers = parseAnswers(b.answers, row => (row.available === true ? null : NOT_AVAILABLE));
    if (refusal === undefined || !answers) return null;
    const closesOpenTasks = b.closesOpenTasks === true;
    return { ...facts, stated: null, answers, refusal, closesOpenTasks, paymentNotice: sentence(b.paymentNotice) };
  }

  const stated = parseStated(b.stated);
  const statementRefusal = parseRefusal(b.statementRefusal);
  const answers = parseAnswers(b.answers, row => parseRefusal(row.refusal));
  if (stated === undefined || statementRefusal === undefined || !answers) return null;
  return action === 'mistake'
    ? { ...facts, stated, answers: [], refusal: statementRefusal, closesOpenTasks: false }
    : {
        ...facts,
        stated,
        answers,
        refusal: stated ? null : { code: IP_RENEWAL_CODES.notStated, detail: '' },
        closesOpenTasks: false,
      };
}

function renewalPath(renewalId: string, route: string, admin = false): string {
  const id = bareGuidOrEmpty(renewalId);
  if (!id) throw new IpRightActionError({ status: 400, title: '' });
  return `/api/ip/${admin ? 'admin/' : ''}renewals/${id}/${route}`;
}

/** The route of each command's preview, and of its change. */
const VIEW_ROUTES: Record<IpRenewalAction, string> = {
  close: 'close-period',
  mistake: 'closed-by-mistake',
  outcome: 'closed-by-mistake',
  decision: 'decision',
};
const ROUTES: Record<IpRenewalAction, string> = { ...VIEW_ROUTES, outcome: 'true-outcome' };

/** Asks what the command can do now. Rejects with an {@link IpRightActionError}. */
export async function readRenewalView(
  authenticatedFetch: ResponseFetchFn,
  bffBaseUrl: string,
  renewalId: string,
  action: IpRenewalAction
): Promise<IIpRenewalPeriodView> {
  const path = renewalPath(renewalId, VIEW_ROUTES[action]);
  const response = await sendIpRequest(authenticatedFetch, bffBaseUrl, 'GET', path);
  const view = parseRenewalView(action, await response.json().catch(() => null));
  if (!view) throw new IpRightActionError({ status: 502, title: '' });
  return view;
}

/** Whether the person is an IP administrator; `false` only when the server says so. Rejects when that could not be told. */
export async function readIsIpAdministrator(authenticatedFetch: ResponseFetchFn, bffBaseUrl: string): Promise<boolean> {
  try {
    await sendIpRequest(authenticatedFetch, bffBaseUrl, 'GET', '/api/ip/admin/numbering');
    return true;
  } catch (err) {
    if (problemOfThrown(err).code === 'ip_administrator_required') return false;
    throw err;
  }
}

// ---------------------------------------------------------------------------
// The form
// ---------------------------------------------------------------------------

export const IP_RENEWAL_REASON_MAX = 2000;
export const IP_RENEWAL_REFERENCE_MAX = 100;
/** The first date the server takes for a payment. */
export const IP_RENEWAL_EARLIEST_PAID_ON = '1900-01-01';

export interface IIpRenewalForm {
  outcome: IpRenewalChoice | '';
  reason: string;
  /** `yyyy-MM-dd`, or `''`. */
  paidOn: string;
  reference: string;
}

export const EMPTY_RENEWAL_FORM: IIpRenewalForm = { outcome: '', reason: '', paidOn: '', reference: '' };

/** What is wrong with the date the fee was paid; `null` when nothing is, or when there is none yet. `today` is the person's own. */
export function paidOnProblem(form: IIpRenewalForm, today: string): string | null {
  if (form.outcome !== 'PAID' || form.paidOn === '') return null;
  if (!isDateOnly(form.paidOn)) return 'Enter the date in full.';
  if (form.paidOn < IP_RENEWAL_EARLIEST_PAID_ON) return 'The date must be on or after 1 January 1900.';
  return form.paidOn > today ? "The date can't be in the future." : null;
}

/**
 * The answers the person can choose from. One that is not available here is left out; one that is refused for another reason stays, with
 * that reason. On the administrator's way "the report can't be used" is no obstacle: that is what the way is for.
 */
export function offeredAnswers(view: IIpRenewalPeriodView, asAdministrator: boolean): readonly IIpRenewalAnswer[] {
  return view.answers
    .filter(a => a.refusal?.code !== IP_RENEWAL_CODES.notAvailable)
    .map(a => (asAdministrator && a.refusal?.code === IP_RENEWAL_CODES.notTrusted ? { ...a, refusal: null } : a));
}

/** Why the command can't be used now, whatever is answered; `null` when it can. */
export function commandRefusal(
  action: IpRenewalAction,
  view: IIpRenewalPeriodView,
  asAdministrator: boolean
): IIpRenewalRefusal | null {
  if (view.refusal || action === 'mistake') return view.refusal;
  const offered = offeredAnswers(view, asAdministrator);
  if (offered.length === 0) return NOT_AVAILABLE;
  const [first] = offered;
  // One reason for every answer is the command's own; a reason for some of them stays with the answer.
  return offered.every(a => a.refusal !== null && a.refusal.code === first.refusal?.code) ? first.refusal : null;
}

/** One request, exactly as it is sent. */
export interface IIpRenewalRequest {
  readonly action: IpRenewalAction;
  readonly asAdministrator: boolean;
  readonly body: Readonly<Record<string, string>>;
}

/** The request that the form and the shown period make, or `null` while anything is missing, wrong or not allowed. */
export function buildRenewalRequest(
  action: IpRenewalAction,
  view: IIpRenewalPeriodView | null,
  form: IIpRenewalForm,
  today: string,
  asAdministrator: boolean
): IIpRenewalRequest | null {
  if (!view || commandRefusal(action, view, asAdministrator)) return null;
  const reason = form.reason.trim();
  if (reason.length > IP_RENEWAL_REASON_MAX) return null;
  if (action === 'decision') {
    const chosen = offeredAnswers(view, false).find(a => a.outcome === form.outcome);
    if (!chosen || chosen.refusal || (chosen.reasonRequired && reason === '')) return null;
    const body = { decision: chosen.outcome, rowVersion: view.rowVersion };
    return { action, asAdministrator: false, body: reason === '' ? body : { ...body, reason } };
  }
  if (reason === '') return null;
  const shown = { reason, rowVersion: view.rowVersion };
  if (action === 'mistake') return { action, asAdministrator: false, body: shown };

  const answer = offeredAnswers(view, asAdministrator).find(a => a.outcome === form.outcome);
  if (!answer || answer.refusal) return null;
  if (action === 'close') return { action, asAdministrator: false, body: { outcome: answer.outcome, ...shown } };

  if (!view.stated) return null;
  const body = { statementId: view.stated.statementId, outcome: answer.outcome, ...shown };
  if (answer.outcome !== 'PAID') return { action, asAdministrator, body };
  const reference = form.reference.trim();
  if (form.paidOn === '' || paidOnProblem(form, today) !== null) return null;
  if (reference === '' || reference.length > IP_RENEWAL_REFERENCE_MAX) return null;
  return { action, asAdministrator, body: { ...body, paidOn: form.paidOn, reference } };
}

// ---------------------------------------------------------------------------
// The change
// ---------------------------------------------------------------------------

/**
 * What the server says of the Tasks after a change that is recorded. `never_planned`: there was none. `ended_not_paid`: the period
 * ended without payment, so they are not closed as paid. After these two, sending it again changes nothing.
 * `not_taken`: they were not updated yet. `not_confirmed`: it could not be told. After these two the same request can be sent again.
 * `switched_off`: renewals are switched off, so nothing was planned. `task_closed`: the Task for the change is already closed.
 * `unassigned`: the Task was created for nobody. After these three, sending it again changes nothing now.
 * `missing_tasks_daily_check` and `open_tasks_stay_open`: after a change of the decision.
 */
export type IpRenewalFollowUp =
  | 'never_planned'
  | 'ended_not_paid'
  | 'not_taken'
  | 'not_confirmed'
  | 'switched_off'
  | 'task_closed'
  | 'unassigned'
  | 'missing_tasks_daily_check'
  | 'open_tasks_stay_open';

const FOLLOW_UPS: readonly unknown[] = [
  'never_planned',
  'ended_not_paid',
  'not_taken',
  'not_confirmed',
  'switched_off',
  'task_closed',
  'unassigned',
  'missing_tasks_daily_check',
  'open_tasks_stay_open',
];

/** Whether sending the same request again can still change what is left. */
export function canSendAgain(followUp: IpRenewalFollowUp | null): boolean {
  return followUp === 'not_taken' || followUp === 'not_confirmed';
}

/** `null`: nothing is left to say. A flag without a word that is known here says only that something is left. */
function followUpOf(body: { followUp?: unknown; followsWithDailyCheck?: unknown } | null): IpRenewalFollowUp | null {
  const given = body?.followUp;
  if (FOLLOW_UPS.includes(given)) return given as IpRenewalFollowUp;
  return body?.followsWithDailyCheck === true ? 'not_confirmed' : null;
}

/** What came of a request. `unknown`: no answer that says whether it was recorded. */
export type IpRenewalAnswer =
  /** `paymentNotice`: what the server says of a payment that was under way; absent when it says nothing. */
  | { outcome: 'done'; followUp: IpRenewalFollowUp | null; paymentNotice?: string }
  | { outcome: 'refused'; problem: IIpActionProblem }
  | { outcome: 'unknown'; problem: IIpActionProblem };

/**
 * Whether the server itself says with `code` that the change may have been recorded, and to send the same request again. A change of the
 * decision gets "could not be read" only while the period still has the version that was sent, so it was not changed.
 */
function leavesItOpen(action: IpRenewalAction, code: string | undefined): boolean {
  return code === IP_RENEWAL_CODES.notConfirmed || (code === IP_RENEWAL_CODES.unreadable && action !== 'decision');
}

function isLostAnswer(action: IpRenewalAction, err: unknown, problem: IIpActionProblem): boolean {
  if (leavesItOpen(action, problem.code)) return true;
  // A code with a text of its own is an answer. A server error with a code that is not known here says nothing certain.
  if (textOfCode(problem.code)) return false;
  // A request without a sign-in was never carried out.
  if (err instanceof IpRightActionError && isAuthFailure(err.thrown)) return false;
  return problem.status === 0 || problem.status === 408 || problem.status >= 500;
}

/**
 * Whether an answer to a repeated request settles what the first one did: a refusal that the server gave after it had looked at the
 * period. A failed check, a missing sign-in and a lost access say nothing of the first request.
 */
export function settlesRenewalRequest(problem: IIpActionProblem): boolean {
  if (!textOfCode(problem.code)) return false;
  return problem.code === IP_RENEWAL_CODES.notTrusted || problem.status === 400 || problem.status === 409;
}

/** Sends one request. Never rejects for a failed one. */
export async function sendRenewalRequest(
  authenticatedFetch: ResponseFetchFn,
  bffBaseUrl: string,
  renewalId: string,
  request: IIpRenewalRequest
): Promise<IpRenewalAnswer> {
  try {
    const path = renewalPath(renewalId, ROUTES[request.action], request.asAdministrator);
    const response = await sendIpRequest(authenticatedFetch, bffBaseUrl, 'POST', path, request.body);
    const body = await response.json().catch(() => null);
    const paymentNotice = sentence(body?.paymentNotice);
    return { outcome: 'done', followUp: followUpOf(body), ...(paymentNotice ? { paymentNotice } : {}) };
  } catch (err) {
    const problem = problemOfThrown(err);
    return { outcome: isLostAnswer(request.action, err, problem) ? 'unknown' : 'refused', problem };
  }
}

// ---------------------------------------------------------------------------
// Words for the period
// ---------------------------------------------------------------------------

/** A calendar date or an instant as the person reads it; `''` when there is none. */
export function longDate(value: string): string {
  return parseDueDate(value)?.toLocaleDateString('en-GB', { day: 'numeric', month: 'long', year: 'numeric' }) ?? '';
}

/** `period 5, due 1 March 2027`. */
export function periodName(view: IIpRenewalPeriodView): string {
  const due = longDate(view.dueDate);
  return `period ${view.period}${due ? `, due ${due}` : ''}`;
}

/** What the person reads about the period, one sentence each. */
export function describeRenewal(view: IIpRenewalPeriodView): string[] {
  const lines = [`Renewal ${periodName(view)}`];
  const last = longDate(view.lastPayableDate);
  if (last && view.lastPayableDate !== view.dueDate) lines.push(`The fee can be paid until ${last}`);
  if (view.decision) {
    const { decision, decidedBy } = view.decision;
    if (decision === 'UNDECIDED') lines.push('Decision: Undecided');
    else if (isDecision(decision)) lines.push(`Decision: ${IP_RENEWAL_DECISION_LABELS[decision]}`);
    if (decidedBy) lines.push(decidedBy === 'PERSON' ? 'Decided by a person' : 'Decided by an instruction');
  }
  const paid = longDate(view.paidOn);
  lines.push(`State: ${renewalStateLabel(view.outcome)}${paid ? `, paid on ${paid}` : ''}`);
  if (view.stated) {
    const on = longDate(view.stated.statedOn);
    lines.push(`Reported as closed by mistake${on ? ` on ${on}` : ''}. The period counts as not settled.`);
  }
  return lines;
}
