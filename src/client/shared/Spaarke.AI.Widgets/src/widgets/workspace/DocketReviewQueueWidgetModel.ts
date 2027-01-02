/**
 * DocketReviewQueueWidgetModel - the pure part of the docket review queue (spaarke-rules-engine-r1 task 600, FR-36, NFR-13): the shapes
 * the review queue and notification routes answer with, the one table that turns a stable code into the sentence a person reads, and what the list, the
 * card, the correction form and the administrators' list derive from an answer. No React, no fetch.
 *
 * Rules held here:
 * - A sentence is chosen from the status and the stable code, never from the server's `detail`, except where the server's own words
 *   name something the screen cannot know (a date that belongs on the right; an earlier correction).
 * - An unknown code reads as the sentence for its status.
 * - A date that has passed reads "Date passed".
 * - A fact or a plan in any state but `shown` counts as withheld, a state this screen does not know included.
 * - "Confirm again" is offered on every stopped recording but that of a right that is not there. Where it is not known whether
 *   confirming again is right, the words say on what condition to do it, and the administrators' list does not ask for it.
 * - A notice is shown only when it is one of the four about docket suggestions, in that kind's fixed words. Every other notification is
 *   left alone.
 * - A plan is a preview. It is read tolerantly: what cannot be read is "No preview."; a withheld plan, and a plan with no new deadline,
 *   say which of the two it is.
 * - What a decision would bring is asked for the card as it is, or with the event type and the date that are typed, while a decision is
 *   offered on it. Where the server has no answer to give (404), nothing is said about it.
 * - A correction needs the event type, a complete office date and a value for every fact. It names the facts only when one of them was
 *   changed, and then all of them.
 */

// -------------------------------------------------------------------------------------------------------------------------------
// Contracts (the server's records, camelCase on the wire)
// -------------------------------------------------------------------------------------------------------------------------------

/** `ReviewQueueItem`. */
export interface ReviewQueueItem {
  candidateId: string;
  rightId: string;
  actionTypeCode: string;
  officeDate: string;
  band: 'yellow' | 'red' | string;
  bandReasons: string[];
  status: 'open' | 'finishing' | 'confirmed' | 'corrected' | 'dismissed' | string;
  ownerId: string | null;
  needsOwner: boolean;
  receivedOn: string | null;
  ageDays: number | null;
  channels: string[];
}

/** `ReviewQueuePage`. */
export interface ReviewQueuePage {
  items: ReviewQueueItem[];
  continuation: string | null;
  incomplete: boolean;
}

/** `CandidateCase`. */
export interface AttentionCase {
  /** Null only for the kinds that have no suggestion (`kindHasSuggestion`). */
  candidateId: string | null;
  kind: string;
  reason: string | null;
  rightId: string;
  /** The closed Task, only of `CLOSE_NOT_FINISHED`. */
  taskId?: string;
}

/** `AttentionPage`. */
export interface AttentionPage {
  cases: AttentionCase[];
  continuation: string | null;
  notAllShown: boolean;
}

/** `ReviewCardSpan`: where in a source a fact was read. A correction sends it back as `span`. */
export interface ReviewSpan {
  sourceRef: string;
  start: number;
  length: number;
}

/** `ReviewCardSource`. */
export interface ReviewSource {
  channel: string;
  signalRef: string | null;
  receivedOn: string | null;
}

/** `ReviewCardFact`. */
export interface ReviewFact {
  name: string;
  value: string | null;
  valueState: 'shown' | 'withheld' | string;
  grounding: ReviewSpan | null;
}

/** `ReviewCardEvidence`: a position only. */
export interface ReviewEvidence {
  factName: string;
  sourceRef: string;
  start: number;
  length: number;
}

/** `ReviewCardPlan`. `plan` is the engine's plan JSON. */
export interface ReviewPlan {
  label: string;
  planHash: string | null;
  releaseId: string;
  planState: 'shown' | 'withheld' | string;
  plan: unknown;
}

/** `ReviewCard`. */
export interface ReviewCard {
  candidate: ReviewQueueItem;
  reviewerState: 'assigned' | 'none' | 'unknown' | string;
  method: string | null;
  confidence: number | null;
  actionEventId: string | null;
  sourceDocumentId: string | null;
  sources: ReviewSource[];
  facts: ReviewFact[];
  evidence: ReviewEvidence[];
  plan: ReviewPlan | null;
  /** Opaque. Every decision sends the version of the card the person saw; without one, no decision is offered. */
  version?: string | null;
  /** While `status` is `finishing`: null while the recording still runs, else why it stopped. */
  stopReason?: string | null;
}

/** `ReviewDispositionResponse`. */
export interface ReviewDisposition {
  candidateId: string;
  outcome: 'applied' | 'alreadyDone' | string;
  status: string;
  ownerId: string | null;
  actionEventId: string | null;
}

/** A fact as a correction sends it. */
export interface CorrectionFact {
  name: string;
  value: string;
  span: ReviewSpan | null;
}

/** `CandidateCorrectionRequest`. */
export interface CorrectionRequest {
  actionTypeCode: string | null;
  officeDate: string | null;
  facts: CorrectionFact[] | null;
  knownActionEventIds: string[] | null;
}

