/**
 * ThreePaneShell.tsx — R2 root shell component for SpaarkeAi.
 *
 * Replaces R1's AppShell (embedded in App.tsx) with a structured three-pane
 * layout that owns the PaneEventBus context and shell-level stage lifecycle.
 *
 * Provider tree (outermost → innermost):
 *   FluentProvider  (theme — owned by App.tsx, ThreePaneShell receives it via props)
 *     PaneEventBusProvider  (single bus instance for all three panes)
 *       AiSessionProvider   (session state + PaneEventBus routing)
 *         ShellStageManager (stage state machine — subscribes to bus events)
 *           ThreePaneLayout
 *             leftPane   = <ConversationPane />       (AIPU2-077)
 *             centerPane = <WorkspacePane />           (AIPU2-078)
 *             rightPane  = <ContextPaneController />   (AIPU2-079)
 *
 * Four-stage pane lifecycle (design.md Section 2.3):
 *
 *   Stage 1 — 'welcome'      Landing: no session or playbook.
 *     Conversation: welcome message + prompt buttons.
 *     Workspace:    "What would you like to work on?" + recent work cards.
 *     Context:      Playbook gallery.
 *
 *   Stage 2 — 'loading'      Playbook Selected: gathering context.
 *     Conversation: chat initialized with agent, awaiting entity/document.
 *     Workspace:    document/entity selection (Upload / Browse / Recent).
 *     Context:      entity info widget or loading spinner.
 *
 *   Stage 3 — 'active-chat'  Active Work: first document/widget loaded.
 *     Conversation: SprkChat with live exchange.
 *     Workspace:    single active widget (document viewer, report, etc.).
 *     Context:      findings, citations, sources.
 *
 *   Stage 4 — 'review'       Multi-Task: second workspace tab opened.
 *     Conversation: chat stays stable.
 *     Workspace:    tabbed widget view (tab bar visible).
 *     Context:      adapts to active workspace tab via tab_change events.
 *
 * Transitions (driven by PaneEventBus events + determineStage()):
 *   welcome → loading      playbook_change event OR first_message event
 *   loading → active-chat  widget_load (first resolved tab) OR entity resolved
 *   active-chat → review   tab_count_change with tabCount >= 2
 *   review → active-chat   tab_count_change with tabCount === 1
 *   any → welcome          session_reset event (session cleared/deleted)
 *
 * Stage determination is centralised in StageTransitionRules.determineStage().
 * ShellStageManager maintains a SessionState snapshot and recomputes the stage
 * after each bus event. This ensures all panes compute the same stage without
 * divergence or race conditions.
 *
 * @see ADR-021 - Fluent v9, dark mode required, semantic tokens only
 * @see ADR-022 - React 19 createRoot for Code Pages
 * @see StageTransitionRules — pure stage computation (determineStage)
 * @see ThreePaneLayout — layout primitive with draggable splitters
 * @see PaneEventBusProvider — cross-pane event bus context
 */

import * as React from "react";
import { makeStyles, Toaster, useToastController, Toast, ToastTitle } from "@fluentui/react-components";
import { ChatRegular, AppsListRegular, DocumentRegular } from "@fluentui/react-icons";
import {
  ThreePaneLayout,
  InAppWizardHost,
  DecisionWizardHost,
  CONFIRM_GUARD_MS,
  useUiScale,
} from "@spaarke/ui-components";
import { authenticatedFetch as spaarkeAuthenticatedFetch, resolveTenantIdSync } from "@spaarke/auth";
import {
  PaneEventBusProvider,
  usePaneEvent,
  useDispatchPaneEvent,
  useAiSession,
  AiSessionProvider,
  determineStage,
  shouldReset,
} from "@spaarke/ai-widgets";
import type { SessionState, EntityContext, EntityType } from "@spaarke/ai-widgets";
import { ConversationPane } from "../conversation/ConversationPane";
import { ContextPaneController } from "../context/ContextPaneController";
import { WorkspacePane } from "../workspace/WorkspacePane";
import { useSessionRestore } from "../../hooks/useSessionRestore";
import type { SessionRestoreSpec } from "../../hooks/useSessionRestore";
import { usePaneCollapse } from "../../hooks/usePaneCollapse";
import type { PaneId } from "../../hooks/usePaneCollapse";
// spaarkeai-compose-r1 task 093: `ComposeLaunchContext` + `useComposeLaunch`
// were hoisted from this file into `@spaarke/compose-components` so
// LegalWorkspace's compose section factory can consume them without importing
// from `src/solutions/SpaarkeAi/*` (unidirectional dep graph per task 091).
// This file continues to PROVIDE the context value (via the Provider inside
// ThreePaneShell) and re-exports `useComposeLaunch` for SpaarkeAi consumers
// (e.g. WorkspacePane) so the local import path stays stable.
import {
  ComposeLaunchContext,
  ComposeActionBridgeProvider,
  type ComposeLaunchContextValue,
  type ComposeDocumentRef,
} from "@spaarke/compose-components";
export { useComposeLaunch } from "@spaarke/compose-components";
export type { ComposeLaunchContextValue } from "@spaarke/compose-components";
// FR-05 create-on-save (task 100, gap 1.8): ThreePaneShell is the only compose-mounting surface
// that can host the SpaarkeAi-owned association hook (LegalWorkspace's compose section factory
// cannot import from `src/solutions/SpaarkeAi/*`). It provides `onCreateOnSaveComplete` on the
// launch context so a chosen parent association is written when a transient draft is first saved.
//
// FR-05 picker (task 014-split): the persist WIRE landed at task 100 (onCreateOnSaveComplete →
// associate), but the SELECTION SURFACE was missing — nothing ever called `setAssociation`, so
// `associate()` always ran with a null selection (a graceful no-op). `useCreateOnSaveAssociationGate`
// closes that gap: it opens the Tier-2c gate dialog (`CreateOnSaveAssociationGateDialog`) hosting the
// FR-05 picker when a create-on-save completes, wires the chosen parent into `setAssociation`, and —
// on confirm — fires the already-landed `associate(newDocumentId)` write. Save is never blocked on a
// parent (the document is persisted before the gate opens).
import { useCreateOnSaveAssociationGate } from "../compose/useCreateOnSaveAssociationGate";
import { CreateOnSaveAssociationGateDialog } from "../compose/CreateOnSaveAssociationGateDialog";
// spaarkeai-assistant-enhancements-r3 task 001 — the widget-agnostic active-item conduit. Mounted above
// both panes (like ComposeActionBridgeProvider) so the workspace tab-focus feed publishes and the
// assistant pane consumes the single active-item handle (id/type/label; NEVER bytes — ADR-015 / ADR-030).
import { ActiveItemConduitProvider } from "../workspace/activeItemConduit";
import { IN_APP_WIZARD_RENDERERS } from "./inAppWizardRenderers";
import { intakePreDecisionProvider } from "../../services/intakeClaimService";
// UAT round-1 follow-on (task 071): "Notify me when completed" — the review-complete toast
// bridge. Mounted alongside the shell's Toaster below (SPAARKEAI_SHELL_TOASTER_ID) so it shares
// the SAME portal/stacking order as restore-failure toasts (§11 reuse — no second Toaster).
import { ReviewCompleteToast } from "./ReviewCompleteToast";

