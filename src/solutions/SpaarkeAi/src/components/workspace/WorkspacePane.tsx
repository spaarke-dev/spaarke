/**
 * WorkspacePane.tsx — Center pane for the SpaarkeAi three-pane shell (R2).
 *
 * Subscribes to the 'workspace' PaneEventBus channel via usePaneEvent and
 * delegates all tab lifecycle work to WorkspaceTabManager. Widget components
 * are resolved lazily from WorkspaceWidgetRegistry — no widget code is bundled
 * at shell startup.
 *
 * Handled PaneEventBus events:
 *   workspace / widget_load       — add new tab, resolve widget component, activate tab
 *   workspace / widget_update     — update existing tab's data payload
 *   workspace / widget_action     — forward action to the active tab's widget via ref
 *   conversation / playbook-selected — clear tabs (if exclusive) + seed defaultWidgets (AIPU2-102)
 *
 * Dispatched PaneEventBus events:
 *   workspace / tab_change       — emitted when the active tab changes so
 *                                  ContextPaneController can adapt its view
 *   workspace / tab_count_change — emitted when the number of open tabs changes
 *                                  so ShellStageManager can drive Stage 3↔4
 *
 * This component replaces R1's OutputPanel.tsx.
 *
 * @see WorkspaceTabManager    — tab state management (plain TS class)
 * @see WorkspaceTabManagerComponent — tab bar + active widget renderer
 * @see resolveWorkspaceWidget — lazy widget registry
 * @see ADR-021 — Fluent v9 tokens only, dark mode, no hardcoded colors
 * @see ADR-022 — React 19, functional components
 */

import * as React from 'react';
import { makeStyles, tokens, Spinner, Text } from '@fluentui/react-components';
import { AppsListRegular } from '@fluentui/react-icons';
import {
  ConfirmModal,
  PaneHeader,
  createXrmDataService,
  createXrmNavigationService,
  createXrmEmailComposeHandlers,
  searchUsersAndContacts,
  ANALYSIS_REGARDING_TARGETS,
  resolveAnalysisFilePreview,
  cleanGuid,
  getXrm,
  personalStorage,
} from "@spaarke/ui-components";
import type { AssociationResult } from "@spaarke/ui-components";
import {
  usePaneEvent,
  useDispatchPaneEvent,
  resolveWorkspaceWidget,
  getWorkspaceWidgetMetadata,
  useAiSession,
  CreateAnalysisWizardWidget,
  whenOntologyAdminGateSettled,
  resolveRestorableWorkspaceWidget,
  ONTOLOGY_ADMIN_WIDGET_TYPE,
} from '@spaarke/ai-widgets';
import type {
  WorkspacePaneEvent,
  ConversationPaneEvent,
  CreateAnalysisWizardData,
} from '@spaarke/ai-widgets';
// R6 Hotfix Wave B-G9c2 (2026-06-10): the previously-eager Summary tab
// auto-install (R5 task 038) was removed. Each summarize invocation now
// dispatches its own `workspace.widget_load` carrying the structured-
// output-stream widget type + SUMMARIZE_SCHEMA + a per-run correlationId.
// Those symbols are no longer needed at this site; capability dispatchers
// (the shared dispatchConsumer helper via its `workspaceTarget` arg +
// FilePreviewContextWidget.dispatchSummarizeOnly) own them now.
import { buildBffApiUrl, isApiError, problemOf } from '@spaarke/auth';
import { usePaneCollapseContext, useComposeLaunch, useAnalysisLaunch } from '../shell/ThreePaneShell';
// R3 ("Visible to assistant") — deep-import the cross-pane bridge hook (not the
// `@spaarke/compose-components` barrel) so this workspace-pane module does NOT transitively pull the
// TipTap editor widgets — mirrors ConversationPane's deep-import rationale. Resolves in Vite + jest.
import {
  useComposeVisibility,
  useWithdrawComposeActiveDocument,
} from '@spaarke/compose-components/context/composeActionBridge';
import { NO_DRAFT_TAB } from '@spaarke/compose-components/context/composeDraftTab';
import { MAX_RETAINED_DRAFTS, composeDraftKey } from '@spaarke/compose-components/widgets/composeDraftStore';
import {
  composeSeedKey,
  draftsOfTab,
  ledgerSourceOf,
  persistActiveComposeLogicalId,
} from '@spaarke/compose-components/widgets/composeIdentity';
// spaarkeai-assistant-enhancements-r3 task 001 — the widget-agnostic active-item conduit. The tab-focus
// feed below publishes the active single-item tab's thin handle (id/type/label; NEVER bytes — ADR-015)
// and clears it for multi-item / dashboard / no tab. Additive to the existing composeVisibility flow.
import { usePublishActiveItem, type ActiveItemHandle } from './activeItemConduit';
import { WorkspaceTabManager, distinctTabId, newTabSequence } from './WorkspaceTabManager';
import type {
  ActiveTabSnapshot,
  SerializableWorkspaceTab,
  WorkspaceTab,
  WorkspaceTabManagerState,
  WorkspaceTabPersistenceSnapshot,
} from './WorkspaceTabManager';
import { WorkspaceTabManagerComponent } from './WorkspaceTabManagerComponent';
import {
  dropStoredDrafts,
  holdsDraft,
  isKeptHere,
  keepDraftsOfDeletedSession,
  keepOwnTextOfLostSession,
  localTabsOf,
  readLocalTabCopy,
  pruneLocalTabCopy,
  removeLocalTab,
  writeLocalTabCopy,
  type LocalTab,
  type LocalTabCopy,
} from './localTabCopy';
import { OpenTabClaims, type IsTextElsewhere } from './openTabClaims';
import {
  SessionTabSaver,
  NO_SESSION_CODES,
  isTemporaryFault,
  retryDelay,
  type TabSaveProblem,
} from './sessionTabSaver';
import {
  generalTitleOf,
  ledgerSessionOf,
  reduceTabData,
  unsavedDraftHtmlOf,
  uploadSessionOf,
  withDraftHtml,
} from './sessionTabContentRules';
import { WorkspaceNotices, type DeletedChatDrafts } from './WorkspaceNotices';
import { WorkspacePaneMenu } from './WorkspacePaneMenu';
// spaarkeai-compose-r2 UNIFY — the DIRECT 'compose' widget's seed shape. Used to
// build the ribbon composeMode=editor launch seed (stored-doc pointer) that the
// workspace handler's 'compose' branch consumes.
import type { ComposeWidgetData, ComposeWidgetSeed } from './composeWidgetData';
// spaarkeai-assistant-enhancements-r2 Phase 0 Fix 2 — derive a Compose tab's
// short display label + full-filename tooltip from the loaded document, so
// multiple open Compose tabs are distinguishable in the tab strip instead of
// all reading "Compose".
import { deriveComposeTabLabel } from './composeTabLabel';
import {
  logTelemetryError,
  TELEMETRY_TAB_RESTORE_LOAD_FAILURE,
  TELEMETRY_TAB_RESTORE_SAVE_FAILURE,
  TELEMETRY_UI_ACTION_ACK_FAILURE,
} from '../../telemetry/errorTelemetry';
import { getPinnedWorkspaces, prunePinnedToKnown } from '../../services/pinnedWorkspaces';
import { onChatDeleted } from '../../services/deletedChats';
// ai-advanced-capabilities-analysis-hub-r1: headless analysis open (grid row-click →
// openSpaarkeAi target:2). Owns the code-page modal primitive (ADR-039 code-routing).
import { openSpaarkeAi } from '../../utils/launch-resolver';
// Wave 2b (task 109): the cold-load default tab is now driven by
// useWorkspaceLayouts().activeLayout (the BFF's discovered default — Daily
// Briefing in dev) instead of a hard-coded Home tab. See the auto-install
// effect below for the dispatch path.
import { useWorkspaceLayouts } from '../../hooks/useWorkspaceLayouts';
// UAT round-5 item #13 (workspace-tab persistence + resume): durable localStorage
// persistence for the UNBOUND home-surface Compose tab(s) + their in-flight review
// runs — the one surface `tabAnchorKeyForContext` (entityContext-keyed) and the
// BFF `/tabs` store (chatSessionId-keyed) both decline to cover. See the module
// header for the exact gap + design.
import {
  readComposeRunState,
  changeComposeRunState,
  upsertPersistedComposeTab,
  removePersistedComposeTab,
  movePersistedComposeTab,
  keepDraftsOfDeletedSession as keepHomeDraftsOfDeletedSession,
  keepOwnTextOfLostSession as keepOwnHomeTextOfLostSession,
  keepDraftsOfSession,
  draftTabsOf,
  clearRunInFlight,
  clearRunInFlightBySession,
  isRunResumable,
  hasFindings,
  findLatestFindingsPayload,
  draftHtmlOfEntry,
  draftTabKey,
  isTabEntry,
  removeDraftsOfTabs,
  removeStoredDrafts,
  withComposeSessionId,
  COMPOSE_RUN_IN_FLIGHT_MAX_MS,
  COMPOSE_RUN_STATE_SCHEMA_VERSION,
  type ComposeLedgerOutputLike,
  type ComposeRunPersistenceSnapshot,
} from './composeRunPersistence';
// UAT round-5 item #13 (resume poll): reuse the SHIPPED live-completion projection
// (conversation/**) so a polled compose-outputs ledger entry materializes findings
// through the EXACT same `compose_advisory_comments` receiver the live path uses —
// no re-implemented projection (§11 reuse).
import { projectFlaggedSectionsToAdvisoryComments } from '../conversation/useNdaReviewAdvisoryCommentsBridge';

// ---------------------------------------------------------------------------
// Styles — Fluent v9 tokens only (ADR-021)
// ---------------------------------------------------------------------------

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    height: '100%',
    width: '100%',
    overflow: 'hidden',
    backgroundColor: tokens.colorNeutralBackground2,
  },

  // ── First-paint / empty-state placeholder. Wave 2b (task 109) — used in
  //    two cases now: (a) the brief window between mount and the
  //    auto-install-default effect dispatching the default workspace tab,
  //    and (b) when the BFF returns NO default (cascade step 4) — the user
  //    sees an empty pane and can pick from the Workspaces dropdown.
  firstPaintPlaceholder: {
    flex: 1,
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
  },
  noTabText: {
    color: tokens.colorNeutralForeground3,
    textAlign: 'center',
  },
});

// ---------------------------------------------------------------------------
// Analysis-anchored tab persistence (task 025 / spec FR-09)
// ---------------------------------------------------------------------------
//
// Tab persistence (NFR-09, task 065) was previously gated entirely on
// `chatSessionId`: the save effect no-op'd and the restore effect settled
// immediately whenever no chat session existed yet. A pre-session tab (e.g.
// the ribbon "compose" launch, which opens a workspace tab before the user
// has sent a first chat message) therefore had NO durable store to persist
// against and was silently lost on refresh — a data-loss bug (task 025
// negative acceptance criterion).
//
// `entityContext` (the Analysis record this ThreePaneShell/WorkspacePane
// instance is bound to) is known at mount — well before any chat session is
// minted. Anchoring a fast, always-available localStorage cache on it closes
// the gap without a new BFF endpoint or server contract change (§11
// Component Justification: extends the SAME per-host-context localStorage
// keying convention `AiSessionProvider.chatSessionKeyForContext` already
// established for `chatSessionId`/`playbookId`). The BFF per-session
// PATCH/GET remains the durable, cross-device store once a session exists;
// this is an additive client-only fallback layer, not a replacement.
const TAB_ANCHOR_KEY_PREFIX = 'sprk_ai2_workspaceTabs';

interface TabAnchorEntityContext {
  entityType?: string;
  entityId?: string;
}

/**
 * Derive the localStorage key anchoring this Analysis (or other host entity)
 * record's workspace-tab snapshot. Returns null when no entity context is
 * bound (e.g. the unbound home surface) — there is no stable anchor to key
 * on in that case, and the existing chatSessionId-gated BFF path is the only
 * persistence available.
 */
export function tabAnchorKeyForContext(entityContext: TabAnchorEntityContext | null | undefined): string | null {
  if (!entityContext?.entityType || !entityContext?.entityId) return null;
  return `${TAB_ANCHOR_KEY_PREFIX}__${entityContext.entityType.toLowerCase()}:${entityContext.entityId.toLowerCase()}`;
}

// ---------------------------------------------------------------------------
// Compose instance-key derivation (spaarkeai-compose-r2 — multi-Compose-tab)
// ---------------------------------------------------------------------------

/**
 * Derive a STABLE per-document instance key from a compose open's `widgetData`.
 *
 * Compose is no longer a hard singleton: a DIFFERENT document opens a NEW tab, while the SAME
 * document reuses its existing tab. This key is the identity used to decide reuse-vs-new. It
 * prefers a durable id over a filename per source door:
 *   - draft   → `draft:<bindingId>` — the ledgerRef's `@t<turn>` suffix is STRIPPED so successive
 *               turns of the SAME drafting binding (e.g. `b1@t1`, `b1@t2`) map to ONE tab
 *               (DEF-08 single-tab reuse across re-drafts).
 *   - upload  → `upload:<sessionFileId>`
 *   - stored  → `stored:<speDriveItemId>` (or `<sprkDocumentId>` fallback)
 *   - name    → `name:<fileName>` — only when no stable id exists.
 *
 * Returns `undefined` when there is no `compose` seed at all (a source-only re-activation), OR the
 * seed carries no identifiable document (a Part-B inline-html draft, or an empty `{ upload: {} }`
 * / blank open) — the caller distinguishes those cases (source-only reuse vs blank new tab).
 *
 * The key is RE-DERIVED from the existing tab's persisted `compose` seed on every reuse decision
 * (see {@link composeTabInstanceKey}) rather than stored on `widgetData` — that keeps the seed
 * clean (its shape is asserted verbatim by tests + consumed by `buildLaunchFromSeed`) and Just
 * Works for tabs restored from persistence, which never carried a stored key.
 */
export function deriveComposeInstanceKey(widgetData: unknown): string | undefined {
  if (widgetData === null || typeof widgetData !== 'object') return undefined;
  const compose = (widgetData as { compose?: unknown }).compose;
  if (compose === null || typeof compose !== 'object') return undefined;
  const c = compose as {
    draft?: { ledgerRef?: string; fileName?: string; html?: string };
    upload?: { sessionFileId?: string; fileName?: string };
    speDriveItemId?: string;
    sprkDocumentId?: string;
    fileName?: string;
  };

  if (typeof c.draft?.ledgerRef === 'string' && c.draft.ledgerRef.length > 0) {
    // `<bindingId>@t<turn>` → strip the per-turn suffix so re-drafts of the SAME binding reuse.
    return `draft:${c.draft.ledgerRef.replace(/@t\d+$/i, '')}`;
  }
  if (typeof c.upload?.sessionFileId === 'string' && c.upload.sessionFileId.length > 0) {
    return `upload:${c.upload.sessionFileId}`;
  }
  if (typeof c.speDriveItemId === 'string' && c.speDriveItemId.length > 0) {
    return `stored:${c.speDriveItemId}`;
  }
  if (typeof c.sprkDocumentId === 'string' && c.sprkDocumentId.length > 0) {
    return `stored:${c.sprkDocumentId}`;
  }
  const fn = c.upload?.fileName ?? c.draft?.fileName ?? c.fileName;
  if (typeof fn === 'string' && fn.length > 0) {
    return `name:${fn}`;
  }
  // A compose object with no durable identity (Part-B inline html, or an empty seed) → no key.
  return undefined;
}

/** The document instance key of an existing compose tab, re-derived from its persisted seed. */
function composeTabInstanceKey(tab: { widgetData?: unknown }): string | undefined {
  return deriveComposeInstanceKey(tab.widgetData);
}

/** The key of a Compose tab in the home-surface store: an unsaved draft has no id of its own, so its tab stands for it. */
function persistedComposeKey(tab: WorkspaceTab): string | undefined {
  return holdsDraft(tab) ? draftTabKey(tab.id) : composeTabInstanceKey(tab);
}

/**
 * Whether the tab holds work of the person that is not saved, beside what its Compose editor says: an unsaved draft it was
 * opened with, text that was written in it and is only in the browser, edits of an analysis, or a Compose tab the server
 * returned without content, which may hold a draft. A tab with a drafted text of a session counts as one that does, always.
 */
function keepsUnsavedWork(tab: WorkspaceTab, sessionId: string | null | undefined): boolean {
  if (tab.widgetType === 'compose' && (tab.state || isDraftedTab(tab))) return true;
  const edits = (tab.widgetData as { draftSections?: unknown } | null)?.draftSections;
  return holdsDraft(tab) || edits != null || draftsOfTab(distinctTabId(tab.id, sessionId) ?? NO_DRAFT_TAB).length > 0;
}

/** The Compose tab shows a drafted text that its editor loads from the ledger of a session. */
const isDraftedTab = (tab: Pick<SerializableWorkspaceTab, 'widgetType' | 'widgetData'>): boolean =>
  tab.widgetType === 'compose' && !holdsDraft(tab as SerializableWorkspaceTab) && ledgerSessionOf(tab.widgetData) !== null;

type IsSessionDeleted = (sessionId: string) => boolean;

/** How long a load of stored tabs waits for the answer about the chat before. */
const PRIOR_READ_WAIT_MS = 5_000;

/** The keys of the browser's own copies of the records. */
const recordCopyKeys = (): string[] =>
  (personalStorage()?.keys() ?? []).filter(key => key.startsWith(`${TAB_ANCHOR_KEY_PREFIX}__`));

/**
 * The text that was typed in a tab without a document, which the browser keeps under the tab's id. `isPlain`: the tab comes back
 * with that text itself. A tab that was opened with a drafted text or an upload comes back with its ids instead, and its editor
 * finds the text once it has loaded the source. When the session of its drafted text is deleted, a draft of the tab counts that
 * needs no session, or one that is still there; without such a draft there is nothing to come back to.
 */
function typedTextOf(
  tab: SerializableWorkspaceTab,
  sessionId: string | null | undefined,
  isDeleted: IsSessionDeleted
): { draftTab: string; typed: ReturnType<typeof draftsOfTab>[number]; isPlain: boolean } | null {
  if (holdsDraft(tab) || tab.widgetType !== 'compose' || tab.state || composeTabInstanceKey(tab)?.startsWith('stored:')) return null;
  const draftTab = distinctTabId(tab.id, sessionId);
  if (!draftTab) return null;
  const ledgerSession = ledgerSessionOf(tab.widgetData);
  const isAnswerGone = !!ledgerSession && isDeleted(ledgerSession);
  const uploadSession = uploadSessionOf(tab.widgetData);
  const isPlain = !ledgerSession && (!uploadSession || isDeleted(uploadSession));
  const typed = draftsOfTab(draftTab).find(({ seed }) => {
    const source = ledgerSourceOf(seed)?.sessionId;
    return !source || (!isPlain && !(isAnswerGone && isDeleted(source)));
  });
  return typed ? { draftTab, typed, isPlain } : null;
}

/**
 * The tabs with unsaved text, as they are kept while the server does not have that text. A tab without a document is kept with the
 * text that was typed in it, so that it opens again and gets the text back. A tab with a drafted text or an upload is kept with its
 * ids.
 */
function tabsWithUnsavedText(
  tabs: readonly SerializableWorkspaceTab[],
  sessionId: string | null | undefined,
  isDeleted: IsSessionDeleted
): LocalTab[] {
  return tabs.flatMap((tab): LocalTab[] => {
    if (holdsDraft(tab)) return [tab];
    const text = typedTextOf(tab, sessionId, isDeleted);
    if (!text) return [];
    const { draftTab, typed, isPlain } = text;
    if (!isPlain) return [{ ...tab, isTextHere: true }];
    // The tab opens with this text from now on. What is typed later goes on as the same draft, and comes back in its place.
    if (typed.seed === '' || typed.seed.startsWith('html:')) {
      persistActiveComposeLogicalId(typed.logicalId, draftTab, composeSeedKey({ draft: { html: typed.html } }));
    }
    return [{ ...tab, widgetData: withDraftHtml(null, typed.html), isTextHere: true }];
  });
}

/**
 * A tab from the browser's own copy, to be opened: the text that was typed in it is the newest one in the editor's draft store, and
 * the text in the copy only when there is none.
 */
function withNewestText(tab: LocalTab, sessionId: string | null | undefined, isDeleted: IsSessionDeleted): LocalTab {
  if (!tab.isTextHere || !holdsDraft(tab)) return tab;
  return tabsWithUnsavedText([{ ...tab, widgetData: null }], sessionId, isDeleted)[0] ?? tab;
}

/** The draft store has as many texts as it keeps, so it can have let older ones go. */
const isDraftStoreFull = (): boolean =>
  (personalStorage()?.keys() ?? []).filter(key => key.startsWith(composeDraftKey(''))).length >= MAX_RETAINED_DRAFTS;

/**
 * The text of a tab without a source, as far as it is the person's own: the newest one that was typed in it. A text of the tab that
 * the draft store does not have was not typed, such as one drafted by the Assistant, unless the tab says that it was, or the draft
 * store can have let it go.
 */
function ownTextOf(tab: LocalTab, sessionId: string, isDeleted: IsSessionDeleted): string | null {
  const html = unsavedDraftHtmlOf(tab.widgetType, tab.widgetData);
  const typed = tabsWithUnsavedText([html === null ? tab : { ...tab, widgetData: null }], sessionId, isDeleted).find(holdsDraft);
  if (typed) return unsavedDraftHtmlOf(typed.widgetType, typed.widgetData);
  return tab.isTextHere || isDraftStoreFull() ? html : null;
}

/**
 * The ids of the open tabs without a draft of their own: what the home-surface store has for them is text that was typed in them.
 * A text in `homeTabs` for a tab with a drafted text of a session took the place of that text after `tabs` was made, so it is a
 * draft. An upload is mounted itself, and its tab offers what was typed in it.
 */
const idsWithoutDraft = (
  tabs: readonly SerializableWorkspaceTab[],
  homeTabs: ComposeRunPersistenceSnapshot | null
): string[] =>
  tabs
    .filter(tab => !tab.state && !holdsDraft(tab))
    .filter(
      tab =>
        !isDraftedTab(tab) ||
        !homeTabs?.tabs.some(entry => entry.instanceKey === draftTabKey(tab.id) && draftHtmlOfEntry(entry) !== null)
    )
    .map(tab => tab.id);

const COMPOSE_LAYOUT_NAME = 'Compose';

/**
 * The workspace `layout` is open, so it is not opened again at the start. The Compose layout opens as a tab of the type `compose`:
 * it is open when a Compose tab has neither a document nor text in its data. A tab that came back without its content does not
 * count. A tab whose typed text is only in the browser does: it comes back with that text, and no empty tab opens beside it.
 */