/** One row of `GET /api/notifications/pending`. */
export interface PendingNoticeItem {
  outboxRowId: string;
  kind: string;
  envelope?: unknown;
}

/** `NotificationsPendingResponse`. */
export interface PendingNotices {
  items: PendingNoticeItem[];
}

/** A notice about a docket suggestion. `rightId` is null when the notice names no IP right. */
export interface ReviewNotice {
  outboxRowId: string;
  text: string;
  rightId: string | null;
}

export type ReviewBandFilter = 'all' | 'yellow' | 'red';
export type ReviewReviewerFilter = 'anyone' | 'me' | 'none';

/** The filters of the list. `reviewer: 'none'` narrows what has been read; the others are the route's query. */
export interface ReviewFilters {
  band: ReviewBandFilter;
  reviewer: ReviewReviewerFilter;
  office: string;
  minAgeDays: string;
}

export const NO_FILTERS: ReviewFilters = { band: 'all', reviewer: 'anyone', office: '', minAgeDays: '' };

/** A failed call. `status` is null when no answer arrived. */
export interface ReviewFailure {
  ok: false;
  status: number | null;
  code: string | null;
  detail: string | null;
  actionEventIds: string[] | null;
}

export type ReviewCall<T> = { ok: true; value: T } | ReviewFailure;

export type ReviewDecision = 'confirm' | 'correct' | 'reassign' | 'dismiss';

// -------------------------------------------------------------------------------------------------------------------------------
// Sentences
// -------------------------------------------------------------------------------------------------------------------------------

export const CODE_ACTION_EXISTS = 'rules.candidate.action_exists';
export const CODE_DATE_ON_RIGHT = 'rules.candidate.date_on_right';
export const CODE_EARLIER_CORRECTION = 'rules.candidate.earlier_correction';
export const CODE_FINISHING = 'rules.candidate.finishing';
export const CODE_UNAVAILABLE = 'rules.candidate.unavailable';
export const CODE_CONFLICT = 'rules.candidate.conflict';
export const CODE_CHOICE_NOT_AS_PLANNED = 'rules.candidate.choice_not_as_planned';
export const CODE_CHOICE_REASON_NEEDED = 'rules.candidate.choice_reason_needed';
export const CODE_CHOICE_UNAVAILABLE = 'rules.candidate.choice_unavailable';
export const CODE_INVALID_CONTINUATION = 'rules.review.invalid_continuation';
export const CODE_INTERNAL_ONLY = 'sdap.access.deny.internal_callers_only';

export const NOT_AVAILABLE_HERE_TEXT = 'The review queue is not available in this environment right now.';
export const NOT_KNOWN_SAVED_TEXT = 'It is not known whether this was saved.';
export const WITHHELD_DECISION_TEXT =
  'Some values come from a source you cannot open, so someone else has to decide this.';
export const WITHHELD_VALUE_TEXT = 'This value comes from a source you cannot open.';
export const RECORDED_TEXT = 'Recorded. The deadlines are being calculated.';
export const RECORDED_NONE_TEXT = 'Confirmed. No Tasks will be created. The Action is still recorded.';
export const RECORDED_WITHOUT_TEXT = 'Confirmed. The Tasks appear in a few moments, without the ones you left out.';
export const TASKS_CHANGED_TEXT = 'The Tasks changed since you opened this. Nothing was saved. Check them again.';
export const TASKS_UNAVAILABLE_TEXT = "The Tasks can't be shown now. Nothing was changed. Try again.";
export const ALREADY_DONE_TEXT = 'This was already done.';
export const DISMISSED_TEXT = 'Dismissed. Nothing was created.';
export const REASSIGNED_TEXT = 'The reviewer was changed.';
export const FINISHING_TEXT = 'Being recorded. Do not enter it again.';
export const UNDECIDABLE_TEXT = "This suggestion can't be decided at the moment.";
export const CLOSE_CORRECTION_FIRST_TEXT = 'Close the correction first to confirm.';
export const NEEDS_REVIEWER_TEXT = 'Needs a reviewer';
export const REVIEWER_UNKNOWN_TEXT = 'The reviewer could not be checked';
export const REVIEWER_ASSIGNED_TEXT = 'A reviewer is assigned';
export const INCOMPLETE_TEXT = 'Some suggestions could not be checked and may be missing.';
export const NOT_ALL_SHOWN_TEXT = 'There is something here you cannot open. Another administrator may be able to.';
export const LIST_EXPIRED_TEXT = 'This list has expired. It was read again from the start.';
export const EMPTY_QUEUE_TEXT = 'No suggestions are waiting.';
export const EMPTY_ATTENTION_TEXT = 'Nothing needs attention.';
export const NO_PREVIEW_TEXT = 'No preview.';
export const WITHHELD_PREVIEW_TEXT = 'The preview is not shown. It uses a value from a source you cannot open.';
export const NO_NEW_DEADLINES_TEXT = 'This would create no new deadlines.';
export const CLOSES_ONLY_TEXT = 'No new deadlines. It would close Tasks that are open now.';
export const ALSO_CLOSES_TEXT = 'It would also close Tasks that are open now.';
export const PREVIEW_TEXT = 'Preview. The deadlines are computed again after confirming.';
export const DATE_PASSED_TEXT = 'Date passed';
export const ACTION_EXISTS_TEXT = 'Events of this type and date are already on the right. Nothing was recorded.';
export const ACTION_NOT_FOUND_TEXT = 'The events named before were not found. Nothing was recorded.';