// ---------------------------------------------------------------------------
// ShellStage — lifecycle state type (four-stage, design.md Section 2.3)
// ---------------------------------------------------------------------------

/**
 * Shell-level lifecycle stages for the SpaarkeAi three-pane experience.
 *
 * These four stages drive high-level layout decisions — which pane content to
 * surface — and are propagated to all child panes via ShellStageContext so
 * panes can adapt without prop-drilling.
 *
 * Identical to PaneStage from StageTransitionRules.ts so the two types are
 * interchangeable. Kept as a local alias to avoid forcing every import of
 * ThreePaneShell to also depend on @spaarke/ai-widgets.
 *
 * Stage summary (design.md Section 2.3):
 *   'welcome'     — Stage 1 Landing: no session, no playbook. Playbook gallery in context.
 *   'loading'     — Stage 2 Playbook Selected: awaiting first document/entity.
 *   'active-chat' — Stage 3 Active Work: first widget loaded, full working mode.
 *   'review'      — Stage 4 Multi-Task: two or more workspace tabs open.
 */
export type ShellStage = "welcome" | "loading" | "active-chat" | "review";

// ---------------------------------------------------------------------------
// ShellStageContext — propagates stage + transition handlers to panes
// ---------------------------------------------------------------------------

export interface ShellStageContextValue {
  /** Current lifecycle stage of the shell. */
  currentStage: ShellStage;

  // ── Forward transitions ──────────────────────────────────────────────────

  /** Stage 1 → Stage 2: playbook selected OR first message sent. */
  toLoading: () => void;
  /** Stage 2 → Stage 3: first workspace widget loaded OR entity context resolved. */
  toActiveChat: () => void;
  /** Stage 3 → Stage 4: second workspace tab opened (tabCount >= 2). */
  toReview: () => void;

  // ── Reverse transitions ──────────────────────────────────────────────────

  /** Stage 4 → Stage 3: all but one workspace tab closed (tabCount === 1). */
  toActiveWork: () => void;
  /** Any → Stage 1: session cleared / deleted. */
  reset: () => void;
}

export const ShellStageContext = React.createContext<ShellStageContextValue | null>(null);
ShellStageContext.displayName = "ShellStageContext";

/**
 * Consume the shell stage and transition handlers from within any pane.
 * Must be called inside a ThreePaneShell subtree.
 */
export function useShellStage(): ShellStageContextValue {
  const ctx = React.useContext(ShellStageContext);
  if (ctx === null) {
    throw new Error(
      "[ThreePaneShell] useShellStage() must be called inside <ThreePaneShell>. " +
        "Ensure the component tree is wrapped with ThreePaneShell."
    );
  }
  return ctx;
}

// ---------------------------------------------------------------------------
// PaneCollapseContext — exposes each pane's collapse-toggle handle to the
// pane subtrees so they can wire their own <PaneHeader onCollapse={...} />.
// Lives inside ThreePaneShell because the shell owns the layout + the
// `usePaneCollapse` state. Task 094.
// ---------------------------------------------------------------------------

export interface PaneCollapseContextValue {
  isCollapsed: (id: PaneId) => boolean;
  toggle: (id: PaneId) => void;
}

export const PaneCollapseContext = React.createContext<PaneCollapseContextValue | null>(
  null
);
PaneCollapseContext.displayName = "PaneCollapseContext";

/**
 * Consume the pane-collapse controller from inside any of the three panes.
 * Returns `null` if rendered outside `<ThreePaneShell>` so consumers can
 * detect the standalone case (e.g. when the pane is unit-tested directly).
 */
export function usePaneCollapseContext(): PaneCollapseContextValue | null {
  return React.useContext(PaneCollapseContext);
}

// ---------------------------------------------------------------------------
// ThreePaneShellProps
// ---------------------------------------------------------------------------

export interface ThreePaneShellProps {
  /** BFF API base URL resolved at bootstrap from Dataverse env vars. */
  bffBaseUrl: string;
  /** BFF access token acquired via @spaarke/auth. Null while acquiring.
   * Deprecated — auth state is now read via useAiSession() inside panes.
   * Task 021 will remove this prop entirely. */
  token?: string | null;
  /** Whether authentication has completed successfully.
   * Deprecated — see token. */
  isAuthenticated?: boolean;
  /** Dataverse entity logical name from URL (e.g. "sprk_matter"). Optional. */
  entityLogicalName?: string;
  /** Dataverse entity record GUID from URL. Optional. */
  entityId?: string;
  /** Matter ID shorthand from URL. Optional. */
  matterId?: string;
  /** Session ID for session restore flow (AIPU2-106). When present, triggers restore before first render. */
  sessionId?: string;

