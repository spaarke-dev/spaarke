/**
 * decisionRecording - pure helpers for the moment a review is posted and the moment it comes back: whether a failed attempt
 * may be repeated with the same review id, and what the record looks like locally once it was written (so the item can flip
 * to read-only in place without another read).
 *
 * Task: spaarke-ontology-platform-r1, task 058.
 */

import { deriveRecordClass } from './decisionDraft';
import type { ItemDraft } from './decisionDraft';
import type {
  DecidedFollowOn,
  DecisionCommitFailure,
  DecisionCommitResult,
  DecisionPlan,
  DecisionResolution,
  DecisionReview,
  DecisionWizardItem,
} from './decisionWizardTypes';
import type { RecordClass } from '../ConsoleKit/consoleStatus';

/**
 * A failure that must keep its review id. The commit route stores the FIRST outcome of a review id: a repeat of the same id with
 * the same content returns it (or resumes it with `retry`), the same id with different content is refused, and a NEW id runs
 * every step again, including the writes that already landed. So only a plain refusal that stored nothing (a 4xx other than
 * 409: forbidden, not found, refused or invalid) may be edited into a different review under a fresh id. Everything else keeps
 * the id: a Failed outcome (500), a review already in progress or in conflict (409), the service unavailable (503), no answer
 * at all (0), and anything that reports landed, possibly landed, resumable, record-may-exist or sent-but-not-recorded.
 */
export function failureKeepsReview(failure: DecisionCommitFailure): boolean {
  // Task 191 fix round 1: refused because ANOTHER review on the item is unfinished. This one stored nothing and wrote nothing.
  if (failure.reasonCode === REVIEW_UNFINISHED) return false;
  if (
    failure.landed.length > 0 ||
    failure.possiblyLanded.length > 0 ||
    failure.resumable ||
    failure.recordMayExist ||
    failure.sentButNotRecorded
  ) {
    return true;
  }
  const plainRefusal = failure.httpStatus >= 400 && failure.httpStatus < 500 && failure.httpStatus !== 409;
  return !plainRefusal;
}

const REVIEW_UNFINISHED = 'ontology.decision.review_unfinished';

/** The Signal states of a 200 answer that mean the item is closed. `InquirySent` and `Unchanged` leave it open. */
const CLOSED_STATES: readonly string[] = ['Acted', 'Dismissed'];

/**
 * Whether the route says it closed this Signal. Only Acted and Dismissed count; an answer that lists no Signals at all (an older
 * route) is taken at the review's word.
 */
export function closesSignal(result: DecisionCommitResult, signalId: string): boolean {
  const state = result.signals.find(s => s.signalId === signalId)?.state;
  if (state === undefined) return result.signals.length === 0;
  return CLOSED_STATES.includes(state);
}

/**
 * A `Failed` outcome: the answer that says what landed and whether the review can be resumed. The route answers 500 for the
 * attempt that failed and 409 with `replayed` when it returns that stored failure again (task 191: a known state, not a fault).
 */
export function isFailedOutcome(failure: DecisionCommitFailure): boolean {
  return failure.httpStatus === 500 || (failure.httpStatus === 409 && failure.replayed);
}

/** Task 191 (D-223): the review resumes only with the person's choice (the inquiry email may have been sent). */
export function needsSendChoice(failure: DecisionCommitFailure | null | undefined): boolean {
  return failure?.sendChoiceRequired === true && failure.resumable;
}

/**
 * Task 191 fix round 2: the failure is resumable at a budget inquiry whose service request landed and whose email failed (sent or
 * not), so the person may record the decision without sending. Mirrors the commit route's own test (`ResumedInquiry`). A record the
 * server does not name counts (#4478): the one record a resumable inquiry has written is its service request, and the route decides.
 */
export function canRecordWithoutSending(failure: DecisionCommitFailure | null | undefined): boolean {
  if (!failure?.resumable) return false;
  return failure.steps.some(
    s =>
      s.code === 'send-budget-inquiry' &&
      s.status === 'Failed' &&
      s.possiblyWritten.length === 0 &&
      s.written.length === 1 &&
      (s.written[0].entity === undefined || s.written[0].entity.toLowerCase() === 'sprk_servicerequest')
  );
}

/** The content of a review without its identity: two reviews with the same key are the same decision. */
export function reviewKey(review: DecisionReview): string {
  const content: Partial<DecisionReview> = { ...review };
  delete content.reviewId;
  delete content.retry;
  delete content.sendChoice;
  return JSON.stringify(content);
}

/**
 * What a recorded-but-left-open item says, chosen by the action that was taken (spaarke-intake-pipeline-r1 task 019, B). An action
 * that leaves its item open for its own reason has its own words. Without an entry here, `leftOpenDetail` and `leftOpenNote` name the
 * inquiry only when one was sent.
 */
const LEFT_OPEN_COPY: Readonly<Record<string, { note: string; detail: string }>> = {
  'complete-triage': {
    note: 'Triage completed; the item closes shortly',
    detail: 'Triage was completed and the decision recorded. This item closes shortly.',
  },
};