/** One sentence per stable code (`errorCode` of the engine, `reasonCode` of the shared access refusals). */
const CODE_TEXT: Readonly<Record<string, string>> = {
  [CODE_INVALID_CONTINUATION]: 'This list has expired.',
  'rules.review.source_withheld': WITHHELD_DECISION_TEXT,
  'rules.candidate.correction_invalid': 'Check the values you changed.',
  'rules.candidate.invalid': 'This could not be done. Sign in again.',
  'rules.candidate.not_permitted': 'You cannot record events on this right.',
  [CODE_ACTION_EXISTS]: ACTION_EXISTS_TEXT,
  [CODE_CHOICE_NOT_AS_PLANNED]: TASKS_CHANGED_TEXT,
  [CODE_CHOICE_UNAVAILABLE]: TASKS_UNAVAILABLE_TEXT,
  [CODE_CONFLICT]: 'Someone changed this in the meantime.',
  'rules.candidate.right_closed':
    'The right is closed. Nothing was recorded. If the Action should be recorded, the right must be reopened first.',
  'rules.candidate.dismissed': 'This was already dismissed.',
  'rules.candidate.already_confirmed': 'This was already confirmed.',
  'rules.candidate.key_held': 'There is already a suggestion with this type and date. Decide that one.',
  [CODE_EARLIER_CORRECTION]:
    'An earlier correction of this candidate is stored and recorded. The values you just sent were not applied.',
  [CODE_DATE_ON_RIGHT]: 'This date is entered on the right itself, not confirmed here.',
  'rules.candidate.assignee_invalid': 'Choose another person.',
  'rules.candidate.payload_too_large': 'This is too long to store. Shorten the values.',
  'rules.candidate.record_refused': 'This could not be recorded. Correct it or dismiss it.',
  'rules.candidate.action_id_held': 'This could not be recorded. Tell your docketing administrator.',
  [CODE_FINISHING]: 'Your decision is stored and is being finished. Do not enter it again.',
  [CODE_INTERNAL_ONLY]: 'Only internal users can use this.',
  'sdap.access.error.system_failure': 'It could not be checked whether you may use this. Try again later.',
  'rules.admin.system_failure': 'It could not be checked whether you may use this. Try again later.',
  'sdap.access.deny.insufficient_rights': 'You can read this right but not change it.',
  'sdap.access.deny.insufficient_privilege': 'Your role does not allow creating events.',
  'rules.admin.not_docketing_admin': 'Only docketing administrators can open this.',
  'sdap.access.deny.record_unavailable': 'This suggestion is not available.',
};

/** The sentence for a status with no code of its own. */
function statusText(status: number | null, write: boolean): string {
  switch (status) {
    case 400:
      return 'This request was not accepted.';
    case 401:
      return 'Sign in again.';
    case 403:
      return 'You cannot do this.';
    case 404:
      return 'This suggestion is not available.';
    case 409:
      return 'Someone changed this in the meantime.';
    case 422:
      return 'This could not be recorded.';
    default:
      return write ? NOT_KNOWN_SAVED_TEXT : 'This could not be read right now. Try again.';
  }
}

/** The sentence for a failed read. */
export function readFailureText(failure: ReviewFailure): string {
  if (failure.code === CODE_UNAVAILABLE) return NOT_AVAILABLE_HERE_TEXT;
  return codeText(failure.code) ?? statusText(failure.status, false);
}

/**
 * The sentence for a preview that could not be read. Null for 404: the server has no preview, or the suggestion is gone, which the next
 * decision says. The card then shows what it shows without one.
 */
export function previewFailureText(failure: ReviewFailure): string | null {
  const { status, code } = failure;
  if (status === 404) return null;
  if (status === null || status >= 500) return TASKS_UNAVAILABLE_TEXT;
  return codeText(code) ?? statusText(status, false);
}

/** True for a refusal that is about the Tasks left out: the Tasks are then read again. */
export const isChoiceRefusal = (code: string | null): boolean => !!code && code.startsWith('rules.candidate.choice_');

/** The sentence for a failed decision. */
export function decisionFailureText(decision: ReviewDecision, failure: ReviewFailure): string {
  const { code, detail } = failure;
  if (code === CODE_UNAVAILABLE) return NOT_KNOWN_SAVED_TEXT;
  // The server's own words: they name the field, or say that the values just sent were not applied.
  const ownWords =
    code === CODE_DATE_ON_RIGHT ||
    (decision === 'correct' && (code === CODE_EARLIER_CORRECTION || code === CODE_FINISHING));
  if (ownWords && detail) return detail;
  return codeText(code) ?? statusText(failure.status, true);
}

function codeText(code: string | null): string | null {
  return code !== null && Object.prototype.hasOwnProperty.call(CODE_TEXT, code) ? CODE_TEXT[code] : null;
}