  // spaarkeai-compose-r1 task 092 (Phase 7 three-pane pivot).
  //
  // When the ribbon "Open in Compose" modal launches SpaarkeAi with
  // `?composeMode=editor&sprkDocumentId=…&speDriveItemId=…&…`, App.tsx passes
  // these fields through so ThreePaneShell can (a) auto-select the "Compose"
  // workspace layout in WorkspacePane and (b) thread the document pointer
  // to the compose-editor section factory via ComposeLaunchContext.
  //
  // Omitting all three preserves the default three-pane experience (BFF's
  // default active layout, no document context).

  /** Set to `'editor'` when the app was launched via ribbon Open-in-Compose. */
  composeMode?: "editor";
  /** Document pointer forwarded from the ribbon URL params (Path A entry). */
  composeDocument?: ComposeDocumentRef | null;
  /** SPE container/drive id from URL — optional; resolved at runtime if absent. */
  composeDriveId?: string;
  /**
   * ai-advanced-capabilities-analysis-hub-r1 task 041 (FR-13): the ACTIVE work type the launch
   * is scoped to (e.g. `"agreement-analysis"` for an Agreement Review; Compose-only). Threaded
   * into `ComposeLaunchContextValue.activeWorkType` so `ComposeWorkspace` → `ComposeEditor` scope
   * the inline AI toolbar via `getToolsForSurface`. Omitted preserves the unscoped `'*'` default.
   */
  activeWorkType?: string;

  // ---------------------------------------------------------------------------
  // Analysis entry-matrix params (task 050 — spec §12 / FR-14).
  //
  // Published to WorkspacePane via AnalysisLaunchContext so it can place the
  // launch in the correct host with pre-set context (2a/2b hub; 2c/2d existing).
  // Omitting all of them preserves the default three-pane cold-load (BFF default
  // layout) — every non-analysis launch is unaffected.
  // ---------------------------------------------------------------------------

  /** Analysis entry mode: 'new' opens the Analysis hub; 'existing' opens an analysis by id. */
  analysisMode?: "new" | "existing";
  /** `sprk_analysis` GUID to open (analysisMode='existing'). */
  analysisId?: string;
  /** `sprk_worktype` Choice value for a new analysis (analysisMode='new'). */
  worktype?: string;
  /**
   * ai-advanced-capabilities-agreements-r1 task 022 (spec FR-09; hub A3 deferred deep-threading
   * leg — cold-load/deep-link door): the level-2 agreement sub-domain (`sprk_agreementtype.sprk_key`,
   * e.g. "nda") for a cold-load open of the Analysis entry matrix. Published on
   * `AnalysisLaunchContextValue` alongside `mode`/`analysisId`/`worktype`; WorkspacePane's
   * analysis-entry effect treats it as EXPLICIT/authoritative over its own open-existing
   * derivation (task 022) — same envelope contract as the wizard-finish door (`bd64a69d4`).
   */
  subDomain?: string;
}

// ---------------------------------------------------------------------------
// AnalysisLaunchContext (task 050 — spec §12 / FR-14)
//
// Publishes the analysis entry-matrix launch info to WorkspacePane (which is
// rendered deep inside ThreePaneLayout with no props). Mirrors the established
// ComposeLaunchContext / useComposeLaunch pattern — WorkspacePane consumes it
// via useAnalysisLaunch() and falls through to the default cold-load when null.
//
// §11 justification — EXISTING: no context carries analysis-entry intent to
// WorkspacePane today (ComposeLaunchContext is Compose-only; entityContext
// carries the record but not the new-vs-existing/hub intent). EXTENSION: a new
// context is required because WorkspacePane takes no props and the four-case
// host mapping needs the mode. COST-OF-DOING-NOTHING: without it, an
// `openSpaarkeAi(analysisId|worktype)` launch cannot open the hub or an existing
// analysis — the entry matrix (2a/2b/2d) is unrealizable.
// ---------------------------------------------------------------------------

export interface AnalysisLaunchContextValue {
  /** 'new' → open the Analysis hub; 'existing' → open an analysis by id. */
  mode: "new" | "existing";
  /** `sprk_analysis` GUID (mode='existing'). */
  analysisId?: string;
  /** `sprk_worktype` Choice value (mode='new'). */
  worktype?: string;
  /**
   * ai-advanced-capabilities-agreements-r1 task 022 (spec FR-09; hub A3 deferred deep-threading
   * leg): the level-2 agreement sub-domain (`sprk_agreementtype.sprk_key`, e.g. "nda") when the
   * cold-load/deep-link URL carried an explicit `subDomain` param. EXPLICIT/authoritative —
   * WorkspacePane's `mode='existing'` effect prefers this over its own DB-derived value (read
   * from the persisted `sprk_agreementtype` lookup on reopen); absent when the launch carried no
   * hint, in which case the derivation (or, later, the classifier) fills the envelope instead.
   */
  subDomain?: string;
}

export const AnalysisLaunchContext =
  React.createContext<AnalysisLaunchContextValue | null>(null);
AnalysisLaunchContext.displayName = "AnalysisLaunchContext";

/**
 * Consume the analysis entry-matrix launch info from inside WorkspacePane.
 * Returns null when the app was not launched into an analysis entry mode.
 */
export function useAnalysisLaunch(): AnalysisLaunchContextValue | null {
  return React.useContext(AnalysisLaunchContext);
}

// ---------------------------------------------------------------------------
// Styles — Fluent v9 tokens only (ADR-021)
// ---------------------------------------------------------------------------

const useStyles = makeStyles({
  shell: {
    display: "flex",
    width: "100%",
    height: "100%",
    overflow: "hidden",
  },
});