/** The left-open words of the first taken action that has its own, or null. */
export function leftOpenCopy(
  steps: ReadonlyArray<{ code: string; taken: boolean }> | null | undefined
): { note: string; detail: string } | null {
  for (const s of steps ?? []) {
    const copy = s.taken ? LEFT_OPEN_COPY[s.code] : undefined;
    if (copy) return copy;
  }
  return null;
}

/**
 * Whether the server gave this reader the record without its details (#4478: values, step statuses, Next steps, reason and decider).
 * The record stores a status for every offered step, taken or skipped, so a read record with none on any step was given without them.
 * A decision recorded in this session has no `status` on its steps (undefined, never null) and is not one.
 */
export function detailsNotShown(steps: ReadonlyArray<{ status?: string | null }> | null | undefined): boolean {
  return steps != null && steps.length > 0 && steps.every(s => s.status === null);
}

/** Task 191 (D-223): the step status of an inquiry the person recorded without sending. */
const NOT_SENT_BY_CHOICE = 'NotSentByChoice';

type LeftOpenSteps = ReadonlyArray<{ code: string; taken: boolean; status?: string | null }> | null | undefined;

/** Whether an inquiry went out with this decision: its step was taken, not recorded without sending, and the details are shown. */
function inquirySent(steps: LeftOpenSteps): boolean {
  return (
    !detailsNotShown(steps) &&
    (steps ?? []).some(s => s.code === 'send-budget-inquiry' && s.taken && s.status !== NOT_SENT_BY_CHOICE)
  );
}

/**
 * The sentence a recorded-but-left-open item shows (the Confirm step's recorded view and the finish screen): the taken action's
 * own words, the inquiry's when one was sent, else only that the item is still open.
 */
export function leftOpenDetail(steps: LeftOpenSteps): string {
  return (
    leftOpenCopy(steps)?.detail ??
    (inquirySent(steps)
      ? 'The inquiry was sent and the decision recorded. This item stays open until the work is done.'
      : 'The decision was recorded. This item is still open.')
  );
}

/** The status bar's words for a recorded-but-left-open item that carries no note of its own. */
export function leftOpenNote(steps: LeftOpenSteps): string {
  return (
    leftOpenCopy(steps)?.note ?? (inquirySent(steps) ? 'Inquiry sent, still open' : 'Decision recorded, still open')
  );
}

const RECORD_CLASSES: readonly RecordClass[] = ['Judgement', 'Routine', 'Dismissal'];

/** What the closed item shows after this session recorded it: built from the review and the commit result, not re-read. */
export function resolutionFromRecord(
  plan: DecisionPlan,
  item: DecisionWizardItem,
  draft: ItemDraft,
  review: DecisionReview,
  result: DecisionCommitResult,
  now: Date
): DecisionResolution {
  const dismissed = review.dismissal != null;
  const stored = RECORD_CLASSES.find(c => c === result.recordClass);
  const reason = dismissed ? plan.dismissalReasons.find(r => r.code === review.dismissal?.code) : undefined;
  const followOns: DecidedFollowOn[] = (review.nextSteps ?? []).map(n => {
    const written = result.steps.find(s => s.code === n.code)?.written[0];
    return { code: n.code, entity: written?.entity ?? null, id: written?.id ?? null };
  });
  const derived = deriveRecordClass(plan, draft).recordClass;
  const leftOpen = !closesSignal(result, item.row.signalId);
  // Task 191 fix round 1 (F1): an inquiry recorded WITHOUT sending leaves the item open too, but no inquiry went out from it.
  const notSent = result.steps.some(s => s.status === NOT_SENT_BY_CHOICE);
  const ownCopy = leftOpen && !notSent ? leftOpenCopy(review.actions) : null;
  return {
    leftOpen,
    ...(leftOpen && notSent ? { note: 'Decision recorded, inquiry not sent - this item is still open' } : {}),
    ...(ownCopy ? { note: ownCopy.note } : {}),
    resolutionType: dismissed ? 'Dismissed' : 'Acted',
    recordClass: stored ?? derived,
    recordNumber: null,
    decidedByName: null,
    decidedOn: now.toISOString(),
    reason: reason ? [reason.label, review.dismissal?.detail].filter(Boolean).join(' - ') : null,
    outcome: dismissed ? 'Dismissed' : 'Authorized',
    steps: review.actions.map(a => ({
      code: a.code,
      taken: a.taken,
      values: a.values ?? null,
      // Kept so that no surface says an inquiry recorded without sending was sent.
      ...(result.steps.some(s => s.code === a.code && s.status === NOT_SENT_BY_CHOICE)
        ? { status: NOT_SENT_BY_CHOICE }
        : {}),
    })),
    followOns,
    // The evidence as it stood when the record was written is what this session just showed.
    factSnapshot: item.evidence,
  };
}
