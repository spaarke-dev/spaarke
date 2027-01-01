/**
 * DocketReviewCard - the review card of one docket suggestion (spaarke-rules-engine-r1 task 600, FR-36, NFR-13): its three parts
 * (source, facts, the deadlines it would create) and the decisions: confirm, correct, reassign, dismiss.
 *
 * Rules held here:
 * - Nothing is shown as decided before the server says so. After every decision the card is read again; while it has not been read
 *   again, no further decision is offered.
 * - A decision applies to the card the person saw: it carries that card's version. A card without a version offers no decision.
 *   "Record another one" carries the version of the card on which the refused call was made.
 * - An older read of the card never replaces a newer one.
 * - A decision is sent once per click and never repeated by itself. "Record another one" sends exactly the ids shown.
 * - A withheld value, or a withheld plan, turns confirm and correct off, with the reason beside them. An open correction turns
 *   confirm off. While a decision is being saved, the correction fields are read-only.
 * - Dismissing cannot be undone and is asked first. So is dropping a typed correction: it stays on screen until the person says so,
 *   and is there again when the card has been off the page meanwhile (`DocketReviewQueueWidgetDrafts`).
 * - While a recording still runs, nothing is offered; once it has stopped, the reason is said.
 * - A waiting suggestion that has a stop reason says it above its decisions.
 * - The Tasks a person leaves out go with confirm and correct, and only when there are some. Nothing is sent while a needed reason is
 *   missing, or while the Tasks on screen are not those of a valid preview. Without a cleared Task the preview decides nothing. When the
 *   server says that the Tasks are others now, they are read again with the person's choices kept, and nothing is sent by itself.
 * - Keyboard focus is never left on a control that has gone away.
 *
 * ADR-021: Fluent v9 and tokens only. ADR-012: everything outside the card comes through `ReviewHost`. React 19, NOT PCF-safe.
 */
