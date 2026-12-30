/**
 * DecisionItemWizard - ONE item in the decision wizard: a `WizardShell` (modal mode, inside `SprkModal`) whose steps are built
 * from the plan: What was found, one step per action in plan order, Next steps, Confirm. The consumer is thin on purpose:
 * the engine is WizardShell, the Next-step cards are FollowOnGrid, and every behaviour here is data-driven (a step per plan
 * action, an exclusion read from the plan's `excludes`), never a switch on a rule, lane or shape.
 *
 * How the stock engine is used (no second engine, no wrapper Dialog):
 *  - **Next takes, Skip leaves out.** The shell's own Skip marks a step 'skipped' (the dashed ring, opt-in `showSkippedSteps`,
 *    D-69) and Next marks it 'completed'. `ShellSync` reads those statuses and records the decision in the draft.
 *  - **Excludes remove later steps.** Taking an action removes the steps it excludes (`removeDynamicStep`); un-taking brings
 *    them back at their plan position (`addDynamicStep` with one canonical order covering every step).
 *  - **Dynamic steps keep no stale closures.** A step added dynamically keeps the config it was added with, so step contents
 *    are components that read the draft from context and `canAdvance` predicates read through refs.
 *  - **Nothing is written here.** Confirm's primary button calls `onRecord`, which posts the one review (task 043).
 *
 * A closed item (opened closed, or just recorded) is read-only: the same steps show what was sent, the footer is
 * Back / Next / Next open item, and the status bar sits above every step.
 *
 * ONE dialog for the whole session (task 165): this component stays mounted from launch to close and is never keyed by the
 * item. While an item loads, or could not be read, the same `WizardShell` shows a single Loading / Unavailable step; when the
 * item is ready, when the host moves to another item and when an item is recorded, `resetKey` starts the shell's step state
 * over IN PLACE. The `SprkModal` is therefore never unmounted and remounted (no close-and-reopen).
 */

import * as React from 'react';
import { Button, MessageBar, MessageBarBody, Spinner, Text, makeStyles, tokens } from '@fluentui/react-components';
import { AddCircleRegular, CheckmarkCircleFilled } from '@fluentui/react-icons';
import { WizardShell } from '../Wizard/WizardShell';
import type { IWizardShellHandle, IWizardStepConfig, IWizardSuccessConfig } from '../Wizard/wizardShellTypes';
import type { SprkModalNav } from '../SprkModal/SprkModal.types';
import type { FollowOnCardConfig } from '../WizardFollowOns/followOnTypes';
import { followOnStepId } from '../WizardFollowOns/followOnTypes';
import { StatusBar } from '../ConsoleKit/StatusBar';
import { resolveConsoleState } from '../ConsoleKit/consoleStatus';
import { composeIssueLine } from '../Worklist/composeIssueLine';
import {
  actionScope,
  clearDecision,
  hasDismissalPath,
  isDismissal,
  nextScope,
  reviewReady,
  stepValid,
  visibleActions,
  withDecision,
} from './decisionDraft';
import type { Decision, ItemDraft, StepScope } from './decisionDraft';
import { DecisionItemContext } from './decisionItemContext';
import { canRecordWithoutSending, leftOpenDetail, leftOpenNote, needsSendChoice } from './decisionRecording';
import { createdNextStepLabels, nextStepsNotShown, recordWarnings, wizardTitle } from './decisionDisplay';
import type {
  DecisionItemContextValue,
  DecisionLookup,
  DecisionOpenLookupForItem,
  DecisionClaimState,
} from './decisionItemContext';
import type {
  DecisionSendChoice,
  DecisionCommitFailure,
  DecisionCommitResult,
  DecisionOpenRecord,
  DecisionPlan,
  DecisionResolution,
  DecisionWizardItem,
  SuppressionStatus,
} from './decisionWizardTypes';
import { ActionStepView } from './steps/ActionStepView';
import { ConfirmStep } from './steps/ConfirmStep';
import { FoundStep } from './steps/FoundStep';
import { NextStepsStep } from './steps/NextStepsStep';

/**
 * How long the Confirm step must have been showing before it can record, for a host that asks for the guard (`confirmGuardMs`). A
 * double click on Next at the last action step would otherwise record: Next and Record decision are the same button, so the second
 * click lands on Record before the user has seen Confirm (NFR-06). A pointer double click and a held Enter are both over well inside
 * this; a person who reads the step is not slowed (the guard ends before they could have read it).
 */
export const CONFIRM_GUARD_MS = 500;