export function isLayoutOpen(
  tabs: readonly Pick<SerializableWorkspaceTab, 'widgetType' | 'widgetData' | 'state'>[],
  layout: { id: string; name: string }
): boolean {
  return tabs.some(tab => {
    if (tab.widgetType === 'workspace') {
      return (tab.widgetData as { layoutId?: string } | null)?.layoutId === layout.id;
    }
    return (
      layout.name === COMPOSE_LAYOUT_NAME &&
      tab.widgetType === 'compose' &&
      !tab.state &&
      composeTabInstanceKey(tab) === undefined &&
      unsavedDraftHtmlOf(tab.widgetType, tab.widgetData) === null
    );
  });
}

/**
 * An open tab shows the same thing as a saved one, so the saved one is not opened beside it. A drafted answer or an upload in which the
 * person typed is another thing than the same answer in another tab: the text is found under the id of its own tab.
 */
export function isSameTab(
  open: Pick<SerializableWorkspaceTab, 'id' | 'widgetType' | 'widgetData' | 'state'>,
  saved: SerializableWorkspaceTab
): boolean {
  if (open.state || saved.state || open.widgetType !== saved.widgetType) return false;
  const draft = unsavedDraftHtmlOf(open.widgetType, open.widgetData);
  if (draft !== null || holdsDraft(saved)) return draft === unsavedDraftHtmlOf(saved.widgetType, saved.widgetData);
  if (open.widgetType === 'compose') {
    const key = composeTabInstanceKey(saved);
    if (key === undefined || key.startsWith('name:') || key !== composeTabInstanceKey(open)) return false;
    const savedId = distinctTabId(saved.id, null);
    return open.id === saved.id || key.startsWith('stored:') || !savedId || draftsOfTab(savedId).length === 0;
  }
  if (open.widgetType === 'workspace') {
    const layoutId = (saved.widgetData as { layoutId?: string } | null)?.layoutId;
    return !!layoutId && layoutId === (open.widgetData as { layoutId?: string } | null)?.layoutId;
  }
  if (open.widgetType === 'document-viewer') {
    const documentId = (saved.widgetData as { documentId?: string } | null)?.documentId;
    if (documentId) return documentId === (open.widgetData as { documentId?: string } | null)?.documentId;
  }
  if (!getWorkspaceWidgetMetadata(open.widgetType)?.allowMultiple) return true;
  const dataOf = (tab: { widgetType: string; widgetData: unknown }): string =>
    JSON.stringify(reduceTabData(tab.widgetType, tab.widgetData));
  return open.id === saved.id && dataOf(open) === dataOf(saved);
}

/**
 * Derive the widget-agnostic ACTIVE-ITEM handle for a workspace tab (spaarkeai-assistant-enhancements-r3
 * task 001). Returns `null` for a multi-item / dashboard / non-single-item tab (or no tab) so the conduit
 * is CLEARED for those — the single-active-item invariant. `compose` (task 001) and `document-viewer`
 * (task 026, FR-11) are the two TAB-FOCUS single-item types wired here; email (task 012) instead uses
 * the sibling IN-WIDGET-SELECTION feed (`deriveEmailActiveItemFromPatch` below), because choosing a
 * different email inside the SAME open Email tab does not change `activeTabId`. The handle is a THIN
 * identity slice ONLY — id/type/label, NEVER document bytes/content (ADR-015); each branch prefers its
 * widget's own stable id and falls back to the tab id.
 */
export function deriveActiveItemHandle(tab: WorkspaceTab | null): ActiveItemHandle | null {
  if (!tab) return null;
  if (tab.widgetType === 'compose') {
    const compose = (tab.widgetData as { compose?: unknown } | null | undefined)?.compose as
      | {
          composeSessionId?: string;
          upload?: { sessionId?: string; fileName?: string | null };
          draft?: { sessionId?: string; fileName?: string | null };
          fileName?: string | null;
        }
      | undefined;
    const id =
      compose?.composeSessionId ??
      compose?.upload?.sessionId ??
      compose?.draft?.sessionId ??
      tab.id;
    const label =
      compose?.fileName ?? compose?.upload?.fileName ?? compose?.draft?.fileName ?? tab.displayName;
    return { id, type: 'compose', label: label ?? tab.displayName };
  }
  if (tab.widgetType === 'document-viewer') {
    // task 026 (FR-11) — the document-viewer's active item IS the focused tab's document
    // (tab-focus pattern, FR-04b), generalizing this SAME effect condition from Compose-only.
    // `documentId` rides on `DocumentViewerWidgetData` (`DocumentViewerWidget.tsx:99-112`) and, at
    // every current dispatch site that populates it (`WorkspacePane`'s own read-only-preview
    // fallback, `CreateAnalysisWizardWidget`'s created-file fallback), is set SYNCHRONOUSLY in the
    // SAME `widget_load` payload that creates the tab — i.e. BEFORE the tab exists, unlike Compose's
    // `composeSessionId` (which back-fills ASYNCHRONOUSLY after the editor mounts and registers,
    // the D-3 defer-issue this task verified does NOT recur here: there is no `onDataChange` /
    // `handleTabDataChange` write-back path for `documentId` on this widget, so the value present
    // at tab-creation is final for the tab's lifetime — no need to re-run this effect on a
    // widgetData mutation). A small minority of legacy dispatch sites (the upload wizard's
    // `documentIds[]` plural payload, the file-preview "toggle workspace" `fileId` payload) never
    // populate `documentId` at all; those fall back to the tab id, mirroring the Compose branch's
    // own `?? tab.id` fallback — never a null/undefined active-item id.
    const doc = (tab.widgetData as { documentId?: string; filename?: string } | null | undefined) ?? undefined;
    const id = doc?.documentId ?? tab.id;
    const label = doc?.filename ?? tab.displayName;
    return { id, type: 'document', label: label ?? tab.displayName };
  }
  // Multi-item widgets (grids), dashboards, and every not-yet-wired single-item type → no single handle.
  return null;
}

/**
 * spaarkeai-assistant-enhancements-r3 task 012 (FR-05) — the email widget's IN-WIDGET SELECTION
 * feed into the active-item conduit. The `activeItemConduit.tsx` docblock reserves TWO feed
 * patterns: tab-focus (above, `deriveActiveItemHandle` — fires only on tab SWITCH) and in-widget
 * selection (this helper) — email needs the latter because choosing a different email while the
 * SAME Email tab stays active does not change `activeTabId`, so the tab-focus effect never re-fires.
 *
 * `EmailWorkspaceWidget` (shared `Spaarke.AI.Widgets` package — CANNOT import this
 * SpaarkeAi-solution conduit per ADR-012's shared-library dependency direction) rides the EXISTING
 * `onDataChange` widget self-update seam with an extra transient `communicationId` field on the
 * patch (§11 — redirects the existing emit rather than adding a new selection model). This PURE
 * helper reads + strips that field so the persisted `widgetData` / BFF `EmailTabWidgetData`
 * contract never sees it:
 *   - `communicationId` a non-empty string → the widget selected an email; returns the id handle
 *     to publish (`{ id, type: 'email', label: subject }` — id/label ONLY, ADR-015) + the patch
 *     MINUS `communicationId` (safe to persist as-is).
 *   - `communicationId === null`           → deselect; returns a `null` handle (clears the
 *     conduit) + an EMPTY persistable patch (nothing to merge — leaves the last persisted Email
 *     carrier intact, mirroring `EmailWorkspaceWidget`'s own "don't clobber on deselect" contract).
 *   - `communicationId` absent / not an 'email' widget → not an email active-item signal; returns
 *     `null` so the caller persists the patch unchanged.
 */
export function deriveEmailActiveItemFromPatch(
  widgetType: string,
  patch: unknown
): { handle: ActiveItemHandle | null; persistablePatch: Record<string, unknown> } | null {
  if (widgetType !== 'email') return null;
  if (patch === null || typeof patch !== 'object') return null;
  const raw = patch as Record<string, unknown>;
  if (!('communicationId' in raw)) return null;

  const communicationId = raw.communicationId;
  const persistablePatch = Object.fromEntries(Object.entries(raw).filter(([key]) => key !== 'communicationId'));

  if (typeof communicationId === 'string' && communicationId.length > 0) {
    const subject = typeof raw.subject === 'string' ? raw.subject : '';
    return { handle: { id: communicationId, type: 'email', label: subject }, persistablePatch };
  }
  return { handle: null, persistablePatch };
}

// ---------------------------------------------------------------------------
// WorkspacePane
// ---------------------------------------------------------------------------

/**
 * WorkspacePane — center pane for the SpaarkeAi three-pane shell (R2).
 *
 * Owns the WorkspaceTabManager instance and drives React state from it.
 * Delegates tab bar rendering and active widget display to
 * WorkspaceTabManagerComponent.
 *
 * `headerAccessory` (spaarke-mda-darkmode-theme-r3, owner 2026-12-06) renders in the header,
 * left of the ⋮ menu; the Console passes its Light/Dark toggle there at full page.
 */