// ---------------------------------------------------------------------------
// Placeholder slot components
// ConversationPaneSlot replaced by ConversationPane (task AIPU2-079).
// WorkspacePaneSlot replaced by WorkspacePane (task AIPU2-077).
// ContextPaneSlot replaced by ContextPaneController (task AIPU2-078).
// ---------------------------------------------------------------------------

// ---------------------------------------------------------------------------
// ShellStageManager — subscribes to PaneEventBus, drives stage transitions
// ---------------------------------------------------------------------------

/**
 * Internal component that lives inside PaneEventBusProvider and manages
 * stage transitions via bus subscriptions.
 *
 * Separated from ThreePaneShell to keep the outer component free of bus
 * hooks — the bus context is only available after PaneEventBusProvider mounts.
 *
 * Stage determination strategy:
 *   Rather than hard-coding per-event if/else chains, ShellStageManager
 *   maintains a `SessionState` snapshot that mirrors workspace and session
 *   status. After each bus event it calls `determineStage(sessionState)` and
 *   sets the result as the current stage. This ensures all panes always agree
 *   on the current stage because they all read from a single computed value.
 *
 * Transitions (design.md Section 2.3 + task AIPU2-105):
 *   welcome → loading      conversation/playbook_change OR conversation/first_message
 *   loading → active-chat  workspace/widget_load (first tab resolved)
 *                          OR workspace/entity_resolved
 *   active-chat → review   workspace/tab_count_change with tabCount >= 2
 *   review → active-chat   workspace/tab_count_change with tabCount === 1
 *   any → welcome          workspace/session_reset  (session cleared/deleted)
 *
 * @see StageTransitionRules — determineStage(), shouldReset()
 */
interface ShellStageManagerProps {
  children: React.ReactNode;
}

function ShellStageManager({ children }: ShellStageManagerProps): React.JSX.Element {
  // ---------------------------------------------------------------------------
  // SessionState snapshot — source of truth for determineStage()
  // Each bus event handler mutates the relevant field(s) and calls recompute().
  // ---------------------------------------------------------------------------

  const sessionRef = React.useRef<SessionState>({
    hasSession: false,
    hasWidget: false,
    tabCount: 0,
    hasEntity: false,
  });

  const [currentStage, setCurrentStage] = React.useState<ShellStage>("welcome");

  /** Recompute stage from the current SessionState snapshot. */
  const recompute = React.useCallback((): void => {
    const next = determineStage(sessionRef.current) as ShellStage;
    setCurrentStage((prev) => (prev !== next ? next : prev));
  }, []);

  // ---------------------------------------------------------------------------
  // Explicit transition handlers — update sessionRef fields, then recompute.
  // Exposed via ShellStageContext so child panes can trigger transitions
  // directly when they have more context than the bus event alone provides
  // (e.g. ConversationPane advances to loading on first user message).
  // ---------------------------------------------------------------------------

  /** Stage 1 → Stage 2: playbook selected or first message sent. */
  const toLoading = React.useCallback((): void => {
    sessionRef.current = { ...sessionRef.current, hasSession: true };
    recompute();
  }, [recompute]);

  /** Stage 2 → Stage 3: first workspace widget loaded or entity resolved. */
  const toActiveChat = React.useCallback((): void => {
    sessionRef.current = { ...sessionRef.current, hasSession: true, hasWidget: true };
    recompute();
  }, [recompute]);

  /** Stage 3 → Stage 4: second workspace tab opened. */
  const toReview = React.useCallback((): void => {
    const prev = sessionRef.current;
    sessionRef.current = {
      ...prev,
      hasSession: true,
      hasWidget: true,
      tabCount: Math.max(prev.tabCount, 2),
    };
    recompute();
  }, [recompute]);

  /** Stage 4 → Stage 3: all but one workspace tab closed. */
  const toActiveWork = React.useCallback((): void => {
    sessionRef.current = { ...sessionRef.current, tabCount: 1 };
    recompute();
  }, [recompute]);

  /** Any → Stage 1: session cleared / deleted. */
  const reset = React.useCallback((): void => {
    sessionRef.current = { hasSession: false, hasWidget: false, tabCount: 0, hasEntity: false };
    setCurrentStage("welcome");
  }, []);

  // ---------------------------------------------------------------------------
  // PaneEventBus subscriptions — advance stage in response to bus events
  //
  // conversation channel:
  //   playbook-selected → marks hasSession=true (Stage 1 → Stage 2, gallery pick) [AIPU2-102]
  //   playbook_change   → marks hasSession=true (Stage 1 → Stage 2, legacy in-chat switch)
  //   first_message     → marks hasSession=true (Stage 1 → Stage 2, from typing)
  //
  // workspace channel:
  //   widget_load (with tabId — post-resolution confirmation) → marks
  //     hasWidget=true and updates tabCount (Stage 2 → Stage 3 / Stage 4)
  //   tab_count_change → updates tabCount for Stage 3 ↔ Stage 4 transitions
  //   entity_resolved  → marks hasEntity=true (Stage 2 → Stage 3 via entity)
  //   session_reset    → resets all state back to Stage 1
  //
  // NOTE: widget_load without tabId is the server-initiated event; WorkspacePane
  // re-dispatches widget_load WITH tabId after the registry promise resolves.
  // ShellStageManager only reacts to the post-resolution confirmation (tabId
  // present) to avoid advancing the stage before the widget is actually ready.
  // ---------------------------------------------------------------------------

  // Conversation channel — playbook selected (gallery) or first message sent
  //
  // `playbook-selected` (AIPU2-102): user picked a playbook from the gallery.
  //   Marks hasSession=true → Stage 1 → Stage 2 (loading).
  // `playbook_change`: legacy in-SprkChat playbook switch → same transition.
  // `first_message`: user typed first message without gallery → same transition.
  usePaneEvent("conversation", (event) => {
    if (
      event.type === "playbook-selected" ||
      event.type === "playbook_change" ||
      event.type === "first_message"
    ) {
      if (!sessionRef.current.hasSession) {
        sessionRef.current = { ...sessionRef.current, hasSession: true };
        recompute();
      }
    }
  });

  // Workspace channel — widget loaded, tab count changed, entity resolved, reset
  usePaneEvent("workspace", (event) => {
    const state = sessionRef.current;

    if (event.type === "widget_load" && event.tabId) {
      // Post-resolution confirmation: widget is now ready in a tab.
      // Update hasWidget and tabCount; recompute handles Stage 2→3 / 3→4.
      const tabCount = event.tabCount ?? state.tabCount;
      sessionRef.current = {
        ...state,
        hasSession: true,
        hasWidget: true,
        tabCount: Math.max(state.tabCount, tabCount > 0 ? tabCount : 1),
      };
      recompute();
    } else if (event.type === "tab_count_change") {
      // Explicit tab count update from WorkspacePane (on addTab / closeTab).
      const count = event.tabCount ?? state.tabCount;
      const wasReset = shouldReset({ ...state, tabCount: count });
      if (wasReset) {
        reset();
      } else {
        sessionRef.current = { ...state, tabCount: count };
        recompute();
      }
    } else if (event.type === "entity_resolved") {
      // Entity context resolved — advance from loading to active-chat.
      sessionRef.current = { ...state, hasSession: true, hasEntity: true };
      recompute();
    } else if (event.type === "session_reset") {
      // Session cleared — hard reset to welcome.
      reset();
    }
  });

  // ---------------------------------------------------------------------------
  // Context value — stable object when stage is unchanged
  // ---------------------------------------------------------------------------

  const stageContextValue = React.useMemo<ShellStageContextValue>(
    () => ({ currentStage, toLoading, toActiveChat, toReview, toActiveWork, reset }),
    [currentStage, toLoading, toActiveChat, toReview, toActiveWork, reset]
  );

  return (
    <ShellStageContext.Provider value={stageContextValue}>
      {children}
    </ShellStageContext.Provider>
  );
}

