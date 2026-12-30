/**
 * decisionDisplay - pure display helpers shared by the Confirm step and the read-only replay: a step's values as
 * label / text rows, and the sentence that names why a step was removed. No React.
 *
 * Task: spaarke-ontology-platform-r1, task 058.
 */

import { canRecordWithoutSending, detailsNotShown } from './decisionRecording';
import { splitEmailParameters } from './emailActionParameters';
import type { WorklistCore } from '../Worklist/types';
import type {
  DecisionAction,
  DecisionCommitFailure,
  DecisionCommitRef,
  DecisionParameter,
  DecisionPlan,
  DecisionResolution,
  DismissalReason,
  SuppressionStatus,
} from './decisionWizardTypes';

export interface ValueRow {
  code: string;
  label: string;
  text: string;
}

/** The core record's number (for example "RQST-0034"), or null when it has none or its name already contains it. */
export function coreNumberToShow(core: WorklistCore | null | undefined): string | null {
  const number = core?.number?.trim() || null;
  if (!number) return null;
  // Whole number only: "100" is not in "1000 Oaks".
  const escaped = number.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  const inName = new RegExp(`(^|[^\\p{L}\\p{N}])${escaped}($|[^\\p{L}\\p{N}])`, 'iu').test(core?.name ?? '');
  return inName ? null : number;
}

/** True when the headline is the core record's name, also when the host was given that name cut short ("Long na…"). */
function isCoreName(headline: string, core: WorklistCore | null | undefined): boolean {
  const name = core?.name?.trim() ?? '';
  if (!name) return false;
  return headline === name || (name.length > 1 && name.endsWith('…') && headline.startsWith(name.slice(0, -1)));
}

/**
 * The wizard's title: the item's headline, led by the record's number when the item is about the core record itself (two
 * requests can carry the same name). An item about something else on that record (an invoice on a matter) keeps its headline.
 */
export function wizardTitle(headline: string, core: WorklistCore | null | undefined): string {
  const number = coreNumberToShow(core);
  return number && isCoreName(headline, core) ? `${number} · ${headline}` : headline;
}

/** The text a stored or typed value shows as. Lookup / Person ids show the picked name when it is known. */
function formatValue(
  parameter: DecisionParameter | undefined,
  value: unknown,
  nameOf: (code: string) => string | null
): string {
  if (value === null || value === undefined) return '';
  // The record stores the picked id, not its name: show the name when this session picked it, else say a record was selected
  // (an id means nothing to a reader).
  if (parameter?.kind === 'Lookup' || parameter?.kind === 'Person')
    return nameOf(parameter.code) ?? '(selected record)';
  if (parameter?.kind === 'Choice') {
    const option = parameter.options?.find(o => o.value === value);
    if (option) return option.label;
  }
  if (parameter?.kind === 'Boolean') return value === true || String(value).toLowerCase() === 'true' ? 'Yes' : 'No';
  if (parameter?.kind === 'Money' && typeof value === 'number')
    return value.toLocaleString(undefined, { minimumFractionDigits: 2 });
  if (parameter?.kind === 'Date' && typeof value === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(value)) {
    const [y, m, d] = value.split('-').map(Number);
    return new Date(y, m - 1, d).toLocaleDateString();
  }
  return String(value);
}

/**
 * The values of one step as rows, in the catalog's parameter order (an email-composer action lists its own fields, such as the
 * Addressee firm, before To, Subject and Message, as the step shows them), then any value the record holds that the plan no longer
 * describes (shown under its code, so a replay never hides what was sent).
 */
export function describeValues(
  action: DecisionAction | undefined,
  values: Record<string, unknown> | null | undefined,
  nameOf: (code: string) => string | null = () => null
): ValueRow[] {
  if (!values) return [];
  const rows: ValueRow[] = [];
  const seen = new Set<string>();
  const { own, composer } = action ? splitEmailParameters(action) : { own: [], composer: [] };
  for (const p of [...own, ...composer]) {
    if (!(p.code in values)) continue;
    const text = formatValue(p, values[p.code], nameOf);
    if (text.trim() !== '') rows.push({ code: p.code, label: p.label, text });
    seen.add(p.code);
  }
  for (const code of Object.keys(values)) {
    if (seen.has(code)) continue;
    const text = formatValue(undefined, values[code], nameOf);
    if (text.trim() !== '') rows.push({ code, label: code, text });
  }
  return rows;
}