const FOUND = 'found';
const NEXT = 'next';
const CONFIRM = 'confirm';
const ACTION_PREFIX = 'action:';
const FOLLOW_ON_PREFIX = 'followon-';

const actionStepId = (code: string): string => `${ACTION_PREFIX}${code}`;

/** The scope a step's decision is kept under, or null for a step that holds no decision. */
function scopeOfStep(stepId: string): StepScope | null {
  if (stepId.startsWith(ACTION_PREFIX)) return actionScope(stepId.slice(ACTION_PREFIX.length));
  if (stepId.startsWith(FOLLOW_ON_PREFIX)) return nextScope(stepId.slice(FOLLOW_ON_PREFIX.length));
  return null;
}

/**
 * A closed item that a person decided has a record to replay; one that closed itself (superseded, cleared) does not. A decided
 * item whose record was not supplied (`steps` absent: the worklist's closed sets, task 059, come from the Signal read route, which
 * does not return the record) has nothing to replay either, and replaying it would show every action as Skipped.
 */
export function hasRecordedDecision(resolution: DecisionResolution | null | undefined): boolean {
  return (
    (resolution?.resolutionType === 'Acted' || resolution?.resolutionType === 'Dismissed') && resolution.steps != null
  );
}

/** Everything the wizard needs about ONE item once it has loaded. */
export interface DecisionItemReady {
  item: DecisionWizardItem;
  plan: DecisionPlan;
  suppression: SuppressionStatus | null;
  suppressionFailed: boolean;
  draft: ItemDraft;
  onDraftChange: (change: (draft: ItemDraft) => ItemDraft) => void;
  /** Present when the item is closed: opened closed, or just recorded (then `justRecorded`). */
  resolution: DecisionResolution | null;
  justRecorded: boolean;
  failure: DecisionCommitFailure | null;
  /**
   * The Failed (or unanswered) attempt that pins the review, while there is one: its id may not change and the route has seen
   * its content, so the steps are read-only until the attempt is repeated or the wizard is closed. `resumable` of THIS failure,
   * not of the latest answer, decides whether the next try resumes it.
   */
  pinnedFailure: DecisionCommitFailure | null;
  /** Items the wizard knows are closed (recorded here, resolved by Also resolve, or opened closed). */
  closedIds: ReadonlySet<string>;
  /** The route's 200 answer for the item just recorded, for its warnings and per-item states. */
  recordResult: DecisionCommitResult | null;
  /** True while the request is in flight. */
  recording: boolean;
  /**
   * Post the one review. Resolves when the attempt is over (recorded or failed); never rejects. `choice` answers an earlier
   * attempt whose inquiry email may have been sent (task 191, D-223); without it such an attempt is not posted.
   */
  onRecord: (choice?: DecisionSendChoice) => Promise<void>;
  lookup: DecisionLookup | null;
  /** The host's side-pane lookup with the item's core already filled in (D-182); null keeps the inline type-ahead. */
  openLookup?: DecisionOpenLookupForItem | null;
  /** The host's open-record-in-a-modal (D-182); absent: the subject is plain text. */
  openRecord?: DecisionOpenRecord | null;
  /** Other open items left in the browse list after this one closed; null when unknown. */
  openItemsLeft: number | null;
  /** Go to the next open item; undefined when there is none. */
  onNextOpenItem?: () => void;
  /** Optional seam (FR-15): Confirm shows an optional "because" box. Absent or false: none, as before. */
  collectBecause?: boolean;
  /** Optional seam: What was found offers "Open in Spaarke" on an evidence line that names a record (needs `openRecord`). Absent or false: none, as before. */
  evidenceLinks?: boolean;
  /** The item's claim prerequisite from its plan (task 025). Absent or null: none, as before. */
  claim?: DecisionClaimState | null;
}

/** What the dialog shows for the current item: its steps once loaded, else a single Loading / Unavailable step. */
export type DecisionItemView =
  | { status: 'loading' }
  | { status: 'error'; message: string; onRetry: () => void }
  | { status: 'ready'; ready: DecisionItemReady };