// ---------------------------------------------------------------------------
// RestoreContext — exposes restore state to panes (conversation summary, etc.)
// ---------------------------------------------------------------------------

export interface RestoreContextValue {
  /** The restored session id — lets panes gate restore-derived UI to the session it belongs to. */
  sessionId: string;
  /** Conversation summary from the restore spec (null if no summary or no restore). */
  conversationSummary: string | null;
  /** Recent messages from the restore spec (empty if no restore). */
  recentMessages: SessionRestoreSpec["recentMessages"];
  /** Whether entities have changed since the session was saved. */
  hasStaleEntities: boolean;
  /**
   * FR-D5 — the restored session's uploaded-files manifest (empty when none). ConversationPane
   * reads this to rehydrate the attachment chip on cold-load restore (ADR-040: existing manifest).
   */
  uploadedFiles: SessionRestoreSpec["uploadedFiles"];
}

export const RestoreContext = React.createContext<RestoreContextValue | null>(null);
RestoreContext.displayName = "RestoreContext";

export function useRestoreContext(): RestoreContextValue | null {
  return React.useContext(RestoreContext);
}

// ---------------------------------------------------------------------------
// SessionRestoreManager — applies restore spec to session + dispatches events
// ---------------------------------------------------------------------------

/**
 * The shell's single, shared Toaster id. Was previously minted per-mount via
 * `useId("restore-toast")` — SessionRestoreManager is a singleton within
 * ThreePaneShell (mounted exactly once per shell instance), so a fixed string
 * is safe and lets OTHER shell-level components target the SAME mounted
 * `<Toaster>` (task 071 `ReviewCompleteToast` — §11 reuse, no second Toaster).
 */
export const SPAARKEAI_SHELL_TOASTER_ID = "spaarkeai-shell-toaster";

interface SessionRestoreManagerProps {
  children: React.ReactNode;
  sessionId: string | undefined;
}

/**
 * Lives inside PaneEventBusProvider + AiSessionProvider + ShellStageManager.
 * When a sessionId URL param is present:
 *   1. Fetches restore spec from BFF via useSessionRestore
 *   2. Sets chatSessionId + playbookId on AiSessionProvider
 *   3. Dispatches widget_load events for each widget state
 *   4. Advances shell stage via toActiveChat()
 *   5. Provides conversation restore data via RestoreContext
 *   6. On 404: shows toast and lets Stage 1 render
 */