/**
 * What dismissing will do to the (policy, core record) suppression count, from the plan's reason and task 034's count - or the
 * plain statement that it cannot be known. Never a guess: when the count could not be read this says so.
 */
export function suppressionEffect(
  suppression: SuppressionStatus | null,
  failedToRead: boolean,
  reason: DismissalReason | undefined,
  subjectName: string | null
): string {
  const subject = subjectName ?? 'this item';
  if (failedToRead || !suppression) {
    return 'The dismissal history could not be read, so the effect of this dismissal on future items is not shown.';
  }
  if (suppression.suppressedUntil) {
    const until = new Date(suppression.suppressedUntil);
    if (!Number.isNaN(until.getTime()) && until.getTime() > Date.now()) {
      return `This rule is already suppressed for ${subject} until ${until.toLocaleDateString()}.`;
    }
  }
  if (!suppression.countsTowardSuppression) return 'Dismissals of this rule do not count toward suppressing it.';
  if (!reason) return 'Choose a reason to see how this dismissal counts toward suppressing the rule.';
  if (!reason.countsTowardSuppression) return 'This reason does not count toward suppressing the rule.';
  const after = suppression.dismissalCount + 1;
  const base = `This dismissal counts: ${after} of ${suppression.threshold} in the last ${suppression.windowDays} days for ${subject}.`;
  return after >= suppression.threshold
    ? `${base} At ${suppression.threshold} the rule stops raising this for a time.`
    : base;
}

/** "Revise budget and Reassign" - a list of names in words. */
export function joinLabels(labels: readonly string[]): string {
  if (labels.length <= 1) return labels.join('');
  return `${labels.slice(0, -1).join(', ')} and ${labels[labels.length - 1]}`;
}

// ---------------------------------------------------------------------------
// Failures and warnings, in words a person can act on (no HTTP phrases, codes or ids)
// ---------------------------------------------------------------------------

/** The commit route's refusal of a billing item (D-207, task 174): decided only in the Invoice Review page. */
const INVOICE_REVIEW_REASON = 'ontology.decision.decided_in_invoice_review';

/** The heading of a failed attempt: what happened to the decision, not the status line of the request. */
export function failureHeading(failure: DecisionCommitFailure): string {
  // Task 175 (D-207): the code says more than the status (the route may answer 409), so it is read first.
  if (failure.reasonCode === INVOICE_REVIEW_REASON) return 'Decide this in Invoice Review';
  // Task 191: a stored failure returned again (409 + replayed) is the same failure, not a review in progress.
  if (failure.httpStatus === 409 && failure.replayed) return 'The decision was not recorded';
  if (failure.reasonCode === SIGNAL_NOT_OPEN) return 'This item is no longer open';
  if (failure.reasonCode === REVIEW_UNFINISHED) return 'An earlier decision on this item is unfinished';
  switch (failure.httpStatus) {
    case 0:
      return 'The decision may not have been recorded';
    case 403:
      return 'You cannot record this decision';
    case 404:
      return 'This item could not be found';
    case 409:
      return 'This decision is already being recorded';
    case 422:
      return 'The decision was refused';
    case 503:
      return 'Recording is unavailable right now';
    default:
      return 'The decision was not recorded';
  }
}

const SIGNAL_NOT_OPEN = 'ontology.decision.signal_not_open';
const REVIEW_UNFINISHED = 'ontology.decision.review_unfinished';
const ACCESS_NOT_CHECKED = 'ontology.decision.access_not_checked';

/**
 * Task 191 fix round 1 (F2): what a step says while the review is pinned by `pinning`, the failure that pinned it. It names the way
 * on that the item actually offers: the send choice, Retry recording (which runs only what did not land), or recording it again.
 */
export function lockedNoteText(pinning: DecisionCommitFailure | null): string {
  const start = 'An earlier attempt to record this decision did not finish, so it cannot be changed now.';
  // Only an attempt whose writes landed is offered again when the item is reopened (the plan read returns it).
  const later =
    pinning && pinning.resumable && pinning.landed.length > 0
      ? ' You can also close and finish it later from this item.'
      : '';
  if (pinning?.sendChoiceRequired && pinning.resumable)
    return `${start} The inquiry email may have been sent: check Sent Items, then choose Send again or Record without sending on the last step.${later}`;
  if (pinning?.resumable && canRecordWithoutSending(pinning))
    return `${start} The inquiry email was not sent. Retry recording sends it without repeating what was already carried out, or Record without sending records the decision without it.${later}`;
  if (pinning?.resumable)
    return `${start} Retry recording finishes it without repeating what was already carried out.${later}`;
  return `${start} Try recording it again, or close without recording.`;
}