const BAND_REASON_TEXT: Readonly<Record<string, string>> = {
  'rules.review.check_right_and_type':
    'Compare the right, the event type and the date with the source before you confirm.',
  'rules.gate.post_check_failed': 'A check of the values failed.',
  'rules.gate.facts_conflict': 'The sources do not agree.',
  'rules.gate.ai_below_threshold': 'The event type was suggested with low confidence.',
  'rules.gate.ai_confidence_unusable': 'The event type was suggested without a usable confidence.',
  'rules.dualpath.right_differs': 'The sources point to different rights.',
  'rules.dualpath.action_differs': 'The sources point to different event types.',
  'rules.dualpath.date_differs': 'The sources give different dates.',
  'rules.dualpath.plan_differs': 'The sources lead to different deadlines.',
  'rules.dualpath.facts_differ': 'The sources give different values.',
};

/** Why a suggestion is red, each sentence once. */
export function bandReasonTexts(codes: readonly string[]): string[] {
  const texts = codes.map(code => BAND_REASON_TEXT[code] ?? 'Check this suggestion.');
  return texts.filter((text, index) => texts.indexOf(text) === index);
}

export function bandLabel(band: string): string {
  if (band === 'yellow') return 'Yellow';
  if (band === 'red') return 'Red';
  return band;
}

const STATUS_TEXT: Readonly<Record<string, string>> = {
  // A row does not tell a recording that runs from one that has stopped; the card does.
  finishing: 'Not finished',
  confirmed: 'Confirmed',
  corrected: 'Corrected',
  dismissed: 'Dismissed',
};

/** The words for a status; null for a waiting suggestion, which needs none. */
export function statusLabel(status: string): string | null {
  return status === 'open' ? null : (STATUS_TEXT[status] ?? status);
}

export const isDecided = (status: string): boolean =>
  status === 'confirmed' || status === 'corrected' || status === 'dismissed';

const CHANNEL_TEXT: Readonly<Record<string, string>> = {
  Email: 'Email',
  Request: 'Request',
  OfficeFeed: 'Office feed',
  ThirdPartyData: 'Third-party data',
};

export const channelLabel = (channel: string): string => CHANNEL_TEXT[channel] ?? channel;

/** A document of a request carries the day it was filed in Spaarke, not the day somebody received it. */
const isFiledDay = (channel: string): boolean => channel === 'Request';

/** The words for a source and its day. */
export const sourceText = ({ channel, receivedOn }: Pick<ReviewSource, 'channel' | 'receivedOn'>): string =>
  receivedOn
    ? `${channelLabel(channel)} ${isFiledDay(channel) ? 'filed in Spaarke on' : 'received'} ${receivedOn}`
    : channelLabel(channel);

/** The words for the day of a suggestion's earliest source; null without a day. */
export const receivedText = ({
  channels,
  receivedOn,
}: {
  channels: readonly string[];
  receivedOn: string | null;
}): string | null =>
  receivedOn
    ? `${channels.length > 0 && channels.every(isFiledDay) ? 'Filed in Spaarke on' : 'Received'} ${receivedOn}`
    : null;

const METHOD_TEXT: Readonly<Record<string, string>> = {
  Code: 'Office code',
  Form: 'Form',
  Title: 'Title',
  Ai: 'AI suggestion',
};

export const methodLabel = (method: string): string => METHOD_TEXT[method] ?? method;

export const confidenceLabel = (confidence: number): string => `${Math.round(confidence * 100)}%`;

export function ageLabel(ageDays: number | null): string | null {
  if (ageDays === null) return null;
  return ageDays === 1 ? '1 day old' : `${ageDays} days old`;
}

/** A fact's name as words: `responsePeriodDays` reads "Response period days". */
export function factLabel(name: string): string {
  const words = name
    .replace(/([a-z0-9])([A-Z])/g, '$1 $2')
    .replace(/[_-]+/g, ' ')
    .toLowerCase()
    .trim();
  return words ? words.charAt(0).toUpperCase() + words.slice(1) : name;
}

/** The labels of a card's facts, in their order. Facts of one name are numbered, so that each label names one fact. */
export function factLabels(facts: readonly { name: string }[]): string[] {
  const labels = facts.map(f => factLabel(f.name));
  return labels.map((label, index) =>
    labels.indexOf(label) === labels.lastIndexOf(label)
      ? label
      : `${label} (${labels.slice(0, index + 1).filter(other => other === label).length})`
  );
}

/** The label of a position of evidence: that of the fact read there, else its name in words. */
export function evidenceLabel(evidence: ReviewEvidence, facts: readonly ReviewFact[]): string {
  const index = facts.findIndex(
    f =>
      f.name === evidence.factName &&
      f.grounding?.sourceRef === evidence.sourceRef &&
      f.grounding.start === evidence.start &&
      f.grounding.length === evidence.length
  );
  return index < 0 ? factLabel(evidence.factName) : factLabels(facts)[index];
}

/** Where in its source a fact was read, in words. Positions count from 1. */
export function positionLabel(span: { start: number; length: number }): string {
  return `characters ${span.start + 1} to ${span.start + span.length}`;
}

// -------------------------------------------------------------------------------------------------------------------------------
// Sources
// -------------------------------------------------------------------------------------------------------------------------------