function SessionRestoreManager({ children, sessionId }: SessionRestoreManagerProps): React.JSX.Element {
  // Spaarke Auth v2 §H-4: function-based auth surface. SessionRestoreManager
  // uses `authenticatedFetch` from useAiSession() — never a snapshotted token.
  const { bffBaseUrl, authenticatedFetch, isAuthenticated, setChatSessionId, setPlaybookId } =
    useAiSession();
  const dispatch = useDispatchPaneEvent();
  const { toActiveChat } = useShellStage();

  const { restoreSpec, isRestoring: _isRestoring, restoreError, isNotFound } = useSessionRestore(
    sessionId,
    bffBaseUrl,
    authenticatedFetch,
    isAuthenticated
  );

  // Toast for restore failure — shared Toaster id (task 071 ReviewCompleteToast
  // targets the SAME id, §11 reuse).
  const toasterId = SPAARKEAI_SHELL_TOASTER_ID;
  const { dispatchToast } = useToastController(toasterId);

  // Track whether we've already applied the restore spec (guard against double-apply).
  const appliedRef = React.useRef<string | null>(null);

  // Apply restore spec once it arrives
  React.useEffect(() => {
    if (!restoreSpec) return;
    if (appliedRef.current === restoreSpec.sessionId) return;
    appliedRef.current = restoreSpec.sessionId;

    // 1. Set session state on AiSessionProvider
    setChatSessionId(restoreSpec.sessionId);
    if (restoreSpec.playbookId) {
      setPlaybookId(restoreSpec.playbookId);
    }

    // 2. Dispatch widget_load events for each saved widget state
    const widgetEntries = Object.entries(restoreSpec.widgetStates);
    for (const [widgetType, serializedData] of widgetEntries) {
      let widgetData: unknown = null;
      try {
        widgetData = JSON.parse(serializedData);
      } catch {
        widgetData = { raw: serializedData };
      }

      dispatch("workspace", {
        type: "widget_load",
        widgetType,
        widgetData,
      });
    }

    // 3. Advance shell stage
    if (widgetEntries.length > 0) {
      toActiveChat();
    }

    console.info(
      `[SessionRestore] Applied restore spec: session=${restoreSpec.sessionId}, ` +
        `widgets=${widgetEntries.length}, summary=${restoreSpec.conversationSummary !== null}`
    );
  }, [restoreSpec, setChatSessionId, setPlaybookId, dispatch, toActiveChat]);

  // Show toast on 404 or error
  React.useEffect(() => {
    if (isNotFound) {
      dispatchToast(
        <Toast>
          <ToastTitle>Session not found. Starting a new session.</ToastTitle>
        </Toast>,
        { intent: "warning", timeout: 5000 }
      );
    } else if (restoreError && !isNotFound) {
      dispatchToast(
        <Toast>
          <ToastTitle>Failed to restore session: {restoreError}</ToastTitle>
        </Toast>,
        { intent: "error", timeout: 5000 }
      );
    }
  }, [isNotFound, restoreError, dispatchToast]);

  // Provide restore context to panes (conversation summary + recent messages)
  const restoreContextValue = React.useMemo<RestoreContextValue | null>(
    () =>
      restoreSpec
        ? {
            sessionId: restoreSpec.sessionId,
            conversationSummary: restoreSpec.conversationSummary,
            recentMessages: restoreSpec.recentMessages,
            hasStaleEntities: restoreSpec.hasStaleEntities,
            uploadedFiles: restoreSpec.uploadedFiles,
          }
        : null,
    [restoreSpec]
  );

  return (
    <RestoreContext.Provider value={restoreContextValue}>
      <Toaster toasterId={toasterId} position="top" />
      {/* task 071 — review-complete toast bridge; headless, shares this Toaster (§11 reuse). */}
      <ReviewCompleteToast toasterId={toasterId} />
      {children}
    </RestoreContext.Provider>
  );
}

// ---------------------------------------------------------------------------
// ThreePaneShell — public root component
// ---------------------------------------------------------------------------

/**
 * Root shell component for the SpaarkeAi Code Page (R2).
 *
 * Replaces R1's AppShell. Renders the full provider tree:
 *   PaneEventBusProvider → ShellStageManager → ThreePaneLayout
 *
 * FluentProvider is owned by App.tsx (theme detection lives there).
 * AiSessionProvider (AIPU2-076) will wrap ThreePaneLayout once implemented.
 *
 * @example
 * // From App.tsx (token prop retained for backwards compat until task 021 deletes it):
 * <FluentProvider theme={theme}>
 *   <ThreePaneShell
 *     bffBaseUrl={bffBaseUrl}
 *     entityLogicalName={entityLogicalName}
 *     entityId={entityId}
 *     matterId={matterId}
 *   />
 * </FluentProvider>
 */