/** Task 191 (D-223): what the person reads when the inquiry email may have been sent, before choosing. */
export const SEND_CHOICE_MESSAGE =
  'The inquiry email may have been sent: the earlier attempt could not tell. Check Sent Items in Outlook, then choose Send again or Record without sending.';

/** What to tell the person; the route's own sentence is used only when it has no code to translate. */
export function failureMessage(failure: DecisionCommitFailure): string {
  if (failure.sendChoiceRequired && failure.resumable) return SEND_CHOICE_MESSAGE;
  switch (failure.reasonCode) {
    case 'ontology.decision.review_changed':
      return 'This decision was changed after an earlier attempt that may have been partly carried out, so it was not recorded again. Put your choices back as they were and try again, or close without recording.';
    case 'ontology.decision.not_resumable':
      return 'The earlier attempt cannot be continued. Nothing more was recorded.';
    case 'ontology.decision.review_in_progress':
      return 'This decision is already being recorded. Wait a moment, then try again.';
    // Task 175 (D-207): a billing item reached the commit route; it is decided only in Invoice Review.
    case INVOICE_REVIEW_REASON:
      return 'Invoice items are decided in Invoice Review. Nothing was recorded.';
    // #5004: Dataverse did not answer a check of the person's access. An earlier attempt may have written something, so it says nothing of that.
    case ACCESS_NOT_CHECKED:
      return 'Your access could not be checked right now. Try again in a moment.';
    case SIGNAL_NOT_OPEN:
      return 'This item was closed in the meantime, so the decision was not recorded on it. Anything listed as already carried out stands.';
    case REVIEW_UNFINISHED:
      return failure.detail && failure.detail !== failure.title
        ? failure.detail
        : 'An earlier decision on this item is unfinished. Close this and open the item again to finish it. Nothing was done.';
  }
  if (failure.httpStatus === 409 && !failure.replayed)
    return 'This decision is already being recorded. Wait a moment, then try again.';
  if (failure.httpStatus === 503) return 'Recording could not start. Nothing was written. Try again in a moment.';
  if (failure.httpStatus === 0)
    return 'The request could not be completed, so it is not known whether anything was written.';
  return failure.detail && failure.detail !== failure.title
    ? failure.detail
    : 'Something went wrong while recording this decision.';
}

const ENTITY_NOUNS: Partial<Record<string, string>> = {
  sprk_budgetrevision: 'Budget revision',
  sprk_budget: 'Budget',
  sprk_event: 'Event',
  sprk_todo: 'To Do',
  sprk_communication: 'Message',
  sprk_workassignment: 'Work assignment',
  sprk_servicerequest: 'Service request',
  sprk_decisionrecord: 'Decision Record',
};

/**
 * The writes of a failed attempt as one line each: the action they belong to ("Revise budget"), else the kind of record
 * ("Budget revision"). Never an entity name or an id. A record the server does not name (#4478) is shown by the steps that wrote one.
 */
export function describeWrites(
  refs: readonly DecisionCommitRef[],
  failure: DecisionCommitFailure,
  plan: DecisionPlan
): string[] {
  const labelOf = (code: string): string | null =>
    [...plan.actions, ...plan.nextSteps].find(a => a.code === code)?.label ?? null;
  const lines: string[] = [];
  const add = (line: string) => {
    if (!lines.includes(line)) lines.push(line);
  };
  for (const ref of refs) {
    if (ref.id === undefined) {
      const steps = failure.steps.filter(s =>
        (refs === failure.possiblyLanded ? s.possiblyWritten : s.written).some(w => w.id === undefined)
      );
      steps.forEach(s => add(labelOf(s.code) ?? 'A record'));
      if (steps.length === 0) add('A record');
      continue;
    }
    const step = failure.steps.find(s => [...s.written, ...s.possiblyWritten].some(w => w.id === ref.id));
    add((step && labelOf(step.code)) ?? (ref.entity && ENTITY_NOUNS[ref.entity]) ?? 'A record');
  }
  return lines;
}