export interface DecisionItemWizardProps {
  /** The item the dialog is about (the Signal id); with the view's state it keys the shell's in-place reset. */
  itemId: string;
  view: DecisionItemView;
  nav?: SprkModalNav;
  /** Close the wizard (the host runs its discard check first). */
  onClose: () => void;
  uiScale?: number;
  today: Date;
  /**
   * Optional seam: render in the page, with no modal envelope (the shell's `embedded` mode), for a host whose frame cannot hold a
   * dialog (the MCP widget's master-detail fallback). Absent or false: the SprkModal wizard, as before.
   */
  embedded?: boolean;
  /** Optional seam: the modal wizard opens maximized (restorable). Ignored when `embedded`. Absent or false: the wizard size, as before. */
  defaultMaximized?: boolean;
  /**
   * Optional seam: the Confirm step cannot record until it has been showing this many milliseconds (see `CONFIRM_GUARD_MS`), and keyboard
   * focus moves onto it when it appears, so a held Enter or a second tap on the button that brought the user here records nothing.
   * Absent or 0: no guard, as before. A fake timer drives it in tests.
   */
  confirmGuardMs?: number;
  /**
   * Optional seam: do not draw the shell's own title bar (and its Close), for an `embedded` host whose frame already carries the title
   * (ADR-050: a wizard under platform chrome). Pass-through to `WizardShell`'s `hideTitle`. Absent or false: the title bar, as before.
   * A host that hides it supplies its own way out through `contentHeader`.
   */
  hideTitle?: boolean;
  /**
   * Optional seam: content drawn above the shell, in the host's own layout (for a host that hid the title bar and needs a way back). It
   * is given the title the title bar would show (`title`, the one value the shell is given) and the wizard's close (`requestClose`, the
   * same path as the title bar's Close: the host's discard check runs first). Absent: nothing is drawn, as before. For an `embedded` host
   * only: it is drawn outside the shell, so under a modal host it would sit outside the dialog frame.
   */
  contentHeader?: (context: DecisionContentHeaderContext) => React.ReactNode;
}

/** What `contentHeader` is given. */
export interface DecisionContentHeaderContext {
  /** The text the shell's title bar would show for the item now showing. */
  title: string;
  /** Close the wizard through the discard check (a no-op while a request is out). */
  requestClose: () => void;
}

const useStyles = makeStyles({
  // The Confirm step is a programmatic focus target (not a tab stop), so it shows no focus ring of its own.
  confirmFocus: { outlineStyle: 'none' },
  center: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    rowGap: tokens.spacingVerticalM,
    padding: tokens.spacingVerticalXXL,
  },
});

const LOADING = 'loading';
const noDraftChange = (): void => undefined;

interface SyncPlan {
  readOnly: boolean;
  desiredKey: string;
  desiredIds: string[];
  canonicalOrder: string[];
  makeConfig: (stepId: string) => IWizardStepConfig | null;
  update: (change: (draft: ItemDraft) => ItemDraft) => void;
}

/**
 * Keeps the shell's step list equal to the desired list, and records Next / Skip as taken / skipped. Rendered inside every
 * step's content; it renders nothing. All state comes from a ref because a dynamic step's closure is as old as the click that
 * added it.
 */