export function ThreePaneShell(props: ThreePaneShellProps): React.JSX.Element {
  const styles = useStyles();
  // Spaarke Auth v2 §H-4: `token` and `isAuthenticated` props are no longer
  // consumed by this shell — auth state is read via useAiSession() (which
  // wraps useAuth()) inside the panes. The props on ThreePaneShellProps are
  // retained for now to avoid churning App.tsx; task 021 removes them entirely.
  const {
    bffBaseUrl,
    entityLogicalName,
    entityId,
    matterId,
    sessionId,
    composeMode,
    composeDocument = null,
    composeDriveId = "",
    activeWorkType,
    analysisMode,
    analysisId,
    worktype,
    subDomain,
  } = props;

  // task 050 (spec §12 / FR-14): assemble the analysis entry-matrix launch value
  // so WorkspacePane can route to the correct host (hub for new; existing by id).
  // Null unless the app was launched into an analysis entry mode — every
  // non-analysis launch keeps the default cold-load.
  //
  // task 022 (spec FR-09; hub A3 deferred deep-threading leg): `subDomain` rides alongside —
  // additive on both branches. Omitted (undefined) when the cold-load URL carried no hint,
  // which WorkspacePane's `mode='existing'` effect treats as "explicit path silent" (falls
  // through to its own DB-derived value, never a fabricated default).
  const analysisLaunch = React.useMemo<AnalysisLaunchContextValue | null>(() => {
    if (analysisMode === "existing" && analysisId) {
      return { mode: "existing", analysisId, ...(subDomain ? { subDomain } : {}) };
    }
    if (analysisMode === "new") {
      return { mode: "new", worktype, ...(subDomain ? { subDomain } : {}) };
    }
    return null;
  }, [analysisMode, analysisId, worktype, subDomain]);

  // spaarkeai-compose-r1 task 092: assemble the Compose launch context so
  // downstream panes can respond to modal-launch mode. `null` when the app is
  // not in Compose mode — consumers use `useComposeLaunch()` and fall through
  // to default behaviour when the value is null.
  // FR-05 create-on-save (task 100 + 014-split): owns the optional parent-association selection +
  // write AND the Tier-2c gate dialog that surfaces the picker. `onCreateOnSaveComplete` opens the
  // gate (it does NOT block Save — the document is already persisted); the user optionally picks a
  // parent (→ setAssociation), and confirming fires `associate(newDocumentId)` (a graceful no-op
  // when "none" is chosen, spec FR-05). Provided to the compose section factory via the launch
  // context so it fires from the transient draft's first Save completion.
  const { onCreateOnSaveComplete: onCreateOnSaveAssociationComplete, dialogProps: associationGateDialogProps } =
    useCreateOnSaveAssociationGate();

  // ontology-platform-r1 task 112 (D-26; ADR-050 launch rule (a)): the app-shell uiScale and tenant id
  // for the ONE in-app Create-wizard host mounted below.
  const { uiScale } = useUiScale();
  const tenantId = resolveTenantIdSync();

  const composeLaunch = React.useMemo<ComposeLaunchContextValue | null>(
    () =>
      composeMode === "editor"
        ? {
            composeMode: "editor",
            document: composeDocument,
            driveId: composeDriveId,
            onCreateOnSaveComplete: (newDocumentId: string): void => {
              // Opens the Tier-2c gate dialog so the user can optionally pick a parent. Non-blocking
              // (void) — the document already exists; a chosen association is written on confirm and a
              // failed/absent association is non-fatal (surfaced via the gate's own `error` state).
              onCreateOnSaveAssociationComplete(newDocumentId);
            },
            // task 041 (FR-13): forward the launch's active work type so getToolsForSurface
            // scopes the Compose AI toolbar (e.g. Agreement Review).
            activeWorkType,
          }
        : null,
    [composeMode, composeDocument, composeDriveId, activeWorkType, onCreateOnSaveAssociationComplete],
  );

  // Build the entity context for AiSessionProvider from URL params.
  // R2: entityContext is resolved at the shell level and passed down via
  // AiSessionProvider rather than inside the deleted R1 standalone provider.
  const entityContext = React.useMemo<EntityContext | null>(() => {
    if (!entityLogicalName || !entityId) return null;
    return {
      // entityLogicalName comes from URL (e.g. "sprk_matter") and may not
      // narrow to the EntityType literal union at compile time. Downstream
      // consumers normalize / map the value, so we widen via cast at the
      // source-of-truth (per task 075 minimum-viable nullability fix).
      entityType: entityLogicalName as EntityType,
      entityId,
      ...(matterId ? { matterId } : {}),
    };
  }, [entityLogicalName, entityId, matterId]);

  // spaarke-intake-pipeline-r1 task 019: the wizard's optional pre-decision step. For an intake Work Item it offers Claim
  // (one SpaarkeAi function, `claimIntakeRequest`); for every other item the provider returns null and the wizard is unchanged.
  const intakePreDecision = React.useMemo(
    () => intakePreDecisionProvider({ bffBaseUrl, authenticatedFetch: spaarkeAuthenticatedFetch }),
    [bffBaseUrl],
  );

  // ── Pane collapse state (Task 094) ──────────────────────────────────────
  //
  // Operator request: click any pane's HEADER to collapse it to a narrow
  // vertical strip (mirrors SmartToDo column collapse). All three panes
  // can be collapsed simultaneously; state persists across sessions via
  // localStorage so refresh restores the user's preference. See
  // `usePaneCollapse.ts` for the implementation + persistence shape.
  const paneCollapse = usePaneCollapse();
  const paneCollapseCtx = React.useMemo<PaneCollapseContextValue>(
    () => ({
      isCollapsed: paneCollapse.isCollapsed,
      toggle: paneCollapse.toggle,
    }),
    [paneCollapse.isCollapsed, paneCollapse.toggle]
  );

  const leftCollapsed = paneCollapse.isCollapsed("assistant");
  const centerCollapsed = paneCollapse.isCollapsed("workspace");
  const rightCollapsed = paneCollapse.isCollapsed("context");
  const toggleLeft = React.useCallback(() => paneCollapse.toggle("assistant"), [paneCollapse]);
  const toggleCenter = React.useCallback(() => paneCollapse.toggle("workspace"), [paneCollapse]);
  const toggleRight = React.useCallback(() => paneCollapse.toggle("context"), [paneCollapse]);

  return (
    <ComposeLaunchContext.Provider value={composeLaunch}>
    {/*
     * FR-13 (task 046): the Compose action bridge spans both panes so the inline
     * AI toolbar (workspace pane) can route its dispatch into the Assistant
     * pane's FIFO serial queue (ConversationPane.dispatchComposeAction, FR-18)
     * via a DIRECT dispatchConsumer call — NOT a PaneEventBus event (Spike 0 /
     * design §7.2). Placed above both panes; ConversationPane registers its
     * dispatcher, the workspace section factory consumes it. Zero new
     * PaneEventBus discriminants (ADR-030 closed union untouched).
     */}
    <ComposeActionBridgeProvider>
    {/*
     * task 001 (spaarkeai-assistant-enhancements-r3): the widget-agnostic active-item conduit spans
     * both panes so the workspace tab-focus feed (WorkspacePane) publishes the single active-item
     * handle and the assistant pane (ConversationPane) can read it. Same non-bus, sibling-pane
     * rationale as ComposeActionBridge — a plain React context carrying id/type/label ONLY, no bytes
     * (ADR-015), no new PaneEventBus discriminant (ADR-030). Placed above both panes.
     */}
    <ActiveItemConduitProvider>
    <PaneEventBusProvider>
      <AiSessionProvider
        bffBaseUrl={bffBaseUrl}
        entityContext={entityContext}
      >
        <ShellStageManager>
          <SessionRestoreManager sessionId={sessionId}>
           <AnalysisLaunchContext.Provider value={analysisLaunch}>
            <PaneCollapseContext.Provider value={paneCollapseCtx}>
              <div className={styles.shell}>
                {/*
                 * ThreePaneLayout dimensions match R1 App.tsx values (340/400/240/240/320).
                 * storageKey is namespaced to the R2 shell so sessionStorage is isolated
                 * from any residual R1 keys.
                 *
                 * Task 094: leftCollapsed / centerCollapsed / rightCollapsed +
                 * the matching toggle callbacks fully drive the layout's collapse
                 * state from `usePaneCollapse` (localStorage-backed). Each pane's
                 * PaneHeader also wires `onCollapse` so clicking the header
                 * collapses the pane. The collapsed-strip click in the layout
                 * re-expands.
                 */}
                <ThreePaneLayout
                  leftPane={<ConversationPane />}
                  centerPane={<WorkspacePane />}
                  rightPane={<ContextPaneController />}
                  storageKey="spaarke-ai-r2-shell"
                  /*
                   * Task 117 (Round 10, 2026-05-22) — Operator request: on a
                   * brand-new session with no saved pane widths, distribute
                   * the three panes as 25% / 50% / 25% of the viewport
                   * (Assistant / Workspace / Context) rather than the fixed
                   * 340/400 pixel defaults (which produced ~17/50/33 on a
                   * typical 2000px viewport — wildly off the desired layout).
                   *
                   * The fixed pixel defaults are retained as a fallback for
                   * SSR / non-browser environments and as a hard floor when
                   * the computed pixel value is below the minimum width.
                   *
                   * Precedence on each cold mount (see resolveInitialWidth):
                   *   1. sessionStorage stored pixel width (user-dragged value
                   *      persists — drag a splitter and the pixel value wins
                   *      on subsequent reloads)
                   *   2. defaultLeftWidthFrac × window.innerWidth (NEW)
                   *   3. defaultLeftWidthPx (legacy pixel default)
                   */
                  defaultLeftWidthPx={340}
                  defaultRightWidthPx={400}
                  defaultLeftWidthFrac={0.25}
                  defaultRightWidthFrac={0.25}
                  minLeftWidthPx={240}
                  minRightWidthPx={240}
                  minCenterWidthPx={320}
                  leftPaneCollapseLabel="Assistant"
                  centerPaneCollapseLabel="Workspace"
                  rightPaneCollapseLabel="Context"
                  /*
                   * Task 096 introduced the `*CollapsedIcon` props on
                   * ThreePaneLayout. Each collapsed strip now renders the
                   * same icon the pane's PaneHeader shows when expanded:
                   *   Assistant  → ChatRegular        (task 097)
                   *   Workspace  → AppsListRegular    (task 098 follow-up)
                   *   Context    → DocumentRegular    (task 099 follow-up)
                   * The rotated-text fallback is no longer used in SpaarkeAi.
                   * Operator feedback (2026-05-22): "in collapse mode use the
                   * icon only as the pane identifier, not the words."
                   */
                  leftCollapsedIcon={<ChatRegular />}
                  centerCollapsedIcon={<AppsListRegular />}
                  rightCollapsedIcon={<DocumentRegular />}
                  leftCollapsed={leftCollapsed}
                  centerCollapsed={centerCollapsed}
                  rightCollapsed={rightCollapsed}
                  onToggleLeft={toggleLeft}
                  onToggleCenter={toggleCenter}
                  onToggleRight={toggleRight}
                />
              </div>
              {/*
               * FR-05 (task 014-split): the Tier-2c gate dialog hosting the optional
               * parent-association picker. Renders inert (open=false) until a create-on-save
               * completes and `onCreateOnSaveComplete` opens it. Mounted here (inside the host
               * FluentProvider owned by App.tsx) so it overlays the whole shell; Save is never
               * blocked on it (the document is persisted before the gate opens).
               */}
              <CreateOnSaveAssociationGateDialog {...associationGateDialogProps} />
              {/*
               * ontology-platform-r1 task 112 (D-26; ADR-050 as amended, launch rule (a)): the ONE
               * in-app host for the Create Matter / Project / Event / To Do / Work Assignment wizards.
               * While it is mounted, every Console launch of those wizards — Quick Start and Assistant
               * hand-offs (launchSurface), the shared launchers, and LegalWorkspace's WorkspaceGrid —
               * opens them here in SprkModal (themed, explicit dismiss, no white platform header)
               * instead of in a navigateTo(webresource) dialog. Renders nothing until a launch.
               * The ribbon scripts are unaffected (they never reach this tree).
               */}
              <InAppWizardHost
                authenticatedFetch={spaarkeAuthenticatedFetch}
                bffBaseUrl={bffBaseUrl}
                tenantId={tenantId || undefined}
                uiScale={uiScale}
                renderers={IN_APP_WIZARD_RENDERERS}
              />
              {/*
               * ontology-platform-r1 task 058 (D-26, D-17): the ONE in-app host for the decision wizard.
               * The worklist widget raises an open-item event when a line is opened and calls
               * `launchDecisionWizard({ ...event, loadItem, lookup })`; this host then opens the wizard in
               * SprkModal here (never a navigateTo code page, never WizardModal). The widget (task 059) owns
               * the Signal read route (task 038), so it brings the item reader and the lookup search with
               * the launch. Renders nothing until a launch.
               *
               * `confirmGuardMs` (NFR-06): Next and Record decision are the same button, so a double click on
               * Next at the last action step used to record the decision before Confirm had been seen. With the
               * guard the Confirm step cannot record until it has been showing half a second.
               */}
              <DecisionWizardHost
                authenticatedFetch={spaarkeAuthenticatedFetch}
                bffBaseUrl={bffBaseUrl}
                uiScale={uiScale}
                confirmGuardMs={CONFIRM_GUARD_MS}
                preDecision={intakePreDecision}
              />
            </PaneCollapseContext.Provider>
           </AnalysisLaunchContext.Provider>
          </SessionRestoreManager>
        </ShellStageManager>
      </AiSessionProvider>
    </PaneEventBusProvider>
    </ActiveItemConduitProvider>
    </ComposeActionBridgeProvider>
    </ComposeLaunchContext.Provider>
  );
}