import * as React from 'react';
import {
  Badge,
  Button,
  MessageBar,
  MessageBarBody,
  Spinner,
  Text,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { ConfirmModal, leaveOutOf, leftOutExtent, reasonProblems, type DocketLeaveOut } from '@spaarke/ui-components';
import {
  ACTION_EXISTS_TEXT,
  ACTION_NOT_FOUND_TEXT,
  ALREADY_DONE_TEXT,
  CLOSE_CORRECTION_FIRST_TEXT,
  CODE_ACTION_EXISTS,
  CODE_CHOICE_NOT_AS_PLANNED,
  CODE_CHOICE_REASON_NEEDED,
  CODE_DATE_ON_RIGHT,
  DISMISSED_TEXT,
  FINISHING_TEXT,
  NEEDS_REVIEWER_TEXT,
  REASSIGNED_TEXT,
  RECORDED_NONE_TEXT,
  RECORDED_TEXT,
  RECORDED_WITHOUT_TEXT,
  REVIEWER_ASSIGNED_TEXT,
  REVIEWER_UNKNOWN_TEXT,
  UNDECIDABLE_TEXT,
  WITHHELD_DECISION_TEXT,
  ageLabel,
  bandLabel,
  bandReasonTexts,
  channelLabel,
  confidenceLabel,
  correctionOf,
  decisionFailureText,
  draftOf,
  draftStillFits,
  hasWithheld,
  isChoiceRefusal,
  isTyped,
  methodLabel,
  previewAskOf,
  previewFailureText,
  readFailureText,
  statusLabel,
  stoppedCard,
  type CorrectionDraft,
  type CorrectionRequest,
  type ReviewCall,
  type ReviewCard,
  type ReviewDecision,
  type ReviewDisposition,
  type ReviewFailure,
} from './DocketReviewQueueWidgetModel';
import {
  draftSaveEnded,
  draftSaveStarted,
  forgetDraft,
  keepDraft,
  keptDraft,
  useDraftSaving,
} from './DocketReviewQueueWidgetDrafts';
import type { ReviewQueueService } from './DocketReviewQueueWidgetService';
import { useName, type ReviewNames } from './DocketReviewQueueWidgetNames';
import { useCardPreview } from './DocketReviewCardPreview';
import { CardFacts, CardPlan, CardSource } from './DocketReviewCardParts';
import { DocketReviewCardCorrection } from './DocketReviewCardCorrection';

/** What the card needs from its host. */
export interface ReviewHost {
  service: ReviewQueueService;
  names: ReviewNames;
  /** The signed-in user's id, or null when the host cannot tell. */
  currentUserId: string | null;
  /**
   * The person picker of "reassign": answers the chosen user's id, or null when the person chose nobody. Absent when the host has none;
   * "Assign to me" still works.
   */
  pickReviewer?: () => Promise<string | null>;
  /** Opens a record over the Console. A promise that rejects means it could not be opened. */
  openRecord?: (entityName: string, id: string) => void | Promise<unknown>;
  /** Opens a right's timeline. */
  openTimeline?: (rightId: string) => void;
}

export interface DocketReviewCardProps {
  candidateId: string;
  host: ReviewHost;
  /** Every card the server answered with. */
  onCardLoaded?: (card: ReviewCard) => void;
  /** Every decision the server took. */
  onDecided?: (disposition: ReviewDisposition) => void;
  /** The suggestion is not there for this person (404). */
  onGone?: (candidateId: string) => void;
  /** True from the moment a decision is sent until the server has answered: the host offers no way out meanwhile. */
  onSendingChange?: (sending: boolean) => void;
  /** True while the card holds a typed correction. */
  onTypedChange?: (typed: boolean) => void;
  /** A decision that was not taken, answered after the card had gone: the host says so where the person is. */
  onNotSaved?: (notSaved: NotSavedDecision) => void;
}

export interface NotSavedDecision {
  candidateId: string;
  rightId: string;
  actionTypeCode: string;
  text: string;
}

export const CONFIRM_LABEL = 'Confirm';
export const CORRECT_LABEL = 'Correct';
export const DISMISS_LABEL = 'Dismiss';
export const ASSIGN_TO_ME_LABEL = 'Assign to me';
export const CHOOSE_REVIEWER_LABEL = 'Choose a reviewer';
export const PICKER_FAILED_TEXT = 'The list of people could not be opened.';
export const CONFIRM_AGAIN_LABEL = 'Confirm again';
export const RECORD_ANOTHER_LABEL = 'Record another one';
export const RECORD_LABEL = 'Record it';
export const OPEN_RIGHT_LABEL = 'Open the right';
export const OPEN_TIMELINE_LABEL = 'Open the timeline';

interface Notice {
  intent: 'success' | 'warning' | 'error';
  text: string;
  timeline: boolean;
  rightLink: boolean;
}

/** What is asked before something is lost for good. */
type Question = 'dismiss' | 'close' | 'restart';

const QUESTIONS: Readonly<
  Record<Question, { title: string; message: string; yes: string; no: string; destructive?: boolean }>
> = {
  dismiss: {
    title: 'Dismiss this suggestion?',
    message:
      'This cannot be undone. A later copy of the same event stays with the dismissed suggestion, so it is not suggested again.',
    yes: 'Dismiss suggestion',
    no: 'Keep it',
    destructive: true,
  },
  close: {
    title: 'Drop what you typed?',
    message: 'The values you typed are not saved and will be lost.',
    yes: 'Drop it',
    no: 'Keep typing',
  },
  restart: {
    title: 'Start the correction again?',
    message: 'The suggestion changed, so what you typed can no longer be saved. Starting again drops it.',
    yes: 'Start again',
    no: 'Keep what I typed',
  },
};

/** The events the server named as already there, and the call to repeat. */
interface Pending {
  decision: 'confirm' | 'correct';
  ids: string[];
  /** That of the card on which the refused call was made. */
  version: string;
  correction: CorrectionRequest | null;
}

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM, minWidth: 0 },
  header: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalXXS, overflowWrap: 'anywhere' },
  line: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    columnGap: tokens.spacingHorizontalS,
    rowGap: tokens.spacingVerticalXXS,
  },
  meta: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  plainList: { margin: 0, paddingLeft: tokens.spacingHorizontalL },
  footer: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalS,
    paddingTop: tokens.spacingVerticalS,
    paddingBottom: tokens.spacingVerticalS,
    borderTop: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
  },
  actions: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'flex-end',
    columnGap: tokens.spacingHorizontalS,
    rowGap: tokens.spacingVerticalS,
  },
});

