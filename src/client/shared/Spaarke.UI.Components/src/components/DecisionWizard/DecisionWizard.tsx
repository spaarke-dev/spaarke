/**
 * DecisionWizard - the decision wizard: one WizardShell consumer for every Decide and Do decision, made and replayed in one
 * place (spaarke-ontology-platform-r1 task 058; D-17, D-23, D-26).
 *
 * This component is the BROWSE and RECORD layer around `DecisionItemWizard`:
 *  - **Browse** walks the list the wizard was opened from ("N of M" in the modal header), no wrap. Each item keeps its own
 *    draft while the wizard is open, so what was typed on one item is still there when the user comes back.
 *  - **Nothing is written by the wizard itself.** Record decision posts ONE review, with a client-generated review id, to the
 *    commit route (task 043) through `service.commit`, once: the request is single-flight, so a double click sends one.
 *  - **Closing** with unrecorded choices on ANY item opens a nested "Discard and close / Keep deciding" check. Escape and the
 *    backdrop never close (the shell's `dismiss: 'explicit'`); a host may opt Escape in with `closeOnEscape` (same check).
 *  - **Recording flips the item to read-only in place**: the status bar takes focus, "Next open item" moves on.
 *
 * Item data (sentence, evidence, other open items, the record of a closed item) comes from the host's `loadItem`: the Signal
 * read route is task 038 and the record read is task 045, so neither exists to call yet. Steps come from the plan route
 * (task 036); the dismissal count from task 034.
 *
 * Context-agnostic (ADR-012): fetch and lookups are injected. Fluent v9 tokens only (ADR-021). React 16/17-safe.
 */

import * as React from 'react';
import { ConfirmModal } from '../SprkModal/presets/ConfirmModal';
import type { SprkModalNav } from '../SprkModal/SprkModal.types';
import { DecisionItemWizard, hasRecordedDecision } from './DecisionItemWizard';
import type { DecisionItemView, DecisionItemWizardProps } from './DecisionItemWizard';
import { buildReview, draftFromReview, emptyDraft, hasUnrecordedChoices, newReviewId } from './decisionDraft';
import type { ItemDraft } from './decisionDraft';
import type { DecisionLookup, DecisionOpenLookupForItem } from './decisionItemContext';
import {
  canRecordWithoutSending,
  closesSignal,
  failureKeepsReview,
  isFailedOutcome,
  needsSendChoice,
  resolutionFromRecord,
  reviewKey,
} from './decisionRecording';
import { withTemplatedDefaults } from './templatedDrafts';
import { DecisionCommitError } from './decisionWizardTypes';
import type {
  DecisionCommitFailure,
  DecisionCommitResult,
  DecisionItemLoader,
  DecisionLookupSearch,
  DecisionOpenLookup,
  DecisionOpenRecord,
  DecisionPlan,
  DecisionResolution,
  DecisionReview,
  DecisionSendChoice,
  DecisionWizardItem,
  DecisionWizardService,
  SuppressionStatus,
} from './decisionWizardTypes';