export function WorkspacePane({
  headerAccessory,
}: { headerAccessory?: React.ReactNode } = {}): React.JSX.Element {
  const styles = useStyles();
  const dispatch = useDispatchPaneEvent();

  // FIX #6 (spaarkeai-compose-r2) — the cross-pane conduit into the Compose editor's active-document
  // register. Null when no Compose editor is registered (no Compose tab open / standalone). Driven from
  // the tab-activation effect below, which withdraws through the bridge when a non-compose tab is active
  // — the withdrawal works with no editor mounted.
  const composeVisibility = useComposeVisibility();
  const withdrawActiveDocument = useWithdrawComposeActiveDocument();

  // spaarkeai-assistant-enhancements-r3 task 001 — the tab-focus feed's stable publisher into the
  // widget-agnostic active-item conduit. Inert no-op off-shell (no ActiveItemConduitProvider mounted).
  const publishActiveItem = usePublishActiveItem();

  // ---------------------------------------------------------------------------
  // Auth surface — NFR-09 tab persistence (task 065)
  //
  // Per ADR-028: `authenticatedFetch` is obtained from useAiSession() (never
  // snapshotted as a prop or token string). `bffBaseUrl` + `chatSessionId`
  // also come from the session provider so write-through targets the correct
  // session and we can no-op cleanly when no session id is set yet.
  // ---------------------------------------------------------------------------

  const { bffBaseUrl, authenticatedFetch, chatSessionId, isAuthenticated, entityContext } = useAiSession();

  // ---------------------------------------------------------------------------
  // Analysis entry-matrix launch (task 050 — spec §12 / FR-14)
  //
  // Published by ThreePaneShell from the URL params (openSpaarkeAi analysis
  // deep-link, ADR-039 CODE path — NOT surfaceLaunchRegistry). Null unless the
  // app was launched into an analysis entry mode. Drives the analysis
  // auto-install effect below (hub for 'new'; existing analysis for 'existing').
  // ---------------------------------------------------------------------------
  const analysisLaunch = useAnalysisLaunch();

  // ---------------------------------------------------------------------------
  // Host-coupled Dataverse services for the Analysis creation wizard (task 050
  // thread 1 — spec FR-12/FR-14).
  //
  // `create-analysis-wizard` (@spaarke/ai-widgets, task 040) is context-agnostic
  // by design (ADR-012): it accepts `dataService`/`navigationService`/`searchUsers`
  // as injected props and MUST NOT construct Xrm-coupled services itself. The
  // SpaarkeAi SOLUTION is the correct layer to resolve them from the Xrm host
  // context — the SAME `createXrmDataService()` / `createXrmNavigationService()` /
  // `searchUsersAndContacts()` factories ConversationPane already uses (per
  // DATA-ACCESS-DECISION-CRITERIA: host-context Xrm.WebApi, no BFF/OBO). Injected
  // into the wizard's `widgetData` in the workspace `widget_load` handler below, so
  // EVERY dispatcher of that type (the hub Agreement Review card in 2a, the
  // record-driven modal in 2b) gets a fully-wired wizard — closing the interim
  // "Connecting to workspace services…" gap task 030 deferred here.
  // ---------------------------------------------------------------------------
  const analysisWizardDataService = React.useMemo(() => createXrmDataService(), []);
  const analysisWizardNavigationService = React.useMemo(() => createXrmNavigationService(), []);
  const analysisWizardSearchUsers = React.useCallback(
    (query: string) => searchUsersAndContacts(analysisWizardDataService, query),
    [analysisWizardDataService]
  );
  // Send Email step composer handlers (task 182, D-219): recipient pane, record lookup, upload, templates, AI draft.
  const analysisWizardEmailComposeHandlers = React.useMemo(
    () => createXrmEmailComposeHandlers({ authenticatedFetch, bffBaseUrl }),
    [authenticatedFetch, bffBaseUrl]
  );

  // SPE container resolver for the Analysis wizard's file upload (UAT #7 fix,
  // 2026-07-30). The wizard's `onFinish` throws "No storage container is configured
  // for your business unit" when `speContainerId` is empty — the root cause was that
  // the modal host never supplied a `resolveSpeContainerId`. This is the SAME
  // current-user → business-unit → `sprk_containerid` chain every shipped Create
  // wizard uses (useWizardPageBootstrap.ts / the Create* code pages). Pure Dataverse
  // Web API via the Xrm host global (no BFF/OBO); the GUID-strip on userId is required.
  const resolveAnalysisSpeContainerId = React.useCallback(async (): Promise<string> => {
    // Shared cross-frame walker (task 081 / C-8).
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    const xrm: any = getXrm(['webApi', 'utility']);
    if (!xrm?.WebApi?.retrieveRecord) throw new Error("Xrm.WebApi not available");
    const userId: string = cleanGuid(xrm.Utility.getGlobalContext().userSettings.userId);
    const user = await xrm.WebApi.retrieveRecord("systemuser", userId, "?$select=_businessunitid_value");
    const buId = user["_businessunitid_value"] as string;
    if (!buId) throw new Error("Could not resolve business unit");
    const bu = await xrm.WebApi.retrieveRecord("businessunit", buId, "?$select=sprk_containerid");
    return (bu["sprk_containerid"] as string) || "";
  }, []);

  // ---------------------------------------------------------------------------
  // Create Analysis wizard MODAL host (ai-advanced-capabilities-analysis-hub-r1
  // tabbed Quick Start). The Quick Start "Agreement Review" card dispatches
  // `open_create_analysis_wizard`; we host `CreateAnalysisWizardWidget` here as a
  // MODAL (`embedded: false`) — it does NOT take a workspace tab, and on finish it
  // opens its result tab exactly as today. WorkspacePane already injects the
  // wizard's Xrm services (above) and is where the result tab lands, so it is the
  // correct host.
  // ---------------------------------------------------------------------------
  const [createAnalysisModal, setCreateAnalysisModal] = React.useState<{
    open: boolean;
    workTypeValue?: number;
    workTypeLabel?: string;
  }>({ open: false });

  // Regarding pre-set: resolve from the host entityContext (the record the
  // SpaarkeAi surface was launched in — e.g. a Matter/Project modal). Mirrors the
  // logic the retired AnalysisHub cards used; only the supported ADR-024 targets
  // (Matter/Project/Document) force a regarding. Absent/unsupported host → no
  // forced regarding (the wizard opens with an empty, user-editable lookup).
  const analysisInitialAssociation = React.useMemo<AssociationResult | undefined>(() => {
    const entityType = entityContext?.entityType;
    const recordId = entityContext?.entityId;
    if (!entityType || !recordId) return undefined;
    const supported = ANALYSIS_REGARDING_TARGETS.some(t => t.entityType === entityType);
    if (!supported) return undefined;
    return { entityType, recordId, recordName: recordId };
  }, [entityContext?.entityType, entityContext?.entityId]);

  // Task 025 (FR-09): the Analysis-record anchor tab persistence keys on — see the
  // module-scope block above. Memoized on the entity identity fields (entityContext
  // itself is a fresh object per AiSessionProvider render).
  const tabAnchorKey = React.useMemo(
    () => tabAnchorKeyForContext(entityContext),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [entityContext?.entityType, entityContext?.entityId]
  );

  // ---------------------------------------------------------------------------
  // Tab manager — single instance per WorkspacePane mount
  // ---------------------------------------------------------------------------

  // Forwarding ref: the manager's onPersistChange callback dereferences this
  // on every mutation. The actual `persistTabs` function below is rebuilt with
  // useCallback (it captures sessionId/bffBaseUrl) and assigned into the ref
  // on each render — so the manager always calls the latest persistTabs.
  const persistTabsRef = React.useRef<((snapshot: WorkspaceTabPersistenceSnapshot) => void) | null>(null);

  // Round 4 Fix 4: Forwarding ref for the active-tab-change signal. Same
  // pattern as persistTabsRef — keeps the manager construction stable while
  // letting the dispatch closure capture the latest `dispatch` reference.
  const activeTabChangeRef = React.useRef<((snapshot: ActiveTabSnapshot) => void) | null>(null);
  /** The tab last announced as active. */
  const announcedTabIdRef = React.useRef<string | null>(null);

  /** The tabs whose Compose editor holds unsaved work now, each with the logical id of the unsaved draft that the editor shows. */
  const unsavedTabsRef = React.useRef(new Map<string, string | undefined>());
  /** The tabs that offer unsaved text which their editor does not show. The editor itself need not hold unsaved work. */
  const moreTextTabsRef = React.useRef(new Set<string>());
  const forgetTabRef = React.useRef<((tab: WorkspaceTab) => void) | null>(null);
  /** A tab was not opened, because every open one holds unsaved work. */
  const [isTabRefused, setIsTabRefused] = React.useState(false);

  // Stable manager reference — never recreated across re-renders.
  // The onPersistChange / onActiveTabChange callbacks are themselves stable;
  // they just dispatch through the current ref values (so updates to deps
  // refresh cleanly without re-instantiating the manager).
  const managerRef = React.useRef<WorkspaceTabManager>(
    new WorkspaceTabManager({
      firstSequence: newTabSequence(),
      holdsUnsavedWork: tab => unsavedTabsRef.current.has(tab.id) || keepsUnsavedWork(tab, chatSessionIdRef.current),
      onTabEvicted: tab => forgetTabRef.current?.(tab),
      onPersistChange: snapshot => {
        persistTabsRef.current?.(snapshot);
      },
      onActiveTabChange: snapshot => {
        activeTabChangeRef.current?.(snapshot);
      },
    })
  );

  // React state mirrors the manager's snapshot; triggers re-renders.
  const [tabState, setTabState] = React.useState<WorkspaceTabManagerState>(() => managerRef.current.getSnapshot());

  // UAT round-4 (item #10a): true while a review whose progress modal was dismissed ("Continue working
  // in background") is STILL running server-side. Fed purely by the additive
  // `nda_review_background_run` broadcast (useNdaReviewRunProgress, Assistant pane); drives the tiny
  // circular progress indicator on the running Compose tab header (WorkspaceTabManagerComponent). Goes
  // false when the run reaches a terminal state - completion then flows through the existing
  // ReviewCompleteToast rules, unchanged.
  const [composeReviewRunningInBackground, setComposeReviewRunningInBackground] = React.useState(false);

  /** Sync React state with the current manager snapshot. */
  // task 023 (FR-06) — open embedded-layout snapshot broadcaster. Held in a ref so
  // `syncState` (below) stays [] -stable; the real implementation (which closes over
  // `dispatch`) is installed by the effect near `broadcastActiveTabChange`. No-op until then.
  const broadcastTabsSnapshotRef = React.useRef<(tabs: readonly WorkspaceTab[]) => void>(() => {});

  const syncState = React.useCallback((): void => {
    const snapshot = managerRef.current.getSnapshot();
    setTabState(snapshot);
    // task 023 (FR-06): broadcast the open embedded-layout id set on EVERY tab-set
    // mutation (this is the single choke point every add/close/restore funnels through)
    // so the Assistant's ConversationPane can gate its "open Daily Briefing / Smart To Do"
    // follow-on cards on already-open state — WITHOUT reaching into this pane's private
    // tab manager (panes stay bus-decoupled, ADR-030). Via a ref so `syncState` keeps its
    // stable [] identity (it's called from ~10 imperative sites + effects).
    broadcastTabsSnapshotRef.current(snapshot.tabs);
  }, []);

  // ---------------------------------------------------------------------------
  // Debounced write-through — NFR-09 (task 065)
  //
  // The manager fires onPersistChange synchronously on every mutation. Two
  // copies are written, each once per ~200ms burst: the browser's own copy
  // (`localTabCopy`, for a surface bound to a record) and the server's
  // (`sessionTabSaver`, once there is a session whose stored tabs this browser
  // has). Neither failure closes or changes an open tab.
  // ---------------------------------------------------------------------------

  const [saveProblem, setSaveProblem] = React.useState<{ sessionId: string; problem: TabSaveProblem } | null>(null);
  const [deletedChatDrafts, setDeletedChatDrafts] = React.useState<DeletedChatDrafts | null>(null);
  const tabRequestRef = React.useRef({ bffBaseUrl, authenticatedFetch, tabAnchorKey });
  tabRequestRef.current = { bffBaseUrl, authenticatedFetch, tabAnchorKey };

  const saverRef = React.useRef<SessionTabSaver | null>(null);
  saverRef.current ??= new SessionTabSaver({
    isSameTab,
    send: async (sessionId, body) => {
      const request = tabRequestRef.current;
      const url = buildBffApiUrl(request.bffBaseUrl, `/ai/chat/sessions/${encodeURIComponent(sessionId)}/tabs`);
      await request.authenticatedFetch(url, {
        method: 'PATCH',
        headers: {
          'Content-Type': 'application/json',
          Accept: 'application/json',
        },
        body: JSON.stringify(body),
      });
    },
    onProblem: (sessionId, problem) => setSaveProblem(problem ? { sessionId, problem } : null),
    onSaved: sessionId => {
      // The server holds these texts now, so the browser's own copies of them can go. A tab that it holds without the text that was
      // typed in it stays there: a save of another window that leaves the tab out takes it off the server.
      const isStored = (tabId: string, html: string): boolean => saver.isDraftStored(sessionId, tabId, html);
      const anchorKey = tabRequestRef.current.tabAnchorKey;
      if (anchorKey) dropStoredDrafts(anchorKey, isStored, sessionId);
      if (readComposeRunState(Date.now())?.tabs.some(isTabEntry)) {
        const isOpenHere = (tabId: string): boolean => claimsRef.current.has(tabId);
        changeHomeTabs(entries => removeStoredDrafts(entries, isStored, sessionId, isOpenHere));
      }
    },
    onFailure: (sessionId, err) =>
      logTelemetryError(TELEMETRY_TAB_RESTORE_SAVE_FAILURE, {
        sessionId,
        message: err instanceof Error ? err.message : String(err),
      }),
    onRefused: (sessionId, openTabs) => {
      // The copy of a record has the tabs already: it is written when they change.
      if (tabRequestRef.current.tabAnchorKey) return;
      // The content of a tab can have changed since the save was sent.
      // One that is not open any more was closed, and is not named.
      const isOpen = sessionId === chatSessionIdRef.current;
      const { tabs } = managerRef.current.serializeForPersistence();
      keepHomeText(isOpen ? tabs.filter(({ id }) => openTabs.some(tab => tab.id === id)) : openTabs, sessionId);
    },
    onDeleted: (sessionId, openTabs) => {
      const own = takeOverTextOfDeletedSources();
      const tabs = openTabs.map(tab => own.get(tab.id) ?? tab);
      const drafts = tabsWithUnsavedText(tabs, sessionId, isSessionDeleted);
      const anchorKey = tabRequestRef.current.tabAnchorKey;
      let isKept: boolean;
      if (anchorKey) {
        isKept = keepDraftsOfDeletedSession(anchorKey, sessionId, drafts, isTextElsewhere);
      } else {
        changeHomeTabs((entries, now) => keepHomeDraftsOfDeletedSession(entries, sessionId, drafts, now));
        const written = readComposeRunState(Date.now())?.tabs ?? [];
        isKept = drafts.every(tab =>
          written.some(
            entry =>
              entry.instanceKey === draftTabKey(tab.id) &&
              draftHtmlOfEntry(entry) === unsavedDraftHtmlOf(tab.widgetType, tab.widgetData)
          )
        );
      }
      // The copies of the other surfaces keep their text as they do for a chat that is not open. The one of this surface has no
      // tab of the session any more, so it stays as it is.
      keepTextOfDeletedChat(sessionId);
      // Of a tab whose content is not shown, nothing is said.
      const isAnyShown = drafts.some(tab => holdsDraft(tab) || unsavedTabsRef.current.has(tab.id));
      if (isAnyShown) setDeletedChatDrafts(isKept ? 'kept' : 'not-kept');
    },
  });
  const saver = saverRef.current;
  /** The deleted sessions this window knows of, beside those the saver has found out about. */
  const deletedSessionsRef = React.useRef(new Set<string>());
  const isSessionDeleted = React.useCallback(
    (sessionId: string): boolean => saver.isDeleted(sessionId) || deletedSessionsRef.current.has(sessionId),
    [saver]
  );

  /** The session that unsaved text in the browser belongs to: none, when the session is deleted. */
  const sessionOfDrafts = React.useCallback(
    (sessionId: string | null | undefined): string | undefined =>
      sessionId && !isSessionDeleted(sessionId) ? sessionId : undefined,
    [isSessionDeleted]
  );

  /**
   * The rule for every write of the browser's own copies, which all windows share: the text of a tab goes from a copy only through the
   * window that has the tab, or once the server has it. A tab whose id does not tell it apart from other tabs has no claim.
   */
  const isTextElsewhere = React.useCallback<IsTextElsewhere>(
    ({ id, sessionId, html, isKept }) => {
      if (distinctTabId(id, null) === null || claimsRef.current.has(id)) return false;
      if (sessionId && isSessionDeleted(sessionId)) return false;
      if (html !== null && saver.isDraftStored(sessionId, id, html)) return false;
      return isKept || draftsOfTab(id).length > 0;
    },
    [saver, isSessionDeleted]
  );
  const changeHomeTabs = React.useCallback(
    (
      change: (entries: ComposeRunPersistenceSnapshot | null, now: number) => ComposeRunPersistenceSnapshot | null
    ): void => {
      const now = Date.now();
      const isOpenHere = (tabId: string): boolean =>
        managerRef.current.getSnapshot().tabs.some(({ id }) => id === tabId);
      changeComposeRunState(entries => change(entries, now), isTextElsewhere, now, undefined, isOpenHere);
    },
    [isTextElsewhere]
  );

  /**
   * Chat `sessionId`, which is not open here, was deleted. No session opens the tabs that the browser's own copies keep for it, so the
   * text the person typed in them is kept without a session, in every copy: a chat can have been open on more than one record.
   */
  const keepTextOfDeletedChat = React.useCallback(
    (sessionId: string): void => {
      // A tab that is kept with its text needs only its session taken off.
      const textOf = (tabs: readonly LocalTab[]): LocalTab[] =>
        tabsWithUnsavedText(tabs.filter(tab => !holdsDraft(tab)), sessionId, isSessionDeleted);
      changeHomeTabs((entries, now) => {
        const tabs = (entries?.tabs ?? []).filter(entry => entry.sessionId === sessionId);
        const drafts = textOf(draftTabsOf({ version: COMPOSE_RUN_STATE_SCHEMA_VERSION, tabs }, sessionId));
        return tabs.length > 0 ? keepHomeDraftsOfDeletedSession(entries, sessionId, drafts, now) : entries;
      });
      for (const key of recordCopyKeys()) {
        const tabs = (readLocalTabCopy(key)?.tabs ?? []).filter(tab => tab.sessionId === sessionId);
        if (tabs.length > 0) keepDraftsOfDeletedSession(key, sessionId, textOf(tabs), isTextElsewhere);
      }
    },
    [isSessionDeleted, changeHomeTabs, isTextElsewhere]
  );

  /** The server holds the unsaved text of the tab. It never does for text that was typed in a tab which it has without a text. */
  const isTextStored = React.useCallback(
    (tab: SerializableWorkspaceTab, sessionId: string | null | undefined): boolean => {
      const html = unsavedDraftHtmlOf(tab.widgetType, tab.widgetData);
      return html !== null && saver.isDraftStored(sessionId, tab.id, html);
    },
    [saver]
  );

  /**
   * Keep the unsaved text of the open tabs `openTabs` in the home-surface store, as far as the server does not hold it. The text of
   * an open tab belongs to the session that is open now, so an entry the tab has from another one goes.
   */
  const keepHomeText = React.useCallback(
    (openTabs: readonly SerializableWorkspaceTab[], sessionId: string | null | undefined): void => {
      const owner = sessionOfDrafts(sessionId);
      const kept = tabsWithUnsavedText(openTabs, sessionId, isSessionDeleted).filter(
        tab => !isTextStored(tab, sessionId)
      );
      changeHomeTabs((entries, now) =>
        keepDraftsOfSession(removeDraftsOfTabs(entries, owner, idsWithoutDraft(openTabs, entries)), kept, now, owner)
      );
    },
    [isTextStored, sessionOfDrafts, isSessionDeleted, changeHomeTabs]
  );

  /** Write the open tabs to the copy of a record. A tab in which the person typed goes with that text, or says that there is one. */
  const writeLocalCopy = React.useCallback(
    (anchorKey: string, snapshot: WorkspaceTabPersistenceSnapshot, sessionId: string | null | undefined): void => {
      const tabs = snapshot.tabs.map(tab => tabsWithUnsavedText([tab], sessionId, isSessionDeleted)[0] ?? tab);
      writeLocalTabCopy(
        anchorKey,
        { ...snapshot, tabs },
        sessionOfDrafts(sessionId),
        (tabId, html) => saver.isDraftStored(sessionId, tabId, html),
        isTextElsewhere
      );
      const isOpenHere = (tabId: string): boolean =>
        managerRef.current.getSnapshot().tabs.some(({ id }) => id === tabId);
      void pruneLocalTabCopy(anchorKey, claimsRef.current, isOpenHere, isTextElsewhere);
    },
    [saver, sessionOfDrafts, isSessionDeleted, isTextElsewhere]
  );

  /** Keep the unsaved text of the open tabs `tabs` where the browser's own copy of this surface is. */
  const keepTextHere = React.useCallback(
    (tabs: readonly SerializableWorkspaceTab[], sessionId: string | null | undefined): void => {
      const anchorKey = tabRequestRef.current.tabAnchorKey;
      if (anchorKey) writeLocalCopy(anchorKey, managerRef.current.serializeForPersistence(), sessionId);
      else keepHomeText(tabs, sessionId);
    },
    [writeLocalCopy, keepHomeText]
  );

  /**
   * The session with the source of a drafted text was deleted, so a tab cannot load it again. The unsaved draft that an open editor
   * shows, and only that one, is the tab's own from here on: the tab opens with it, or offers it when the tab has something else
   * that can be loaded. A tab whose content is not shown stays as it is. Returns the tabs that were changed, by id.
   */
  const takeOverTextOfDeletedSources = React.useCallback((): Map<string, SerializableWorkspaceTab> => {
    const manager = managerRef.current;
    const sessionId = chatSessionIdRef.current;
    const isGone = (source: string | null | undefined): boolean => !!source && isSessionDeleted(source);
    const changedIds = [...unsavedTabsRef.current].flatMap(([tabId, shownId]) => {
      const tab = manager.getSnapshot().tabs.find(({ id }) => id === tabId);
      const isAnswerGone = !!tab && isDraftedTab(tab) && isGone(ledgerSessionOf(tab.widgetData));
      const draftTab = distinctTabId(tabId, sessionId);
      const shown = draftTab ? draftsOfTab(draftTab).find(({ logicalId }) => logicalId === shownId) : undefined;
      if (!shown) return [];
      const source = ledgerSourceOf(shown.seed)?.sessionId;
      if (source ? !isGone(source) : !isAnswerGone) return [];
      persistActiveComposeLogicalId(shown.logicalId, draftTab, composeSeedKey({ draft: { html: shown.html } }));
      if (!isAnswerGone) return [];
      if (!tabRequestRef.current.tabAnchorKey) {
        // The home-surface store has the tab under its answer until now.
        const priorKey = composeTabInstanceKey(tab);
        changeHomeTabs(entries => {
          const prior = entries?.tabs.find(entry => entry.instanceKey === priorKey && entry.tabId === tabId);
          return prior ? removePersistedComposeTab(entries, prior.instanceKey) : entries;
        });
      }
      manager.updateTab(tabId, withDraftHtml(null, shown.html));
      return [tabId];
    });
    const changed = manager.serializeForPersistence().tabs.filter(({ id }) => changedIds.includes(id));
    if (changed.length > 0) {
      keepTextHere(changed, sessionId);
      syncState();
    }
    return new Map(changed.map(tab => [tab.id, tab]));
  }, [isSessionDeleted, keepTextHere, syncState, changeHomeTabs]);

  /**
   * An editor holds unsaved work, or has written its text. A tab finds that text only when the tab itself is opened again, so the
   * browser's own copy names it until the server holds that text, whether or not it holds the tab. The text of an answer whose
   * session was deleted becomes the tab's own. A blank page is named with the text as it is now: two blank pages with the same text
   * would open as one.
   */
  const handleTabUnsavedWorkChange = React.useCallback(
    (tabId: string, hasUnsavedWork: boolean, shownDraftId?: string, hasMoreText?: boolean): void => {
      if (hasMoreText) moreTextTabsRef.current.add(tabId);
      else if (hasMoreText === false) moreTextTabsRef.current.delete(tabId);
      if (!hasUnsavedWork) {
        unsavedTabsRef.current.delete(tabId);
        return;
      }
      unsavedTabsRef.current.set(tabId, shownDraftId);
      const sessionId = chatSessionIdRef.current;
      if (takeOverTextOfDeletedSources().has(tabId)) return;
      const tab = managerRef.current.serializeForPersistence().tabs.find(({ id }) => id === tabId);
      const text = tab ? typedTextOf(tab, sessionId, isSessionDeleted) : null;
      if (!tab || !text) return;
      const anchorKey = tabRequestRef.current.tabAnchorKey;
      const kept = anchorKey
        ? readLocalTabCopy(anchorKey)?.tabs.find(copy => copy.id === tabId && isKeptHere(copy))
        : readComposeRunState(Date.now())?.tabs.find(({ instanceKey }) => instanceKey === draftTabKey(tabId));
      const isKept =
        !!kept &&
        kept.sessionId === sessionOfDrafts(sessionId) &&
        unsavedDraftHtmlOf('compose', kept.widgetData) === (text.isPlain ? text.typed.html : null);
      if (!isKept) keepTextHere([tab], sessionId);
    },
    [sessionOfDrafts, isSessionDeleted, keepTextHere, takeOverTextOfDeletedSources]
  );

  /** The upload a Compose tab was opened from, by tab id, once it was saved as a document: opening the upload again shows that tab. */
  const savedUploadsRef = React.useRef(new Map<string, string>());
  React.useEffect(() => {
    saver.start();
    return () => saver.stop();
  }, [saver]);

  const pendingLocalCopyRef = React.useRef<(() => void) | null>(null);
  const localCopyTimerRef = React.useRef<number | null>(null);

  /** Write the waiting local copy now, or drop it. */
  const endLocalCopyWait = React.useCallback((write: boolean): void => {
    if (localCopyTimerRef.current !== null) window.clearTimeout(localCopyTimerRef.current);
    localCopyTimerRef.current = null;
    const pending = pendingLocalCopyRef.current;
    pendingLocalCopyRef.current = null;
    if (write) pending?.();
  }, []);

  /** The Compose tabs that this window, and no other one, has open. */
  const claimsRef = React.useRef(new OpenTabClaims());
  const holdOpenTabs = React.useCallback((sessionId: string | null | undefined): void => {
    // The manager's own tabs: one that was opened is there before it is rendered.
    const { tabs } = managerRef.current.getSnapshot();
    claimsRef.current.hold(
      tabs.flatMap(tab => ((tab.widgetType === 'compose' || holdsDraft(tab)) && distinctTabId(tab.id, sessionId)) || [])
    );
  }, []);
  React.useEffect(() => holdOpenTabs(chatSessionId), [tabState.tabs, chatSessionId, holdOpenTabs]);
  const isUnmountedRef = React.useRef(false);
  React.useEffect(() => {
    const claims = claimsRef.current;
    isUnmountedRef.current = false;
    return () => {
      isUnmountedRef.current = true;
      claims.releaseAll();
    };
  }, []);

  const persistTabs = React.useCallback(
    (snapshot: WorkspaceTabPersistenceSnapshot): void => {
      // Task 025 (FR-09): the local copy is anchored on the bound record — NOT gated on chatSessionId —
      // so a pre-session/ribbon-compose tab survives a refresh.
      if (tabAnchorKey) {
        endLocalCopyWait(false);
        pendingLocalCopyRef.current = () => writeLocalCopy(tabAnchorKey, snapshot, chatSessionId);
        localCopyTimerRef.current = window.setTimeout(() => endLocalCopyWait(true), 200);
      }
      if (chatSessionId && bffBaseUrl && isAuthenticated) saver.save(chatSessionId, snapshot);
    },
    [chatSessionId, tabAnchorKey, bffBaseUrl, isAuthenticated, saver, writeLocalCopy, endLocalCopyWait]
  );

  // Update the forwarding ref every render so the manager calls the latest
  // persistTabs (which captures the latest sessionId/bffBaseUrl deps).
  React.useEffect(() => {
    persistTabsRef.current = persistTabs;
  }, [persistTabs]);

  /**
   * The server does not return chat `sessionId` any more: it is deleted, or the person may not read it any more. The browser's
   * own copies keep only the person's own text of it, for new blank pages, and nothing that the server returned for the chat.
   */
  const noteLostChat = React.useCallback(
    (sessionId: string): void => {
      deletedSessionsRef.current.add(sessionId);
      const textOf = (tab: LocalTab): string | null => ownTextOf(tab, sessionId, isSessionDeleted);
      changeHomeTabs(entries => keepOwnHomeTextOfLostSession(entries, sessionId, textOf));
      const anchorKey = tabRequestRef.current.tabAnchorKey;
      for (const key of recordCopyKeys()) {
        keepOwnTextOfLostSession(key, sessionId, key === anchorKey, isTextElsewhere, textOf);
      }
      keepTextOfDeletedChat(sessionId);
    },
    [changeHomeTabs, isTextElsewhere, isSessionDeleted, keepTextOfDeletedChat]
  );

  // The open conversation was deleted, here or in another window. The server answers a save with that, and then the text of the
  // unsaved drafts is kept here (see `onDeleted` above). What the browser keeps for another chat is changed at once.
  React.useEffect(
    () =>
      onChatDeleted(sessionId => {
        if (sessionId === chatSessionId) persistTabs(managerRef.current.serializeForPersistence());
        else {
          deletedSessionsRef.current.add(sessionId);
          takeOverTextOfDeletedSources();
          keepTextOfDeletedChat(sessionId);
        }
      }),
    [chatSessionId, persistTabs, takeOverTextOfDeletedSources, keepTextOfDeletedChat]
  );

  // ---------------------------------------------------------------------------
  // D-F3 UI-action truthfulness — client-ack (FR-A1-08 / task AIR2-037)
  //
  // A server-initiated `widget_load` (no tabId) carrying a `frameId` means the
  // emitting tool call (e.g. SendWorkspaceArtifactHandler's workspace_open_tab
  // frame) is WAITING for this exact ack before its tool result can complete
  // truthfully. Fired ONLY after the tab is actually materialized
  // (manager.addTab below) — never before — so the ack is a genuine confirmation,
  // not a hopeful echo of the frame. Fire-and-forget: on failure the server-side
  // wait simply times out and the tool call reports an honest failure to the
  // model (never a fabricated success) — there is no user-facing retry needed.
  // ---------------------------------------------------------------------------

  const sendUiActionAck = React.useCallback(
    (frameId: string): void => {
      if (!chatSessionId || !bffBaseUrl || !isAuthenticated) return;

      const ackUrl = buildBffApiUrl(bffBaseUrl, `/ai/chat/sessions/${encodeURIComponent(chatSessionId)}/ack`);
      void authenticatedFetch(ackUrl, {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json',
          Accept: 'application/json',
        },
        body: JSON.stringify({ frameId }),
      }).catch(err => {
        logTelemetryError(TELEMETRY_UI_ACTION_ACK_FAILURE, {
          sessionId: chatSessionId,
          message: err instanceof Error ? err.message : String(err),
        });
      });
    },
    [chatSessionId, bffBaseUrl, isAuthenticated, authenticatedFetch]
  );

  // ---------------------------------------------------------------------------
  // FR-34 D-F3 honest CONTENT-render ack — deferral map (task 071)
  //
  // The base D-F3 loop (above) acks a server `workspace_open_tab` frame the moment
  // the TAB SHELL is materialized (manager.addTab). That is correct for a plain
  // layout open, but WRONG for a CONTENT-bearing open — a chat "open as a document"
  // frame that carries a full-document draft SEED
  // (widgetData.compose.draft.{ledgerRef,sessionId}, DEF-08). For those, the tab
  // opening is NOT the draft rendering: a seed that fails to materialize would still
  // ack tab-open (false "the draft is in the editor" — the exact R2-D fabrication).
  //
  // So for a draft-seeded frame we DEFER: stash the server frame id keyed by the
  // draft's ledgerRef here (instead of acking on tab-open), and fire the ack only
  // when ComposeWorkspace emits `workspace.compose_content_rendered` for that
  // ledgerRef (the editor actually rendered the seeded body). If it never renders,
  // we never ack → the server's WaitForAckAsync times out → honest failure. Plain
  // (non-seeded) opens are UNCHANGED: they still ack on tab-open below.
  const pendingRenderAcksRef = React.useRef<Map<string, string>>(new Map());

  // ---------------------------------------------------------------------------
  // Active-tab signal — Round 4 Fix 4 (2026-05-21)
  //
  // Foundation signal for cross-pane coordination: when the active workspace
  // tab changes, broadcast `active_widget_changed` on the `workspace` channel
  // so future subscribers (Assistant + Context panes) can scope themselves to
  // the active workspace context. NO consumers are wired in this task — this
  // is the signal infrastructure only.
  //
  // The dispatch is mediated by activeTabChangeRef so the WorkspaceTabManager
  // ref stays stable across renders even as `dispatch` evolves.
  // ---------------------------------------------------------------------------

  const broadcastActiveTabChange = React.useCallback(
    (snapshot: ActiveTabSnapshot): void => {
      // Skip events that have no active tab — they're a "no active context"
      // state that subscribers can derive from a separate `session_reset` or
      // `tabs_clear` event when needed.
      if (!snapshot.tabId || !snapshot.widgetType) return;

      dispatch('workspace', {
        type: 'active_widget_changed',
        widgetType: snapshot.widgetType,
        // FR-B1/FR-C3 (task 020): resolve the widget's declared closed
        // contextType from the registry so subscribers (e.g. the FR-A1 focus
        // stamp) can scope to the active tab's surface kind. `undefined` for
        // widgets that declared none (registry lookup miss or omitted field).
        widgetContextType: getWorkspaceWidgetMetadata(snapshot.widgetType)?.contextType,
        widgetData: snapshot.widgetData,
        tabId: snapshot.tabId,
        displayName: snapshot.displayName ?? snapshot.widgetType,
      });
    },
    [dispatch]
  );

  React.useEffect(() => {
    activeTabChangeRef.current = snapshot => {
      announcedTabIdRef.current = snapshot.tabId;
      broadcastActiveTabChange(snapshot);
    };
  }, [broadcastActiveTabChange]);

  // task 023 (FR-06) — broadcast the open embedded-layout id set for sibling-pane
  // open-tab gating. Only `widgetType: 'workspace'` tabs (embedded LegalWorkspaceApp
  // layouts — Daily Briefing / Smart To Do / Calendar / …) carry a `widgetData.layoutId`;
  // every other tab kind (document viewers, Compose, wizards) contributes nothing, so the
  // emitted set is exactly the open layouts. Installed into the ref `syncState` calls.
  const broadcastTabsSnapshot = React.useCallback(
    (tabs: readonly WorkspaceTab[]): void => {
      const openLayoutIds = tabs
        .filter((t) => t.widgetType === 'workspace')
        .map((t) => (t.widgetData as { layoutId?: string } | null)?.layoutId)
        .filter((id): id is string => typeof id === 'string' && id.length > 0);
      dispatch('workspace', { type: 'workspace_tabs_snapshot', openLayoutIds });
    },
    [dispatch]
  );

  React.useEffect(() => {
    broadcastTabsSnapshotRef.current = broadcastTabsSnapshot;
  }, [broadcastTabsSnapshot]);

  // On unmount: write a waiting local copy, which may hold a draft that is stored nowhere else.
  React.useEffect(() => () => endLocalCopyWait(true), [endLocalCopyWait]);

  // ---------------------------------------------------------------------------
  // Restore on mount — NFR-09 (task 065)
  //
  // Fetches the persisted tab snapshot for the current chat session and
  // adds its tabs beside the ones that are open. 404 is benign (no tabs to
  // restore). After any other failure the session's tabs are unknown: nothing
  // is saved for it, the local copy is not opened, and the read is tried
  // again; the workspace settles meanwhile, so the person can work.
  //
  // G-P3 UAT round-3 R3-3 (2026-07-07): `tabRestoreSettled` sequences the
  // auto-install-default and pin auto-open effects AFTER this restore. Before
  // this gate existed, the auto-install effect's `addTab` routinely landed
  // FIRST on refresh (its layouts fetch resolves faster than restore's
  // GET + widget resolution), which (a) opened a default tab beside the
  // persisted ones and
  // (b) fired the debounced PATCH write-through, OVERWRITING the server
  // store with only the fresh default tab (App Insights: SaveTabs
  // tabCount=2 at 16:48:10Z → refresh GET 16:49:05Z → SaveTabs tabCount=1
  // at 16:49:07Z with a freshly-numbered wstab-1-workspace id). Chat-opened
  // (workspace_open_tab bridge) and menu-opened tabs were BOTH persisted
  // correctly — the loss happened entirely on the restore path.
  // ---------------------------------------------------------------------------

  const [tabRestoreSettled, setTabRestoreSettled] = React.useState(false);
  /** The session `tabRestoreSettled` was last raised for: after a switch the tabs of the new one are awaited again. */
  const [settledSessionId, setSettledSessionId] = React.useState<string | null | undefined>(undefined);

  /** The stored tabs of the session are here (or there is no session): the browser's own copies may be opened. */
  const [areStoredTabsHere, setAreStoredTabsHere] = React.useState(false);
  const [isTabLoadFailed, setIsTabLoadFailed] = React.useState(false);
  /** Raised by "Try again" to read the session's tabs once more. */
  const [tabLoadRequest, setTabLoadRequest] = React.useState(0);

  /** The session of the existing Analysis this page was opened for: undefined until known, null when it has none. */
  const [analysisSessionId, setAnalysisSessionId] = React.useState<string | null | undefined>(undefined);

  // FR-D1 (spaarkeai-assistant-enhancements-r2) — in-place SESSION SWITCH support.
  //
  // `lastRestoredSessionIdRef` holds the id of the session whose tabs this manager
  // currently reflects. It distinguishes the initial cold-load restore (null → first
  // session — nothing to clear) from a genuine in-place session SWITCH (session A →
  // session B, i.e. reopening a History entry). On a switch the manager still holds
  // the PRIOR session's tabs, so the restore effect below must clear them FIRST —
  // otherwise the prior tabs stay visible on the reopened session AND get PATCHed
  // onto the reopened session's /tabs store (the overwrite hazard).
  const lastRestoredSessionIdRef = React.useRef<string | null>(null);

  /** How the current session was opened: loading it again keeps that. `isDocumentOnly`: its stored tabs stay out of view. */
  const openingRef = React.useRef<{ sessionId: string | null; isSwitch: boolean; isDocumentOnly: boolean } | null>(null);

  const isExistingAnalysis = analysisLaunch?.mode === 'existing';

  /** The reads that loads of stored tabs wait for: one of them can say that its chat is lost. */
  const tabReadsRef = React.useRef(new Set<Promise<void>>());

  /**
   * The session's stored tabs, or null when the server knows no such session. When it says that it does not have the session any
   * more, `onLost` is called, also when nothing waits for the tabs any more. Any other failure is thrown.
   */
  const loadStoredTabs = React.useCallback(
    async (
      sessionId: string,
      onLost: (sessionId: string) => void
    ): Promise<WorkspaceTabPersistenceSnapshot | null> => {
      const url = buildBffApiUrl(bffBaseUrl, `/ai/chat/sessions/${encodeURIComponent(sessionId)}/tabs`);
      try {
        const response = await authenticatedFetch(url, { method: 'GET', headers: { Accept: 'application/json' } });
        const stored = (await response.json()) as Partial<WorkspaceTabPersistenceSnapshot>;
        deletedSessionsRef.current.delete(sessionId);
        return { tabs: Array.isArray(stored.tabs) ? stored.tabs : [], activeTabId: stored.activeTabId ?? null };
      } catch (err) {
        if (!isApiError(err, 404)) throw err;
        if (NO_SESSION_CODES.includes(problemOf(err)?.errorCode)) onLost(sessionId);
        return null;
      }
    },
    [bffBaseUrl, authenticatedFetch]
  );

  // FR-D1: set when a compose `widget_load` ADOPTS a session (the wizard→review
  // hand-off, or the cold-load compose re-adoption — both carry `composeSessionId`
  // and drive `ConversationPane.handleSelectHistorySession` to change chatSessionId
  // to that same session). Those flows intentionally show JUST the adopted document,
  // not the session's full stored tab set (mirroring the analysis-existing rule
  // below), so the session-switch clear below must NOT wipe the just-opened compose
  // tab. The session's stored tabs stay out of view and go with every save, so they
  // stay stored. This is a precise causal marker written by WorkspacePane's own compose
  // widget_load handler — not a timing heuristic.
  const composeAdoptionSessionRef = React.useRef<string | null>(null);

  // Task 025 (FR-09): the BFF (chatSessionId-keyed) restore remains the durable,
  // cross-device path once a session exists — UNCHANGED below. It is no longer the
  // ONLY restore path: when there is no session yet (pre-session/ribbon-compose tab)
  // OR the BFF has no tabs for this session (404 — e.g. a session freshly promoted
  // from a pre-session tab whose saves only ever reached localStorage so far), this
  // effect falls back to the Analysis-anchored local copy (tabAnchorKey) instead
  // of leaving the workspace silently Home-only. A draft that only the local copy
  // holds is opened in every case.
  React.useEffect(() => {
    if (!bffBaseUrl || !isAuthenticated) return;

    // Focused analysis open (headless modal / entry 2c–2d "open existing analysis"): show an
    // INDEPENDENT session with ONLY this analysis loaded — the accumulated workspace tab set
    // (the server-session tabs and the per-Analysis local copy) is NOT shown. The
    // existing-analysis effect below mounts JUST the Compose document; the Assistant pane
    // restores the bound session's conversation via session_switch. Settle immediately so that
    // (tabRestoreSettled-gated) effect can proceed. (Owner UAT 2026-07-31: the headless analysis
    // modal must open independent, not reopen the full workspace tabs.)
    // The bound session's stored tabs are still loaded, once it is the current one: they stay
    // out of view and go with every save. Reopening the session from History shows all of them.
    const isAnalysisSessionAwaited =
      isExistingAnalysis &&
      (analysisSessionId === undefined ||
        (analysisSessionId !== null &&
          chatSessionId !== analysisSessionId &&
          lastRestoredSessionIdRef.current === null));
    if (isAnalysisSessionAwaited) {
      setTabRestoreSettled(true);
      return;
    }

    const isLoaded =
      !!chatSessionId && lastRestoredSessionIdRef.current === chatSessionId && saver.isReceived(chatSessionId);
    if (isLoaded) return;

    // The prior session's last change goes to that session, before its tabs are cleared below.
    if (lastRestoredSessionIdRef.current) saver.flush(lastRestoredSessionIdRef.current);
    endLocalCopyWait(true);
    if (chatSessionId) saver.expect(chatSessionId);

    // FR-D1 (spaarkeai-assistant-enhancements-r2) — clear-before-restore on an
    // in-place SESSION SWITCH (reopening a History entry via
    // ConversationPane.handleSelectHistorySession → setChatSessionId).
    //
    // A switch is chatSessionId changing FROM a previously-restored session TO a
    // different one. The manager still holds the prior session's tabs, so
    // without clearing first (a) the prior session's tabs remain visible on the
    // reopened session and (b) they get PATCHed onto the reopened session's /tabs
    // store — corrupting it (the overwrite hazard). Clear FIRST so the GET+restore
    // below repopulates from the reopened session's OWN store.
    //
    // EXCLUDED — compose adoption: when the switch's target session was just adopted
    // by a compose widget_load (composeAdoptionSessionRef), the just-opened compose
    // tab must survive — those flows intentionally show JUST the adopted document, not
    // the session's full stored tab set, so clearing would wipe the document they opened.
    //
    // ESCALATION (POML <escalation>): compose tabs on a real History switch ARE
    // cleared. This does NOT silently discard unsaved work: the compose document is
    // server-authoritative (ADR-049 — OOXML byte-store on the server, TipTap is a
    // lossy view) and, on the home surface, additionally persisted in localStorage
    // (composeRunPersistence — removal is explicit-close only). Clearing the TAB
    // therefore never destroys the document; it is re-restored from the reopened
    // session's own store. No in-flight UNSAVED artifact is silently lost, so the
    // "risk losing an in-flight unsaved tab" trigger is evaluated-and-not-fired (the
    // residual editor-flush-cadence question is surfaced to the orchestrator).
    const isSessionSwitch =
      !!chatSessionId &&
      lastRestoredSessionIdRef.current !== null &&
      lastRestoredSessionIdRef.current !== chatSessionId;
    const isComposeAdoption =
      !!chatSessionId && composeAdoptionSessionRef.current === chatSessionId;
    const opening =
      openingRef.current?.sessionId === (chatSessionId ?? null)
        ? openingRef.current
        : {
            sessionId: chatSessionId ?? null,
            isSwitch: isSessionSwitch,
            isDocumentOnly: isComposeAdoption || (isExistingAnalysis && openingRef.current === null),
          };
    openingRef.current = opening;
    // From here on the open tabs are those of this session, also when the person goes on before its tabs are here.
    lastRestoredSessionIdRef.current = chatSessionId ?? null;
    if (isSessionSwitch) {
      const manager = managerRef.current;
      const priorTabs = manager.getSnapshot().tabs;
      if (!isComposeAdoption) {
        // History reopen — FULL clear (incl. any compose tab; the document survives
        // per the ADR-049 rationale above). Only touch the store if there is
        // something to clear.
        if (priorTabs.some((t) => t.kind === 'widget')) {
          manager.clearAllTabs();
          // clearAllTabs() just scheduled a write of the now-EMPTY tab set to the local copy. Drop it: the
          // tabs were cleared from view, not closed. Nothing is sent to the server, because this session's
          // stored tabs are still awaited (see `saver.expect` above).
          endLocalCopyWait(false);
          syncState();
        }
      } else if (priorTabs.some((t) => t.kind === 'widget' && (t.widgetType !== 'compose' || holdsDraft(t)))) {
        // Compose adoption (Finding 2 guard): the adoption skips the FULL clear so the
        // just-opened compose tab survives — but the manager may still hold NON-compose
        // tabs from the PRIOR session (e.g. the home default layout at a cold-load
        // re-adoption, or whatever the user had open before an in-session wizard→review
        // hand-off). Those do NOT belong to the adopted session and would otherwise
        // ride onto it on the next write-through. Clear them while PRESERVING compose
        // (the adopted document + any compose work-product) — the same preserve
        // semantics the exclusive-playbook path uses. An unsaved draft belongs to the
        // session it was opened in: it is stored there, or in the browser's copy for it.
        manager.clearAllTabs({ preserveWidgetTypes: ['compose'] });
        for (const tab of priorTabs) if (holdsDraft(tab)) manager.closeTab(tab.id);
        syncState();
      }
    }

    let cancelled = false;
    let retryTimer: number | null = null;
    const isCancelled = (): boolean => cancelled;
    const manager = managerRef.current;

    // Ontology task 104 (D-22): the 'ontology-admin' tab is registered only after the capability probe answers
    // (main.tsx step 2b). Start waiting for it NOW (bounded, ONTOLOGY_ADMIN_GATE_RESTORE_WAIT_MS) but do not block the
    // tabs GET on it: the wait overlaps the GET, and `addTabs` below awaits it only when the tabs being restored
    // hold an 'ontology-admin' tab, so every other restore, default-layout install and pinned-tab auto-open runs at the
    // same time as before. Restore resolves through resolveRestorableWorkspaceWidget, which skips a persisted admin tab
    // the gate has not made available.
    const gateSettled = whenOntologyAdminGateSettled();
    const addTabs = async (snapshot: WorkspaceTabPersistenceSnapshot): Promise<void> => {
      if (snapshot.tabs.length === 0) return;
      if (snapshot.tabs.some((t) => t.widgetType === ONTOLOGY_ADMIN_WIDGET_TYPE)) await gateSettled;
      if (cancelled) return;
      await manager.restoreFromPersistence(snapshot, resolveRestorableWorkspaceWidget, {
        addToOpenTabs: true,
        isSameTab,
        isCancelled,
      });
    };

    const settle = (): void => {
      syncState();

      // Notify ShellStageManager about the restored tab count so it can
      // advance to the appropriate stage (Stage 3 / Stage 4).
      dispatch('workspace', {
        type: 'tab_count_change',
        tabCount: manager.getSnapshot().tabs.length,
      });

      // FR-D1: consume the one-shot compose-adoption marker now that this session's
      // restore settled.
      if (composeAdoptionSessionRef.current === chatSessionId) {
        composeAdoptionSessionRef.current = null;
      }

      // R3-3: settle on EVERY terminal path (server success, local fallback,
      // no anchor at all, or error) so the auto-install-default + pin
      // auto-open effects below can proceed.
      setTabRestoreSettled(true);
      setSettledSessionId(chatSessionId ?? null);

      // A restore selects a tab without announcing it: the other panes are told here which tab is active. A tab that stays
      // open and active while its chat begins is known to them; tab ids repeat across chats, so a switch always tells.
      const active = manager.getActiveTab();
      if (!active) {
        announcedTabIdRef.current = null;
      } else if ((opening.isSwitch && !isComposeAdoption) || active.id !== announcedTabIdRef.current) {
        activeTabChangeRef.current?.({
          tabId: active.id,
          widgetType: active.widgetType,
          widgetData: active.widgetData,
          displayName: active.displayName,
          kind: active.kind,
        });
      }
    };

    /**
     * After a failed read the start opens an empty Compose tab. When the stored tabs come later and have an empty one too, that one
     * stays, because its text can be in another browser. Of the tabs `ids`, the empty ones without typed text are closed.
     */
    const closeEmptyComposeOf = (ids: ReadonlySet<string>, storedActiveId: string | null): void => {
      const { tabs, activeTabId } = manager.getSnapshot();
      const isEmptyCompose = (tab: WorkspaceTab): boolean =>
        tab.widgetType === 'compose' && isLayoutOpen([tab], { id: '', name: COMPOSE_LAYOUT_NAME });
      const storedEmpty = tabs.find(tab => !ids.has(tab.id) && isEmptyCompose(tab));
      if (!storedEmpty) return;
      const extra = tabs.filter(
        tab =>
          ids.has(tab.id) &&
          isEmptyCompose(tab) &&
          !unsavedTabsRef.current.has(tab.id) &&
          !keepsUnsavedWork(tab, chatSessionId ?? null)
      );
      if (extra.some(tab => tab.id === activeTabId)) {
        const isStoredActiveOpen = tabs.some(tab => tab.id === storedActiveId && !ids.has(tab.id));
        manager.setActiveTab(isStoredActiveOpen && storedActiveId ? storedActiveId : storedEmpty.id);
      }
      for (const tab of extra) manager.closeTab(tab.id);
    };

    const load = async (failures: number): Promise<void> => {
      const openBefore = manager.getSnapshot().tabs;
      let stored: WorkspaceTabPersistenceSnapshot | null = null;
      if (chatSessionId) {
        try {
          const read = loadStoredTabs(chatSessionId, noteLostChat);
          const forget = (): void => void tabReadsRef.current.delete(answered);
          const answered: Promise<void> = read.then(forget, forget);
          tabReadsRef.current.add(answered);
          stored = await read;
        } catch (err) {
          if (cancelled) return;
          logTelemetryError(TELEMETRY_TAB_RESTORE_LOAD_FAILURE, {
            sessionId: chatSessionId,
            message: err instanceof Error ? err.message : String(err),
          });
          // What this session has stored is unknown: nothing is saved for it and the local copy stays closed.
          if (failures === 0) settle();
          setIsTabLoadFailed(true);
          if (isTemporaryFault(err)) retryTimer = window.setTimeout(() => void load(failures + 1), retryDelay(failures));
          return;
        }
        if (cancelled) return;
      }

      // A read for the chat before this one can still be under way, and can say that it is lost: the copies are read after it,
      // unless it takes so long that this chat would be held back.
      if (tabReadsRef.current.size > 0) {
        await Promise.race([
          Promise.all(tabReadsRef.current),
          new Promise(resolve => window.setTimeout(resolve, PRIOR_READ_WAIT_MS)),
        ]);
        if (isCancelled()) return;
      }

      const isCopyOpened = !opening.isDocumentOnly && (opening.isSwitch || !isExistingAnalysis);
      const readCopy = (): LocalTabCopy | null => (tabAnchorKey ? readLocalTabCopy(tabAnchorKey) : null);
      const readHomeDrafts = (): LocalTab[] =>
        isHomeSurfaceRef.current ? draftTabsOf(readComposeRunState(Date.now()), chatSessionId) : [];
      // The server returned a tab without its text, and the tab does not find the text by itself: the text took the place of the
      // answer the tab was opened with, or the text of a blank page is only in the browser's own copy. The tab opens with the text,
      // unless another window has it open. Then it opens as the server returned it.
      const drafts = (isCopyOpened ? [...localTabsOf(readCopy(), chatSessionId), ...readHomeDrafts()] : []).filter(
        (tab) => holdsDraft(tab) && distinctTabId(tab.id, null) !== null
      );
      const newerTabs = new Map(
        (stored?.tabs ?? []).flatMap(tab => {
          const isBlank = tab.widgetType === 'compose' && !holdsDraft(tab) && composeTabInstanceKey(tab) === undefined;
          const hasNoText = isDraftedTab(tab) || (isBlank && !typedTextOf(tab, chatSessionId, isSessionDeleted));
          const newer = !tab.state && hasNoText ? drafts.find(({ id }) => id === tab.id) : undefined;
          return newer ? [[tab.id, newer] as const] : [];
        })
      );
      const freeIds = new Set<string>();
      const newerOpener = {};
      try {
        await Promise.all(
          [...newerTabs.keys()].map(async id => {
            if (await claimsRef.current.claim(id, newerOpener)) freeIds.add(id);
          })
        );
        if (cancelled) return;
        if (stored && !opening.isDocumentOnly) {
          const openedMeanwhile = new Set(manager.getSnapshot().tabs.map(({ id }) => id));
          await addTabs({
            ...stored,
            tabs: stored.tabs.map(tab => {
              const newer = freeIds.has(tab.id) ? newerTabs.get(tab.id) : undefined;
              return newer ? withNewestText(newer, chatSessionId, isSessionDeleted) : tab;
            }),
          });
          if (!isCancelled() && failures > 0) closeEmptyComposeOf(openedMeanwhile, stored.activeTabId);
        }
        if (cancelled) return;
        if (freeIds.size > 0) holdOpenTabs(chatSessionId);
      } finally {
        claimsRef.current.release(newerOpener);
      }

      if (isCopyOpened) {
        // The local copy is for a session without stored tabs, and for a tab with unsaved text that the server did not return.
        // After a session switch it holds the tabs of the prior session, so only those with text are taken from it. A draft whose
        // tab the server returned without its content stays in the copy, unopened.
        const isLocalCopyNeeded = !opening.isSwitch && !manager.getSnapshot().tabs.some((t) => t.kind === 'widget');
        const heldBackIds = (stored?.tabs ?? []).filter((t) => t.state).map((t) => t.id);
        const copy = readCopy();
        // Text that was typed in a tab that is still open: the session changed, not the page.
        const isTabOpen = ({ id }: SerializableWorkspaceTab): boolean =>
          distinctTabId(id, null) !== null && openBefore.some((open) => open.id === id && !open.state && !holdsDraft(open));
        // The server returned the tab the text was typed in, and that tab finds the text by itself.
        const isTextOfStoredTab = (tab: SerializableWorkspaceTab): boolean =>
          !!chatSessionId &&
          (stored?.tabs ?? []).some(
            (t) => t.id === tab.id && (!holdsDraft(tab) || typedTextOf(t, chatSessionId, isSessionDeleted) !== null)
          );
        const opener = {};
        // Another window that has a tab open writes its text there: the tab stays in the browser's copy for later.
        const isFreeHere = (tab: SerializableWorkspaceTab): Promise<boolean> => {
          const draftTab = distinctTabId(tab.id, chatSessionId);
          const hasText = holdsDraft(tab) || (!!draftTab && draftsOfTab(draftTab).length > 0);
          return hasText ? claimsRef.current.claim(draftTab ?? tab.id, opener) : Promise.resolve(true);
        };
        const kept = [
          ...localTabsOf(copy, chatSessionId).filter((t) => isLocalCopyNeeded || isKeptHere(t)),
          ...readHomeDrafts(),
        ].filter((t) => !heldBackIds.includes(t.id) && !newerTabs.has(t.id) && !isTabOpen(t) && !isTextOfStoredTab(t));
        try {
          const areFree = await Promise.all(kept.map(isFreeHere));
          if (cancelled) return;
          await addTabs({
            tabs: kept
              .filter((_, index) => areFree[index])
              .map(tab => withNewestText(tab, chatSessionId, isSessionDeleted)),
            activeTabId: isLocalCopyNeeded ? (copy?.activeTabId ?? null) : null,
          });
          if (cancelled) return;
          holdOpenTabs(chatSessionId);
        } finally {
          claimsRef.current.release(opener);
        }
      }

      setIsTabLoadFailed(false);
      setAreStoredTabsHere(true);
      const open = manager.serializeForPersistence();
      // Nothing is ever saved for a chat that is lost.
      const isChatLost = !!chatSessionId && deletedSessionsRef.current.has(chatSessionId);
      if (chatSessionId && !isChatLost) {
        saver.received(chatSessionId, stored, opening.isDocumentOnly ? open : undefined);
      }
      // From here on the copy of the record has the tabs of this session, and no longer those of the one before.
      if (opening.isSwitch && tabAnchorKey) writeLocalCopy(tabAnchorKey, open, chatSessionId);
      settle();

      // Tabs the session does not have yet (opened before its stored ones were here, or from the local copy) are saved now.
      const storedIds = new Set((stored?.tabs ?? []).map((t) => t.id));
      const isAnyNew = freeIds.size > 0 || open.tabs.some((t) => !storedIds.has(t.id));
      if (chatSessionId && (isAnyNew || saver.hasUnsentIds(chatSessionId))) {
        persistTabs(open);
      }
    };
    void load(0);

    return () => {
      cancelled = true;
      if (retryTimer !== null) window.clearTimeout(retryTimer);
      // FR-D1 (Finding 1 — leak-proof marker): the compose-adoption marker is a
      // one-shot consumed at settle (above). If THIS run was a compose adoption whose
      // restore is CANCELLED before it settles (the user switches again before the
      // async GET resolves), the settle-consume never runs and the marker would leak —
      // a later genuine History reopen of this same session would then see
      // isComposeAdoption===true, SKIP the overwrite clear, and let the prior session's
      // tabs corrupt it. Reset the marker here (guarded to THIS run's session so a
      // newer adoption's marker for a DIFFERENT session is never wiped) so a cancelled
      // adoption can't suppress a later clear.
      if (composeAdoptionSessionRef.current === chatSessionId) {
        composeAdoptionSessionRef.current = null;
      }
    };
    // authenticatedFetch is a stable module-level function from @spaarke/auth
    // (returned by useAiSession() but identical reference across renders).
    // Including it in deps would re-fire the effect needlessly.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [chatSessionId, tabAnchorKey, bffBaseUrl, isAuthenticated, isExistingAnalysis, analysisSessionId, tabLoadRequest]);

  // "Try again" on a tab the server returned without its content.
  const [tryingTabIds, setTryingTabIds] = React.useState<readonly string[]>([]);
  const handleTabTryAgain = React.useCallback(
    async (tabId: string): Promise<void> => {
      if (!chatSessionId) return;
      setTryingTabIds((ids) => [...ids, tabId]);
      try {
        // The page stays on the chat: a save of the open tabs is refused, which keeps their text and says so.
        const saveOpenTabs = (): void => {
          if (chatSessionIdRef.current === chatSessionId) persistTabs(managerRef.current.serializeForPersistence());
        };
        const returned = (await loadStoredTabs(chatSessionId, saveOpenTabs))?.tabs.find((t) => t.id === tabId);
        if (returned) {
          const Component = await resolveRestorableWorkspaceWidget(returned.widgetType).catch(() => null);
          // The answer is for the session that was open then: another one can have a tab with the same id.
          if (chatSessionIdRef.current !== chatSessionId) return;
          managerRef.current.replaceStateTab(returned, Component);
          syncState();
        }
      } catch (err) {
        logTelemetryError(TELEMETRY_TAB_RESTORE_LOAD_FAILURE, {
          sessionId: chatSessionId,
          message: err instanceof Error ? err.message : String(err),
        });
      } finally {
        setTryingTabIds((ids) => ids.filter((id) => id !== tabId));
      }
    },
    [chatSessionId, loadStoredTabs, persistTabs, syncState]
  );

  // ---------------------------------------------------------------------------
  // Auto-install default workspace tab — Wave 2b (task 109)
  //
  // The hard-coded "Home" tab (formerly installed via
  // WorkspaceTabManager.ensureHomeTab + WorkspaceHomeTab) is GONE. Round 8
  // operator decision Option B: architectural unity — every workspace
  // (Corporate Workspace, the 4 Wave 2a Dataverse-seeded system layouts,
  // and user-created layouts) flows through the same `widget_load →
  // WorkspaceLayoutWidget → LegalWorkspaceApp(embedded) → section factories`
  // pipeline. The cold-load tab is therefore the BFF's discovered default
  // (typically "Daily Briefing" in dev, per Wave 2a's seed) — NOT a code-
  // local Home tab.
  //
  // The BFF's GetDefaultLayoutAsync cascade (task 109 BFF changes):
  //   1. Per-user default (user's customized choice)
  //   2. Dataverse system default (sprk_issystem=true + sprk_isdefault=true)
  //   3. Hard-coded system flagged as global default (forward-compat path)
  //   4. null — no default; we render an empty pane.
  //
  // Coordination with task 101's pin auto-open (effect declared below):
  //   - If the resolved default is in the pinned list, this effect SKIPS the
  //     dispatch and lets the pin auto-open handle it (the pin loop opens
  //     pinned workspaces in their persisted order; the default IS opened
  //     because it's pinned).
  //   - If the default is NOT pinned, this effect dispatches it independently
  //     as the first tab.
  //
  // Subscription-race fix carried forward from task 101: defer the dispatch
  // to a macrotask via setTimeout(..., 0). The usePaneEvent('workspace', ...)
  // subscription below is registered in its own useEffect that runs AFTER
  // this one in React's commit order; without the macrotask deferral the
  // dispatch lands on a zero-subscriber channel and is silently dropped.
  //
  // Step 4 fallback: if activeLayout is null (BFF returned null OR no
  // layouts at all), do NOT install any tab. The user sees an empty workspace
  // pane and can pick from the Workspaces dropdown. This is acceptable — no
  // default tab is the correct UX when the system has no default to offer.
  // ---------------------------------------------------------------------------

  const { activeLayout, layouts, isLoading: areLayoutsLoading } = useWorkspaceLayouts({
    bffBaseUrl,
    authenticatedFetch,
    isAuthenticated,
  });

  // A restored layout tab has a general title until the person's own list of layouts is here.
  React.useEffect(() => {
    let isChanged = false;
    for (const tab of tabState.tabs) {
      if (tab.widgetType !== 'workspace' || tab.state || tab.displayName !== generalTitleOf('workspace')) continue;
      const layoutId = (tab.widgetData as { layoutId?: string } | null)?.layoutId;
      const name = layouts.find((layout) => layout.id === layoutId)?.name;
      if (!name || name === tab.displayName) continue;
      managerRef.current.setTabTitle(tab.id, name);
      isChanged = true;
    }
    if (isChanged) syncState();
  }, [tabState.tabs, layouts, syncState]);

  // spaarkeai-compose-r2 UNIFY (completes the R1 flip): when App.tsx was
  // launched with `composeMode=editor` (ribbon Open-in-Compose modal path), we
  // NO LONGER install the "Compose" workspace LAYOUT tab (widgetType
  // 'workspace'). Instead the compose-launch auto-install effect below opens a
  // DIRECT 'compose' widget tab (widgetType 'compose'), so EVERY Compose mount
  // is protected by the keep-mounted-hidden keep-alive
  // (WorkspaceTabManagerComponent) and never unmounts on a tab switch (the
  // transient/Browse doc survives). Non-compose default layouts (Daily
  // Briefing, dashboards, …) still flow through the 'workspace' LAYOUT door.
  const composeLaunch = useComposeLaunch();
  const isComposeLaunch = composeLaunch?.composeMode === 'editor';

  // Build the DIRECT-widget seed from the launch context's stored document.
  // main.tsx parses the ribbon URL params (sprkDocumentId / speDriveItemId /
  // speDriveId / speFileName) into `composeLaunch.document` + `.driveId`; we map
  // them onto the stored-document door of the compose seed. An empty seed (no
  // document — should not happen for the ribbon path, which always carries a
  // stored doc) opens the Compose empty state.
  const composeLaunchSeed = React.useMemo<ComposeWidgetSeed>(() => {
    if (!isComposeLaunch) return {};
    const doc = composeLaunch?.document ?? null;
    const driveId = composeLaunch?.driveId ?? '';
    const seed: ComposeWidgetSeed = {};
    if (doc?.speDriveItemId) seed.speDriveItemId = doc.speDriveItemId;
    if (doc?.sprkDocumentId) seed.sprkDocumentId = doc.sprkDocumentId;
    if (driveId) seed.speDriveId = driveId;
    if (doc?.fileName) seed.fileName = doc.fileName;
    return seed;
  }, [isComposeLaunch, composeLaunch]);

  // The NON-compose default layout still auto-installs through the 'workspace'
  // LAYOUT door (unchanged). In compose-launch mode the layout auto-install
  // effect early-returns so we don't open the BFF default BEHIND the Compose
  // tab — the compose-Direct effect owns the mount.
  const layoutForAutoInstall = activeLayout;

  const autoInstalledDefaultRef = React.useRef<boolean>(false);
  React.useEffect(() => {
    if (!isAuthenticated) return;
    // spaarkeai-compose-r2 UNIFY: in compose-launch mode the DIRECT 'compose'
    // tab is installed by the dedicated effect below — skip the layout
    // auto-install entirely so we don't ALSO open the BFF default layout behind
    // the Compose tab (the ribbon user must land ONLY on the editor).
    if (isComposeLaunch) return;
    // task 050 (spec §12 / FR-14): in an analysis entry mode the dedicated
    // analysis auto-install effect below owns the cold-load tab (the hub for
    // 'new', the existing analysis for 'existing') — skip the BFF default layout
    // so the analysis user lands ONLY on the analysis surface.
    if (analysisLaunch) return;
    // R3-3 (2026-07-07): wait for the NFR-09 tab restore to settle so the
    // `alreadyOpen` check below sees the RESTORED tabs. Without this gate the
    // default-tab addTab raced restore, no-op'd it (hasNonHomeTab guard) and
    // its write-through overwrote the persisted store — refresh lost every tab.
    if (!tabRestoreSettled) return;
    if (autoInstalledDefaultRef.current) return; // run once per mount
    if (!layoutForAutoInstall) return; // wait for the layout to resolve, or stay empty if null

    // Defer the guard arming until after we actually have a default to
    // process so a transient `layoutForAutoInstall === null` (cold load before
    // fetch resolves) doesn't lock the effect out.
    autoInstalledDefaultRef.current = true;

    const manager = managerRef.current;

    // Skip if this layout is already open (e.g. NFR-09 tab restore brought
    // it back from the last session).
    if (isLayoutOpen(manager.getSnapshot().tabs, layoutForAutoInstall)) return;

    // Skip if the default is in the pinned list — the pin auto-open effect
    // below will open it; we don't want to double-dispatch.
    const isPinned = getPinnedWorkspaces().some(p => p.layoutId === layoutForAutoInstall.id);
    if (isPinned) return;

    // Defer to a macrotask so usePaneEvent's subscription effect (declared
    // later in this component) has registered. Identical pattern to the pin
    // auto-open effect below — see that effect's block comment for the
    // subscription-race rationale.
    const timerId = window.setTimeout(() => {
      // eslint-disable-next-line no-console
      console.info(
        `[WorkspacePane] Auto-installing default workspace: ${layoutForAutoInstall.name} (${layoutForAutoInstall.id})`
      );
      dispatch('workspace', {
        type: 'widget_load',
        widgetType: 'workspace',
        widgetData: {
          layoutId: layoutForAutoInstall.id,
          layoutName: layoutForAutoInstall.name,
        },
        displayName: layoutForAutoInstall.name,
      });
    }, 0);

    return () => {
      window.clearTimeout(timerId);
    };
    // Run once when auth AND the tab restore AND layoutForAutoInstall are
    // ready; the ref guard prevents re-runs on subsequent dependency changes
    // (e.g. refetch).
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [isAuthenticated, isComposeLaunch, analysisLaunch, tabRestoreSettled, layoutForAutoInstall]);

  // ---------------------------------------------------------------------------
  // spaarkeai-compose-r2 UNIFY — compose-launch auto-install (DIRECT 'compose')
  //
  // The ribbon composeMode=editor launch now opens a widgetType:'compose' tab
  // (not the "Compose" workspace LAYOUT tab). We dispatch a single 'compose'
  // widget_load carrying the stored-document seed (composeLaunchSeed). The
  // workspace handler's 'compose' branch REUSES the single existing compose tab
  // (activating it — this covers the relaunch/restore case, issue #572 Defect
  // 1d, since a restored compose tab is reused-and-activated) or creates one.
  // Because every Compose mount is now widgetType 'compose', it is covered by
  // the keep-mounted-hidden keep-alive and survives switching to the Email (or
  // any) tab.
  //
  // Same macrotask deferral + tabRestoreSettled gate + run-once ref guard as
  // the layout auto-install effect above.
  // ---------------------------------------------------------------------------
  const autoInstalledComposeRef = React.useRef<boolean>(false);
  React.useEffect(() => {
    if (!isComposeLaunch) return;
    if (!isAuthenticated) return;
    if (!tabRestoreSettled) return;
    if (autoInstalledComposeRef.current) return; // run once per mount
    autoInstalledComposeRef.current = true;

    const timerId = window.setTimeout(() => {
      // eslint-disable-next-line no-console
      console.info('[WorkspacePane] Auto-installing compose (direct widget)');
      dispatch('workspace', {
        type: 'widget_load',
        widgetType: 'compose',
        widgetData: { compose: composeLaunchSeed },
        displayName: 'Compose',
      });
    }, 0);

    return () => {
      window.clearTimeout(timerId);
    };
    // composeLaunchSeed is intentionally omitted from deps — the ref guard runs
    // this once per mount; the seed is stable for the life of a compose launch.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [isComposeLaunch, isAuthenticated, tabRestoreSettled]);

  // ===========================================================================
  // UAT round-5 item #13 — home-surface Compose-tab persistence + resume
  //
  // Extends (does NOT replace) the two shipped tab-persistence mechanisms for the
  // one surface they both decline to cover: the UNBOUND "home" surface (Daily
  // Briefing → direct-Compose door), where `tabAnchorKeyForContext` returns null
  // (no entityContext) AND the BFF `/tabs` store has no `chatSessionId` at
  // tab-open time. See `composeRunPersistence.ts` for the exact gap + the storage
  // choice (localStorage, following the existing `sprk_ai2_*` convention + the
  // owner's conditional; reliable across the code-page iframe teardown).
  //
  // "Home surface" = no bound host record (no local anchor), not an analysis
  // deep-link, and not a ribbon compose-launch (each of those owns its own cold
  // mount). When bound, the shipped anchors already restore the Compose tab.
  // ===========================================================================
  const isHomeSurface = !tabAnchorKey && !analysisLaunch && !isComposeLaunch;

  // Refs mirror the values the (inline) PaneEventBus handler + the callbacks below
  // read, so they never go stale regardless of the subscription's closure vintage.
  const isHomeSurfaceRef = React.useRef(isHomeSurface);
  const chatSessionIdRef = React.useRef<string | null>(chatSessionId ?? null);
  React.useEffect(() => {
    isHomeSurfaceRef.current = isHomeSurface;
  }, [isHomeSurface]);
  React.useEffect(() => {
    chatSessionIdRef.current = chatSessionId ?? null;
  }, [chatSessionId]);

  // Persist-on-open + capture-session-when-available. Runs whenever the open
  // Compose tab set OR chatSessionId changes: read-modify-writes the durable
  // localStorage snapshot (never in-memory-only, so it can't drop a tab it did
  // not itself open), upserting every currently-open Compose tab. Upsert MERGES
  // (preserves any prior `run`/`sessionId`), so this never wipes an in-flight
  // flag captured by the background-run handler. It NEVER removes — removal is
  // explicit-close only (agency; see handleTabClose). No-op off the home surface.
  React.useEffect(() => {
    if (!isHomeSurface) return;
    // The manager's own tabs: at a session switch the prior session's are gone from it already, and are not this session's.
    const composeTabs = managerRef.current.getSnapshot().tabs.filter(t => t.widgetType === 'compose');
    if (composeTabs.length === 0) return;
    changeHomeTabs((entries, now) => {
      let snap = entries;
      for (const t of composeTabs) {
        const instanceKey = persistedComposeKey(t);
        if (!instanceKey) continue; // no durable document identity → cannot reliably restore; skip
        if (holdsDraft(t)) continue; // kept as unsaved text below, unless the server returns it with the session
        snap = upsertPersistedComposeTab(snap, {
          instanceKey,
          widgetType: 'compose',
          widgetData: t.widgetData,
          displayName: t.displayName,
          savedAt: now,
          sessionId: sessionOfDrafts(chatSessionId),
          tabId: distinctTabId(t.id, null) ?? undefined,
        });
      }
      return snap;
    });
  }, [tabState.tabs, chatSessionId, isHomeSurface, sessionOfDrafts, changeHomeTabs]);

  // The unsaved text of the open tabs goes with the session that is open now, also when the person goes on without one: the
  // browser's own copy names every tab with text that is not stored in this session.
  React.useEffect(() => {
    const tabs = managerRef.current.serializeForPersistence().tabs.filter(tab => !isTextStored(tab, chatSessionId));
    if (tabsWithUnsavedText(tabs, chatSessionId, isSessionDeleted).length > 0) keepTextHere(tabs, chatSessionId);
  }, [tabState.tabs, chatSessionId, tabAnchorKey, isTextStored, isSessionDeleted, keepTextHere]);

  // Background-run capture (round-4 dismiss signal): `nda_review_background_run` fires true when a
  // review whose progress modal was dismissed ("Continue working in background") is still executing.
  //
  // UAT round-6 (item #15a): this signal is now PURELY a UI concern — it drives the in-page tab
  // spinner ONLY. It NO LONGER stamps the persisted run-in-flight flag. The owner's repro proved the
  // gap: they navigated away WITHOUT ever dismissing the modal, so this signal never fired and nothing
  // persisted. The persistence flag is now stamped at DISPATCH time instead (see the
  // `nda_review_dispatch_active` handler below), which fires for EVERY review path regardless of
  // whether the modal is later dismissed.
  const handleBackgroundRunChange = React.useCallback((active: boolean): void => {
    setComposeReviewRunningInBackground(active);
  }, []);

  // Dispatch-time run capture (UAT round-6 item #15a): `nda_review_dispatch_active` fires true the
  // instant a review binding is dispatched from the Assistant (the ONE `runBindingDispatch`
  // chokepoint — chip/typed/gate/wizard/rerun all funnel through it), and false when that dispatch
  // settles WITHOUT completing (failure). On the home surface we stamp the ACTIVE Compose tab's
  // persisted entry with `run:{inFlight,dispatchedAt}` + the current session so a navigate-away-and-
  // return trip resumes the spinner + poll — INDEPENDENT of the round-4 dismiss signal (the exact gap
  // the owner hit). Clearing on COMPLETION rides `compose_advisory_comments` (keyed by session — see
  // below); this false branch is the failure clear.
  const handleReviewDispatchActive = React.useCallback((active: boolean): void => {
    if (!isHomeSurfaceRef.current) return;
    const activeTab = managerRef.current.getActiveTab();
    if (!activeTab || activeTab.widgetType !== 'compose') return;
    const instanceKey = persistedComposeKey(activeTab);
    if (!instanceKey) return;
    if (active) {
      // Upsert-with-run guarantees the entry exists even if persist-on-open has not
      // flushed yet (races the same tab-open), capturing the session to poll on.
      changeHomeTabs((entries, now) =>
        upsertPersistedComposeTab(entries, {
          instanceKey,
          widgetType: 'compose',
          widgetData: activeTab.widgetData,
          displayName: activeTab.displayName,
          savedAt: now,
          sessionId: sessionOfDrafts(chatSessionIdRef.current),
          run: { inFlight: true, dispatchedAt: now },
        })
      );
    } else {
      // Dispatch failed — clear the active tab's flag so a return trip doesn't resume a dead run.
      changeHomeTabs(entries => clearRunInFlight(entries, instanceKey));
    }
  }, [sessionOfDrafts, changeHomeTabs]);

  // Completion clear (UAT round-6 item #15a): a review completion — including a zero-findings clean
  // review, which now dispatches unconditionally (see useNdaReviewAdvisoryCommentsBridge) — arrives as
  // `compose_advisory_comments` carrying the completing `sessionId`. Clear the persisted in-flight flag
  // for the tab bound to THAT session (keyed by session, not the active tab, because a dismissed run can
  // complete while the user has switched to a different workspace tab). Idempotent no-op when nothing
  // matches (e.g. the run was never stamped, or already cleared, or the completion is the resume poll's
  // own re-dispatch on restore, which already cleared via `finish()`).
  const handleReviewCompletionForSession = React.useCallback((sessionId: string | undefined): void => {
    if (!isHomeSurfaceRef.current) return;
    if (!sessionId) return;
    changeHomeTabs(entries => clearRunInFlightBySession(entries, sessionId));
  }, [changeHomeTabs]);

  // Resume poll (still-running case): show the tab spinner (reusing round-4's
  // `composeReviewRunning` slot) and poll compose-outputs until the review's
  // findings land, then materialize them through the SAME `compose_advisory_comments`
  // receiver the live path uses (+ the completion-toast rules run for free). A
  // `sawEmpty` guard makes this fire ONLY when findings arrive AFTER we observed an
  // empty ledger — so it never double-places with the reopened tab's own FR-16
  // mount-materialize (which handles the already-complete case). Bounded by the
  // young-run ceiling; a single shared boolean drives the spinner (round-4 parity).
  const [composeReviewResuming, setComposeReviewResuming] = React.useState(false);
  const resumeActiveCountRef = React.useRef(0);
  const resumePollCleanupsRef = React.useRef<Array<() => void>>([]);
  React.useEffect(() => {
    return () => {
      resumePollCleanupsRef.current.forEach(fn => fn());
      resumePollCleanupsRef.current = [];
    };
  }, []);

  const runResumePoll = React.useCallback(
    (instanceKey: string, sessionId: string): void => {
      if (!sessionId || !bffBaseUrl || !isAuthenticated) return;
      resumeActiveCountRef.current += 1;
      setComposeReviewResuming(resumeActiveCountRef.current > 0);

      let sawEmpty = false;
      let cancelled = false;
      let timerId: number | null = null;
      const startedAt = Date.now();
      const POLL_INTERVAL_MS = 5000;

      const finish = (): void => {
        if (cancelled) return;
        cancelled = true;
        if (timerId !== null) {
          window.clearInterval(timerId);
          timerId = null;
        }
        resumeActiveCountRef.current = Math.max(0, resumeActiveCountRef.current - 1);
        setComposeReviewResuming(resumeActiveCountRef.current > 0);
        // Clear the in-flight flag durably (the run is now resolved/timed-out for us);
        // the seed + session stay persisted so a later open still recalls findings.
        changeHomeTabs(entries => clearRunInFlight(entries, instanceKey));
      };

      const poll = async (): Promise<void> => {
        if (cancelled) return;
        if (Date.now() - startedAt > COMPOSE_RUN_IN_FLIGHT_MAX_MS) {
          finish();
          return;
        }
        try {
          const url = buildBffApiUrl(
            bffBaseUrl,
            `/ai/chat/sessions/${encodeURIComponent(sessionId)}/compose-outputs`
          );
          const resp = await authenticatedFetch(url, {
            method: 'GET',
            headers: { Accept: 'application/json' },
          });
          if (cancelled) return;
          const outputs = (await resp.json()) as ComposeLedgerOutputLike[];
          if (cancelled) return;
          const reviews = Array.isArray(outputs) ? outputs.filter(o => o?.disposition === 'compose') : [];
          if (reviews.some(o => o.state === 'try-again')) return; // not an empty ledger: ask again at the next tick
          const present = hasFindings(outputs);
          if (!present && reviews.some(o => o.state === 'unavailable')) {
            // The outputs are there and are not returned to this person; the open document says so. Nothing will arrive.
            finish();
            return;
          }
          if (present && sawEmpty) {
            // Findings arrived AFTER an empty observation → the reopened tab's own
            // mount-materialize already ran empty and will NOT re-fire. Place them
            // via the live event (dispatched ONCE), then stop.
            const payload = findLatestFindingsPayload(outputs);
            if (payload) {
              dispatch('workspace', {
                type: 'compose_advisory_comments',
                advisoryComments: projectFlaggedSectionsToAdvisoryComments(
                  payload.flaggedSections as Parameters<typeof projectFlaggedSectionsToAdvisoryComments>[0]
                ),
                overallRisk: payload.overallRisk,
                sessionId,
                timestamp: new Date().toISOString(),
              });
            }
            finish();
            return;
          }
          if (present && !sawEmpty) {
            // Findings already present on the FIRST check → the reopened tab's own
            // FR-16 mount-materialize is placing them from the SAME ledger; defer to
            // it (no dispatch → no double-placement).
            finish();
            return;
          }
          sawEmpty = true;
        } catch {
          /* network/parse transient — keep polling until the deadline */
        }
      };

      timerId = window.setInterval(() => {
        void poll();
      }, POLL_INTERVAL_MS);
      resumePollCleanupsRef.current.push(finish);
      void poll(); // immediate first check
    },
    [bffBaseUrl, isAuthenticated, authenticatedFetch, dispatch, changeHomeTabs]
  );

  // Cold-load restore (home surface): once the shipped restore has settled, reopen
  // any FRESH persisted Compose tab that is not already open — via the EXACT same
  // `widget_load{ compose }` door a normal open uses (so ComposeDirectWidget →
  // ComposeWorkspace resumes the document via the threaded `composeSessionId` and
  // FR-16 recall re-materializes completed findings on mount). For a still-young
  // in-flight run, start the resume poll (spinner + findings-on-arrival). It waits for
  // the session's stored tabs, which may hold the same document or draft.
  const composeRunRestoreRef = React.useRef(false);
  /** The id the tab that is being reopened had before. */
  const ownTabIdRef = React.useRef<string | undefined>(undefined);
  React.useEffect(() => {
    if (!isAuthenticated) return;
    if (!tabRestoreSettled || !areStoredTabsHere) return;
    if (!isHomeSurface) return;
    if (composeRunRestoreRef.current) return;
    composeRunRestoreRef.current = true;

    const now = Date.now();
    const snapshot = readComposeRunState(now);
    if (!snapshot || snapshot.tabs.length === 0) return;

    const manager = managerRef.current;
    const composeTabs = manager.getSnapshot().tabs.filter(t => t.widgetType === 'compose');
    const openKeys = new Set(composeTabs.map(t => composeTabInstanceKey(t)).filter((k): k is string => !!k));
    const openIds = new Set(composeTabs.map(t => t.id));
    // Tabs with unsaved text are opened with the tabs of the session they belong to (see the restore effect).
    const toRestore = snapshot.tabs.filter(
      t => !isTabEntry(t) && !openKeys.has(t.instanceKey) && !(t.tabId && openIds.has(t.tabId))
    );
    if (toRestore.length === 0) return;

    // Macrotask deferral — same subscription-race guard as the auto-install effects:
    // usePaneEvent's 'workspace' subscription (declared later) must be live when we
    // dispatch, or the widget_load lands on a zero-subscriber channel.
    const reopen = async (): Promise<void> => {
      const opener = {};
      try {
        // The text that was typed in a tab is found under its id, so the tab gets that id back, in one window.
        const ownIds = await Promise.all(
          toRestore.map(async ({ tabId }) =>
            tabId && draftsOfTab(tabId).length > 0 && (await claimsRef.current.claim(tabId, opener)) ? tabId : undefined
          )
        );
        if (isUnmountedRef.current) return;
        for (const [index, t] of toRestore.entries()) {
          ownTabIdRef.current = ownIds[index];
          const seed = withComposeSessionId(t.widgetData, t.sessionId);
          // eslint-disable-next-line no-console
          console.info(
            `[WorkspacePane] Restoring home-surface Compose tab: ${t.displayName} (${t.instanceKey})` +
              (isRunResumable(t.run, Date.now()) ? ' [review in-flight → resuming]' : '')
          );
          dispatch('workspace', {
            type: 'widget_load',
            widgetType: 'compose',
            widgetData: seed,
            displayName: t.displayName,
          });
          ownTabIdRef.current = undefined;
          if (t.sessionId && isRunResumable(t.run, Date.now())) {
            runResumePoll(t.instanceKey, t.sessionId);
          }
        }
        holdOpenTabs(chatSessionIdRef.current);
      } finally {
        claimsRef.current.release(opener);
      }
    };
    const timerId = window.setTimeout(() => void reopen(), 0);
    return () => window.clearTimeout(timerId);
  }, [isAuthenticated, tabRestoreSettled, areStoredTabsHere, isHomeSurface, dispatch, runResumePoll, holdOpenTabs]);

  // ---------------------------------------------------------------------------
  // Analysis entry-matrix auto-install (task 050 — spec §12 / FR-14)
  //
  // When the app is launched into an analysis entry mode (analysisLaunch != null),
  // this effect owns the cold-load surface (the layout + pin auto-installs above
  // early-return on `analysisLaunch`):
  //   - mode='new'      → open the Analysis hub tab ('analysis-hub'). The hub
  //                       renders the "Create new" work-type cards; when a record
  //                       context is present (entityContext, threaded by the 052
  //                       ribbon's entityLogicalName/entityId) the hub's card
  //                       dispatch pre-sets regarding=parent (2b). With no record
  //                       context the hub opens unforced (2a).
  //   - mode='existing' → resolve the analysis's bound session via the task-031
  //                       `GET /ai/chat/sessions/by-analysis/{id}` endpoint and
  //                       dispatch `conversation.session_switch` so the modal
  //                       opens on the existing analysis's transcript (2d/2c),
  //                       with NO hub cards. A 404 (no session ever bound) is a
  //                       graceful no-op — never mints an empty session (mirrors
  //                       the hub's own reopen escalation contract, task 031).
  //
  // Same macrotask deferral + tabRestoreSettled gate + run-once ref guard as the
  // layout/compose auto-install effects above (subscription-race + restore
  // sequencing). ADR-039 / §13.3: this is the deterministic CODE routing path,
  // not the reactive in-chat surface-launch registry.
  // ---------------------------------------------------------------------------
  const autoInstalledAnalysisRef = React.useRef<boolean>(false);
  React.useEffect(() => {
    if (!analysisLaunch) return;
    if (!isAuthenticated) return;
    if (!tabRestoreSettled) return;
    if (autoInstalledAnalysisRef.current) return; // run once per mount
    autoInstalledAnalysisRef.current = true;

    if (analysisLaunch.mode === 'new') {
      const timerId = window.setTimeout(() => {
        // eslint-disable-next-line no-console
        console.info('[WorkspacePane] Auto-installing Analysis hub (entry matrix 2a/2b)');
        dispatch('workspace', {
          type: 'widget_load',
          widgetType: 'analysis-hub',
          widgetData: null,
          displayName: 'Analysis',
        });
      }, 0);
      return () => window.clearTimeout(timerId);
    }

    // mode === 'existing' — load the analysis's latest conversation history (if a
    // session is bound) AND surface the analysis's document. UAT round 4: for an
    // analysis with no bound session yet (e.g. freshly created), the modal must still
    // SHOW the analysis (its linked document) rather than an empty workspace.
    const analysisId = analysisLaunch.analysisId;
    if (!analysisId || !bffBaseUrl) return;
    let cancelled = false;
    const timerId = window.setTimeout(() => {
      void (async () => {
        let boundSessionId: string | null = null;
        try {
          const lookupUrl = buildBffApiUrl(
            bffBaseUrl,
            `/ai/chat/sessions/by-analysis/${encodeURIComponent(analysisId)}`
          );
          const response = await authenticatedFetch(lookupUrl, {
            headers: { Accept: 'application/json' },
          });
          if (cancelled) return;
          // 404 (no session ever bound) / any non-OK is THROWN (ApiError) → the catch falls
          // through to the document-only surface below; never mint an empty session (task 031).
          const session = (await response.json()) as { sessionId?: string };
          if (!cancelled && session.sessionId) {
            boundSessionId = session.sessionId;
            // Restores the transcript (Assistant history) + session-keyed
            // review/findings widgets. The Compose document is mounted separately
            // below so it survives a cross-browser reopen (no localStorage tab).
            dispatch("conversation", {
              type: "session_switch",
              sessionId: session.sessionId,
            });
          }
        } catch {
          // Non-OK (thrown ApiError) / network / parse failure — fall through to the document-only surface.
        }

        // Surface the analysis's linked document in the EDITABLE Compose/TipTap
        // surface (Phase 1, UAT round 5): the analysis surface IS the review surface,
        // not a read-only preview. Resolve the SPE pointer from the linked
        // sprk_document (`sprk_graphitemid` = drive-item, `sprk_graphdriveid` = drive
        // — BOTH required by ComposeEditor; mirrors DocumentComposeLaunch). Falls back
        // to the read-only document-viewer if the pointer is incomplete.
        //
        // Cross-browser reopen MUST-HAVE (durable Compose + history together): mount
        // the document even when a session was restored above. `session_switch`
        // restores the CONVERSATION transcript (server-backed by-analysis lookup); the
        // session's stored tabs stay out of view, so this is the one tab that is shown.
        // When they hold the same document, this tab takes the place of the stored one.
        if (cancelled) return;
        setAnalysisSessionId(boundSessionId);
        try {
          // task 022 (spec FR-09; hub A3 deferred deep-threading leg — open-existing door):
          // $expand the persisted `sprk_agreementtype` lookup so a reopened Analysis's sub-domain
          // rides into the Compose envelope alongside `activeWorkType`. `$expand` takes the
          // NAVIGATION property, `sprk_AgreementType`, not the column name: the column name
          // answers 400 and the whole read fails, leaving the Workspace empty (GitHub #4338).
          // The expanded object comes back under the navigation property's name too.
          const rec = (await analysisWizardDataService.retrieveRecord(
            "sprk_analysis",
            analysisId,
            "?$select=sprk_name,sprk_worktype,_sprk_documentid_value,_sprk_agreementtype_value" +
              "&$expand=sprk_documentid($select=sprk_filename,sprk_graphitemid,sprk_graphdriveid)," +
              "sprk_AgreementType($select=sprk_key)",
          )) as Record<string, unknown>;
          if (cancelled) return;
          const doc = (rec["sprk_documentid"] ?? {}) as Record<string, unknown>;
          const speDriveItemId = doc["sprk_graphitemid"] as string | undefined;
          const speDriveId = doc["sprk_graphdriveid"] as string | undefined;
          const documentId = rec["_sprk_documentid_value"] as string | undefined;
          const fileName =
            (doc["sprk_filename"] as string | undefined) ?? (rec["sprk_name"] as string | undefined) ?? "Document";
          // Agreement/NDA work-type (100000000) scopes the Compose AI toolbar tools.
          const activeWorkType = rec["sprk_worktype"] === 100000000 ? "agreement-analysis" : undefined;
          // task 022: ONE envelope contract — an EXPLICIT subDomain from the cold-load deep-link
          // door (`analysisLaunch.subDomain`, task 022's other leg) is authoritative; the
          // open-existing derivation (the expanded lookup's `sprk_key`) fills it only when the
          // explicit value is absent. Neither present → field stays absent (no fabricated
          // default; the classifier, task 021, owns filling it later during the review dispatch).
          const agreementType = (rec["sprk_AgreementType"] ?? {}) as Record<string, unknown>;
          const derivedSubDomain = agreementType["sprk_key"] as string | undefined;
          const subDomain = analysisLaunch.subDomain ?? derivedSubDomain;

          if (speDriveItemId && speDriveId) {
            dispatch("workspace", {
              type: "widget_load",
              widgetType: "compose",
              widgetData: {
                compose: {
                  speDriveItemId,
                  speDriveId,
                  ...(documentId ? { sprkDocumentId: documentId } : {}),
                  fileName,
                  ...(activeWorkType ? { activeWorkType } : {}),
                  ...(subDomain ? { subDomain } : {}),
                },
              },
              displayName: fileName,
            });
            return;
          }

          // Incomplete SPE pointer → read-only preview fallback (ADR-007 hop).
          const preview = resolveAnalysisFilePreview(
            rec as Parameters<typeof resolveAnalysisFilePreview>[0],
            { bffBaseUrl, authenticatedFetch },
          );
          if (preview.status !== "resolved") return;
          dispatch("workspace", {
            type: "widget_load",
            widgetType: "document-viewer",
            widgetData: {
              filename: preview.documentName,
              contentType: "application/octet-stream",
              textContent: "",
              documentId: preview.documentId,
              fetchPreviewUrl: preview.fetchPreviewUrl,
            },
            displayName: preview.documentName,
          });
        } catch {
          // Could not resolve the document — leave the workspace to the default surface.
        }
      })();
    }, 0);
    return () => {
      cancelled = true;
      window.clearTimeout(timerId);
    };
    // Run once per mount when auth + restore are ready; the ref guard prevents
    // re-runs. authenticatedFetch + analysisWizardDataService are stable refs.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [analysisLaunch, isAuthenticated, tabRestoreSettled, bffBaseUrl, analysisWizardDataService]);

  // ---------------------------------------------------------------------------
  // Auto-open pinned workspaces — task 092 / round 5 / task 101 fix
  //
  // Reads the multi-pin list from `services/pinnedWorkspaces.ts` (backed by
  // `localStorage` key `spaarke:workspace:pinned-list`) and dispatches a
  // `widget_load` event for each pinned workspace. The existing event handler
  // below converts each into a tab via the WorkspaceTabManager pipeline —
  // identical machinery used by `WorkspacePaneMenu.handleLayoutSelect`. Home
  // tab remains the default and is NOT replaced (pinned tabs open IN ADDITION
  // to Home so the user can close Home if they don't want it).
  //
  // Deferral on auth: pinned workspaces resolve via LegalWorkspace's embedded
  // `useWorkspaceLayouts` which calls the BFF — we wait for `isAuthenticated`
  // before dispatching so the auto-opened tabs hydrate cleanly instead of
  // rendering a 401 or empty state.
  //
  // Duplicate guard: if a pinned workspace is already open (e.g. user
  // refreshes the page mid-session and tab restore via NFR-09 restored that
  // workspace), we skip the auto-open dispatch to avoid stacking duplicate
  // tabs (`isLayoutOpen`).
  //
  // Subscription-race fix (task 101 — operator feedback):
  //   The `usePaneEvent('workspace', ...)` subscription below is registered
  //   via its own internal `useEffect`. React runs effects in declaration
  //   order, so this auto-open effect (declared earlier in this component)
  //   ran BEFORE the workspace subscription was attached. When `widget_load`
  //   was dispatched, PaneEventBus had zero subscribers on the workspace
  //   channel → the event fell on the floor → pinned tabs never opened on
  //   refresh, even though the pin indicator persisted correctly.
  //
  //   Fix: defer the dispatches to a macrotask via `setTimeout(..., 0)`. By
  //   the time the macrotask runs, every useEffect in this render's commit
  //   phase has executed (including usePaneEvent's), so the subscription is
  //   live when the events fire. We cancel the timer on unmount to avoid a
  //   late dispatch into a torn-down tree.
  // ---------------------------------------------------------------------------

  const autoOpenedPinsRef = React.useRef<boolean>(false);
  React.useEffect(() => {
    if (!isAuthenticated) return;
    if (layouts.length === 0) return; // wait for layouts to load before pruning
    // R3-3 (2026-07-07): same sequencing gate as the auto-install-default
    // effect — the duplicate guard below must see the RESTORED tabs or the
    // pin auto-open re-stacks (and its write-through clobbers) them.
    if (!tabRestoreSettled) return;
    if (autoOpenedPinsRef.current) return; // run once per mount
    autoOpenedPinsRef.current = true;

    // Stale-pin cleanup: drop pinned entries whose layoutId is no longer in
    // the server-side layouts list (e.g. another device or the Manage
    // Workspaces drawer deleted the layout). Persists the cleaned list back
    // to localStorage in the same call. Returns the live (cleaned) list so we
    // do not dispatch widget_load for non-existent layouts.
    const knownLayoutIds = new Set(layouts.map(l => l.id));
    const pinned = prunePinnedToKnown(knownLayoutIds);
    if (pinned.length === 0) return;

    const openTabs = managerRef.current.getSnapshot().tabs;

    // Filter to the pins that actually need opening so we can log + skip
    // cleanly if there's nothing to do.
    const pinsToOpen = pinned.filter(pin => !isLayoutOpen(openTabs, { id: pin.layoutId, name: pin.layoutName }));
    if (pinsToOpen.length === 0) return;

    // Defer dispatch to a macrotask so usePaneEvent's subscription effect
    // (declared later in this component) has had a chance to register on the
    // workspace channel. Without this, dispatches land on a zero-subscriber
    // channel and are silently dropped — see block comment above.
    const timerId = window.setTimeout(() => {
      // eslint-disable-next-line no-console
      console.info(`[WorkspacePane] Auto-opening ${pinsToOpen.length} pinned workspace(s):`, pinsToOpen);
      for (const pin of pinsToOpen) {
        dispatch('workspace', {
          type: 'widget_load',
          widgetType: 'workspace',
          widgetData: { layoutId: pin.layoutId, layoutName: pin.layoutName },
          displayName: pin.layoutName,
        });
      }
    }, 0);

    return () => {
      window.clearTimeout(timerId);
    };
    // Auto-open is a one-shot per mount. `isAuthenticated` flipping false→true
    // is the trigger; subsequent state changes (re-auth on token refresh, or
    // layouts refetch) MUST NOT re-trigger or we'd re-stack tabs. The ref
    // guard above enforces this. `layouts` is in deps so the effect re-runs
    // once after the initial empty array is replaced with the loaded list
    // (the early-return guard at top blocks the first empty-array invocation).
    // `tabRestoreSettled` is in deps so the effect re-runs once restore
    // completes (R3-3 sequencing gate above).
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [isAuthenticated, layouts, tabRestoreSettled]);

  // ---------------------------------------------------------------------------
  // R6 Hotfix Wave B-G9c2 (B7 + B8) — DEFERRED Summary-tab install + per-run
  // tab (2026-06-10).
  //
  // Previously (R5 task 038): a single "Summary" tab was eagerly prepended on
  // WorkspacePane mount as a persistent event sink for `workspace.streaming_*`
  // events tagged with `streamId === chatSessionId`. This caused two bugs
  // surfaced during the Phase B walkthrough:
  //
  //   B7: An empty Summary tab appeared (and was default-active) BEFORE any
  //       summarize had run — confusing the user.
  //
  //   B8: Every subsequent `/summarize` run REPLACED the prior tab's content
  //       because all runs shared `streamId = chatSessionId`. File A's summary
  //       was lost when file B was summarized.
  //
  // The fix shifts BOTH responsibilities to the invoking dispatcher (today
  // the shared `dispatchConsumer` helper's `workspaceTarget` arg; formerly
  // the retired R5 per-capability summarize orchestrator):
  //
  //   - Each run generates a UNIQUE `streamId` (no reuse of `chatSessionId`).
  //   - The run synchronously emits `workspace.widget_load` with the structured-
  //     output-stream widget + `correlationId = streamId` + tab title
  //     `Summary: <fileName>` BEFORE the SSE stream opens. The existing
  //     `widget_load` handler below (~line 720+) installs a NEW tab via
  //     `addTab`, which honors `MAX_WORKSPACE_TABS`.
  //   - The subsequent `streaming_started` event flows to the same tab via
  //     the widget's `correlationId === streamId` gate.
  //
  // Race handling: PaneEventBus dispatch is SYNCHRONOUS, so the `widget_load`
  // event installs the tab BEFORE any `streaming_started` event from the
  // same call site. The widget itself mounts asynchronously
  // (resolveWorkspaceWidget()), but the tab carries the `widgetData` payload
  // including correlationId from the moment it's installed; the widget's
  // initial effect picks up the early events via its own subscription.
  // ---------------------------------------------------------------------------

  // ---------------------------------------------------------------------------
  // R6 Hotfix Wave B-G9c2 — auto-focus is now NATURAL via `addTab`
  //
  // Each summarize run dispatches a `workspace.widget_load`; the existing
  // `widget_load` handler below calls `manager.addTab(...)` which
  // AUTO-ACTIVATES the new tab (see WorkspaceTabManager.addTab), so the new
  // Summary tab is focused as soon as the run starts — no separate
  // `streaming_started` focus handler required. (The R5 task 038 manual
  // Summary-override refs were removed here: each run owns its own tab, so the
  // override semantic was vestigial and its `handleTabChange` block was
  // unreachable — `summaryTabIdRef` was permanently null.)
  // ---------------------------------------------------------------------------

  // ---------------------------------------------------------------------------
  // PaneEventBus subscription — 'workspace' channel
  // ---------------------------------------------------------------------------

  usePaneEvent('workspace', (event: WorkspacePaneEvent): void => {
    const manager = managerRef.current;

    // ai-advanced-capabilities-analysis-hub-r1 (tabbed Quick Start): open the
    // Create Analysis wizard AS A MODAL (not a tab). Just flip state; the modal
    // render below injects the Xrm services + regarding and, on finish, the wizard
    // opens its own result tab (document-viewer) exactly as before.
    if (event.type === 'open_create_analysis_wizard') {
      setCreateAnalysisModal({
        open: true,
        workTypeValue: event.analysisWorkType,
        workTypeLabel: event.analysisWorkTypeLabel,
      });
      return;
    }

    // ai-advanced-capabilities-analysis-hub-r1 (headless analysis open): the Analysis
    // hub grid row-click opens the picked analysis as a HEADLESS SpaarkeAi code-page
    // modal (`openSpaarkeAi` target:2 — no OOB `sprk_analysis` form chrome), instead of
    // the OOB form. A fresh SpaarkeAi instance mounts on `analysisId` → the existing-
    // analysis effect restores Compose + history (cross-browser durable recall).
    if (event.type === 'open_analysis_headless') {
      if (event.analysisId) {
        openSpaarkeAi({ analysisId: event.analysisId }, 2);
      }
      return;
    }

    // UAT round-4 (item #10a): a backgrounded review run's liveness lives on the Compose tab now.
    // Track the latest state so the tab strip can show/hide the tiny circular progress indicator; the
    // dismissed progress card itself is fully unmounted (useNdaReviewRunProgress `visible=false` →
    // NdaReviewProgressModal returns null), so this signal is the ONLY remaining liveness surface.
    if (event.type === 'nda_review_background_run') {
      // Round-4 dismiss signal — drives the in-page tab spinner ONLY. UAT round-6 (item #15a): it no
      // longer stamps the persisted run flag; dispatch-time stamping does that (see below).
      handleBackgroundRunChange(event.backgroundRunActive === true);
      return;
    }

    // UAT round-6 (item #15a): stamp / clear the persisted run-in-flight flag at DISPATCH time (true)
    // and on dispatch failure (false). This fires for EVERY review path (chip/typed/gate/wizard/rerun)
    // because they all funnel through the ONE `runBindingDispatch` chokepoint — so the flag is now
    // captured whether or not the user ever dismisses the progress modal (the owner's navigate-away
    // repro never dismissed it).
    if (event.type === 'nda_review_dispatch_active') {
      handleReviewDispatchActive(event.dispatchActive === true);
      return;
    }

    // UAT round-6 (item #15a): a review COMPLETION (incl. a zero-findings clean review) arrives as
    // `compose_advisory_comments`. Clear the persisted in-flight flag for the completing session so a
    // later navigate-away doesn't resurrect a stale spinner. (This runs alongside ComposeWorkspace's
    // own advisory-comments receiver — the bus is broadcast; both subscribers act independently.)
    if (event.type === 'compose_advisory_comments') {
      handleReviewCompletionForSession(event.sessionId);
      return;
    }

    // FR-34 D-F3 (task 071): the deferred CONTENT-render ack. ComposeWorkspace emits
    // `compose_content_rendered` once a seeded draft actually renders in the editor.
    // If we deferred an ack for this ledgerRef on the originating `workspace_open_tab`
    // frame, fire it NOW (the genuine "content is on screen" confirmation) — mirroring
    // the tab-open ack, only later + honest. No pending entry ⇒ no-op (a client-
    // originated open, or a render we never gated on).
    if (event.type === 'compose_content_rendered') {
      const ledgerRef = event.ledgerRef;
      if (ledgerRef) {
        const frameId = pendingRenderAcksRef.current.get(ledgerRef);
        if (frameId) {
          pendingRenderAcksRef.current.delete(ledgerRef);
          sendUiActionAck(frameId);
        }
      }
      return;
    }

    if (event.type === 'widget_load' && !event.tabId) {
      // Guard: ignore our own re-dispatched widget_load confirmations (which carry tabId).
      // Only the server-initiated events (no tabId) should open a new tab.
      const widgetType = event.widgetType ?? 'unknown';
      const widgetData = event.widgetData ?? null;

      // NOTE: All 'email' widget_load events now fall through to the generic registry
      // path below (→ resolveWorkspaceWidget('email') → the REAL EmailWorkspaceWidget).
      // The former "Email — coming soon" stub intercept (FIX #10b) was removed once the
      // full email widget shipped (email-communication-solution-r5); nothing dispatches
      // the compose-draft hand-off payload (mode/bodyText/attachmentFileName) any more.

      // Resolve the tab display name with this precedence:
      //   1. Event payload `displayName` (Round 4 Fix 4: lets the menu set the
      //      tab title to a per-instance label such as "Corporate Workspace"
      //      rather than the generic registry label "Workspace").
      //   2. Registry metadata `displayName`.
      //   3. The raw widgetType string as last resort.
      const meta = getWorkspaceWidgetMetadata(widgetType);
      const displayName = event.displayName ?? meta?.displayName ?? widgetType;

      // ── spaarkeai-compose-r2 UNIFY — "Compose" layout → Direct 'compose' ────
      // A "Compose" workspace-LAYOUT load — the WorkspacePaneMenu "Compose"
      // menu selection (WorkspacePaneMenu.handleLayoutSelect dispatches
      // widgetType:'workspace' + layoutName:'Compose'), or any legacy
      // Compose-layout dispatch — is RE-ROUTED here to the DIRECT 'compose'
      // widget so it mounts as widgetType 'compose' and is protected by the
      // keep-mounted-hidden keep-alive. Detected by the layout NAME "Compose";
      // ALL other layouts (Daily Briefing, dashboards, …) keep the 'workspace'
      // LAYOUT door and flow through the generic addTab path below, unchanged.
      // The menu selection carries no document → empty Compose editor.
      const isComposeLayoutLoad =
        widgetType === 'workspace' &&
        ((widgetData as { layoutName?: string } | null)?.layoutName === COMPOSE_LAYOUT_NAME ||
          event.displayName === COMPOSE_LAYOUT_NAME);
      const effectiveWidgetType = isComposeLayoutLoad ? 'compose' : widgetType;

      // ── Compose DIRECT widget — single-tab reuse (spaarkeai-compose-r2) ─────
      // Compose is a first-class DIRECT workspace widget (widgetType 'compose' →
      // ComposeDirectWidget → ComposeWorkspace), NOT a LegalWorkspace LAYOUT tab.
      // Every Compose open (a chat "open as a document" draft, an "Open in
      // Compose" upload, a stored open, or an empty open) mounts through THIS
      // branch, so ComposeWorkspace renders UNCONDITIONALLY — never
      // LegalWorkspaceApp/dashboard, and with NO layout-row lookup or race. It
      // REUSES the single existing 'compose' tab (allowMultiple:false) instead
      // of stacking duplicates. Other layouts (Daily Briefing, Documents, …)
      // keep the 'workspace' LAYOUT door and flow through the generic addTab
      // path below, unchanged.
      if (effectiveWidgetType === 'compose') {
        // FR-D1 (spaarkeai-assistant-enhancements-r2): a compose open that ADOPTS a
        // session (wizard→review hand-off / cold-load compose re-adoption — seed
        // carries `composeSessionId`) will imminently change chatSessionId to that
        // session. Mark it so the restore effect's session-switch clear does NOT wipe
        // this just-opened compose tab (those flows show the adopted document, not the
        // session's full stored tab set — the analysis-existing skip, applied to the
        // in-place compose door).
        {
          const adoptSid = (widgetData as { compose?: { composeSessionId?: string } } | null)
            ?.compose?.composeSessionId;
          if (adoptSid) composeAdoptionSessionRef.current = adoptSid;
        }
        // FR-34 D-F3 (task 071): a CONTENT-bearing open carries a full-document
        // draft SEED (widgetData.compose.draft.ledgerRef — DEF-08 Part A). When
        // present, the ack is DEFERRED until ComposeWorkspace signals the draft
        // actually rendered (compose_content_rendered), keyed by this ledgerRef.
        // Absent for upload/stored/empty opens, which ack on tab-open as before.
        const composeData = widgetData as { compose?: { draft?: { ledgerRef?: string } } } | null;
        const composeDraftLedgerRef =
          composeData?.compose && typeof composeData.compose === 'object'
            ? composeData.compose.draft?.ledgerRef
            : undefined;

        // R3 filename contract — hoist the loaded document's filename to a TOP-LEVEL `filename` on
        // the compose tab's widgetData so it is readable server-side (a sibling server agent maps it
        // to a DocumentViewer visible-state). Sourced from the seed's known locations (upload /
        // draft) or an already-hoisted top-level value. When a re-seed carries none (e.g. an
        // add-to-DMS re-activation with only a `source` marker), the existing tab's filename is
        // preserved rather than clobbered with undefined.
        const composeSeed = widgetData as {
          filename?: string;
          compose?: {
            fileName?: string;
            upload?: { fileName?: string };
            draft?: { fileName?: string };
          };
        } | null;
        const seedFilename =
          composeSeed?.compose?.upload?.fileName ??
          composeSeed?.compose?.draft?.fileName ??
          // spaarkeai-compose-r2 UNIFY: the ribbon stored-doc seed carries its
          // name at `compose.fileName` (speFileName) — hoist it too so the
          // R3 server-readable top-level `filename` contract covers the ribbon
          // Open-in-Compose path, not just upload/draft opens.
          composeSeed?.compose?.fileName ??
          composeSeed?.filename;

        const ackComposeFrame = (): void => {
          if (!event.frameId) return;
          if (composeDraftLedgerRef) {
            pendingRenderAcksRef.current.set(composeDraftLedgerRef, event.frameId);
          } else {
            sendUiActionAck(event.frameId);
          }
        };

        // ── Instance-keyed reuse (spaarkeai-compose-r2 — multi-Compose-tab) ────
        // Compose is no longer a hard singleton. Decide reuse-vs-new by DOCUMENT
        // IDENTITY, not by widgetType:
        //   • the open carries an identity key AND an existing compose tab has the
        //     SAME key → REUSE that tab (relaunch/restore of the same doc; a
        //     re-draft of the same binding across turns);
        //   • a source-only / seedless re-activation (no new `compose` seed, no
        //     identity — e.g. the add-to-DMS `{source}` marker, issue #572 1d) →
        //     REUSE the ACTIVE compose tab (else any existing one) so add-to-DMS
        //     keeps working without minting a blank tab;
        //   • an identity key with NO match, OR an explicit blank open (the
        //     Workspaces-menu "Compose" layout load) → fall through to a NEW tab.
        const instanceKey = deriveComposeInstanceKey(widgetData);
        const hasComposeSeed =
          widgetData != null &&
          typeof widgetData === 'object' &&
          typeof (widgetData as { compose?: unknown }).compose === 'object' &&
          (widgetData as { compose?: unknown }).compose !== null;
        // UAT (tab independence): the seedless-reuse-active branch below must fire ONLY for the
        // KNOWN source-only re-activation flows (add-to-DMS / reporting-email / welcome-compose),
        // which carry an explicit `widgetData.source` marker and legitimately act on the CURRENT
        // compose doc's tab. WITHOUT this gate, ANY seedless compose open adopted whatever compose
        // tab was active and OVERWROTE it — e.g. opening a new file clobbered an open NDA analysis.
        // A seedless open with no `source` marker is an ambiguous/new open → mint a NEW tab (below),
        // keeping every analysis tab independent.
        const hasSourceReactivationMarker =
          widgetData != null &&
          typeof widgetData === 'object' &&
          typeof (widgetData as { source?: unknown }).source === 'string' &&
          ((widgetData as { source?: string }).source ?? '').length > 0;

        const snapshot0 = manager.getSnapshot();
        const composeTabs = snapshot0.tabs.filter(t => t.widgetType === 'compose');
        let reuseTab: (typeof composeTabs)[number] | undefined;
        if (instanceKey) {
          reuseTab = composeTabs.find(
            t => composeTabInstanceKey(t) === instanceKey || savedUploadsRef.current.get(t.id) === instanceKey
          );
        } else if (!hasComposeSeed && !isComposeLayoutLoad && hasSourceReactivationMarker) {
          // Source-only re-activation (explicit `widgetData.source`) — reuse the ACTIVE compose tab,
          // else the first open one. Never mints a duplicate (source-only opens carry no new
          // document + intentionally target the current doc). A blank menu "Compose" open
          // (isComposeLayoutLoad) and any UN-marked seedless open both fall through to a NEW tab.
          reuseTab = composeTabs.find(t => t.id === snapshot0.activeTabId) ?? composeTabs[0];
        }

        if (reuseTab) {
          const existingComposeTab = reuseTab;
          const existingData = (existingComposeTab.widgetData ?? {}) as {
            filename?: string;
            compose?: Record<string, unknown>;
          };
          const newData = (widgetData ?? {}) as { compose?: Record<string, unknown> };
          const existingFilename = existingData.filename;
          const mergedFilename = seedFilename ?? existingFilename;
          // UAT round-7 #1 seed-merge: a seedless re-activation (e.g. an
          // add-to-DMS `source`-only marker) carries NO new `compose` seed.
          // The prior implementation spread ONLY the new event's widgetData,
          // OVERWRITING the tab's reloadable `compose` seed with nothing — so a
          // later remount had nothing to reload. Preserve the existing seed when
          // the re-activation brings none (merge, don't overwrite); a genuine
          // new seed (fresh draft/upload) still wins. The tab's stable identity
          // is re-derived from this seed on the next reuse decision, so nothing
          // extra is stamped onto it (keeps the seed shape clean).
          // The upload of a tab that was saved as a document: the tab keeps that document.
          const isSavedUpload = composeTabInstanceKey(existingComposeTab) !== instanceKey && !!instanceKey;
          const mergedCompose = isSavedUpload ? existingData.compose : (newData.compose ?? existingData.compose);
          const reuseWidgetData: Record<string, unknown> = {
            ...(widgetData ?? {}),
            ...(mergedCompose !== undefined ? { compose: mergedCompose } : {}),
            ...(mergedFilename ? { filename: mergedFilename } : {}),
          };
          manager.updateTab(existingComposeTab.id, reuseWidgetData);
          manager.setActiveTab(existingComposeTab.id);
          syncState();
          ackComposeFrame();
          window.setTimeout(() => {
            dispatch('workspace', {
              type: 'tab_change',
              tabId: existingComposeTab.id,
              widgetType: existingComposeTab.widgetType,
              widgetData: reuseWidgetData,
            });
          }, 0);
          return;
        }

        // No matching Compose tab — add a NEW one and lazily resolve the DIRECT
        // 'compose' widget (ComposeDirectWidget) from the registry. Hoist the
        // seed's filename to a top-level `filename` (R3 server-readable contract).
        // The tab's stable identity is re-derived from its seed on later reuse
        // decisions, so nothing extra is stamped onto widgetData.
        const composeWidgetData = seedFilename ? { ...(widgetData ?? {}), filename: seedFilename } : widgetData;
        // Fix 2 (spaarkeai-assistant-enhancements-r2): every compose entry path
        // (upload / draft / stored-doc / ribbon-launch) already resolves
        // `seedFilename` above — derive the short tab label + full-filename
        // tooltip from it HERE, the single funnel point, instead of touching
        // each dispatch call site. A seedless/blank open (no filename known —
        // e.g. the Workspaces-menu "Compose" selection or the welcome-card
        // blank open) falls back to the plain `displayName` ("Compose"),
        // identical to the pre-fix behavior.
        const composeLabel = deriveComposeTabLabel(seedFilename, displayName);
        const composeTabId = manager.addTab(
          'compose',
          composeWidgetData,
          composeLabel.displayName,
          composeLabel.tooltip,
          ownTabIdRef.current
        );
        setIsTabRefused(composeTabId === null);
        if (composeTabId === null) {
          // Not acked: the server's tool call must not claim that something was opened. No tab adopts a session either.
          composeAdoptionSessionRef.current = null;
          return;
        }
        syncState();
        // UC-5 truthfulness (task 020 / FR-C1): a NEW compose tab's widget has
        // NOT resolved yet — only the empty shell exists. Acking here would
        // claim "opened the draft in Compose" before anything materialized (the
        // R2-D fabrication). Register a DRAFT's deferred render-ack now
        // (stashing a pending id is not itself a claim); a NON-draft open's ack
        // is withheld until the compose widget actually resolves + attaches, in
        // the .then() below. Never ack at bare shell creation.
        if (event.frameId && composeDraftLedgerRef) {
          pendingRenderAcksRef.current.set(composeDraftLedgerRef, event.frameId);
        }
        resolveWorkspaceWidget('compose').then(Component => {
          const resolvedMeta = getWorkspaceWidgetMetadata('compose');
          manager.resolveTabComponent(
            composeTabId,
            Component,
            event.displayName ? undefined : resolvedMeta?.displayName
          );
          syncState();
          // UC-5 (task 020): the compose widget has now resolved + attached — a
          // NON-draft open (upload/stored/empty) is genuinely materialized, so
          // ack it here. Draft opens still defer to compose_content_rendered
          // (registered above); if that render never fires, no ack is sent and
          // the server's WaitForAckAsync times out into an honest failure.
          if (event.frameId && !composeDraftLedgerRef) {
            sendUiActionAck(event.frameId);
          }
          const snapshot = manager.getSnapshot();
          const currentTabCount = snapshot.tabs.length;
          dispatch('workspace', {
            type: 'widget_load',
            widgetType: 'compose',
            tabId: composeTabId,
            ...(currentTabCount > 0 ? { tabCount: currentTabCount } : {}),
          });
          dispatch('workspace', {
            type: 'tab_count_change',
            tabCount: currentTabCount,
          });
        });
        return;
      }

      // ── Analysis wizard host-service injection (task 050 thread 1) ──────────
      // The context-agnostic `create-analysis-wizard` needs Xrm-coupled Dataverse
      // services the shared-lib widget MUST NOT construct itself (ADR-012). The
      // SpaarkeAi solution injects them here from the Xrm host context, merging
      // OVER the dispatcher-supplied widgetData (e.g. the hub card's workTypeValue
      // + 2b initialAssociation) so pre-set context is preserved. Every other
      // widgetType flows through unchanged.
      const effectiveWidgetData =
        widgetType === 'create-analysis-wizard'
          ? {
              ...((widgetData as Record<string, unknown> | null) ?? {}),
              dataService: analysisWizardDataService,
              navigationService: analysisWizardNavigationService,
              searchUsers: analysisWizardSearchUsers,
              searchAssignees: analysisWizardSearchUsers,
              emailComposeHandlers: analysisWizardEmailComposeHandlers,
              resolveSpeContainerId: resolveAnalysisSpeContainerId,
              authenticatedFetch,
              bffBaseUrl,
              ...(chatSessionId ? { sessionId: chatSessionId } : {}),
            }
          : widgetData;

      // ── Fix 1 (spaarkeai-assistant-enhancements-r2, UAT: duplicate tabs) ────
      // This generic path had NO de-dup guard, unlike the compose branch's
      // instance-keyed reuse above and the startup-default-layout effect's
      // layoutId match (~line 960). A second `widget_load` for an already-open
      // workspace LAYOUT or singleton widget type stacked a duplicate tab
      // instead of focusing the existing one — e.g. asking "do you see the
      // daily briefing tab?" opened a SECOND Daily Briefing tab.
      //
      // Reuse rule (mirrors the two existing guards' style):
      //   - widgetType === 'workspace' (a LAYOUT tab) → match an existing
      //     'workspace' tab by `widgetData.layoutId`. The 'workspace' registry
      //     entry is itself allowMultiple:true (different LAYOUTS may coexist
      //     side-by-side — Corporate Workspace + Litigation Workspace), but the
      //     SAME layoutId must not stack a second tab.
      //   - any other widgetType → match an existing tab by widgetType alone,
      //     but ONLY when the registry metadata's `allowMultiple` is falsy (a
      //     true singleton, e.g. a global dashboard). Widgets registered
      //     allowMultiple:true (email, document-viewer, analysis, …) keep
      //     stacking as before — untouched by this guard.
      const incomingLayoutId =
        widgetType === 'workspace' ? (widgetData as { layoutId?: string } | null)?.layoutId : undefined;
      const dedupeSnapshot = manager.getSnapshot();
      const existingSingletonTab =
        widgetType === 'workspace'
          ? incomingLayoutId
            ? dedupeSnapshot.tabs.find(t => {
                if (t.widgetType !== 'workspace') return false;
                const data = t.widgetData as { layoutId?: string } | null;
                return data?.layoutId === incomingLayoutId;
              })
            : undefined
          : !meta?.allowMultiple
            ? dedupeSnapshot.tabs.find(t => t.kind === 'widget' && t.widgetType === widgetType)
            : undefined;

      if (existingSingletonTab) {
        // Reuse: update the existing tab's data + focus it — no new tab, no
        // FIFO eviction slot consumed. Mirrors the compose branch's reuse
        // handling (update then activate) rather than a bare setActiveTab, so
        // a re-dispatch carrying fresher widgetData (e.g. a changed
        // workTypeValue) still reaches the mounted widget.
        manager.updateTab(existingSingletonTab.id, effectiveWidgetData);
        manager.setActiveTab(existingSingletonTab.id);
        syncState();

        // Same truthfulness contract as a normal open (UC-5 / FR-C1): the
        // widget is already resolved+mounted (it was reused, not freshly
        // created), so acking + the confirmation dispatches are safe here —
        // no need to wait on resolveWorkspaceWidget() again.
        if (event.frameId) {
          sendUiActionAck(event.frameId);
        }

        const snapshotAfterReuse = manager.getSnapshot();
        const reuseTabCount = snapshotAfterReuse.tabs.length;
        dispatch('workspace', {
          type: 'widget_load',
          widgetType,
          tabId: existingSingletonTab.id,
          ...(reuseTabCount > 0 ? { tabCount: reuseTabCount } : {}),
        });
        dispatch('workspace', {
          type: 'tab_count_change',
          tabCount: reuseTabCount,
        });
        return;
      }

      // Add the tab — this enforces MAX_WORKSPACE_TABS eviction internally. A tab there is no room for is not acked.
      const tabId = manager.addTab(widgetType, effectiveWidgetData, displayName);
      setIsTabRefused(tabId === null);
      if (tabId === null) return;
      syncState();

      // Lazy-resolve the widget component; update the tab once resolved.
      resolveWorkspaceWidget(widgetType).then(Component => {
        const resolvedMeta = getWorkspaceWidgetMetadata(widgetType);
        // Round 4 Fix 4: preserve a per-instance displayName from the event
        // payload (e.g. "Corporate Workspace") over the registry's generic
        // label (e.g. "Workspace"). Pass `undefined` for displayName when the
        // event carried one so resolveTabComponent does not overwrite it.
        manager.resolveTabComponent(tabId, Component, event.displayName ? undefined : resolvedMeta?.displayName);
        syncState();

        // UC-5 truthfulness (task 020 / FR-C1) — MOVED here from tab-shell
        // creation (was AIR2-037 acking at addTab). The tab's widget component
        // has now genuinely resolved + attached; only NOW is "opened X" a true
        // claim. If the server frame carried a frameId (an ack-gated tool call
        // is waiting), ack it referencing that EXACT frame id. Client-originated
        // widget_load events (menu-opened tabs) never carry a frameId, so this
        // is a no-op for them. If resolution never completes, no ack is sent →
        // the server's WaitForAckAsync times out into an honest failure, never a
        // fabricated success. (This is the LAYOUT/other-widget path — Daily
        // Briefing, Documents, …; a content-bearing Compose draft open defers
        // its ack to compose_content_rendered in the 'compose' branch above.)
        if (event.frameId) {
          sendUiActionAck(event.frameId);
        }

        // Snapshot the current tab count after resolution so ShellStageManager
        // can advance stage (Stage 2 → Stage 3 / Stage 4).
        const snapshot = manager.getSnapshot();
        const currentTabCount = snapshot.tabs.length;

        // Dispatch widget_load WITH tabId so ShellStageManager reacts to it
        // (server-initiated events carry no tabId; this is the confirmation).
        // tabCount is included so ShellStageManager can also derive Stage 4.
        dispatch('workspace', {
          type: 'widget_load',
          widgetType,
          tabId,
          ...(currentTabCount > 0 ? { tabCount: currentTabCount } : {}),
        });

        // Dispatch tab_count_change so ShellStageManager can drive Stage 3↔4.
        dispatch('workspace', {
          type: 'tab_count_change',
          tabCount: currentTabCount,
        });
      });
    } else if (event.type === 'widget_update') {
      if (event.tabId) {
        manager.updateTab(event.tabId, event.widgetData ?? null);
        syncState();
        // task 042c-fr-c4 (FR-C4) companion focus-stamp fix. `WorkspaceTabManager.updateTab`
        // fires `_notifyPersistChange` but NOT `_notifyActiveTabChange` (:515-523), so when the
        // user browses emails WITHIN the active email tab (each pick re-fires `widget_update` with
        // a fresh `emlDocumentId`), the ConversationPane focus stamp goes stale — the deterministic
        // "Summarize this email" chip would target the previously-viewed email. When the updated tab
        // IS the active tab AND its data is an Email payload, re-broadcast `active_widget_changed`
        // (the EXISTING ADR-030 event — no new type) so the stamp refreshes to the current email.
        // Both subscribers tolerate the extra broadcast idempotently: `ReviewCompleteToast` only sets
        // `activeWidgetTypeRef`; ConversationPane's `fireProactiveSuggestion` is once-per-tabId
        // guarded (so this never causes a proactive-suggest re-fire).
        const updated = manager.getSnapshot();
        if (updated.activeTabId === event.tabId) {
          const activeTab = updated.tabs.find((t) => t.id === event.tabId);
          const widgetData = activeTab?.widgetData as { kind?: unknown } | null | undefined;
          if (activeTab && widgetData != null && widgetData.kind === 'Email') {
            broadcastActiveTabChange({
              tabId: activeTab.id,
              widgetType: activeTab.widgetType,
              widgetData: activeTab.widgetData,
              displayName: activeTab.displayName,
              kind: activeTab.kind,
            });
          }
        }
      }
    } else if (event.type === 'widget_action') {
      // Forward widget_action events are handled by the widget itself via
      // the bus — WorkspacePane is a transparent router here.
      // No tab-manager state change needed.
    }
  });

  // ---------------------------------------------------------------------------
  // PaneEventBus subscription — 'conversation' channel (AIPU2-102)
  //
  // Receives `playbook-selected` events dispatched by PlaybookGalleryWidget
  // when the user picks a playbook from the gallery in the Context pane.
  //
  // Behaviour:
  //   isExclusive === true  → clear all existing tabs, then seed defaultWidgets
  //   isExclusive === false → keep existing tabs, then seed defaultWidgets (additive)
  //   defaultWidgets empty  → no tab seeding (workspace retains current state)
  //
  // Each defaultWidget follows the same addTab → resolveWorkspaceWidget path
  // used by server-initiated widget_load events, ensuring identical tab lifecycle.
  // ---------------------------------------------------------------------------

  usePaneEvent('conversation', (event: ConversationPaneEvent): void => {
    if (event.type !== 'playbook-selected') return;

    const manager = managerRef.current;
    const defaultWidgets = event.defaultWidgets ?? [];
    const isExclusive = event.isExclusive ?? false;

    // Clear existing tabs when the playbook is exclusive (guardrail mode).
    //
    // No-collateral-teardown (task 020 / FR-C2 / UC-4): this teardown is an
    // ORCHESTRATED action's side-effect. It must stay scoped to the workspace
    // "stage" it owns and MUST NOT tear down an unrelated live Compose tab
    // (the editor holds an unsaved draft/document — losing it was the UC-4
    // regression). Preserve 'compose' work-product tabs across the clear.
    if (isExclusive && manager.getSnapshot().tabs.length > 0) {
      manager.clearAllTabs({ preserveWidgetTypes: ['compose'] });
      syncState();
      // Emit tabs_clear so subscribers (e.g. ContextPaneController) can reset.
      dispatch('workspace', { type: 'tabs_clear' });
    }

    // Seed each default widget as a new tab.
    // When defaultWidgets is empty the workspace retains its current state.
    for (const widgetConfig of defaultWidgets) {
      const widgetType = widgetConfig.widgetType;
      const widgetData = widgetConfig.widgetData ?? null;
      const meta = getWorkspaceWidgetMetadata(widgetType);
      const displayName = widgetConfig.displayName ?? meta?.displayName ?? widgetType;

      const tabId = manager.addTab(widgetType, widgetData, displayName);
      setIsTabRefused(tabId === null);
      if (tabId === null) break;
      syncState();

      // Lazy-resolve the widget component — same pattern as workspace channel.
      resolveWorkspaceWidget(widgetType).then(Component => {
        const resolvedMeta = getWorkspaceWidgetMetadata(widgetType);
        manager.resolveTabComponent(tabId, Component, resolvedMeta?.displayName);
        syncState();

        // Dispatch widget_load (with tabId) so ShellStageManager can advance stage.
        dispatch('workspace', { type: 'widget_load', widgetType, tabId });
      });
    }
  });

  // ---------------------------------------------------------------------------
  // Tab change handler — called by WorkspaceTabManagerComponent
  // ---------------------------------------------------------------------------

  const handleTabChange = React.useCallback(
    (tabId: string): void => {
      const manager = managerRef.current;
      manager.setActiveTab(tabId);
      syncState();

      // Find the newly active tab to include widget info in the event.
      const activeTab = manager.getActiveTab();

      // Dispatch tab_change so ContextPaneController can adapt its view.
      dispatch('workspace', {
        type: 'tab_change',
        tabId,
        widgetType: activeTab?.widgetType,
        widgetData: activeTab?.widgetData,
      });
    },
    [dispatch, syncState]
  );

  // ---------------------------------------------------------------------------
  // Tab close handler — called by WorkspaceTabManagerComponent
  // ---------------------------------------------------------------------------

  // ---------------------------------------------------------------------------
  // FIX #6 (spaarkeai-compose-r2) — the Assistant's active document FOLLOWS the
  // active workspace tab. The manual "Visible to assistant" toggle + its
  // handleToggleVisibility handler were REMOVED: the SELECTED Compose tab IS
  // what the Assistant works with (implicit visibility).
  //
  // When a Compose tab is the active tab, register its document (identity +
  // extracted text) as the session's active document by driving the editor's
  // visibility conduit (→ ComposeWorkspace.handleComposeVisibilityChange
  // → registerActiveDocument → ChatSessionFile RAG + ActiveDocument, so the
  // Assistant can answer "what file is loaded"). A Compose tab with no file to
  // share withdraws from its own editor. When ANY non-Compose tab is active
  // (Daily Briefing / dashboard / other), a Compose tab shows a message in
  // place of its content (`tab.state`: no editor), or no tab is left, the registered
  // document is withdrawn through the bridge, so exactly one active doc = the
  // selected Compose tab, and NONE when no document is in view. Closing one of
  // two Compose tabs withdraws nothing: the tab taking over registers itself.
  //
  // `composeVisibility` is null until a Compose editor registers its handler (no
  // Compose tab open / standalone mount) → no-op then. Re-fires if the handler
  // registers while the Compose tab is already active (composeVisibility
  // null→non-null) so the doc still registers on first mount.
  // ---------------------------------------------------------------------------
  React.useEffect(() => {
    const activeTab = managerRef.current.getActiveTab();
    if (activeTab?.widgetType === 'compose' && !activeTab.state) composeVisibility?.();
    else withdrawActiveDocument();
    // spaarkeai-assistant-enhancements-r3 task 001 — ADDITIVELY publish the active single-item tab's
    // widget-agnostic handle (id/type/label; NEVER bytes — ADR-015). `deriveActiveItemHandle` returns
    // null for multi-item / dashboard / non-single-item tabs (and no tab), which CLEARS the conduit —
    // the single-active-item invariant + clear-on-tab-switch. Does NOT alter the composeVisibility
    // bytes flow above (a different layer). 'compose' (task 001) and 'document-viewer' (task 026,
    // FR-11) are both TAB-FOCUS feeds handled here; 'email' (task 012) instead publishes from the
    // IN-WIDGET-SELECTION feed in `handleTabDataChange` below (a same-tab selection change doesn't
    // change `activeTabId`, so this effect alone would miss it).
    publishActiveItem(deriveActiveItemHandle(activeTab));
    // tabState.activeTabId drives every activation path (click, compose reuse,
    // close-restore, restore-from-persistence, auto-install); composeVisibility
    // re-runs the sync when the editor's handler registers/unregisters.
  }, [tabState.activeTabId, composeVisibility, withdrawActiveDocument, publishActiveItem]);

  /**
   * The tab is gone for good, closed or evicted: that is what lets the server and the browser's own copies remove it. This window
   * still has the tab here. A tab with text that another window has open stays in the copies for that window.
   */
  const forgetTab = React.useCallback(
    (tab: WorkspaceTab): void => {
      if (chatSessionIdRef.current) saver.tabClosed(chatSessionIdRef.current, tab.id);
      const anchorKey = tabRequestRef.current.tabAnchorKey;
      if (anchorKey) removeLocalTab(anchorKey, tab.id, isTextElsewhere);

      // UAT round-5 (item #13): do not resurrect this Compose tab on return: drop it from the home-surface persisted snapshot.
      // (Navigation teardown never comes here, so those tabs are retained.)
      if (!anchorKey && tab.widgetType === 'compose') {
        const instanceKey = tab.state || !isHomeSurfaceRef.current ? undefined : persistedComposeKey(tab);
        changeHomeTabs(entries => {
          const others = removePersistedComposeTab(entries, draftTabKey(tab.id));
          return instanceKey ? removePersistedComposeTab(others, instanceKey) : others;
        });
      }
    },
    [saver, isTextElsewhere, changeHomeTabs]
  );
  forgetTabRef.current = forgetTab;

  const handleTabClose = React.useCallback(
    (tabId: string): void => {
      const manager = managerRef.current;
      const closing = manager.getSnapshot().tabs.find(t => t.id === tabId);
      if (closing) forgetTab(closing);
      setIsTabRefused(false);

      const newActiveId = manager.closeTab(tabId);
      syncState();

      const snapshot = manager.getSnapshot();
      const currentTabCount = snapshot.tabs.length;

      // Dispatch tab_count_change so ShellStageManager can revert Stage 4 → Stage 3
      // when the user closes tabs down to one, or Stage 3 → Stage 1 when all tabs close.
      dispatch('workspace', {
        type: 'tab_count_change',
        tabCount: currentTabCount,
      });

      // If closing the tab changed the active tab, dispatch a tab_change so
      // ContextPaneController can adapt its view to the new active widget.
      if (newActiveId !== null) {
        const newActive = manager.getActiveTab();
        dispatch('workspace', {
          type: 'tab_change',
          tabId: newActiveId,
          widgetType: newActive?.widgetType,
          widgetData: newActive?.widgetData,
        });
      }
    },
    [dispatch, syncState, forgetTab]
  );

  /** The tab the person asked to close and has to confirm: its content is not shown, or it has more unsaved text (`hasMoreText`). */
  const [closingTab, setClosingTab] = React.useState<{ id: string; hasMoreText: boolean } | null>(null);
  /** The server returned the tab without content, or the editor does not show the drafted text the tab was opened with. */
  const isContentNotShown = React.useCallback(
    (tab: WorkspaceTab): boolean => !!tab.state || (isDraftedTab(tab) && !unsavedTabsRef.current.has(tab.id)),
    []
  );
  const handleTabCloseRequest = React.useCallback(
    (tabId: string): void => {
      const isNotShown = managerRef.current.getSnapshot().tabs.some(tab => tab.id === tabId && isContentNotShown(tab));
      // What the editor says about its tab comes first: it knows that there is more text.
      const hasMoreText = moreTextTabsRef.current.has(tabId);
      if (isNotShown || hasMoreText) setClosingTab({ id: tabId, hasMoreText });
      else handleTabClose(tabId);
    },
    [handleTabClose, isContentNotShown]
  );

  // ---------------------------------------------------------------------------
  // Tab title handler — a widget reports the name of what it has loaded. Only a
  // general title is replaced: a title given when the tab was opened stays.
  // ---------------------------------------------------------------------------

  const handleTabTitleChange = React.useCallback(
    (tabId: string, title: string): void => {
      const manager = managerRef.current;
      const tab = manager.getSnapshot().tabs.find((t) => t.id === tabId);
      if (!tab || !title || tab.displayName !== generalTitleOf(tab.widgetType) || title === tab.displayName) return;
      const label = tab.widgetType === 'compose' ? deriveComposeTabLabel(title) : { displayName: title };
      manager.setTabTitle(tabId, label.displayName, label.tooltip);
      syncState();
    },
    [syncState]
  );

  // ---------------------------------------------------------------------------
  // Tab data-change handler — task 025 (FR-09) live edit-state persistence
  //
  // A widget (e.g. AnalysisEditorWidget) reports a data patch via its `onDataChange`
  // prop when the user is mid-edit. The patch is MERGED onto the tab's current
  // widgetData (updateTab replaces wholesale, so the merge happens here — the widget
  // only needs to report what changed) and pushed through
  // WorkspaceTabManager.updateTab, which now fires the same persist-change signal
  // every other mutation does (see WorkspaceTabManager.updateTab fix). This is what
  // makes a live edit survive a tab close/reopen or page refresh instead of being
  // silently lost (task 025 negative acceptance criterion).
  // ---------------------------------------------------------------------------

  const handleTabDataChange = React.useCallback(
    (tabId: string, patch: unknown): void => {
      const manager = managerRef.current;
      const current = manager.getSnapshot().tabs.find(t => t.id === tabId);
      if (!current) return;

      // spaarkeai-assistant-enhancements-r3 task 012 (FR-05) — the email widget's in-widget
      // selection feed into the active-item conduit. See `deriveEmailActiveItemFromPatch` docblock.
      const emailActiveItem = deriveEmailActiveItemFromPatch(current.widgetType, patch);
      if (emailActiveItem) {
        publishActiveItem(emailActiveItem.handle);
        if (Object.keys(emailActiveItem.persistablePatch).length === 0) return; // pure clear-signal — nothing to persist
        const currentData =
          current.widgetData !== null && typeof current.widgetData === 'object'
            ? (current.widgetData as Record<string, unknown>)
            : {};
        manager.updateTab(tabId, { ...currentData, ...emailActiveItem.persistablePatch });
        syncState();
        return;
      }

      const currentData =
        current.widgetData !== null && typeof current.widgetData === 'object'
          ? (current.widgetData as Record<string, unknown>)
          : {};
      const patchData = patch !== null && typeof patch === 'object' ? (patch as Record<string, unknown>) : {};
      const nextData = { ...currentData, ...patchData };

      // The draft was saved as a document: its text is not needed any more, here or on the server.
      if (holdsDraft(current) && unsavedDraftHtmlOf(current.widgetType, nextData) === null) {
        if (chatSessionIdRef.current) saver.draftDiscarded(chatSessionIdRef.current, tabId);
      }

      // The tab shows another document from here on, for example the one its upload or draft was saved as.
      const priorKey = current.widgetType === 'compose' ? persistedComposeKey(current) : undefined;
      const nextKey = composeTabInstanceKey({ widgetData: nextData });
      const isMovedBelow = isHomeSurfaceRef.current && holdsDraft(current);
      if (current.widgetType === 'compose' && nextKey?.startsWith('stored:') && !tabRequestRef.current.tabAnchorKey && !isMovedBelow) {
        // The text that was kept for the tab is that document's now.
        changeHomeTabs(entries => removePersistedComposeTab(entries, draftTabKey(tabId)));
      }
      if (priorKey && priorKey !== nextKey) {
        if (priorKey.startsWith('upload:')) savedUploadsRef.current.set(tabId, priorKey);
        if (isHomeSurfaceRef.current) {
          changeHomeTabs(entries => movePersistedComposeTab(entries, priorKey, nextKey, nextData));
        }
      }

      manager.updateTab(tabId, nextData);
      const savedName = (nextData as ComposeWidgetData).compose?.fileName;
      if (current.widgetType === 'compose' && savedName && nextKey?.startsWith('stored:') && nextKey !== composeTabInstanceKey(current)) {
        const label = deriveComposeTabLabel(savedName);
        manager.setTabTitle(tabId, label.displayName, label.tooltip);
      }
      syncState();
    },
    [publishActiveItem, syncState, saver, changeHomeTabs]
  );

  // ---------------------------------------------------------------------------
  // Render
  //
  // FR-10: Render the shared <PaneHeader> at the top of every paint, with the
  // brand-colored AppsListRegular icon.
  //
  // FR-12 (task 032): `PaneHeader.rightSlot` hosts `WorkspacePaneMenu` — a
  // Fluent v9 Dropdown that surfaces workspace switching + "+ New Workspace"
  // wizard launch + Manage workspaces. The menu is fed tab state from
  // `WorkspaceTabManager` snapshots via the `tabs` / `activeTabId` props and
  // dispatches selection / close back through the existing `handleTabChange`
  // / `handleTabClose` callbacks.
  //
  // Wave 2b (task 109): `tabs.length === 0` is now a reachable steady state
  // (not just a single render window) — it occurs when the BFF returns no
  // default layout (cascade step 4) AND the user has no pinned workspaces.
  // We render a minimal Spinner placeholder while auth, the session's tabs and
  // the default-layout fetch are still resolving; once they settle, a line says
  // that no tab is open and names the Workspaces menu. Operator UX rationale: no fake "Home" tab; an empty pane is
  // the honest signal that no default is configured.
  // ---------------------------------------------------------------------------

  const { tabs, activeTabId } = tabState;

  // A page that was opened for a document or an analysis brings its own first tab, which can take a while.
  const hasLaunchTab = isComposeLaunch || !!analysisLaunch;
  const [hasOpenedTab, setHasOpenedTab] = React.useState(false);
  React.useEffect(() => {
    if (tabs.length > 0) setHasOpenedTab(true);
  }, [tabs.length]);
  const isFirstTabAwaited =
    areLayoutsLoading || settledSessionId !== (chatSessionId ?? null) || (hasLaunchTab && !hasOpenedTab);

  // ── Pane collapse (Task 094) ────────────────────────────────────────────
  //
  // The Workspace pane is the CENTER pane in the three-pane shell. Clicking
  // the PaneHeader (anywhere except the WorkspacePaneMenu dropdown trigger)
  // toggles collapse via `paneCollapse.toggle('workspace')`. The shared
  // PaneHeader applies stopPropagation on its rightSlot wrapper so the
  // dropdown menu doesn't bubble its click up to the header.
  const paneCollapse = usePaneCollapseContext();
  const handleHeaderCollapse = React.useCallback(() => {
    paneCollapse?.toggle('workspace');
  }, [paneCollapse]);
  const isWorkspaceExpanded = !(paneCollapse?.isCollapsed('workspace') ?? false);

  // spaarkeai-compose-r1 task 100 (Phase 10 polish, FR-S7):
  //
  // In compose-launch mode (`composeMode="editor"`) the user is locked to
  // the Compose surface — the workspace-layout picker (WorkspacePaneMenu:
  // "Select Workspace" list + "+ New Workspace" wizard + "Manage workspaces")
  // and the tab bar (WorkspaceTabManagerComponent tab strip) are suppressed
  // so the user cannot browse to Matters / Documents / Daily Briefing /
  // other layouts from inside a compose session.
  //
  // Widget-add extensibility is PRESERVED — future Compose-focused widgets
  // can still be dispatched via `widget_load` PaneEventBus events; they
  // will render normally (the tab manager still creates tabs; only the tab
  // strip UI is hidden). See `hideTabBar` prop on WorkspaceTabManagerComponent.
  const isComposeLaunchMode = isComposeLaunch;

  const header = (
    <PaneHeader
      title="Workspace"
      icon={<AppsListRegular />}
      onCollapse={paneCollapse ? handleHeaderCollapse : undefined}
      expanded={isWorkspaceExpanded}
      rightSlot={
        isComposeLaunchMode ? (
          headerAccessory
        ) : (
          <>
            {headerAccessory}
            <WorkspacePaneMenu
              tabs={tabs}
              activeTabId={activeTabId}
              onTabSelect={handleTabChange}
              onTabClose={handleTabCloseRequest}
            />
          </>
        )
      }
    />
  );

  const notices = (
    <WorkspaceNotices
      deletedChatDrafts={deletedChatDrafts}
      onDeletedChatRead={() => setDeletedChatDrafts(null)}
      saveProblem={saveProblem && saveProblem.sessionId === chatSessionId ? saveProblem.problem : null}
      isTabLoadFailed={isTabLoadFailed}
      isTabRefused={isTabRefused}
      onTabRefusedRead={() => setIsTabRefused(false)}
      onLoadTabsAgain={() => setTabLoadRequest((n) => n + 1)}
    />
  );

  if (tabs.length === 0) {
    // Rendered before any auto-install / restore / dispatched `widget_load` has
    // committed a tab (a spinner), for a session without tabs and when the user
    // has closed every tab (a line that says so).
    return (
      <div className={styles.root} data-testid="workspace-first-paint">
        {header}
        {notices}
        <div className={styles.firstPaintPlaceholder}>
          {isFirstTabAwaited ? (
            <Spinner size="tiny" />
          ) : (
            <Text className={styles.noTabText}>
              {isComposeLaunchMode ? 'No tab is open.' : 'No tab is open. Open one from the Workspaces menu above.'}
            </Text>
          )}
        </div>
      </div>
    );
  }

  return (
    <div className={styles.root}>
      {header}
      {notices}
      <WorkspaceTabManagerComponent
        sessionId={chatSessionId}
        tabs={tabs}
        activeTabId={activeTabId}
        onTabChange={handleTabChange}
        onTabClose={handleTabCloseRequest}
        onTabDataChange={handleTabDataChange}
        onTabTitleChange={handleTabTitleChange}
        onTabUnsavedWorkChange={handleTabUnsavedWorkChange}
        onTabTryAgain={handleTabTryAgain}
        tryingTabIds={tryingTabIds}
        // UAT round-4 (item #10a): a dismissed-but-still-running review shows a tiny circular
        // progress indicator on the running Compose tab header until completion.
        // UAT round-5 (item #13): the SAME slot shows while a restored Compose tab's
        // in-flight review is being resumed (poll until findings land).
        composeReviewRunning={composeReviewRunningInBackground || composeReviewResuming}
        // spaarkeai-compose-r1 task 100 — suppress the tab strip in compose
        // mode; the Compose widget renders full-pane. See the block comment
        // above the header definition for rationale + widget-add contract.
        hideTabBar={isComposeLaunchMode}
      />

      {/* The same text for every tab whose content is not shown: whether there is a draft in it is not known here. */}
      <ConfirmModal
        open={tabs.some(t => t.id === closingTab?.id && (closingTab.hasMoreText || isContentNotShown(t)))}
        title="Close this tab?"
        message={
          closingTab?.hasMoreText
            ? 'This tab has more unsaved text than the one shown. You may not be able to open it again after you close the tab.'
            : 'The content of this tab is not shown. If it has an unsaved draft, the draft may be lost when you close the tab.'
        }
        confirmLabel="Close tab"
        cancelLabel="Keep tab"
        destructive
        onClose={() => setClosingTab(null)}
        onConfirm={() => {
          setClosingTab(null);
          if (closingTab) handleTabClose(closingTab.id);
        }}
      />

      {/* ai-advanced-capabilities-analysis-hub-r1 (tabbed Quick Start): the Create
          Analysis wizard hosted AS A MODAL. Mounted only while open; `embedded:false`
          makes CreateRecordWizard render its own Fluent Dialog (portal). On close/finish
          `onRequestClose` unmounts it; on finish the wizard also opens its result tab. */}
      {createAnalysisModal.open && (
        <CreateAnalysisWizardWidget
          widgetType="create-analysis-wizard"
          data={
            {
              embedded: false,
              workTypeValue: createAnalysisModal.workTypeValue,
              workTypeLabel: createAnalysisModal.workTypeLabel,
              dataService: analysisWizardDataService,
              navigationService: analysisWizardNavigationService,
              searchUsers: analysisWizardSearchUsers,
              searchAssignees: analysisWizardSearchUsers,
              emailComposeHandlers: analysisWizardEmailComposeHandlers,
              resolveSpeContainerId: resolveAnalysisSpeContainerId,
              authenticatedFetch,
              bffBaseUrl,
              ...(chatSessionId ? { sessionId: chatSessionId } : {}),
              ...(analysisInitialAssociation ? { initialAssociation: analysisInitialAssociation } : {}),
              onRequestClose: () => setCreateAnalysisModal({ open: false }),
            } as CreateAnalysisWizardData
          }
        />
      )}
    </div>
  );
}