const ShellSync: React.FC<{ handle: IWizardShellHandle; syncRef: React.MutableRefObject<SyncPlan> }> = ({
  handle,
  syncRef,
}) => {
  const key = syncRef.current.desiredKey;
  const steps = handle.state.steps;

  // Next takes, Skip leaves out: read the status of every step the user has left.
  React.useEffect(() => {
    const sync = syncRef.current;
    if (sync.readOnly) return;
    const changes: Array<[StepScope, Decision]> = [];
    for (const step of steps) {
      const scope = scopeOfStep(step.id);
      if (!scope) continue;
      if (step.status === 'completed') changes.push([scope, 'taken']);
      else if (step.status === 'skipped') changes.push([scope, 'skipped']);
    }
    if (changes.length > 0)
      sync.update(d => changes.reduce((acc, [scope, decision]) => withDecision(acc, scope, decision), d));
  }, [steps, syncRef]);

  // Excludes and Next-step cards: add and remove steps until the shell matches the plan of this review.
  React.useEffect(() => {
    const sync = syncRef.current;
    const have = new Set(handle.state.steps.map(s => s.id));
    const current = handle.state.steps[handle.state.currentStepIndex]?.id;
    const want = new Set(sync.desiredIds);
    // Only steps this component manages are ever removed.
    const remove = [...have].filter(
      id => !want.has(id) && (id.startsWith(ACTION_PREFIX) || id.startsWith(FOLLOW_ON_PREFIX) || id === NEXT)
    );
    // The steps that are not being viewed go first: one action can exclude several later steps, and removing the step being
    // viewed steps the shell back, so it must be the last removal.
    for (const id of remove.filter(x => x !== current)) handle.removeDynamicStep(id);
    if (current && remove.includes(current)) {
      // Next on an action that excludes the step after it has already moved the shell onto that step. Removing the step being
      // viewed steps the shell back one, so go forward again, onto what follows it.
      handle.removeDynamicStep(current);
      handle.nextStep();
    }
    // A step an exclusion removed has not been decided (it will be asked again if the exclusion lifts).
    if (!sync.readOnly) {
      for (const id of remove) {
        const scope = scopeOfStep(id);
        if (scope) sync.update(d => clearDecision(d, scope));
      }
    }
    for (const id of sync.desiredIds) {
      if (have.has(id)) continue;
      const config = sync.makeConfig(id);
      if (config) handle.addDynamicStep(config, sync.canonicalOrder);
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps -- `key` stands for the desired list; `steps` for the shell's list
  }, [key, steps]);

  return null;
};

/**
 * Wraps the Confirm step's content. While it is mounted (the step is showing) and a guard is asked for, the step cannot record until
 * `guardMs` has passed, and keyboard focus is on the step, not on the button that brought the user here (the button is the same node
 * as Record decision, so a held Enter would otherwise reach it). Layout effect: the guard is up before the browser can deliver another
 * event. Without a guard it adds no behaviour (a plain wrapper).
 * `choiceShown` is true while the footer offers the send-choice buttons (Send again, Record without sending, Retry recording): the
 * guard is armed again when they appear, so a click aimed at the button they replace (or the second click of a double click) cannot land on them.
 */
const ConfirmArrival: React.FC<{
  guardMs: number;
  choiceShown: boolean;
  setReady: (ready: boolean) => void;
  children: React.ReactNode;
}> = ({ guardMs, choiceShown, setReady, children }) => {
  const styles = useStyles();
  const ref = React.useRef<HTMLDivElement>(null);
  const guarded = guardMs > 0;
  React.useLayoutEffect(() => {
    if (!guarded) return undefined;
    setReady(false);
    ref.current?.focus({ preventScroll: true });
    const timer = window.setTimeout(() => setReady(true), guardMs);
    return () => {
      window.clearTimeout(timer);
      setReady(true);
    };
  }, [guarded, guardMs, choiceShown, setReady]);
  return (
    <div ref={ref} tabIndex={guarded ? -1 : undefined} className={guarded ? styles.confirmFocus : undefined}>
      {children}
    </div>
  );
};

export const DecisionItemWizard: React.FC<DecisionItemWizardProps> = ({
  itemId,
  view,
  nav,
  onClose,
  uiScale,
  today,
  embedded,
  defaultMaximized,
  confirmGuardMs,
  hideTitle,
  contentHeader,
}) => {
  const styles = useStyles();
  const ready = view.status === 'ready' ? view.ready : null;
  const plan = ready?.plan ?? null;
  const draft = ready?.draft ?? null;
  const resolution = ready?.resolution ?? null;
  const justRecorded = ready?.justRecorded ?? false;
  const failure = ready?.failure ?? null;
  const pinnedFailure = ready?.pinnedFailure ?? null;
  const readOnly = resolution != null;
  const locked = pinnedFailure != null && !readOnly;
  const replayable = readOnly && hasRecordedDecision(resolution);

  // What the dialog is showing, as one string: a change starts the shell's step state over in place (WizardShell `resetKey`).
  // Loading, an unreadable item, a ready item, and that item once recorded (it reopens on its Confirm step, and the steps it
  // listed while being decided can differ from the steps a closed item lists) each get their own.
  const resetKey = ready ? `${itemId}${justRecorded ? ':recorded' : ''}` : `${itemId}:${view.status}`;

  // A just-recorded item shows the finish screen, as the other wizards do; "Review decision" there goes back to the read-only
  // steps. Kept per `resetKey`, so the next item recorded starts on its finish screen. (The same item recorded a second time in
  // one dialog would keep the same key and stay on the steps; a recorded item has no Record button, so that does not happen.)
  const [reviewingKey, setReviewingKey] = React.useState<string | null>(null);
  const reviewing = reviewingKey === resetKey;

  // Latest values for predicates and effects that outlive a render (dynamic steps keep their first closure). Kept from the
  // last ready render: the predicates are only reached from a ready item's steps.
  const latest = React.useRef<DecisionItemReady | null>(ready);
  if (ready) latest.current = ready;

  // The Confirm guard (optional seam): false while the step has not been showing long enough. Read through a ref, like `latest`.
  const [confirmReady, setConfirmReady] = React.useState(true);
  const confirmReadyRef = React.useRef(true);
  confirmReadyRef.current = confirmReady;
  // No guard on a closed item (nothing to record), and none unless the host asked for one. A ref: the step's content keeps the closure it was added with.
  const guardMsRef = React.useRef(0);
  guardMsRef.current = readOnly ? 0 : (confirmGuardMs ?? 0);
  // True while the footer offers the send-choice buttons; the step's content keeps its first closure, so this too is read through a ref.
  const choiceShownRef = React.useRef(false);

  // The draft updater of every item this dialog has shown, by item id. A field hands `update` to an async path (the side-pane
  // lookup), and that pick can come back after the person moved on: `update` is bound to the item it was rendered for, so the
  // pick lands in that item's draft, never in the item that is current when it returns (and is not lost while that one loads).
  const updaters = React.useRef(new Map<string, (change: (d: ItemDraft) => ItemDraft) => void>());
  if (ready) updaters.current.set(itemId, ready.onDraftChange);
  const update = React.useMemo(
    () => (change: (d: ItemDraft) => ItemDraft) => (updaters.current.get(itemId) ?? noDraftChange)(change),
    [itemId]
  );

  const shellRef = React.useRef<IWizardShellHandle>(null);
  const syncRef = React.useRef<SyncPlan>(null as unknown as SyncPlan);

  // ---- The step list -------------------------------------------------------------------------------
  const nextSteps = plan?.nextSteps ?? [];
  const followOnCount = resolution?.followOns?.length ?? 0;
  // A record given without its Next steps (#4478) keeps the step, which says they are not shown.
  const showNext = readOnly ? followOnCount > 0 || nextStepsNotShown(resolution, plan) != null : nextSteps.length > 0;

  const canonicalOrder = React.useMemo(
    () =>
      plan
        ? [
            FOUND,
            ...plan.actions.map(a => actionStepId(a.code)),
            NEXT,
            ...plan.nextSteps.map(n => followOnStepId(n.code)),
            CONFIRM,
          ]
        : [],
    [plan]
  );

  const desiredIds: string[] = [FOUND];
  if (plan && draft && (!readOnly || replayable)) {
    const actions = readOnly ? plan.actions : visibleActions(plan, draft);
    for (const a of actions) desiredIds.push(actionStepId(a.code));
    if (showNext) desiredIds.push(NEXT);
    if (!readOnly) for (const code of draft.nextSelected) desiredIds.push(followOnStepId(code));
    desiredIds.push(CONFIRM);
  }
  const lastStepId = desiredIds[desiredIds.length - 1];

  const cards: FollowOnCardConfig[] = React.useMemo(
    () =>
      (plan?.nextSteps ?? []).map(n => ({
        id: n.code,
        label: n.label,
        icon: <AddCircleRegular />,
        description: n.effectLines[0] ?? '',
        renderStep: (handle: IWizardShellHandle) => (
          <>
            <ShellSync handle={handle} syncRef={syncRef} />
            <ActionStepView kind="next" code={n.code} />
          </>
        ),
        canAdvance: () => {
          const l = latest.current;
          return l ? stepValid(n, l.draft, nextScope(n.code)) : false;
        },
        isSkippable: true,
      })),
    [plan?.nextSteps]
  );

  const makeConfig = React.useCallback(
    (stepId: string): IWizardStepConfig | null => {
      if (!plan) return null;
      if (stepId === FOUND) {
        return {
          id: FOUND,
          label: 'What was found',
          // The claim prerequisite (task 025): the item's actions are not reachable until the plan says the caller holds the claim.
          // No prerequisite: always true, as before.
          canAdvance: () => {
            const claim = latest.current?.claim;
            return !claim || claim.satisfied;
          },
          renderContent: handle => (
            <>
              <ShellSync handle={handle} syncRef={syncRef} />
              <FoundStep />
            </>
          ),
        };
      }
      if (stepId === NEXT) {
        return {
          id: NEXT,
          label: 'Next steps',
          canAdvance: () => true,
          renderContent: handle => (
            <>
              <ShellSync handle={handle} syncRef={syncRef} />
              <NextStepsStep handle={handle} cards={cards} canonicalOrder={canonicalOrder} />
            </>
          ),
        };
      }
      if (stepId === CONFIRM) {
        return {
          id: CONFIRM,
          label: 'Confirm',
          canAdvance: () => {
            const l = latest.current;
            if (!l || l.resolution || l.recording) return false;
            if (!confirmReadyRef.current) return false;
            // A message went out and the first attempt cannot be resumed: the owner decides, not another click (task 043).
            const pinned = l.pinnedFailure ?? l.failure;
            if (pinned?.sentButNotRecorded && !pinned.resumable) return false;
            // Task 191 (D-223): the inquiry email may have been sent; only one of the two choices in the footer goes on.
            if (needsSendChoice(pinned)) return false;
            return reviewReady(l.plan, l.draft);
          },
          renderContent: handle => (
            <>
              <ShellSync handle={handle} syncRef={syncRef} />
              <ConfirmArrival
                guardMs={guardMsRef.current}
                choiceShown={choiceShownRef.current}
                setReady={setConfirmReady}
              >
                <ConfirmStep />
              </ConfirmArrival>
            </>
          ),
        };
      }
      if (stepId.startsWith(ACTION_PREFIX)) {
        const code = stepId.slice(ACTION_PREFIX.length);
        const action = plan.actions.find(a => a.code === code);
        if (!action) return null;
        return {
          id: stepId,
          label: action.label,
          isSkippable: true,
          // A recorded decision replays with the action the person left out still marked skipped (dashed), not ticked.
          settledSkipped: replayable && resolution.steps?.find(s => s.code === code)?.taken !== true,
          canAdvance: () => {
            const l = latest.current;
            return l ? (l.resolution ? true : stepValid(action, l.draft, actionScope(code))) : false;
          },
          renderContent: handle => (
            <>
              <ShellSync handle={handle} syncRef={syncRef} />
              <ActionStepView kind="action" code={code} />
            </>
          ),
        };
      }
      if (stepId.startsWith(FOLLOW_ON_PREFIX)) {
        const card = cards.find(c => followOnStepId(c.id) === stepId);
        return card
          ? {
              id: stepId,
              label: card.stepLabel ?? card.label,
              canAdvance: card.canAdvance ?? (() => true),
              isSkippable: card.isSkippable,
              renderContent: card.renderStep,
            }
          : null;
      }
      return null;
    },
    [plan, cards, canonicalOrder, replayable, resolution]
  );

  syncRef.current = {
    readOnly,
    desiredKey: desiredIds.join('|'),
    desiredIds,
    canonicalOrder,
    makeConfig,
    update,
  };

  // The base steps of the shell: every step this item can have. The shell builds its list from these once, on mount; the
  // reconciler in `ShellSync` then removes what a draft excludes.
  const baseIds = React.useMemo(() => {
    const ids = [FOUND];
    if (plan && (!readOnly || replayable)) {
      for (const a of plan.actions) ids.push(actionStepId(a.code));
      if (showNext) ids.push(NEXT);
      ids.push(CONFIRM);
    }
    return ids;
    // eslint-disable-next-line react-hooks/exhaustive-deps -- base steps are fixed for what the dialog shows (`resetKey`)
  }, [resetKey]);
  const pendingStep: IWizardStepConfig = {
    id: LOADING,
    label: view.status === 'error' ? 'Unavailable' : 'Loading',
    canAdvance: () => false,
    renderContent: () =>
      view.status === 'error' ? (
        <div className={styles.center} data-testid="item-error">
          <MessageBar intent="error">
            <MessageBarBody>{view.message}</MessageBarBody>
          </MessageBar>
          <Button appearance="primary" onClick={view.onRetry}>
            Try again
          </Button>
        </div>
      ) : (
        <div className={styles.center} data-testid="item-loading">
          <Spinner size="small" />
          <Text>Loading the decision...</Text>
        </div>
      ),
  };
  const stepConfigs = ready
    ? baseIds.map(id => makeConfig(id)).filter((c): c is IWizardStepConfig => c !== null)
    : [pendingStep];

  // ---- Focus moves to the status bar when an item is recorded in place ---------------------------------
  const statusBarRef = React.useRef<HTMLDivElement>(null);
  React.useEffect(() => {
    if (justRecorded) statusBarRef.current?.focus();
  }, [justRecorded, resetKey]);

  const title = ready ? wizardTitle(composeIssueLine(ready.item.row, today).headline, ready.item.core) : 'Decision';
  // A plan with no dismissal reasons has no dismissal path (task 019, A): its Record button never says "Dismiss and record".
  const dismissal = plan && draft ? isDismissal(plan, draft) && hasDismissalPath(plan) : false;

  const statusBar = resolution ? (
    <StatusBar
      ref={statusBarRef}
      state={resolution.leftOpen ? 'Open' : resolveConsoleState(resolution.resolutionType, resolution.recordClass)}
      note={resolution.leftOpen ? (resolution.note ?? leftOpenNote(resolution.steps)) : undefined}
      recordId={resolution.recordNumber ?? undefined}
      recordClass={resolution.recordClass ?? undefined}
      decidedBy={resolution.decidedByName}
      decidedOn={resolution.decidedOn}
      recorded={justRecorded}
      reason={resolution.reason}
      supersededBy={resolution.supersededBy}
      openItemsLeft={justRecorded ? (ready?.openItemsLeft ?? null) : null}
    />
  ) : undefined;

  // Null while the item loads: the Provider stays in the tree either way so the shell below never changes position.
  const contextValue: DecisionItemContextValue | null = ready
    ? {
        item: ready.item,
        plan: ready.plan,
        suppression: ready.suppression,
        suppressionFailed: ready.suppressionFailed,
        draft: ready.draft,
        update,
        resolution,
        justRecorded,
        failure,
        locked,
        lockedBy: locked ? pinnedFailure : null,
        closedIds: ready.closedIds,
        recordResult: ready.recordResult,
        lookup: ready.lookup,
        openLookup: ready.openLookup ?? null,
        openRecord: ready.openRecord ?? null,
        openItemsLeft: ready.openItemsLeft,
        today,
        collectBecause: ready.collectBecause,
        evidenceLinks: ready.evidenceLinks,
        claim: ready.claim ?? null,
      }
    : null;

  const baseLabel = dismissal ? 'Dismiss and record' : 'Record decision';
  const finishLabel = (pinnedFailure ?? failure)?.resumable
    ? 'Retry recording'
    : failure?.httpStatus === 0
      ? 'Try again'
      : baseLabel;

  // The in-flight / after-success guard (#1386 K3): the shell leaves Finish enabled with stayOpenOnFinish and no success
  // screen, so the request itself is single-flight (parent) and the button is disabled by `canAdvance` while it runs and
  // once the item is closed.
  const onRecord = ready?.onRecord;
  const onFinish = React.useCallback(async () => {
    await onRecord?.();
  }, [onRecord]);
  const onNextOpenItem = ready?.onNextOpenItem;
  // Task 191 (D-223): the earlier attempt's inquiry email may have been sent. Confirm offers exactly two ways on: send it again,
  // or record the decision without sending. Never a plain retry.
  const choiceRequired = !readOnly && needsSendChoice(pinnedFailure ?? failure);
  // Task 191 fix round 2: an inquiry that did NOT go out (it may fail the same way on every retry, e.g. a mailbox that may not send)
  // can also be recorded without sending, next to Retry recording, so the item is never stuck.
  const notSentOffer = !readOnly && !choiceRequired && canRecordWithoutSending(pinnedFailure ?? failure);
  const recording = ready?.recording ?? false;
  choiceShownRef.current = choiceRequired || notSentOffer;
  const choose = React.useCallback(
    (choice: DecisionSendChoice) => {
      void onRecord?.(choice);
    },
    [onRecord]
  );

  // ---- The finish screen (owner 2026-12-05: "same as others with finish screen", "follow same pattern") -----------------
  // Shown in place of the steps once the item is recorded here, in the other wizards' success-screen pattern (Create Matter,
  // Project, Event, Work Assignment): "<thing> recorded" (+ "with warnings"), one sentence naming the item in brand colour that
  // ends "See details below." when there are warnings, short notes below it (here: the next steps created, owner "Yes, list
  // them"), and the warnings in the success screen's own warnings section. The status bar stays above it (the shell's slot).
  const recordResult = ready?.recordResult ?? null;
  const finishScreen: IWizardSuccessConfig | null =
    ready && plan && justRecorded && resolution && !reviewing
      ? (() => {
          const warnings = recordWarnings(recordResult);
          const hasWarnings = warnings.length > 0;
          const dismissed = resolution.resolutionType === 'Dismissed';
          const outcome = dismissed
            ? 'has been dismissed'
            : resolution.leftOpen
              ? 'has been decided'
              : 'has been decided and closed';
          const created = createdNextStepLabels(resolution.followOns, plan.nextSteps);
          return {
            icon: <CheckmarkCircleFilled fontSize={64} style={{ color: tokens.colorPaletteGreenForeground1 }} />,
            title: `${dismissed ? 'Dismissal' : 'Decision'} recorded${hasWarnings ? ' with warnings' : ''}`,
            body: (
              <div data-testid="decision-finish">
                <Text size={300} style={{ color: tokens.colorNeutralForeground2 }}>
                  <span style={{ color: tokens.colorBrandForeground1, fontWeight: 600 }}>&ldquo;{title}&rdquo;</span>{' '}
                  {outcome}
                  {hasWarnings ? ', with warnings. See details below.' : '.'}
                </Text>
                {resolution.leftOpen ? (
                  <Text block size={300} style={{ color: tokens.colorNeutralForeground2 }}>
                    {leftOpenDetail(resolution.steps)}
                  </Text>
                ) : null}
                {created.length > 0 ? (
                  <Text
                    block
                    size={300}
                    style={{ color: tokens.colorNeutralForeground2 }}
                    data-testid="finish-next-steps"
                  >
                    Next steps created: {created.join(', ')}.
                  </Text>
                ) : null}
              </div>
            ),
            warnings,
            // Right-aligned like the others: the way on is primary, then the secondary ways out.
            actions: (
              <>
                {onNextOpenItem ? (
                  <Button appearance="primary" onClick={onNextOpenItem}>
                    Next open item
                  </Button>
                ) : (
                  <Button appearance="primary" onClick={onClose} data-testid="decision-done">
                    Done
                  </Button>
                )}
                {replayable ? (
                  <Button appearance="secondary" onClick={() => setReviewingKey(resetKey)}>
                    Review decision
                  </Button>
                ) : null}
                {onNextOpenItem ? (
                  <Button appearance="secondary" onClick={onClose}>
                    Close
                  </Button>
                ) : null}
              </>
            ),
          };
        })()
      : null;

  return (
    <DecisionItemContext.Provider value={contextValue}>
      {contentHeader ? contentHeader({ title, requestClose: onClose }) : null}
      <WizardShell
        ref={shellRef}
        open
        title={title}
        steps={stepConfigs}
        initialStepId={readOnly ? lastStepId : undefined}
        resetKey={resetKey}
        successScreen={finishScreen}
        onClose={onClose}
        onFinish={onFinish}
        finishLabel={ready ? finishLabel : undefined}
        finishingLabel="Recording..."
        stayOpenOnFinish
        showSkippedSteps
        dismiss="explicit"
        uiScale={uiScale}
        embedded={embedded}
        hideTitle={hideTitle}
        defaultMaximized={defaultMaximized}
        nav={nav}
        statusBar={statusBar}
        footer={
          ready && (choiceRequired || notSentOffer)
            ? context => ({
                end: context.isLastStep ? (
                  <>
                    {!context.isFirstStep ? (
                      <Button appearance="secondary" onClick={context.goBack} disabled={recording}>
                        Back
                      </Button>
                    ) : null}
                    <Button
                      appearance="secondary"
                      onClick={() => choose('record-without-sending')}
                      disabled={recording || !confirmReady}
                      data-testid="record-without-sending"
                    >
                      Record without sending
                    </Button>
                    {choiceRequired ? (
                      <Button
                        appearance="primary"
                        onClick={() => choose('send-again')}
                        disabled={recording || !confirmReady}
                        data-testid="send-again"
                      >
                        Send again
                      </Button>
                    ) : (
                      <Button
                        appearance="primary"
                        onClick={() => void onRecord?.()}
                        disabled={recording || !confirmReady}
                        data-testid="retry-recording"
                      >
                        Retry recording
                      </Button>
                    )}
                  </>
                ) : undefined,
              })
            : ready && readOnly
              ? context => ({
                  // A recorded (or already decided) item is done: like the other wizards' finish screens, the footer
                  // ends in a primary Close. When there is another open item to move on to, that is the primary
                  // action and Close stays a secondary button at the start.
                  start: onNextOpenItem ? (
                    <Button appearance="secondary" onClick={context.close}>
                      Close
                    </Button>
                  ) : undefined,
                  end: (
                    <>
                      {!context.isFirstStep ? (
                        <Button appearance="secondary" onClick={context.goBack}>
                          Back
                        </Button>
                      ) : null}
                      {!context.isLastStep ? (
                        <Button appearance="secondary" onClick={context.goNext}>
                          Next
                        </Button>
                      ) : null}
                      {onNextOpenItem ? (
                        <Button appearance="primary" onClick={onNextOpenItem}>
                          Next open item
                        </Button>
                      ) : (
                        <Button appearance="primary" onClick={context.close} data-testid="decision-done-close">
                          Close
                        </Button>
                      )}
                    </>
                  ),
                })
              : undefined
        }
      />
    </DecisionItemContext.Provider>
  );
};