export interface DecisionWizardProps {
  /** The Signal ids the wizard was opened from, in the order shown (the worklist's visible list). */
  itemIds: readonly string[];
  /** The item to open on. */
  startItemId: string;
  service: DecisionWizardService;
  /** The host's reader for one item (the Signal read route, task 038, and the record read, task 045). */
  loadItem: DecisionItemLoader;
  /** Searches for Lookup / Person fields. Absent: those fields say they cannot be searched. */
  lookup?: DecisionLookupSearch;
  /**
   * The host's side-pane lookup (`Xrm.Utility.lookupObjects` through `INavigationService.openLookup`, D-182). Present: every
   * Person / Lookup field opens it (or, when it lists `supportedEntities`, every field on a listed table; the rest keep the
   * inline type-ahead). Absent: those fields keep the inline type-ahead over `lookup`.
   */
  openLookup?: DecisionOpenLookup;
  /** The host's open-record-in-a-modal (`INavigationService.openRecordModal`, D-182). Absent: the subject is plain text. */
  openRecord?: DecisionOpenRecord;
  /** Close the wizard. Called only after the discard check (or when nothing is unrecorded). */
  onClose: () => void;
  /** Raised after an item was recorded, so the host can refresh its worklist. */
  onRecorded?: (event: { signalId: string; alsoResolved: readonly string[]; result: DecisionCommitResult }) => void;
  /** Raised after a claim made in the wizard was answered (claimed or refused): the item's claim may have changed, so the host refreshes
   *  its worklist (task 025). */
  onClaimChanged?: (event: { signalId: string }) => void;
  /** The `--sprk-ui-scale` factor the host passes to `scaleTheme`. */
  uiScale?: number;
  /** "Now" for ages and due states; tests inject a fixed date. */
  today?: Date;
  /** Optional seam (FR-15): Confirm shows an optional "because" box and the review carries it. Absent or false: none, as before. */
  collectBecause?: boolean;
  /**
   * Optional seam: What was found offers "Open in Spaarke" on each evidence line that names a record, through `openRecord`. Absent or
   * false: no evidence line is a link, as before (the Console).
   */
  evidenceLinks?: boolean;
  /** Optional seam: render in the page with no modal envelope (a frame too small for a dialog). Absent or false: the modal wizard. */
  embedded?: boolean;
  /** Optional seam: the modal wizard opens maximized (restorable). Ignored when `embedded`. Absent or false: the wizard size. */
  defaultMaximized?: boolean;
  /**
   * Optional seam: the Confirm step cannot record until it has been showing this long (`CONFIRM_GUARD_MS`), so a double click on Next
   * at the last action step cannot record a decision the user has not seen (NFR-06). Absent or 0: no guard, as before.
   */
  confirmGuardMs?: number;
  /**
   * Optional seam: Escape closes the wizard (through the same discard check as Close), in the modal and embedded forms alike. Absent
   * or false: Escape never closes it (the shell's explicit dismissal), as before.
   */
  closeOnEscape?: boolean;
  /**
   * Optional seam: with `embedded`, do not draw the wizard's own title bar and Close, for a host whose frame already carries the title
   * (ADR-050). Absent or false: the title bar, as before (the Console, the Copilot widget). A host that hides it supplies its own way
   * out through `contentHeader`, which closes through the same discard check.
   */
  hideTitle?: boolean;
  /**
   * Optional seam: content drawn above the wizard, given the title the title bar would show and `requestClose` (the discard check,
   * then `onClose`). For a host that hid the title bar and needs a way back. Absent: nothing, as before.
   */
  contentHeader?: DecisionItemWizardProps['contentHeader'];
}

type Loaded =
  | { status: 'loading' }
  | { status: 'error'; message: string }
  | {
      status: 'ready';
      item: DecisionWizardItem;
      plan: DecisionPlan;
      suppression: SuppressionStatus | null;
      suppressionFailed: boolean;
    };

interface Recorded {
  result: DecisionCommitResult;
  resolution: DecisionResolution;
}

/** The plan of an item that closed without a person deciding it (superseded, cleared): there is nothing to replay. */
function emptyPlan(item: DecisionWizardItem): DecisionPlan {
  return {
    signalId: item.row.signalId,
    lane: item.row.lane,
    policyVersionId: '',
    actions: [],
    nextSteps: [],
    dismissalReasons: [],
  };
}

const errorMessage = (err: unknown, fallback: string): string =>
  err instanceof Error && err.message ? err.message : fallback;

