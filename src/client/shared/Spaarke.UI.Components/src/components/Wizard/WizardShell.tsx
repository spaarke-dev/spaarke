/**
 * WizardShell.tsx
 *
 * Generic, domain-free wizard engine — and the wizard preset of the canonical modal shell
 * (ADR-050 as amended 2026-10-07, D-26).
 *
 * Two render modes, one engine:
 *
 *   Modal (default, `embedded={false}`) — renders INSIDE `SprkModal`, which owns the
 *   envelope, header (‹ N of M › nav · title · maximize · ×), body and footer slots:
 *     SprkModal size={size ?? 'wizard'} dismiss={dismiss ?? 'explicit'} uiScale nav
 *               [nonBlocking yieldToSidePane — opt-in, a host lookup pane in the same document; task 194]
 *       footerStart = Cancel + footerLeftExtra       footer = [spinner] [step actions] Skip · Back · Next/Finish
 *       body        = WizardStepper sidebar | statusBar + error bar + step content / success screen
 *
 *   Embedded (`embedded`) — no envelope; fills its host (workspace tab, full page, or a Code Page
 *   under `navigateTo` platform chrome with `hideTitle`). Its markup is UNCHANGED by the re-base
 *   (locked by the characterization snapshot, ontology task 056).
 *
 * The shell handles:
 *   - Navigation state via useReducer (wizardShellReducer), incl. 'skipped' steps
 *   - Dynamic step insertion/removal via imperative handle
 *   - Finish flow with async onFinish, error display, success screen, optional stay-open
 *     While `onFinish` runs the header ‹ ›, ×, Escape, backdrop and Cancel are held. Known limit: `onFinish` is not cancellable, so a
 *     promise that never settles leaves no way out of the wizard (the host must make `onFinish` time out).
 *   - Footer button logic, with an optional footer override
 *
 * Domain-specific content is injected via IWizardStepConfig.renderContent
 * callbacks. The shell has ZERO domain imports.
 *
 * Constraints:
 *   - Fluent v9 only, semantic tokens only — ZERO hardcoded colors (ADR-021)
 *   - React 16/17-safe (PCF consumers) — no React 18-only APIs
 *   - No domain-specific imports
 *
 * History: task 080 (spaarke-modal-system) aligned the header/footer TOKENS to SprkModal; ontology
 * task 056 replaced the shell's own Fluent `Dialog` with SprkModal itself (P2) — intended UAT changes:
 * Escape / backdrop no longer close a wizard (dismiss 'explicit'), the old `resize: both` surface is
 * gone, and the header title is SprkModal's `aria-labelledby` span.
 */

import * as React from 'react';
import {
  Button,
  MessageBar,
  MessageBarBody,
  Text,
  Spinner,
  makeStyles,
  mergeClasses,
  messageBarClassNames,
  tokens,
} from '@fluentui/react-components';

import { ModalWindowControls } from '../ModalWindowControls';
import { SprkModal } from '../SprkModal/SprkModal';
import { thinScrollbarDescendantStyle, thinScrollbarStyle } from '../../theme/scrollbar';
import type { SprkModalNav } from '../SprkModal/SprkModal.types';
import { WizardStepper } from './WizardStepper';
import { WizardSuccessScreen } from './WizardSuccessScreen';
import { wizardShellReducer, buildInitialShellState } from './wizardShellReducer';
import type {
  IWizardShellProps,
  IWizardShellHandle,
  IWizardStepConfig,
  IWizardSuccessConfig,
  IWizardFooterContext,
} from './wizardShellTypes';

// ---------------------------------------------------------------------------
// Styles (generic shell layout only)
// ---------------------------------------------------------------------------
// The embedded-mode slots (embeddedRoot, titleBar, titleText, mainArea, contentArea, footer*,
// progressRow) are unchanged by the SprkModal re-base: their generated class names are part of the
// locked embedded markup. Modal-only additions get their own slots.