/** The record a source reference names (`email:{id}`, `document:{id}`), or null when it names neither. */
export function sourceRecord(sourceRef: string | null): { entityName: string; id: string } | null {
  if (!sourceRef) return null;
  const match = /^(email|document):([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})$/i.exec(sourceRef);
  if (!match) return null;
  return { entityName: match[1].toLowerCase() === 'email' ? 'sprk_communication' : 'sprk_document', id: match[2] };
}

/** The words for the source a span is in: the card's source of that reference, else the kind the reference names. */
export function sourceLabel(sourceRef: string, sources: readonly ReviewSource[]): string {
  const source = sources.find(s => s.signalRef === sourceRef);
  if (source) return sourceText(source);
  const record = sourceRecord(sourceRef);
  if (!record) return 'A source';
  return record.entityName === 'sprk_communication' ? 'An email' : 'A document';
}

// -------------------------------------------------------------------------------------------------------------------------------
// The card
// -------------------------------------------------------------------------------------------------------------------------------

/** The one rule for the state of a fact or of a plan: anything but `shown` counts as withheld. */
export const isWithheld = (state: string): boolean => state !== 'shown';

/** True when a value of the card, or of the plan computed from the values, is withheld: confirm and correct are then not offered. */
export function hasWithheld(card: ReviewCard): boolean {
  return card.facts.some(f => isWithheld(f.valueState)) || (!!card.plan && isWithheld(card.plan.planState));
}

/** A Task the plan would create. */
export interface PlannedTask {
  key: string;
  typeCode: string | null;
  dueDate: string | null;
  finalDueDate: string | null;
  ruleKey: string | null;
  ruleVersion: number | null;
}

const isRecordValue = (value: unknown): value is Record<string, unknown> =>
  typeof value === 'object' && value !== null && !Array.isArray(value);
const text = (value: unknown): string | null => (typeof value === 'string' && value.length > 0 ? value : null);

/**
 * The Tasks of a stored plan (`PlanJson`: `intents[]`, each with a `kind`). A system Action and a Task that would be created closed are
 * not work to do and are left out. Anything that does not read as such is left out too.
 */
export function plannedTasks(plan: ReviewPlan | null): PlannedTask[] {
  if (!plan || isWithheld(plan.planState) || !isRecordValue(plan.plan) || !Array.isArray(plan.plan.intents)) return [];
  const tasks: PlannedTask[] = [];
  (plan.plan.intents as unknown[]).forEach((intent, index) => {
    if (!isRecordValue(intent) || intent.kind !== 'CreateTask') return;
    if (intent.eventKind !== 'Task' || intent.closedOutcome !== undefined) return;
    const trace = isRecordValue(intent.trace) ? intent.trace : null;
    const rule = trace && isRecordValue(trace.rule) ? trace.rule : null;
    const task: PlannedTask = {
      key: text(intent.intentId) ?? `intent-${index}`,
      typeCode: text(intent.typeCode),
      dueDate: text(intent.dueDate),
      finalDueDate: text(intent.finalDueDate),
      ruleKey: rule ? text(rule.ruleKey) : null,
      ruleVersion: rule && typeof rule.version === 'number' ? rule.version : null,
    };
    if (task.typeCode || task.dueDate) tasks.push(task);
  });
  return tasks;
}

/** What the preview says beside, or instead of, its list of Tasks; null when the list says it all. */
export function planNote(plan: ReviewPlan | null): string | null {
  if (plan && isWithheld(plan.planState)) return WITHHELD_PREVIEW_TEXT;
  if (!plan || !isRecordValue(plan.plan) || !Array.isArray(plan.plan.intents)) {
    return NO_PREVIEW_TEXT;
  }
  const closes = (plan.plan.intents as unknown[]).some(i => isRecordValue(i) && i.kind === 'CloseTask');
  if (plannedTasks(plan).length > 0) return closes ? ALSO_CLOSES_TEXT : null;
  return closes ? CLOSES_ONLY_TEXT : NO_NEW_DEADLINES_TEXT;
}

/** Today as yyyy-MM-dd, in the person's own time zone. */
export function todayIso(now: Date = new Date()): string {
  const two = (n: number) => String(n).padStart(2, '0');
  return `${now.getFullYear()}-${two(now.getMonth() + 1)}-${two(now.getDate())}`;
}

// -------------------------------------------------------------------------------------------------------------------------------
// The correction
// -------------------------------------------------------------------------------------------------------------------------------

export interface CorrectionDraftFact {
  name: string;
  value: string;
  original: string;
  grounding: ReviewSpan | null;
}

/** What the person is typing, beside what the card showed when they started. */
export interface CorrectionDraft {
  actionTypeCode: string;
  officeDate: string;
  facts: CorrectionDraftFact[];
  originalActionTypeCode: string;
  originalOfficeDate: string;
}

export function draftOf(card: ReviewCard): CorrectionDraft {
  return {
    actionTypeCode: card.candidate.actionTypeCode,
    officeDate: card.candidate.officeDate,
    facts: card.facts.map(f => ({
      name: f.name,
      value: f.value ?? '',
      original: f.value ?? '',
      grounding: f.grounding,
    })),
    originalActionTypeCode: card.candidate.actionTypeCode,
    originalOfficeDate: card.candidate.officeDate,
  };
}