type LeftOut = ReturnType<typeof leftOutExtent>;

function successText(decision: ReviewDecision, disposition: ReviewDisposition, leftOut: LeftOut): string {
  if (disposition.outcome === 'alreadyDone') {
    return decision === 'confirm' && disposition.status === 'corrected'
      ? `${ALREADY_DONE_TEXT} It was recorded as corrected.`
      : ALREADY_DONE_TEXT;
  }
  if (decision === 'dismiss') return DISMISSED_TEXT;
  if (decision === 'reassign') return REASSIGNED_TEXT;
  if (leftOut === 'all') return RECORDED_NONE_TEXT;
  return leftOut === 'some' ? RECORDED_WITHOUT_TEXT : RECORDED_TEXT;
}

const EventRow: React.FC<{ eventId: string; host: ReviewHost }> = ({ eventId, host }) => {
  const styles = useStyles();
  const event = useName(eventId, () => host.names.event(eventId));
  const label = [event?.name ?? `Event ${eventId.slice(0, 8)}`, event?.date].filter(Boolean).join(', ');
  return (
    <li>
      <div className={styles.line}>
        <Text>{label}</Text>
        {host.openRecord ? (
          <Button size="small" aria-label={`Open ${label}`} onClick={() => host.openRecord?.('sprk_event', eventId)}>
            Open
          </Button>
        ) : null}
      </div>
    </li>
  );
};