const useStyles = makeStyles({
  // Embedded mode: fills the host container (e.g., Dataverse dialog iframe)
  embeddedRoot: {
    display: 'flex',
    flexDirection: 'column',
    width: '100%',
    height: '100%',
    overflow: 'hidden',
    backgroundColor: tokens.colorNeutralBackground1,
    ...thinScrollbarDescendantStyle,
  },
  // Custom title bar (embedded mode only — in modal mode SprkModal owns the header).
  titleBar: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: tokens.spacingHorizontalM,
    paddingBlock: tokens.spacingVerticalS,
    paddingInline: tokens.spacingHorizontalL,
    borderBottom: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    flexShrink: 0,
  },
  // Ellipsized title — matches SprkModal's title token set exactly.
  titleText: {
    flex: '1 1 auto',
    minWidth: 0,
    color: tokens.colorNeutralForeground1,
    fontWeight: tokens.fontWeightSemibold,
    fontSize: tokens.fontSizeBase400,
    lineHeight: tokens.lineHeightBase400,
    whiteSpace: 'nowrap',
    overflow: 'hidden',
    textOverflow: 'ellipsis',
  },
  // Main body: sidebar + content side by side
  mainArea: {
    display: 'flex',
    flex: '1 1 auto',
    overflow: 'hidden',
  },
  // Modal mode: SprkModal's body is a block scroll container, so the sidebar + content row must fill
  // its height explicitly (the content area scrolls; the stepper stays put).
  // `footerLeftExtra` while finishing: a style-neutral wrapper (a fieldset has a border, padding and min-width by default).
  extraFinishing: {
    display: 'contents',
    border: 'none',
    padding: 0,
    margin: 0,
    minWidth: 0,
  },
  mainAreaFill: {
    height: '100%',
  },
  // Content area (right of sidebar)
  contentArea: {
    flex: '1 1 auto',
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalM,
    overflowY: 'auto',
    paddingTop: tokens.spacingVerticalXL,
    paddingBottom: tokens.spacingVerticalL,
    paddingLeft: tokens.spacingHorizontalXL,
    paddingRight: tokens.spacingHorizontalXL,
    ...thinScrollbarStyle,
    // #3898: a MessageBar that is a direct child of this column must keep its content height. Its root has an explicit
    // `min-height: 36px`, which replaces the flex item's automatic minimum (its content), so once the step is taller than
    // the dialog the bar is squashed to 36px while its text and options overflow it and paint over the next sibling (the
    // step's heading). Everything else keeps the default shrink behaviour.
    [`& > .${messageBarClassNames.root}`]: { flexShrink: 0 },
  },
  // Added only with `resetKey` (task 165) or after a step move (#4851): the content area is a programmatic focus target, not a tab stop, so no ring.
  contentFocusTarget: { outlineStyle: 'none' },
  // Footer (embedded mode — in modal mode SprkModal renders the footer from the same slot content).
  footer: {
    display: 'flex',
    alignItems: 'center',
    gap: tokens.spacingHorizontalS,
    paddingBlock: tokens.spacingVerticalS,
    paddingInline: tokens.spacingHorizontalL,
    borderTop: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    backgroundColor: tokens.colorNeutralBackground1,
    flexShrink: 0,
  },
  footerBetween: { justifyContent: 'space-between' },
  footerEnd: { justifyContent: 'flex-end' },
  footerSlot: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalS },
  // Progress indicator row (spinner + label)
  progressRow: {
    display: 'flex',
    alignItems: 'center',
    gap: tokens.spacingHorizontalS,
    color: tokens.colorNeutralForeground3,
  },
});

// ---------------------------------------------------------------------------
// WizardShell (exported — forwardRef)
// ---------------------------------------------------------------------------