/** True while the card still shows what the person started from. */
export function draftStillFits(draft: CorrectionDraft, card: ReviewCard): boolean {
  return (
    draft.originalActionTypeCode === card.candidate.actionTypeCode &&
    draft.originalOfficeDate === card.candidate.officeDate &&
    draft.facts.length === card.facts.length &&
    draft.facts.every((f, i) => f.name === card.facts[i].name && f.original === (card.facts[i].value ?? ''))
  );
}

/** True when the person changed anything in the form, also to something that cannot be saved. */
export function isTyped(draft: CorrectionDraft): boolean {
  return (
    draft.actionTypeCode !== draft.originalActionTypeCode ||
    draft.officeDate !== draft.originalOfficeDate ||
    draft.facts.some(f => f.value !== f.original)
  );
}

/** What stops a correction from being saved, per field; null where the field is fine. */
export interface DraftProblems {
  actionTypeCode: string | null;
  officeDate: string | null;
  facts: (string | null)[];
}

export const TYPE_REQUIRED_TEXT = 'Enter the event type code.';
export const DATE_REQUIRED_TEXT = 'Enter a complete date.';
export const VALUE_REQUIRED_TEXT = 'Enter a value.';

/** A date input gives '' while the date is incomplete; a year typed in part gives an early year. */
const COMPLETE_DATE = /^(19|2\d)\d{2}-\d{2}-\d{2}$/;

export function draftProblems(draft: CorrectionDraft): DraftProblems {
  return {
    actionTypeCode: draft.actionTypeCode.trim() ? null : TYPE_REQUIRED_TEXT,
    officeDate: COMPLETE_DATE.test(draft.officeDate) ? null : DATE_REQUIRED_TEXT,
    facts: draft.facts.map(f => (f.value.trim() ? null : VALUE_REQUIRED_TEXT)),
  };
}

export function hasProblems(problems: DraftProblems): boolean {
  return [problems.actionTypeCode, problems.officeDate, ...problems.facts].some(p => p !== null);
}

/**
 * The correction to send, or null when nothing was changed or a field cannot be saved. `facts` is null unless a fact was changed; it
 * replaces the whole list, so then every fact is sent: an unchanged one with the span it was read from, a typed one without.
 */
export function correctionOf(draft: CorrectionDraft): CorrectionRequest | null {
  if (hasProblems(draftProblems(draft))) return null;
  const typeCode = draft.actionTypeCode.trim();
  const typeChanged = typeCode !== draft.originalActionTypeCode;
  const dateChanged = draft.officeDate !== draft.originalOfficeDate;
  const factsChanged = draft.facts.some(f => f.value !== f.original);
  if (!typeChanged && !dateChanged && !factsChanged) return null;
  return {
    actionTypeCode: typeChanged ? typeCode : null,
    officeDate: dateChanged ? draft.officeDate : null,
    facts: factsChanged
      ? draft.facts.map(f => ({ name: f.name, value: f.value, span: f.value === f.original ? f.grounding : null }))
      : null,
    knownActionEventIds: null,
  };
}

// -------------------------------------------------------------------------------------------------------------------------------
// The preview of a decision
// -------------------------------------------------------------------------------------------------------------------------------

/** What the preview is read for. */
export interface PreviewAsk {
  /** That of the card on screen. */
  version: string;
  /** The typed event type, or null for the card's own. */
  actionTypeCode: string | null;
  /** The typed date, or null for the card's own. */
  officeDate: string | null;
  /** The event type and the date that result: another value is another Action. */
  action: string;
  /** True while the typed event type or date cannot be saved. The values are then the card's own. */
  incomplete: boolean;
}

/** What to ask for this card and what is typed on it; null when no decision is offered on it, or its values are withheld. */
export function previewAskOf(card: ReviewCard | null, draft: CorrectionDraft | null): PreviewAsk | null {
  if (!card?.version || hasWithheld(card)) return null;
  const { status, actionTypeCode, officeDate } = card.candidate;
  const open = status === 'open';
  if (!open && !(status === 'finishing' && card.stopReason && stoppedCard(card.stopReason, open).confirmAgain)) {
    return null;
  }
  const typing = open && draft && draftStillFits(draft, card) ? draft : null;
  const problems = typing ? draftProblems(typing) : null;
  const incomplete = !!problems && (problems.actionTypeCode !== null || problems.officeDate !== null);
  const typedType = typing && !incomplete ? typing.actionTypeCode.trim() : actionTypeCode;
  const typedDate = typing && !incomplete ? typing.officeDate : officeDate;
  return {
    version: card.version,
    actionTypeCode: typedType === actionTypeCode ? null : typedType,
    officeDate: typedDate === officeDate ? null : typedDate,
    action: `${typedType} ${typedDate}`,
    incomplete,
  };
}

// -------------------------------------------------------------------------------------------------------------------------------
// Notices
// -------------------------------------------------------------------------------------------------------------------------------

/** The outcome kinds of a `rules-notice` that belong to this screen, each with the server's text (`RulesNoticeEnvelope`), word for word. */
const NOTICE_TEXT: Readonly<Record<string, string>> = {
  'candidate-stopped':
    'The confirmation of a suggested Action could not be finished. Please check it in the review queue.',
  'candidate-deleted': 'A suggested Action was deleted before it was decided. Please check the right.',
  'candidate-event-joined':
    'A new office event belongs to a suggested Action that was already decided. Please check the right.',
  'candidate-action-changed':
    'The Action of a confirmed suggestion is not as it was confirmed. Please check the right and its Tasks with your docketing team.',
};