export const DocketReviewCard: React.FC<DocketReviewCardProps> = ({
  candidateId,
  host,
  onCardLoaded,
  onDecided,
  onGone,
  onSendingChange,
  onTypedChange,
  onNotSaved,
}) => {
  const styles = useStyles();
  const reasonId = React.useId();
  const formReasonId = React.useId();
  const previewStateId = React.useId();
  const { service, names, currentUserId } = host;

  const [card, setCard] = React.useState<ReviewCard | null>(null);
  const [loadFailure, setLoadFailure] = React.useState<ReviewFailure | null>(null);
  const [busy, setBusy] = React.useState(false);
  /** True from a decision until the card has been read again. */
  const [stale, setStale] = React.useState(false);
  const [notice, setNotice] = React.useState<Notice | null>(null);
  const [pending, setPending] = React.useState<Pending | null>(null);
  const [draft, setDraft] = React.useState<CorrectionDraft | null>(() => keptDraft(candidateId));
  const [asking, setAsking] = React.useState<Question | null>(null);
  /** The question last asked: the dialog keeps its words while it closes, and is mounted from the first question on. */
  const asked = React.useRef<Question | null>(null);
  if (asking) asked.current = asking;
  /** Counts the answered calls after which the pressed control may be gone. */
  const [ended, setEnded] = React.useState(0);
  /** Counts the closed correction forms. */
  const [closed, setClosed] = React.useState(0);
  /** Another value brings keyboard focus to the correction form. */
  const [formFocus, setFormFocus] = React.useState(0);

  /** The Tasks at which a missing reason is said, since the person last asked to record. */
  const [missingAt, setMissingAt] = React.useState<readonly string[]>([]);
  const [reasonFocus, setReasonFocus] = React.useState<{ taskId: string; count: number } | null>(null);
  /** True from the server's answer that a reason is needed until the Tasks have been read again. */
  const reasonRefused = React.useRef(false);

  const sending = React.useRef(false);
  /** Numbers the reads of the card: only the answer to the latest one is taken. */
  const reads = React.useRef(0);
  const mounted = React.useRef(true);
  /** True once the card has been on screen. */
  const shown = React.useRef(false);
  const noticeRef = React.useRef<HTMLDivElement>(null);
  const correctRef = React.useRef<HTMLButtonElement>(null);
  const callbacks = React.useRef({ onCardLoaded, onDecided, onGone, onSendingChange, onTypedChange, onNotSaved });
  callbacks.current = { onCardLoaded, onDecided, onGone, onSendingChange, onTypedChange, onNotSaved };

  const load = React.useCallback(async () => {
    const read = ++reads.current;
    const result = await service.card(candidateId);
    if (!mounted.current || read !== reads.current) return;
    if (result.ok) {
      shown.current = true;
      setCard(result.value);
      setStale(false);
      setLoadFailure(null);
      callbacks.current.onCardLoaded?.(result.value);
    } else {
      setLoadFailure(result);
      if (result.status === 404) {
        // Nothing shows a correction that was kept for it.
        if (!shown.current) setDraft(null);
        callbacks.current.onGone?.(candidateId);
      }
    }
  }, [service, candidateId]);

  React.useEffect(() => {
    mounted.current = true;
    void load();
    return () => {
      mounted.current = false;
    };
  }, [load]);

  // The buttons of a decided suggestion go away: keyboard focus moves to what happened.
  React.useEffect(() => {
    if (notice?.intent === 'success') noticeRef.current?.focus();
  }, [notice]);

  // So does a pressed control that went away with the answer, whatever it said.
  React.useEffect(() => {
    const shown = noticeRef.current;
    if (ended === 0 || !shown) return;
    const active = shown.ownerDocument.activeElement;
    if (!active || active === shown.ownerDocument.body) shown.focus();
  }, [ended]);

  // A closed correction form hands focus back to the button that opens it, when there still is one.
  React.useEffect(() => {
    if (closed > 0) (correctRef.current ?? noticeRef.current)?.focus();
  }, [closed]);

  /** A save of this correction is running, sent from here or from a card that has left the page. */
  const draftSaving = useDraftSaving(candidateId);
  const saveSeen = React.useRef(draftSaving);
  const ownSave = React.useRef(false);
  React.useEffect(() => {
    const ended = saveSeen.current && !draftSaving;
    saveSeen.current = draftSaving;
    if (!ended) return;
    if (ownSave.current) {
      ownSave.current = false;
      return;
    }
    // Another card's save was answered: what is on screen is from before it.
    setDraft(keptDraft(candidateId));
    setStale(true);
    void load().then(() => setEnded(count => count + 1));
  }, [draftSaving, candidateId, load]);

  const typed = draft !== null && isTyped(draft) && !draftSaving;
  // Before the person can act on what is shown: Back asks only while there is something to lose.
  React.useLayoutEffect(() => {
    callbacks.current.onTypedChange?.(typed);
  }, [typed]);
  React.useEffect(() => {
    if (draft && isTyped(draft)) keepDraft(candidateId, draft);
    else forgetDraft(candidateId);
  }, [candidateId, draft]);

  const rightId = card?.candidate.rightId ?? null;
  const typeCode = card?.candidate.actionTypeCode ?? null;
  const ownerId = card?.reviewerState === 'assigned' ? card.candidate.ownerId : null;
  const rightName = useName(rightId, () => names.right(rightId as string));
  const typeName = useName(typeCode, () => names.type(typeCode as string));
  const ownerName = useName(ownerId, () => names.user(ownerId as string));

  // A card that is about to be read again is not asked about in between.
  const ask = previewAskOf(card, draft);
  const tasks = useCardPreview(service, candidateId, ask && stale ? { ...ask, incomplete: true } : ask);
  /** Cleared Tasks can only be sent against the preview of what is on screen. */
  const tasksOff = tasks.choices.size > 0 && !tasks.upToDate;

  /** Says at its field which reason is missing or too long, and goes to the first. True when there is one. */
  const askForReasons = (): boolean => {
    const problems = tasks.preview ? reasonProblems(tasks.choices, tasks.preview) : [];
    setMissingAt(problems.map(one => one.taskId));
    if (problems.length === 0) return false;
    setReasonFocus(last => ({ taskId: problems[0].taskId, count: (last?.count ?? 0) + 1 }));
    return true;
  };

  // The server needs a reason that the Tasks on screen did not ask for: it is asked for once they have been read again.
  const askLater = React.useRef(askForReasons);
  askLater.current = askForReasons;
  React.useEffect(() => {
    if (!reasonRefused.current || !tasks.upToDate || stale) return;
    reasonRefused.current = false;
    askLater.current();
  }, [tasks.upToDate, tasks.preview, stale]);

  /** The Tasks to leave out, or null when a decision can't be sent with them as they are. */
  const leftOut = (): DocketLeaveOut[] | null => {
    if (tasks.choices.size === 0) return [];
    if (tasksOff || !tasks.preview || askForReasons()) return null;
    return leaveOutOf(tasks.choices, tasks.preview);
  };

  const decide = async (
    decision: ReviewDecision,
    /** The version the call sends. */
    seen: string,
    send: () => Promise<ReviewCall<ReviewDisposition>>,
    correction: CorrectionRequest | null = null,
    /** What the call leaves out. */
    left: LeftOut = 'nothing'
  ) => {
    if (sending.current || stale || draftSaving) return;
    sending.current = true;
    setBusy(true);
    setNotice(null);
    callbacks.current.onSendingChange?.(true);
    if (decision === 'correct') {
      ownSave.current = true;
      draftSaveStarted(candidateId);
    }
    const result = await send();
    callbacks.current.onSendingChange?.(false);
    // The list learns of a decision, taken or not, also when this card is no longer open.
    if (result.ok) callbacks.current.onDecided?.(result.value);
    if (decision === 'correct') draftSaveEnded(candidateId, result.ok);
    if (!mounted.current) {
      if (!result.ok && card) {
        callbacks.current.onNotSaved?.({
          candidateId,
          rightId: card.candidate.rightId,
          actionTypeCode: card.candidate.actionTypeCode,
          text: decisionFailureText(decision, result),
        });
      }
      return;
    }
    setStale(true);

    if (result.ok) {
      setPending(null);
      // Taken now or before: either way the correction is saved.
      if (decision === 'correct') setDraft(null);
      const recorded = result.value.status === 'confirmed' || result.value.status === 'corrected';
      setNotice({
        intent: 'success',
        text: successText(decision, result.value, left),
        timeline: recorded && (decision === 'confirm' || decision === 'correct'),
        rightLink: false,
      });
    } else if (
      result.code === CODE_ACTION_EXISTS &&
      result.actionEventIds &&
      (decision === 'confirm' || decision === 'correct')
    ) {
      const ids = result.actionEventIds;
      setPending({ decision, ids, version: seen, correction });
      setNotice({
        intent: 'warning',
        text: ids.length > 0 ? ACTION_EXISTS_TEXT : ACTION_NOT_FOUND_TEXT,
        timeline: false,
        rightLink: false,
      });
    } else {
      setPending(null);
      setNotice({
        intent: 'error',
        text: decisionFailureText(decision, result),
        timeline: false,
        rightLink: result.code === CODE_DATE_ON_RIGHT,
      });
    }

    await load();
    if (!result.ok && isChoiceRefusal(result.code)) {
      reasonRefused.current = result.code === CODE_CHOICE_REASON_NEEDED;
      tasks.readAgain(result.code === CODE_CHOICE_NOT_AS_PLANNED);
    }
    sending.current = false;
    setBusy(false);
    setEnded(count => count + 1);
  };

  // Every decision carries the version of the card on screen; only a repeated call keeps the one it was first made on.
  const version = card?.version || null;
  const extent = (): LeftOut => (tasks.preview ? leftOutExtent(tasks.choices, tasks.preview) : 'nothing');
  const confirm = (ids: string[] | null, seen = version) => {
    const without = seen ? leftOut() : null;
    if (!seen || !without) return;
    void decide('confirm', seen, () => service.confirm(candidateId, seen, ids, without), null, extent());
  };
  const correct = (correction: CorrectionRequest, seen = version) => {
    const without = seen ? leftOut() : null;
    if (!seen || !without) return;
    const send = () => service.correct(candidateId, seen, correction, without);
    void decide('correct', seen, send, correction, extent());
  };
  const reassign = (userId: string) => {
    if (version) void decide('reassign', version, () => service.reassign(candidateId, version, userId));
  };
  const dismiss = () => {
    if (version) void decide('dismiss', version, () => service.dismiss(candidateId, version));
  };
  const loadAgain = () => void load().then(() => setEnded(count => count + 1));

  const chooseReviewer = async () => {
    if (!host.pickReviewer) return;
    try {
      const userId = await host.pickReviewer();
      if (userId && mounted.current) reassign(userId);
    } catch {
      console.warn('[reviewQueue.picker] the person picker could not be opened');
      if (mounted.current) setNotice({ intent: 'error', text: PICKER_FAILED_TEXT, timeline: false, rightLink: false });
    }
  };

  /** Sends the refused call again, naming exactly the ids shown. */
  const recordAgain = (again: Pending) => {
    const ids = again.ids.length > 0 ? again.ids : null;
    if (again.decision === 'confirm') confirm(ids, again.version);
    else if (again.correction) correct({ ...again.correction, knownActionEventIds: ids }, again.version);
  };

  /** The events named for a correction go with the values they were named for. */
  const forgetCorrectionEvents = () => setPending(current => (current?.decision === 'correct' ? null : current));

  const startCorrection = () => {
    if (!card) return;
    setDraft(draftOf(card));
    forgetCorrectionEvents();
    setFormFocus(count => count + 1);
  };

  const openCorrection = () => {
    if (!card || !draft) startCorrection();
    else if (draftStillFits(draft, card)) setFormFocus(count => count + 1);
    else if (isTyped(draft)) setAsking('restart');
    else startCorrection();
  };

  const dropCorrection = () => {
    setDraft(null);
    forgetCorrectionEvents();
    setClosed(count => count + 1);
  };

  const answerYes = () => {
    const question = asking;
    setAsking(null);
    if (question === 'dismiss') dismiss();
    else if (question === 'close') dropCorrection();
    else if (question === 'restart') startCorrection();
  };

  if (!card) {
    if (!loadFailure) return <Spinner size="small" label="Reading the suggestion..." />;
    return (
      <MessageBar intent={loadFailure.status === 404 ? 'info' : 'error'}>
        <MessageBarBody>{readFailureText(loadFailure)}</MessageBarBody>
        {loadFailure.status !== 404 ? (
          <Button size="small" onClick={loadAgain}>
            Try again
          </Button>
        ) : null}
      </MessageBar>
    );
  }

  const { candidate } = card;
  const open = candidate.status === 'open';
  const finishing = candidate.status === 'finishing';
  const stopped = (open || finishing) && card.stopReason ? stoppedCard(card.stopReason, open) : null;
  const confirmAgain = finishing && stopped?.confirmAgain === true;
  /** True when this card would offer a decision, given a version. */
  const decidable = open || confirmAgain;
  const formOpen = draft !== null;
  const withheld = hasWithheld(card);
  const saving = busy || draftSaving;
  const blocked = saving || stale;
  const confirmReasons = [withheld ? reasonId : null, formOpen ? formReasonId : null, tasksOff ? previewStateId : null]
    .filter(Boolean)
    .join(' ');
  const confirmOff = blocked || withheld || formOpen || tasksOff;
  /** "Record another one" repeats a call: a confirm like any confirm, a correction only while its values still fit the card. */
  const recordOff =
    pending?.decision === 'correct'
      ? blocked || withheld || tasksOff || !draft || !draftStillFits(draft, card)
      : confirmOff;
  const question = asked.current ? QUESTIONS[asked.current] : null;
  const reasons = bandReasonTexts(candidate.bandReasons);
  const status = statusLabel(candidate.status);
  /** A refusal that the card as it is explains is not worth another try; one of a card that has moved on is, with the card. */
  const refused = tasks.failure?.status ?? null;
  const retryTasks =
    refused === 409 || refused === 404
      ? () => void load().then(() => tasks.readAgain())
      : refused === null || refused === 401 || refused >= 500
        ? () => tasks.readAgain()
        : undefined;
  const openRight = host.openRecord ? () => host.openRecord?.('sprk_ipright', candidate.rightId) : null;

  return (
    <article className={styles.root} aria-label="Review card" data-testid="docket-review-card">
      <header className={styles.header}>
        <div className={styles.line}>
          <Text as="h2" size={500} weight="semibold">
            {typeName ?? candidate.actionTypeCode}
          </Text>
          <Badge appearance="filled" color={candidate.band === 'red' ? 'danger' : 'warning'} shape="rounded">
            {bandLabel(candidate.band)}
          </Badge>
          {status && !finishing ? (
            <Badge appearance="outline" color="informative" shape="rounded">
              {status}
            </Badge>
          ) : null}
        </div>
        <div className={styles.line}>
          <Text>{rightName ?? 'IP right'}</Text>
          {openRight ? (
            <Button size="small" onClick={openRight}>
              {OPEN_RIGHT_LABEL}
            </Button>
          ) : null}
        </div>
        <Text className={styles.meta}>
          {[
            candidate.actionTypeCode,
            `Office date ${candidate.officeDate}`,
            candidate.receivedOn ? `Received ${candidate.receivedOn}` : null,
            ageLabel(candidate.ageDays),
            candidate.channels.map(channelLabel).join(', '),
          ]
            .filter(Boolean)
            .join(' · ')}
        </Text>
        {reasons.length > 0 ? (
          <ul className={styles.plainList} aria-label="Why it is red">
            {reasons.map(reason => (
              <li key={reason}>
                <Text>{reason}</Text>
              </li>
            ))}
          </ul>
        ) : null}
        {card.reviewerState === 'assigned' ? (
          <Text data-testid="docket-review-reviewer">
            {ownerName ? `Reviewer: ${ownerName}` : REVIEWER_ASSIGNED_TEXT}
          </Text>
        ) : card.reviewerState === 'unknown' ? (
          <Text data-testid="docket-review-reviewer">{REVIEWER_UNKNOWN_TEXT}</Text>
        ) : candidate.needsOwner ? (
          <Text data-testid="docket-review-reviewer" weight="semibold">
            {NEEDS_REVIEWER_TEXT}
          </Text>
        ) : null}
        {card.method !== null || card.confidence !== null ? (
          <Text className={styles.meta} data-testid="docket-review-method">
            {[
              card.method !== null ? `Recognised by: ${methodLabel(card.method)}` : null,
              card.confidence !== null ? `Confidence: ${confidenceLabel(card.confidence)}` : null,
            ]
              .filter(Boolean)
              .join(' · ')}
          </Text>
        ) : null}
      </header>

      {finishing ? (
        <MessageBar intent={stopped ? 'warning' : 'info'}>
          <MessageBarBody>{stopped ? stopped.text : FINISHING_TEXT}</MessageBarBody>
        </MessageBar>
      ) : null}

      <CardSource card={card} openRecord={host.openRecord} />
      <CardFacts card={card} />
      <CardPlan
        card={card}
        names={names}
        tasks={tasks}
        stateId={previewStateId}
        failureText={
          tasks.failure
            ? // Gone after it was there: that is said, because cleared Tasks can't be sent any more.
              (previewFailureText(tasks.failure) ?? (tasks.preview ? readFailureText(tasks.failure) : null))
            : null
        }
        onRetry={retryTasks}
        disabled={blocked}
        missingAt={missingAt}
        focusOn={reasonFocus}
      />

      {draft ? (
        <DocketReviewCardCorrection
          draft={draft}
          editable={open && !withheld && version !== null && draftStillFits(draft, card)}
          busy={blocked || tasksOff}
          saving={saving}
          focusKey={formFocus}
          onChange={next => {
            setDraft(next);
            forgetCorrectionEvents();
          }}
          onSubmit={() => {
            const correction = correctionOf(draft);
            if (correction) correct(correction);
          }}
          onClose={() => {
            if (isTyped(draft)) setAsking('close');
            else dropCorrection();
          }}
        />
      ) : null}

      <div className={styles.footer}>
        {/* Always in the page, so that a new sentence is announced. */}
        <div ref={noticeRef} tabIndex={-1} role="status" data-testid="docket-review-notice">
          {notice ? (
            <MessageBar intent={notice.intent}>
              <MessageBarBody>{notice.text}</MessageBarBody>
            </MessageBar>
          ) : null}
        </div>
        {notice?.timeline && host.openTimeline ? (
          <div>
            <Button onClick={() => host.openTimeline?.(candidate.rightId)}>{OPEN_TIMELINE_LABEL}</Button>
          </div>
        ) : null}
        {notice?.rightLink && openRight ? (
          <div>
            <Button onClick={openRight}>{OPEN_RIGHT_LABEL}</Button>
          </div>
        ) : null}
        {/* A suggestion that is gone is not said a second time: there is nothing to load again. */}
        {loadFailure && !(loadFailure.status === 404 && readFailureText(loadFailure) === notice?.text) ? (
          <MessageBar intent="error">
            <MessageBarBody>{readFailureText(loadFailure)}</MessageBarBody>
            <Button size="small" onClick={loadAgain}>
              Load again
            </Button>
          </MessageBar>
        ) : null}

        {/* Next to the decisions, so that it is seen where one is taken, also after the card was read again. */}
        {open && stopped ? (
          <MessageBar intent="warning">
            <MessageBarBody>{stopped.text}</MessageBarBody>
          </MessageBar>
        ) : null}

        {pending && decidable && version ? (
          <div data-testid="docket-review-existing">
            {pending.ids.length > 0 ? (
              <ul className={styles.plainList} aria-label="Events already on the right">
                {pending.ids.map(id => (
                  <EventRow key={id} eventId={id} host={host} />
                ))}
              </ul>
            ) : null}
            <Button
              disabledFocusable={recordOff}
              aria-describedby={pending.decision === 'confirm' && confirmReasons ? confirmReasons : undefined}
              onClick={() => recordAgain(pending)}
            >
              {pending.ids.length > 0 ? RECORD_ANOTHER_LABEL : RECORD_LABEL}
            </Button>
          </div>
        ) : null}

        {(open || finishing) && withheld ? (
          <Text id={reasonId} data-testid="docket-review-withheld">
            {WITHHELD_DECISION_TEXT}
          </Text>
        ) : null}
        {decidable && version && formOpen ? (
          <Text id={formReasonId} data-testid="docket-review-form-open">
            {CLOSE_CORRECTION_FIRST_TEXT}
          </Text>
        ) : null}
        {decidable && !version ? <Text data-testid="docket-review-undecidable">{UNDECIDABLE_TEXT}</Text> : null}

        {open && version ? (
          <div className={styles.actions} role="group" aria-label="Decisions">
            {pending?.decision !== 'confirm' ? (
              <Button
                appearance="primary"
                disabledFocusable={confirmOff}
                aria-describedby={confirmReasons || undefined}
                onClick={() => confirm(null)}
              >
                {CONFIRM_LABEL}
              </Button>
            ) : null}
            <Button
              ref={correctRef}
              disabledFocusable={blocked || withheld}
              aria-describedby={withheld ? reasonId : undefined}
              onClick={openCorrection}
            >
              {CORRECT_LABEL}
            </Button>
            {currentUserId && ownerId?.toLowerCase() !== currentUserId.toLowerCase() ? (
              <Button disabledFocusable={blocked} onClick={() => reassign(currentUserId)}>
                {ASSIGN_TO_ME_LABEL}
              </Button>
            ) : null}
            {host.pickReviewer ? (
              <Button disabledFocusable={blocked} onClick={() => void chooseReviewer()}>
                {CHOOSE_REVIEWER_LABEL}
              </Button>
            ) : null}
            <Button disabledFocusable={blocked} onClick={() => setAsking('dismiss')}>
              {DISMISS_LABEL}
            </Button>
          </div>
        ) : null}

        {confirmAgain && version && pending?.decision !== 'confirm' ? (
          <div className={styles.actions}>
            <Button
              disabledFocusable={confirmOff}
              aria-describedby={confirmReasons || undefined}
              onClick={() => confirm(null)}
            >
              {CONFIRM_AGAIN_LABEL}
            </Button>
          </div>
        ) : null}
        {saving ? <Spinner size="tiny" label="Saving..." /> : null}
      </div>

      {question ? (
        <ConfirmModal
          open={asking !== null}
          onClose={() => setAsking(null)}
          onConfirm={answerYes}
          title={question.title}
          message={question.message}
          confirmLabel={question.yes}
          cancelLabel={question.no}
          destructive={question.destructive}
        />
      ) : null}
    </article>
  );
};