const WARNING_TEXT: Record<string, string> = {
  signal_close_not_checked: 'An item could not be checked, so it was left open.',
  signal_close_not_authorized: 'You are not allowed to close one of the other items, so it was left open.',
  signal_unreadable: 'An item could not be read, so it was left open.',
  signal_unversioned: 'An item could not be closed safely, so it was left open.',
  signal_changed: 'An item kept changing while it was being closed, so it was left as it is.',
  signal_close_failed: 'An item could not be closed and was left open.',
  signal_subject_missing: 'An item refers to a record that no longer exists, so it was left open.',
  // Task 191: the item had been closed automatically after the earlier attempt; this decision closed it again (Signal and record agree).
  reclosed_after_system_resolution:
    'This item had been closed automatically after the earlier attempt; it is now closed with this decision.',
  // Task 176 (D-216): the inquiry email went out; its copy was not filed in the matter's documents.
  inquiry_email_not_archived: 'The inquiry email was sent, but a copy of it could not be saved to the matter.',
  inquiry_replies_not_tracked:
    'The inquiry email was sent, but replies to it will not be tracked because no mailbox Spaarke reads will receive them. Record the outcome by hand when the firm answers.',
  inquiry_reply_routing_not_checked:
    "The inquiry email was sent, but Spaarke could not check whether replies to it will be tracked. If the firm's reply does not appear on the matter, record the outcome by hand.",
  // Task 168 (D-194): the task was created and the decision recorded; only the email did not go.
  assignee_email_not_sent: 'The task was assigned, but the email to the assignee could not be sent.',
  assignee_email_missing: 'The task was assigned, but the assignee has no email address, so no email was sent.',
  // Task 168 fix round (D-199): the assignee is emailed only when they can see the record.
  assignee_email_not_sent_no_access:
    'The task was assigned, but no email was sent: the assignee does not have access to this record.',
  assignee_email_not_sent_several_users:
    "The task was assigned, but no email was sent: the assignee's contact is linked to more than one user.",
  assignee_email_not_sent_unverified:
    'The task was assigned, but no email was sent: whether the assignee can see this record could not be checked.',
  // Task 207 (#3063, DI-171): the assignee's user account is Administrative-only, so Dataverse gives it no Read on the task.
  assignee_email_not_sent_admin_account:
    "The task was assigned, but no email was sent: the assignee's user account is set up for administration only and cannot use the app.",
};

/** A warning from the commit answer as a sentence; a code this build does not know reads generically. */
export function describeWarning(warning: string): string {
  return (
    WARNING_TEXT[warning] ??
    (/^[a-z0-9_.]+$/.test(warning) ? 'The decision was recorded, but one follow-up step needs a look.' : warning)
  );
}

/**
 * The next steps a recorded decision created, by the plan's label (the code when the plan does not name it). One place for the
 * Confirm step's recorded view and the finish screen.
 */
export function createdNextStepLabels(
  followOns: ReadonlyArray<{ code: string }> | null | undefined,
  nextSteps: ReadonlyArray<{ code: string; label: string }>
): string[] {
  return (followOns ?? []).map(f => nextSteps.find(n => n.code === f.code)?.label ?? f.code);
}

/**
 * What a closed item says about its Next steps when the record came without them (#4478), or null when there is nothing to say: the
 * details were given, or the record's class or outcome means none was created (any Next step makes the record an authorized
 * judgement). A judgement with no action taken created Next steps; which ones is not in the record as given.
 */
export function nextStepsNotShown(
  resolution: DecisionResolution | null | undefined,
  plan: DecisionPlan | null | undefined
): string | null {
  if (!resolution || !detailsNotShown(resolution.steps) || (resolution.followOns?.length ?? 0) > 0) return null;
  const { recordClass, outcome } = resolution;
  if (recordClass === 'Routine' || recordClass === 'Dismissal') return null;
  if (outcome === 'Denied' || outcome === 'Dismissed') return null;
  if (recordClass === 'Judgement' && outcome === 'Authorized' && !resolution.steps?.some(s => s.taken))
    return 'This decision created Next steps. They are not shown here.';
  return (plan?.nextSteps.length ?? 0) > 0 ? 'Any Next steps this decision created are not shown here.' : null;
}

/**
 * What the route said while closing, as sentences: its own warnings and each Signal's (an item it could not close is named, not
 * hidden), each said once. One place for the Confirm step's recorded view and the finish screen.
 */
export function recordWarnings(
  recordResult: { warnings: readonly string[]; signals: ReadonlyArray<{ warning?: string | null }> } | null
): string[] {
  if (!recordResult) return [];
  const codes = [...recordResult.warnings, ...recordResult.signals.map(s => s.warning).filter((w): w is string => !!w)];
  return Array.from(new Set(codes.map(describeWarning)));
}