const isObject = (value: unknown): value is Record<string, unknown> => typeof value === 'object' && value !== null;
const has = (table: Readonly<Record<string, unknown>>, key: string): boolean =>
  Object.prototype.hasOwnProperty.call(table, key);

/** The notices of this screen among the pending notifications, in the order of the route. */
export function candidateNotices(items: PendingNoticeItem[]): ReviewNotice[] {
  return items.flatMap(item => {
    const envelope = item.kind === 'rules-notice' && isObject(item.envelope) ? item.envelope : null;
    const outcome = envelope?.outcomeKind;
    if (!envelope || typeof outcome !== 'string' || !has(NOTICE_TEXT, outcome)) return [];
    const right = envelope.regardingRecordType === 'sprk_ipright' ? envelope.regardingRecordId : null;
    return [
      {
        outboxRowId: item.outboxRowId,
        text: NOTICE_TEXT[outcome],
        rightId: typeof right === 'string' && right.length > 0 ? right : null,
      },
    ];
  });
}

// -------------------------------------------------------------------------------------------------------------------------------
// The administrators' list
// -------------------------------------------------------------------------------------------------------------------------------

/** An office's answer about the right waits to be saved. */
export const OFFICE_ANSWER_WAITING = 'officeAnswerWaiting';

/** A close at which a person left out Tasks was not finished, or not as the person left it. */
export const CLOSE_NOT_FINISHED = 'closeNotFinished';

/** False for the kinds that are about a right or a Task, not about a suggestion. */
export const kindHasSuggestion = (kind: string): boolean =>
  kind !== OFFICE_ANSWER_WAITING && kind !== CLOSE_NOT_FINISHED;

const CASE_TEXT: Readonly<Record<string, string>> = {
  deleted: 'A suggestion was deleted before anyone decided it. Check the right.',
  confirmationStopped: 'A confirmation could not be finished. Check the right, then confirm it again.',
  rowRefused:
    'The stored suggestion was changed and cannot be used, and no new suggestion can be added for this right. Put it back or delete it.',
  reviewerCannotRead: 'The reviewer cannot open this right. Choose another one.',
  eventNotTold:
    'An office event was added to a suggestion that was already decided, and nobody could be told. Check the right.',
  [OFFICE_ANSWER_WAITING]:
    "An office update for this right could not be saved for more than 7 days. Check the office's record yourself.",
};

/** `actionNotAsConfirmed`, by its reason: the agreed words of the list. */
const ACTION_CASE_TEXT: Readonly<Record<string, string>> = {
  moved: 'The Action was moved to another right. No Tasks are made from it now. Tasks made before are still there.',
  not_as_confirmed:
    'The Action is not as it was confirmed. No Tasks are made from it now. Tasks made before are still there.',
};

/** The same case with a reason this screen does not know: it makes no claim about the Action's Tasks. */
const ACTION_CHANGED_CASE_TEXT = "The Action isn't as it was confirmed. Please check it.";

const ALL_CREATED_TEXT =
  "The choice of Tasks could not be used, so all Tasks were created. Open the Action and delete the ones that aren't needed.";
const MAY_BE_MISSING_TEXT = 'This Task was closed, but its next Tasks may be missing. Check them.';

/** Why what a person left out was not used (`TaskChoiceNotUsed`), with the words that are true of a confirmation. */
const CHOICE_CASE_TEXT: Readonly<Record<string, string>> = {
  not_trusted: ALL_CREATED_TEXT,
  other_choice: 'This Action already had a choice of Tasks from an earlier confirmation. That one was used.',
  closed_again: ALL_CREATED_TEXT,
  already_recorded: MAY_BE_MISSING_TEXT,
};

/** Why a close was not finished (`CloseFinishCodes`), and the reasons above after which its next Tasks may be missing. */
const CLOSE_MAY_MISS_TASKS: readonly string[] = [
  'other_choice',
  'already_recorded',
  'task_gone',
  'task_open',
  'other_close',
  'marks_apart',
  'action_changed',
  'right_changed',
  'not_verified',
  'not_ordinary',
  'nothing_to_record',
  'tries_spent',
  'finished',
  'closer_unknown',
  'release_changed',
  'closer_may_not',
  'changed_since',
  'not_evaluated',
];

/** The same of a close. */
const CLOSE_CASE_TEXT: Readonly<Record<string, string>> = {
  ...Object.fromEntries(CLOSE_MAY_MISS_TASKS.map(reason => [reason, MAY_BE_MISSING_TEXT])),
  not_trusted: ALL_CREATED_TEXT,
  closed_again: ALL_CREATED_TEXT,
  close_record_gone: ALL_CREATED_TEXT,
};

/** The kinds about Tasks left out: the words of their known reasons, and those of a reason this screen does not know. */
const LEFT_OUT_CASES: Readonly<Record<string, { known: Readonly<Record<string, string>>; other: string }>> = {
  choiceNotUsed: { known: CHOICE_CASE_TEXT, other: 'Check this suggestion.' },
  [CLOSE_NOT_FINISHED]: { known: CLOSE_CASE_TEXT, other: MAY_BE_MISSING_TEXT },
};