export const WizardShell = React.forwardRef<IWizardShellHandle, IWizardShellProps>((props, ref) => {
  const {
    open,
    embedded = false,
    title,
    hideTitle = false,
    ariaLabel,
    steps: stepConfigs,
    onClose,
    onFinish,
    finishingLabel = 'Processing…',
    finishLabel = 'Finish',
    footerLeftExtra,
    initialStepId,
    // ontology task 056 — additive props (modal-only where noted in wizardShellTypes)
    size = 'wizard',
    dismiss = 'explicit',
    defaultMaximized,
    uiScale,
    // ontology task 194 — additive, opt-in, modal-only: yield to the host's lookup side pane (SendEmailDialog contract)
    nonBlocking,
    yieldToSidePane,
    nav,
    statusBar,
    footer: footerOverride,
    stayOpenOnFinish = false,
    showSkippedSteps = false,
    // ontology task 165 — additive, opt-in: a changed value starts the wizard over without unmounting the dialog
    resetKey,
    // additive, opt-in: a success screen the host shows and takes away (the decision wizard's "Decision recorded")
    successScreen,
  } = props;

  const styles = useStyles();

  // ── Navigation state via reducer ───────────────────────────────────────
  // R2 UAT §3.1 (2026-07-03): pass `initialStepId` through the lazy-init
  // arg so the wizard opens at the operator-requested step (edit-mode flows).
  // `useReducer`'s third arg is invoked ONCE on mount; changing `initialStepId`
  // later has no effect (consumers use the imperative handle to jump instead).
  const initArgRef = React.useRef({ stepConfigs, initialStepId });
  const [shellState, dispatch] = React.useReducer(wizardShellReducer, initArgRef.current, arg =>
    buildInitialShellState(arg.stepConfigs, arg.initialStepId)
  );

  // ── Moving between steps ───────────────────────────────────────────────
  // Every Next, Back and Skip goes through here. Next keeps its DOM node and becomes Finish on the last step, so focus left on it means a
  // second Enter submits a step the user has not seen, and a screen reader hears nothing of the new step (#4851). `leftFromRef` holds what had
  // focus at the press; the effect below hands that focus to the new step's content.
  const leftFromRef = React.useRef<Element | null>(null);
  const embeddedRootRef = React.useRef<HTMLDivElement>(null);
  const [stepMoved, setStepMoved] = React.useState(false);
  const moveStep = React.useCallback((action: { type: 'NEXT_STEP' | 'PREV_STEP' | 'SKIP_STEP' }) => {
    leftFromRef.current = document.activeElement;
    setStepMoved(true);
    dispatch(action);
  }, []);

  // ── Step config lookup map ─────────────────────────────────────────────
  const configMapRef = React.useRef<Map<string, IWizardStepConfig>>(new Map());

  // ── Force-update counter (for requestUpdate) ─────────────────────────
  const [, forceRender] = React.useReducer((x: number) => x + 1, 0);

  // ── Finishing flow state ───────────────────────────────────────────────
  const [isFinishing, setIsFinishing] = React.useState(false);
  // The same fact as `isFinishing`, readable synchronously by the handlers below (a click can land before the re-render).
  const finishingRef = React.useRef(false);
  // Which finish run owns `finishingRef` / `isFinishing`. A reset, a reopen or an unmount bumps it, so a run that was in flight
  // (it cannot be cancelled) is stale: it may complete, but it shows nothing, closes nothing and clears nothing.
  const finishRunRef = React.useRef(0);
  const releaseFinishing = () => {
    finishRunRef.current += 1;
    finishingRef.current = false;
  };
  // While `onFinish` runs the wizard cannot be closed or moved to another record: a result would land under the wrong item,
  // and an error from a multi-call save would never be seen. Every user-driven close (×, Escape, backdrop, Cancel, a footer
  // override's `close`) goes through this; `handleFinish` closes with the raw `onClose` once the save has succeeded.
  const guardedClose = React.useCallback(() => {
    if (!finishingRef.current) onClose();
  }, [onClose]);
  // Header ‹ › : disabled (visually, in SprkModal) while finishing; `onNavigate` is also guarded for a click that beat the render.
  const guardedNav = React.useMemo<SprkModalNav | undefined>(
    () =>
      nav
        ? {
            ...nav,
            disabled: nav.disabled || isFinishing,
            onNavigate: dir => {
              if (!finishingRef.current) nav.onNavigate(dir);
            },
          }
        : undefined,
    [nav, isFinishing]
  );
  const [finishError, setFinishError] = React.useState<string | null>(null);
  const [successConfig, setSuccessConfig] = React.useState<IWizardSuccessConfig | null>(null);
  // The success screen on show: the host's (`successScreen`) while it sets one, else the one `onFinish` returned.
  const shownSuccess = successScreen ?? successConfig;

  // ── Imperative handle ──────────────────────────────────────────────────
  React.useImperativeHandle(
    ref,
    () => ({
      addDynamicStep(config: IWizardStepConfig, canonicalOrder?: string[]) {
        // Add config to the lookup map
        configMapRef.current.set(config.id, config);
        // Dispatch to reducer to add the step to navigation state
        dispatch({
          type: 'ADD_DYNAMIC_STEP',
          config,
          canonicalOrder,
        });
      },

      removeDynamicStep(stepId: string) {
        // Remove from lookup map
        configMapRef.current.delete(stepId);
        // Dispatch to reducer to remove the step from navigation state
        dispatch({
          type: 'REMOVE_DYNAMIC_STEP',
          stepId,
        });
      },

      requestUpdate() {
        forceRender();
      },

      nextStep() {
        moveStep({ type: 'NEXT_STEP' });
      },

      get state() {
        return shellState;
      },
    }),
    [shellState, forceRender, moveStep]
  );

  // ── Reset in place when `resetKey` changes (task 165) ──────────────────
  // Applied DURING render (React's derived-state pattern), not in an effect: an effect would let one render commit the new
  // `steps` against the previous step state, and the step contents (which act on the shell state they see) would run
  // against it before the reset landed. React re-renders this component at once with the reset state, so the committed
  // output is never the mixed one. The dialog is not remounted; the keyed fragment below remounts only its content.
  const [appliedResetKey, setAppliedResetKey] = React.useState(resetKey);
  // Object.is, not !==: a NaN key must compare equal to itself or the reset would run on every render, forever.
  if (!Object.is(resetKey, appliedResetKey)) {
    setAppliedResetKey(resetKey);
    dispatch({ type: 'RESET', steps: stepConfigs, initialStepId });
    releaseFinishing();
    setIsFinishing(false);
    setFinishError(null);
    setSuccessConfig(null);
    // Dynamic steps of the previous session are gone with the state; the base configs are re-registered below.
    configMapRef.current = new Map();
  }

  // After a reset the content has been remounted, so the control that held keyboard focus (Try again, Next open item) is gone and
  // focus would fall to <body>, outside the dialog. Put it on the content area only when focus was LOST (on <body> or nowhere):
  // focus held anywhere else (a control still in the dialog, a confirm or side pane opened above it) is left alone. Skips the
  // first mount (under StrictMode in development the ref survives the simulated remount, so it may focus the content area once
  // at open, which is harmless); a shell without `resetKey` never changes `appliedResetKey`, so it never runs there after mount.
  const contentRef = React.useRef<HTMLDivElement>(null);
  const resetMountedRef = React.useRef(false);
  React.useEffect(() => {
    if (!resetMountedRef.current) {
      resetMountedRef.current = true;
      return;
    }
    const content = contentRef.current;
    if (!content) return;
    const active = document.activeElement;
    if (!active || active === document.body) content.focus();
  }, [appliedResetKey]);

  // After a step move (#4851): put focus on the new step's content when it is still on the pressed button or was lost with a removed one. A
  // control the new step focused itself, or a dialog opened above, keeps it.
  const currentStepId = shellState.steps[shellState.currentStepIndex]?.id;
  React.useEffect(() => {
    const leftFrom = leftFromRef.current;
    leftFromRef.current = null;
    const content = contentRef.current;
    if (!leftFrom || !content) return;
    const active = document.activeElement;
    // Only from this shell's own chrome: a host may move the step late (after a server check), when the user is already in a confirm above it.
    const shell = embeddedRootRef.current ?? content.closest('[role="dialog"]');
    const onChrome = active === leftFrom && !!shell?.contains(active) && !content.contains(active);
    // The content area is a scroller of its own: focusing it must not scroll the page around the wizard (an inline Copilot card).
    if (!active || active === document.body || onChrome) content.focus({ preventScroll: true });
  }, [currentStepId]);

  // ── Reset on open (false -> true) ──────────────────────────────────────
  const prevOpenRef = React.useRef(open);
  React.useEffect(() => {
    const wasOpen = prevOpenRef.current;
    prevOpenRef.current = open;

    if (open && !wasOpen) {
      // Start over on the first step with only the static steps: a fresh session has nothing skipped and none of the
      // follow-on steps picked last time (DI-155). RESET rebuilds the state a fresh mount would have; no initialStepId, so
      // a reopen still lands on step 1.
      dispatch({ type: 'RESET', steps: stepConfigs });

      // Clear finishing state
      releaseFinishing();
      setSuccessConfig(null);
      setFinishError(null);
      setIsFinishing(false);

      // Rebuild config map from base step configs
      const newMap = new Map<string, IWizardStepConfig>();
      stepConfigs.forEach(config => {
        newMap.set(config.id, config);
      });
      configMapRef.current = newMap;
    }
  }, [open, stepConfigs]);

  // ── Sync configMapRef when base step configs change ────────────────────
  // Sync during render (not in an effect) so canAdvance() reads latest
  // configs immediately. This fixes the stale-closure bug where AI pre-fill
  // updates form validity but the Next button stays disabled until user
  // interaction triggers a re-render.
  stepConfigs.forEach(config => {
    configMapRef.current.set(config.id, config);
  });

  // ── Derived values ────────────────────────────────────────────────────
  const currentStepDef = shellState.steps[shellState.currentStepIndex];
  const currentConfig = currentStepDef ? configMapRef.current.get(currentStepDef.id) : undefined;

  const isFirstStep = shellState.currentStepIndex === 0;
  const isLastStep = shellState.currentStepIndex === shellState.steps.length - 1;

  // Early finish: the current step config says we can finish early
  const isEarlyFinish = currentConfig?.isEarlyFinish?.() ?? false;
  const showFinish = isLastStep || isEarlyFinish;

  const canAdvance = currentConfig ? currentConfig.canAdvance() : true;
  const isSkippable = currentConfig?.isSkippable ?? false;

  // ── Primary button label ──────────────────────────────────────────────
  const primaryButtonLabel: string = (() => {
    if (isFinishing) return finishingLabel;
    if (showFinish) return finishLabel;
    return 'Next';
  })();

  // ── Handle finish ─────────────────────────────────────────────────────
  const handleFinish = React.useCallback(async () => {
    // One save at a time: a second Finish while one runs would start a second onFinish.
    if (finishingRef.current) return;
    finishingRef.current = true;
    const run = (finishRunRef.current += 1);
    // A run is stale once a reset, a reopen or an unmount has happened since it started: the wizard is now on another item
    // (or gone), so a late result must not show there. The save itself still completes; its outcome is dropped silently.
    const isStale = () => run !== finishRunRef.current;
    setIsFinishing(true);
    setFinishError(null);

    try {
      const result = await onFinish();
      if (isStale()) return;
      if (result) {
        setSuccessConfig(result);
      } else if (!stayOpenOnFinish) {
        onClose();
      }
    } catch (err: unknown) {
      if (isStale()) return;
      const message = err instanceof Error ? err.message : 'An unknown error occurred.';
      setFinishError(message);
    } finally {
      // Only the latest run releases the guard: a stale run's finally must not clear a newer run's flag.
      if (!isStale()) {
        finishingRef.current = false;
        setIsFinishing(false);
      }
    }
  }, [onFinish, onClose, stayOpenOnFinish]);

  // Unmount: any run still in flight is stale (no state update on an unmounted component).
  React.useEffect(
    () => () => {
      finishRunRef.current += 1;
    },
    []
  );

  // ── Primary button click ──────────────────────────────────────────────
  const handlePrimaryButtonClick = React.useCallback(() => {
    if (showFinish) {
      void handleFinish();
    } else {
      moveStep({ type: 'NEXT_STEP' });
    }
  }, [showFinish, handleFinish, moveStep]);

  // ── Back button click ─────────────────────────────────────────────────
  const handleBack = React.useCallback(() => {
    moveStep({ type: 'PREV_STEP' });
  }, [moveStep]);

  // ── Skip button click (advances without canAdvance check) ──
  // Default (master behaviour): the skipped step is ticked like any completed step. With
  // `showSkippedSteps` (opt-in, D-69) it is marked 'skipped' and shows the dashed ring instead.
  const handleSkip = React.useCallback(() => {
    moveStep({ type: showSkippedSteps ? 'SKIP_STEP' : 'NEXT_STEP' });
  }, [showSkippedSteps, moveStep]);

  // ── Build the imperative handle for renderContent ─────────────────────
  // We need a stable-ish reference to pass into renderContent. Since
  // renderContent is called during render, we build the handle inline.
  const handle: IWizardShellHandle = React.useMemo(
    () => ({
      addDynamicStep(config: IWizardStepConfig, canonicalOrder?: string[]) {
        configMapRef.current.set(config.id, config);
        dispatch({
          type: 'ADD_DYNAMIC_STEP',
          config,
          canonicalOrder,
        });
      },
      removeDynamicStep(stepId: string) {
        configMapRef.current.delete(stepId);
        dispatch({
          type: 'REMOVE_DYNAMIC_STEP',
          stepId,
        });
      },
      requestUpdate() {
        forceRender();
      },
      nextStep() {
        moveStep({ type: 'NEXT_STEP' });
      },
      get state() {
        return shellState;
      },
    }),
    [shellState, forceRender, moveStep]
  );

  // ── Body: sidebar + content area (shared by both modes) ───────────────
  const isFocusTarget = resetKey !== undefined || stepMoved;
  const renderMainArea = (className: string) => (
    <div className={className}>
      <WizardStepper steps={shellState.steps} />

      {/* A programmatic focus target only with `resetKey` (task 165) or once a step was left (#4851), and then named after the step so a
          screen reader says where it is; before that the wizard renders as before. */}
      <div
        className={isFocusTarget ? mergeClasses(styles.contentArea, styles.contentFocusTarget) : styles.contentArea}
        ref={contentRef}
        tabIndex={isFocusTarget ? -1 : undefined}
        role={stepMoved ? 'group' : undefined}
        aria-label={stepMoved ? (shownSuccess ? (ariaLabel ?? title) : currentStepDef?.label) : undefined}
      >
        {/* Keyed by `resetKey` (task 165): a reset remounts the content, never the dialog. No key: a plain fragment. */}
        <React.Fragment key={resetKey}>
          {/* Status bar slot (task 056) — above everything else in the content area */}
          {statusBar}

          {/* Finish error bar */}
          {finishError && (
            <MessageBar intent="error" role="alert">
              <MessageBarBody>{finishError}</MessageBarBody>
            </MessageBar>
          )}

          {/* Success screen replaces step content */}
          {shownSuccess ? <WizardSuccessScreen config={shownSuccess} /> : currentConfig?.renderContent(handle)}
        </React.Fragment>
      </div>
    </div>
  );

  // ── Footer slot content (shared by both modes) ────────────────────────
  // Standard footer: Cancel (+ footerLeftExtra) LEFT; [spinner] [step actions] Skip · Back · Next RIGHT.
  const standardFooterStart = (
    <>
      <Button appearance="secondary" onClick={guardedClose} disabled={isFinishing}>
        Cancel
      </Button>
      {footerLeftExtra &&
        (isFinishing ? (
          // Natively disables every button / input in the slot while a save runs (the Cancel above is disabled the same way).
          <fieldset disabled className={styles.extraFinishing}>
            {footerLeftExtra}
          </fieldset>
        ) : (
          footerLeftExtra
        ))}
    </>
  );

  const standardFooterEnd = (
    <>
      {/* In-progress spinner */}
      {isFinishing && (
        <div className={styles.progressRow}>
          <Spinner size="tiny" />
          <Text size={200}>{finishingLabel}</Text>
        </div>
      )}

      {/* Per-step custom footer actions */}
      {currentConfig?.footerActions}

      {/* Skip button — shown on skippable steps (optional follow-on
          steps). Ordered BEFORE Back (Skip · Back · Next), `transparent`. */}
      {isSkippable && !isLastStep && !isFinishing && (
        <Button appearance="transparent" onClick={handleSkip}>
          Skip
        </Button>
      )}

      {/* Back button — hidden on step 0, disabled when finishing */}
      {!isFirstStep && (
        <Button appearance="secondary" onClick={handleBack} disabled={isFinishing}>
          Back
        </Button>
      )}

      {/* Next / Finish */}
      <Button appearance="primary" onClick={handlePrimaryButtonClick} disabled={!canAdvance || isFinishing}>
        {primaryButtonLabel}
      </Button>
    </>
  );

  // Footer override (task 056): a supplied slot replaces that side; an omitted slot keeps the standard.
  // Not applied on the success screen, whose footer is the success config's own actions.
  let footerStart: React.ReactNode = standardFooterStart;
  let footerEnd: React.ReactNode = standardFooterEnd;
  if (footerOverride && !shownSuccess) {
    const context: IWizardFooterContext = {
      currentStepId: currentStepDef?.id,
      isFirstStep,
      isLastStep,
      isFinishing,
      canAdvance,
      goBack: () => moveStep({ type: 'PREV_STEP' }),
      goNext: () => moveStep({ type: 'NEXT_STEP' }),
      close: guardedClose,
    };
    const slots = footerOverride(context);
    if (slots) {
      if (slots.start !== undefined) footerStart = slots.start;
      if (slots.end !== undefined) footerEnd = slots.end;
    }
  }

  // ── Render ──────────────────────────────────────────────────────────────

  // Embedded mode: no envelope. Used for workspace tabs, full pages, and Code Pages hosted under
  // platform chrome (with hideTitle). Markup unchanged by the SprkModal re-base.
  if (embedded) {
    if (!open) return null;
    return (
      <div className={styles.embeddedRoot} aria-label={ariaLabel ?? title} ref={embeddedRootRef}>
        {/* Custom title bar with close button (hidden when host provides its own chrome) */}
        {!hideTitle && (
          <div className={styles.titleBar}>
            <Text as="h1" title={title} className={styles.titleText}>
              {title}
            </Text>
            {/* Close only — an embedded mount has no independent viewport to maximize into. */}
            <ModalWindowControls isMaximized={false} onToggleMaximize={undefined} onClose={guardedClose} />
          </div>
        )}

        {renderMainArea(styles.mainArea)}

        {/* Footer — success screen shows its actions right-aligned; steps show the standard split. */}
        {shownSuccess ? (
          <div className={mergeClasses(styles.footer, styles.footerEnd)}>
            <div className={styles.footerSlot}>{shownSuccess.actions}</div>
          </div>
        ) : (
          <div className={mergeClasses(styles.footer, styles.footerBetween)}>
            <div className={styles.footerSlot}>{footerStart}</div>
            <div className={styles.footerSlot}>{footerEnd}</div>
          </div>
        )}
      </div>
    );
  }

  // Modal mode: the wizard preset of SprkModal (ADR-050 as amended 2026-10-07). SprkModal owns the
  // envelope, the header (nav · title · maximize · ×), dismiss, size + uiScale, and the footer layout.
  return (
    <SprkModal
      open={open}
      onClose={guardedClose}
      title={title}
      size={size}
      dismiss={dismiss}
      defaultMaximized={defaultMaximized}
      uiScale={uiScale}
      nonBlocking={nonBlocking}
      yieldToSidePane={yieldToSidePane}
      nav={guardedNav}
      padded={false}
      footerStart={shownSuccess ? undefined : footerStart}
      footer={shownSuccess ? shownSuccess.actions : footerEnd}
    >
      {renderMainArea(mergeClasses(styles.mainArea, styles.mainAreaFill))}
    </SprkModal>
  );
});

WizardShell.displayName = 'WizardShell';