export const DecisionWizard: React.FC<DecisionWizardProps> = ({
  itemIds,
  startItemId,
  service,
  loadItem,
  lookup,
  openLookup,
  openRecord,
  onClose,
  onRecorded,
  onClaimChanged,
  uiScale,
  today: todayProp,
  collectBecause,
  evidenceLinks,
  embedded,
  defaultMaximized,
  confirmGuardMs,
  closeOnEscape,
  hideTitle,
  contentHeader,
}) => {
  const today = React.useMemo(() => todayProp ?? new Date(), [todayProp]);

  const [index, setIndex] = React.useState(() => Math.max(0, itemIds.indexOf(startItemId)));
  const [loaded, setLoaded] = React.useState<Partial<Record<string, Loaded>>>({});
  const [drafts, setDrafts] = React.useState<Partial<Record<string, ItemDraft>>>({});
  const [recorded, setRecorded] = React.useState<Partial<Record<string, Recorded>>>({});
  const [failures, setFailures] = React.useState<Partial<Record<string, DecisionCommitFailure>>>({});
  const [pinned, setPinned] = React.useState<Partial<Record<string, DecisionCommitFailure>>>({});
  const [recording, setRecording] = React.useState<string | null>(null);
  const [alsoClosed, setAlsoClosed] = React.useState<readonly string[]>([]);
  const [confirmClose, setConfirmClose] = React.useState(false);

  const currentId = itemIds[index] ?? startItemId;

  // Everything an async path needs, read at call time.
  const live = React.useRef({ service, loadItem, loaded, drafts, failures, recorded, onRecorded, onClaimChanged });
  live.current = { service, loadItem, loaded, drafts, failures, recorded, onRecorded, onClaimChanged };
  const recordingRef = React.useRef<string | null>(null);
  // Per item: the review a failed attempt posted. Once a failure keeps the review id it is PINNED: the id never changes again,
  // the review cannot be edited, and `pinning` is the Failed outcome whose `resumable` decides `retry`. `posted` is the review
  // itself when it came from the server (an unfinished review the plan read returned, task 191 fix round 1): it is posted back
  // exactly as stored, so its content is the content the route holds.
  const attempts = React.useRef<
    Partial<
      Record<
        string,
        {
          key: string;
          pinned: boolean;
          pinning: DecisionCommitFailure | null;
          sent: ItemDraft | null;
          posted?: DecisionReview;
          /** Fix round 2: the item the stored review is posted to (its primary), when it was opened from another item. */
          postTo?: string;
        }
      >
    >
  >({});
  const closedNow = React.useRef<(id: string) => boolean>(() => false);
  const mounted = React.useRef(true);
  React.useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  // ---- Loading one item ---------------------------------------------------------------------------
  const loadOne = React.useCallback(async (id: string) => {
    setLoaded(prev => ({ ...prev, [id]: { status: 'loading' } }));
    try {
      const loadedItem = await live.current.loadItem(id);
      const decided = hasRecordedDecision(loadedItem.resolution);
      const open = !loadedItem.resolution;
      // Every item's plan is read (task 191 fix round 1): a closed item the person did not decide may hold their UNFINISHED
      // decision (the budget-revision trigger closes the Signal after the revision lands), which the plan read returns.
      const [plan, suppression] = await Promise.all([
        live.current.service.getPlan(id).catch(err => {
          // A decided item replays from its record; without the plan it still shows the record, the status bar and the
          // fact snapshot, just no per-action steps. An open item needs the plan to be decided at all.
          if (open) throw err;
          return emptyPlan(loadedItem);
        }),
        open
          ? live.current.service.getSuppression(id).then(
              s => ({ s, failed: false }),
              () => ({ s: null, failed: true })
            )
          : Promise.resolve({ s: null, failed: false }),
      ]);
      if (!mounted.current) return;
      // Task 191 fix round 1 (criterion 134): the person's unfinished review of this item is RESUMED, never started over (a new
      // review id would run its landed writes again; the route refuses one anyway). The item is open for them until it is
      // finished, also when the system closed it meanwhile: finishing it re-closes the Signal with the decision.
      const unfinished = !decided ? (plan.unfinished ?? null) : null;
      const item = unfinished ? { ...loadedItem, resolution: null } : loadedItem;
      if (unfinished && !attempts.current[id]?.pinned) {
        const shown = draftFromReview(plan, unfinished.review);
        attempts.current[id] = {
          key: reviewKey(unfinished.review),
          pinned: true,
          pinning: unfinished.failure,
          sent: shown,
          posted: unfinished.review,
          postTo: unfinished.signalId,
        };
        setDrafts(prev => ({ ...prev, [id]: shown }));
        setPinned(prev => ({ ...prev, [id]: unfinished.failure }));
        setFailures(prev => ({ ...prev, [id]: unfinished.failure }));
      }
      setLoaded(prev => ({
        ...prev,
        [id]: { status: 'ready', item, plan, suppression: suppression.s, suppressionFailed: suppression.failed },
      }));
      if (open || unfinished) {
        setDrafts(prev =>
          prev[id] ? prev : { ...prev, [id]: withTemplatedDefaults(emptyDraft(newReviewId()), plan, item) }
        );
      }
    } catch (err) {
      if (!mounted.current) return;
      setLoaded(prev => ({
        ...prev,
        [id]: { status: 'error', message: errorMessage(err, 'This item could not be loaded.') },
      }));
    }
  }, []);

  React.useEffect(() => {
    if (!live.current.loaded[currentId]) void loadOne(currentId);
  }, [currentId, loadOne]);

  // ---- Drafts ------------------------------------------------------------------------------------------
  const updateDraft = React.useCallback((id: string, change: (d: ItemDraft) => ItemDraft) => {
    // A pinned review is read-only: any change would be a different decision under an id the route has already seen.
    if (attempts.current[id]?.pinned) return;
    setDrafts(prev => (prev[id] ? { ...prev, [id]: change(prev[id]) } : prev));
  }, []);

  // ---- Record: the ONE write, single-flight --------------------------------------------------------------
  const record = React.useCallback(
    async (id: string, choice?: DecisionSendChoice) => {
      if (recordingRef.current) return; // a second click while a request is out sends nothing
      const l = live.current.loaded[id];
      const draft = live.current.drafts[id];
      if (!l || l.status !== 'ready' || !draft || live.current.recorded[id]) return;
      recordingRef.current = id;
      setRecording(id);

      const previous = attempts.current[id];
      const isPinned = previous?.pinned === true;
      // `retry` resumes the Failed first attempt; it comes from the failure that pinned the review, not from the latest answer
      // (a refusal after it says nothing about whether the first attempt can be resumed).
      const retry = isPinned && previous.pinning?.resumable === true;
      // A pinned review is posted exactly as first sent (items that closed since were already dropped from it).
      let sendDraft = isPinned && previous.sent ? previous.sent : draft;
      if (!isPinned) {
        // Items that closed since they were ticked are not asked for again.
        const stillOpen = draft.alsoResolve.filter(x => !closedNow.current(x));
        if (stillOpen.length !== draft.alsoResolve.length) sendDraft = { ...draft, alsoResolve: stillOpen };
      }
      // A review the server returned as unfinished is posted back exactly as it stored it (task 191 fix round 1).
      let review: DecisionReview =
        isPinned && previous.posted
          ? { ...previous.posted, ...(retry ? { retry: true } : {}) }
          : buildReview(l.plan, sendDraft, { retry });
      // Task 191 (D-223): the inquiry email of the pinned attempt may have been sent; the person's choice goes on the same POST.
      // Without a choice such a retry would only get the stored failure back, so it is not sent at all.
      if (retry && needsSendChoice(previous.pinning)) {
        if (!choice) {
          recordingRef.current = null;
          setRecording(null);
          return;
        }
        review = { ...review, sendChoice: choice };
      } else if (retry && choice && canRecordWithoutSending(previous.pinning)) {
        // Fix round 2: an inquiry that was not sent may be recorded without sending (or retried) on the same POST.
        review = { ...review, sendChoice: choice };
      }
      // An edit after a plain refusal (nothing stored) is a different decision and gets its own review id. A pinned review
      // is never edited and never changes id: a new id would run the steps that already landed again.
      if (previous && !isPinned && previous.key !== reviewKey(review)) {
        sendDraft = { ...sendDraft, reviewId: newReviewId() };
        review = buildReview(l.plan, sendDraft, { retry: false });
        updateDraft(id, d => ({ ...d, reviewId: sendDraft.reviewId }));
      }

      try {
        const result = await live.current.service.commit(isPinned && previous.postTo ? previous.postTo : id, review);
        if (!mounted.current) return;
        const resolution = resolutionFromRecord(l.plan, l.item, sendDraft, review, result, new Date());
        delete attempts.current[id];
        setRecorded(prev => ({ ...prev, [id]: { result, resolution } }));
        setPinned(prev => {
          if (!(id in prev)) return prev;
          const next = { ...prev };
          delete next[id];
          return next;
        });
        setFailures(prev => {
          if (!(id in prev)) return prev;
          const next = { ...prev };
          delete next[id];
          return next;
        });
        // Only what the route says it closed (Acted or Dismissed) counts as closed here; an item it left open stays open.
        // Fix round 2: a review finished from one of its "also resolve" items was posted to its primary item, which it closes too;
        // the item it was opened from is this one (recorded above), never one of the others.
        const target = isPinned && previous.postTo ? previous.postTo : id;
        const covered = target !== id ? [target, ...(review.alsoResolve ?? [])] : (review.alsoResolve ?? []);
        const also = covered.filter(x => x !== id && closesSignal(result, x));
        if (also.length > 0) {
          setAlsoClosed(prev => [...prev, ...also.filter(x => !prev.includes(x))]);
          // Their cached copies are open; a later visit must read them again.
          setLoaded(prev => {
            const next = { ...prev };
            for (const x of also) delete next[x];
            return next;
          });
        }
        live.current.onRecorded?.({ signalId: id, alsoResolved: also, result });
      } catch (err) {
        if (!mounted.current) return;
        const failure =
          err instanceof DecisionCommitError
            ? err.failure
            : ({
                httpStatus: 0,
                title: 'The decision may not have been recorded',
                detail: errorMessage(err, 'The request could not be completed.'),
                landed: [],
                possiblyLanded: [],
                steps: [],
                recordMayExist: false,
                sentButNotRecorded: false,
                resumable: false,
                replayed: false,
              } as DecisionCommitFailure);
        const keeps = failureKeepsReview(failure);
        const prior = attempts.current[id];
        const wasPinned = prior?.pinned === true;
        // The first failure that keeps the id pins the review. After that only a new Failed outcome replaces the failure that
        // decides `retry`; a refusal or an in-progress answer leaves it alone.
        const pinning = keeps && (!wasPinned || isFailedOutcome(failure)) ? failure : (prior?.pinning ?? null);
        const isNowPinned = keeps || wasPinned;
        attempts.current[id] = {
          key: wasPinned ? prior.key : reviewKey(review),
          pinned: isNowPinned,
          pinning,
          sent: wasPinned ? (prior.sent ?? sendDraft) : sendDraft,
          posted: wasPinned ? prior.posted : undefined,
          postTo: wasPinned ? prior.postTo : undefined,
        };
        setFailures(prev => ({ ...prev, [id]: failure }));
        setPinned(prev => {
          const shown = attempts.current[id]?.pinning;
          if (!isNowPinned || !shown) return prev;
          return prev[id] === shown ? prev : { ...prev, [id]: shown };
        });
      } finally {
        recordingRef.current = null;
        if (mounted.current) setRecording(null);
      }
    },
    [updateDraft]
  );

  // ---- The claim prerequisite (task 025) -----------------------------------------------------------------
  // The plan says whether the caller holds the claim (`prerequisites`, kind `claim`); the wizard never decides that itself. Per item:
  // whether the call is in flight and the last refusal. Single-flight per item: a second click while it is out sends nothing. After a
  // claim, successful or refused, the plan is READ AGAIN from the server (in place: the dialog does not go back to Loading and keeps its
  // step) so the prerequisite is re-read, never assumed.
  const [claimStates, setClaimStates] = React.useState<
    Partial<Record<string, { running: boolean; failure: string | null }>>
  >({});
  const claiming = React.useRef(new Set<string>());
  const runClaim = React.useCallback(async (id: string) => {
    const svc = live.current.service;
    if (!svc.claim || claiming.current.has(id)) return;
    claiming.current.add(id);
    setClaimStates(prev => ({ ...prev, [id]: { running: true, failure: null } }));
    let failure: string | null = null;
    try {
      const answer = await svc.claim(id);
      // Claimed or refused, the host's lists may now be stale (a refusal usually means someone else holds it): tell the host.
      try {
        live.current.onClaimChanged?.({ signalId: id });
      } catch {
        // A host callback never breaks the claim.
      }
      // After ANY answer the plan is read again: a refusal usually means what the dialog showed was stale (someone else holds it now,
      // or the caller's access changed), so the prerequisite is re-read rather than left offering a Claim that just failed.
      let refreshed = true;
      try {
        const plan = await svc.getPlan(id);
        if (mounted.current) {
          setLoaded(prev => {
            const l = prev[id];
            return l?.status === 'ready'
              ? { ...prev, [id]: { ...l, plan: { ...l.plan, prerequisites: plan.prerequisites } } }
              : prev;
          });
        }
      } catch {
        refreshed = false;
      }
      if (!answer.ok) failure = answer.message;
      else if (!refreshed)
        failure = 'This item was claimed, but it could not be refreshed. Close it and open it again.';
    } catch {
      // The service never throws; a double that does is a plain failure (its text is not shown: it may name a record).
      failure = 'The item could not be claimed right now. Try again.';
    }
    claiming.current.delete(id);
    if (!mounted.current) return;
    setClaimStates(prev => ({ ...prev, [id]: { running: false, failure } }));
  }, []);

  // ---- What is closed, what is open --------------------------------------------------------------------
  const isClosed = React.useCallback(
    (id: string): boolean => {
      const r = recorded[id];
      // Recorded, but the route left the item open (an inquiry was sent: Acknowledged, linked to the record).
      if (r) return !r.resolution.leftOpen;
      if (alsoClosed.includes(id)) return true;
      const l = loaded[id];
      return l?.status === 'ready' && l.item.resolution != null;
    },
    [recorded, alsoClosed, loaded]
  );
  closedNow.current = isClosed;
  const closedIds = React.useMemo(() => new Set(itemIds.filter(isClosed)), [itemIds, isClosed]);

  const openItemsLeft = itemIds.filter(id => id !== currentId && !isClosed(id)).length;
  const nextOpenIndex = (() => {
    for (let i = index + 1; i < itemIds.length; i++) if (!isClosed(itemIds[i])) return i;
    for (let i = 0; i < index; i++) if (!isClosed(itemIds[i])) return i;
    return -1;
  })();

  // ---- Close with the discard check ------------------------------------------------------------------
  const hasUnrecorded = Object.entries(drafts).some(
    ([id, d]) => d !== undefined && !recorded[id] && !alsoClosed.includes(id) && hasUnrecordedChoices(d)
  );
  // Task 191: a pinned attempt that landed writes is an unfinished decision, not choices that write nothing when discarded.
  const unfinishedWrites = Object.values(pinned).some(f => f !== undefined && f.landed.length > 0);
  const requestClose = React.useCallback(() => {
    if (recordingRef.current) return;
    if (hasUnrecorded) setConfirmClose(true);
    else onClose();
  }, [hasUnrecorded, onClose]);

  // ---- Browse -----------------------------------------------------------------------------------------------
  const nav: SprkModalNav = {
    index,
    total: itemIds.length,
    onNavigate: dir => setIndex(i => Math.min(itemIds.length - 1, Math.max(0, i + (dir === 'next' ? 1 : -1)))),
    // Browsing keeps every draft; it only waits for a request in flight.
    onBeforeNavigate: () => recordingRef.current === null,
  };

  const state = loaded[currentId];
  // Stable per item and host search: a lookup field re-runs its search whenever this function changes identity.
  const readyItem = state?.status === 'ready' ? state.item : null;
  const itemLookup = React.useMemo<DecisionLookup | null>(
    () =>
      lookup && readyItem
        ? Object.assign(
            (req: Parameters<DecisionLookup>[0]) =>
              lookup({
                ...req,
                core: readyItem.core
                  ? { recordType: readyItem.core.recordType, recordId: readyItem.core.recordId }
                  : null,
                signalId: readyItem.row.signalId,
              }),
            // The host's optional seams (`minChars`, `failureText`) ride along; absent, the fields behave as they always did.
            { minChars: lookup.minChars, failureText: lookup.failureText }
          )
        : null,
    [lookup, readyItem]
  );
  const itemOpenLookup = React.useMemo<DecisionOpenLookupForItem | null>(
    () =>
      openLookup && readyItem
        ? Object.assign(
            (req: Parameters<DecisionOpenLookupForItem>[0]) =>
              openLookup({
                ...req,
                core: readyItem.core
                  ? { recordType: readyItem.core.recordType, recordId: readyItem.core.recordId }
                  : null,
              }),
            { supportedEntities: openLookup.supportedEntities }
          )
        : null,
    [openLookup, readyItem]
  );
  const draft = drafts[currentId];
  const done = recorded[currentId];

  // ONE dialog for the whole session (task 165): `DecisionItemWizard` is always mounted, with no key. What changes with the item
  // (loading, an error and Try again, ready, another item, recorded) is its `view`; it starts the shell's steps over in place.
  let view: DecisionItemView;
  if (state?.status === 'ready' && (draft || state.item.resolution)) {
    const resolution = done?.resolution ?? state.item.resolution ?? null;
    // The claim prerequisite applies to an OPEN item only. A review already pinned by a failed attempt is past it (it was claimed then).
    // Only the `claim` kind is read: any other kind is ignored as if it were absent (the set is closed, and the server may add kinds).
    const prerequisite = state.plan.prerequisites?.find(p => p.kind === 'claim');
    const stepState = claimStates[currentId];
    const claimState =
      prerequisite && !resolution
        ? {
            satisfied: prerequisite.satisfied === true || pinned[currentId] != null,
            claimedByName: prerequisite.claimedByName?.trim() || null,
            // A name implies a holder too (a server that names but does not flag is still read as "held by someone else").
            claimedByOther: prerequisite.claimedByOther === true || !!prerequisite.claimedByName?.trim(),
            // The host can claim AND the server found this caller able to (a reader outside the owning team is never offered Claim).
            canClaim: typeof service.claim === 'function' && prerequisite.canClaim === true,
            callerCanClaim: prerequisite.canClaim === true,
            running: stepState?.running ?? false,
            failure: stepState?.failure ?? null,
            run: () => void runClaim(currentId),
          }
        : null;
    view = {
      status: 'ready',
      ready: {
        item: state.item,
        plan: state.plan,
        suppression: state.suppression,
        suppressionFailed: state.suppressionFailed,
        draft: draft ?? emptyDraft(currentId),
        onDraftChange: change => updateDraft(currentId, change),
        resolution,
        justRecorded: done != null,
        failure: failures[currentId] ?? null,
        pinnedFailure: pinned[currentId] ?? null,
        closedIds,
        recordResult: done?.result ?? null,
        recording: recording === currentId,
        onRecord: (choice?: DecisionSendChoice) => record(currentId, choice),
        lookup: itemLookup,
        openLookup: itemOpenLookup,
        openRecord: openRecord ?? null,
        openItemsLeft,
        onNextOpenItem: nextOpenIndex >= 0 ? () => setIndex(nextOpenIndex) : undefined,
        collectBecause,
        evidenceLinks,
        claim: claimState,
      },
    };
  } else if (state?.status === 'error') {
    view = { status: 'error', message: state.message, onRetry: () => void loadOne(currentId) };
  } else {
    view = { status: 'loading' };
  }

  const body = (
    <DecisionItemWizard
      itemId={currentId}
      view={view}
      nav={nav}
      onClose={requestClose}
      uiScale={uiScale}
      today={today}
      embedded={embedded}
      defaultMaximized={defaultMaximized}
      confirmGuardMs={confirmGuardMs}
      hideTitle={hideTitle}
      contentHeader={contentHeader}
    />
  );

  // Escape (optional seam). A React event reaches here through the modal's portal. It is taken in the capture phase, before the
  // dialog surface sees it (which would only swallow it: the shell's dismissal is explicit). A control that has its own list or menu
  // open keeps its Escape (it closes that, not the wizard), and nothing is closed while a request is out (`requestClose`).
  const onEscape = (e: React.KeyboardEvent<HTMLDivElement>): void => {
    if (e.key !== 'Escape') return;
    if (
      e.target instanceof Element &&
      e.target.closest('[data-results-open="true"],[aria-expanded="true"],[role="listbox"],[role="menu"]')
    )
      return;
    e.stopPropagation();
    requestClose();
  };

  return (
    <>
      {closeOnEscape ? (
        // eslint-disable-next-line jsx-a11y/no-static-element-interactions -- listens for Escape from the wizard's own controls
        <div style={{ display: 'contents' }} onKeyDownCapture={onEscape}>
          {body}
        </div>
      ) : (
        body
      )}
      {/* Mounted only while asked: a closed Fluent dialog left mounted marks the open wizard surface aria-hidden. */}
      {confirmClose && (
        <ConfirmModal
          open={confirmClose}
          onClose={() => setConfirmClose(false)}
          onConfirm={() => {
            setConfirmClose(false);
            onClose();
          }}
          title="Discard unrecorded choices?"
          message={
            unfinishedWrites
              ? 'An earlier attempt to record a decision already carried out part of it. Closing now leaves it unfinished: what was carried out stands, and the decision is not recorded.'
              : 'Some choices have not been recorded. Closing now discards them, and nothing is written.'
          }
          confirmLabel="Discard and close"
          cancelLabel="Keep deciding"
          destructive
          uiScale={uiScale}
        />
      )}
    </>
  );
};

DecisionWizard.displayName = 'DecisionWizard';