const STOP_REASON_TEXT: Readonly<Record<string, string>> = {
  right_gone: 'The right is not there any more.',
  right_closed: 'The right is closed.',
  right_changed: 'The right changed after the confirmation.',
  tries_spent: 'It was tried several times without success.',
  no_person: 'It is not stored who confirmed it.',
};

/** `confirmationStopped` with these reasons: the agreed words of the list, which say the reason themselves. */
const STOPPED_CASE_TEXT: Readonly<Record<string, string>> = {
  action_deleted:
    'The Action of a confirmation was deleted. Check the right. Confirm it only if it should be recorded again.',
  action_not_found:
    'A confirmation could not be finished: it is not known whether the Action was recorded or was deleted. Check the right.',
};

/** The stops after which the administrators' list asks to confirm again. */
const CONFIRM_AGAIN_STOPS: readonly string[] = ['right_changed', 'tries_spent', 'no_person'];

/** A stop reason on the card: why, and what to do. */
const CARD_STOP_TEXT: Readonly<Record<string, string>> = {
  right_gone:
    'Recording stopped: the right is not there any more. Nothing more can be recorded from this suggestion. Tell your docketing administrator.',
  right_closed: 'Recording stopped because the right was closed. If it is open again, check it, then confirm again.',
  right_changed: 'Recording stopped: the right changed after the decision. Check the right, then confirm again.',
  tries_spent: 'Recording stopped after several tries without success. Check the right, then confirm again.',
  no_person: 'Recording stopped: it is not stored who made the decision. Check the right, then confirm again.',
  action_deleted:
    'The Action of this confirmation was deleted. Nothing was recorded again. Confirm only if it should be recorded again. If not, dismiss the suggestion.',
  action_not_found:
    'Recording stopped: it is not known whether the Action was recorded or was deleted. Check the right. Confirm again only if it should be recorded. For another type or date, enter it on the right yourself.',
};

/** `action_not_found` on a card that waits for a decision again: the confirmation is over, so it can be corrected and dismissed. */
const OPEN_NOT_FOUND_TEXT =
  'It is not known whether the Action of this confirmation was recorded or was deleted. None was found. Check the right. Confirm or correct only if it should be recorded. If not, dismiss the suggestion.';

/** `stopped`, and a reason this screen does not know. */
const UNKNOWN_STOP_TEXT = 'Recording stopped. Check the right. Confirm again only if this should still be recorded.';

/** The words of a stop reason on a card that is `open` (or still finishing), and whether a stopped recording offers "Confirm again". */
export function stoppedCard(stopReason: string, open: boolean): { text: string; confirmAgain: boolean } {
  const text = has(CARD_STOP_TEXT, stopReason) ? CARD_STOP_TEXT[stopReason] : UNKNOWN_STOP_TEXT;
  return {
    text: open && stopReason === 'action_not_found' ? OPEN_NOT_FOUND_TEXT : text,
    confirmAgain: stopReason !== 'right_gone',
  };
}

export const caseText = (kind: string, reason: string | null = null): string => {
  if (kind === 'confirmationStopped') {
    if (reason !== null && has(STOPPED_CASE_TEXT, reason)) return STOPPED_CASE_TEXT[reason];
    if (reason === null || !CONFIRM_AGAIN_STOPS.includes(reason)) {
      return 'A confirmation could not be finished. Check the right.';
    }
  }
  if (kind === 'actionNotAsConfirmed') {
    return reason !== null && has(ACTION_CASE_TEXT, reason) ? ACTION_CASE_TEXT[reason] : ACTION_CHANGED_CASE_TEXT;
  }
  if (has(LEFT_OUT_CASES, kind)) {
    const { known, other } = LEFT_OUT_CASES[kind];
    return reason !== null && has(known, reason) ? known[reason] : other;
  }
  return CASE_TEXT[kind] ?? 'Check this suggestion.';
};

/** What to show of a case's reason: a sentence, or the code in small print for support. */
export function caseReason(item: AttentionCase): { text: string; support: boolean } | null {
  if (!item.reason) return null;
  if (item.kind === 'confirmationStopped') {
    if (has(STOPPED_CASE_TEXT, item.reason)) return null;
    const known = STOP_REASON_TEXT[item.reason];
    return known ? { text: known, support: false } : { text: `Reason: ${item.reason}`, support: false };
  }
  if (item.kind === 'actionNotAsConfirmed') {
    // A known reason is already the case's text.
    return has(ACTION_CASE_TEXT, item.reason) ? null : { text: `Reason: ${item.reason}`, support: true };
  }
  if (has(LEFT_OUT_CASES, item.kind)) {
    return has(LEFT_OUT_CASES[item.kind].known, item.reason) ? null : { text: `Reason: ${item.reason}`, support: true };
  }
  return { text: `Reason: ${item.reason}`, support: item.kind === 'rowRefused' };
}

/** False when the card of a case may not be there, or there is none: the screen then links to the right only. */
export const caseHasCard = (kind: string): boolean =>
  kind !== 'deleted' && kind !== 'rowRefused' && kindHasSuggestion(kind);
