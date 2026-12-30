/**
 * WorkspaceTabManager.ts — Plain TypeScript tab state manager for WorkspacePane.
 *
 * Manages an ordered array of workspace tabs with a configurable cap on the
 * number of non-Home tabs (`MAX_WORKSPACE_TABS`). When a new non-Home tab is
 * added and the count of non-Home tabs would exceed the cap, the oldest
 * non-Home tab (by insertion order) that holds no unsaved work is evicted
 * first. When every tab holds unsaved work, the new tab is not added.
 *
 * The Home tab (kind === 'home') is exempt from the cap and never evicted
 * by FIFO. It also cannot be closed via closeTab. This supports the
 * SpaarkeAi WorkspacePane model where Home is always present as a non-closable
 * default tab (typically the embedded LegalWorkspace) and widget tabs are
 * added/evicted around it (FR-13, design §C-2 / §F-3).
 *
 * This is a plain class, NOT a React component. WorkspacePane holds an instance
 * in a React ref and drives re-renders by copying managed state into React state.
 *
 * Tab lifecycle:
 *   ensureHomeTab(displayName?, widgetData?, Component?) → returns the Home tab id
 *   addTab(widgetType, data) → returns the new (non-Home) tab id, or null when
 *                              there is no room for it
 *   updateTab(tabId, data)   → updates an existing tab's data payload
 *   closeTab(tabId)          → removes a non-Home tab; returns the id that
 *                              became active (or null). No-op for Home.
 *   setActiveTab(tabId)      → changes the active tab
 *
 * @see WorkspacePane — the React component that owns this manager
 * @see ADR-021 — no hardcoded colors in component layer
 * @see ADR-012 — constants are a single source of truth, exported by name
 * @see FR-13 — `MAX_WORKSPACE_TABS = 8` exempts Home from cap and FIFO
 */

import type React from "react";

// ---------------------------------------------------------------------------
// Constants — exported as the single source of truth
// ---------------------------------------------------------------------------

/**
 * Maximum number of concurrent **non-Home** workspace tabs.
 *
 * When a new non-Home tab is added and `nonHomeTabCount >= MAX_WORKSPACE_TABS`,
 * the oldest non-Home tab (by insertion order) without unsaved work is evicted
 * first. The Home tab — if present — is exempt from the cap and never evicted.
 *
 * Single source of truth (ADR-012): consumers MUST import this constant by
 * name rather than hardcoding a numeric value.
 *
 * @see FR-13 — Acceptance: 9th non-Home widget evicts oldest; Home preserved.
 */
export const MAX_WORKSPACE_TABS = 8;

// ---------------------------------------------------------------------------
// WorkspaceTab — public tab state record
// ---------------------------------------------------------------------------

/**
 * Discriminant for tab kind.
 *   'home'   — the always-present non-closable, non-evictable tab.
 *   'widget' — a normal widget tab subject to FIFO eviction.
 */
export type WorkspaceTabKind = "home" | "widget";

// ---------------------------------------------------------------------------
// Persistence — NFR-09 tab write-through (task 065)
//
// Workspace tabs are persisted via the BFF `PATCH /api/ai/chat/sessions/
// {sessionId}/tabs` endpoint so non-Home tabs survive a page refresh. The
// Home tab is NOT persisted — it is recreated by ensureHomeTab() on every
// WorkspacePane mount. React component references are NOT persisted either
// — they are re-resolved from `resolveWorkspaceWidget(widgetType)` on
// restore.
// ---------------------------------------------------------------------------

/**
 * Why a restored tab has no content: `unavailable` - it is no longer available to the person; `try-again` - it could not be
 * loaded just now. Absent on every other tab.
 */
export type WorkspaceTabState = "unavailable" | "try-again";

/** `value` as a {@link WorkspaceTabState}, or undefined when it is none of them. */
export function asWorkspaceTabState(value: unknown): WorkspaceTabState | undefined {
  return value === "unavailable" || value === "try-again" ? value : undefined;
}

/** Serializable view of a non-Home tab (Component excluded; widgetType drives re-resolution on restore). */
export interface SerializableWorkspaceTab {
  /** Stable tab id; preserved across restore so deep-linking and event tabId carry over. */
  id: string;
  /** Widget type string — re-resolved through resolveWorkspaceWidget() on restore. */
  widgetType: string;
  /** Opaque widget payload — server stores it round-trip; client may shape as needed. */
  widgetData: unknown;
  /** Human-readable display label persisted alongside the tab. */
  displayName: string;
  /**
   * Optional full-length hover tooltip (spaarkeai-assistant-enhancements-r2
   * Phase 0 Fix 2). Display-only — persisted alongside `displayName` so a
   * truncated Compose tab label (e.g. "Corteva…") still shows its full
   * filename on hover after a page refresh / tab restore. Absent when the
   * tab's `displayName` is already the complete label (no truncation).
   */
  tooltip?: string;
  /** Set by the server on a tab it returns without content; never part of a save. */
  state?: WorkspaceTabState;
}

/** Persistence snapshot returned by serializeForPersistence(). */
export interface WorkspaceTabPersistenceSnapshot {
  tabs: SerializableWorkspaceTab[];
  /** Active tab id at save time; may be `"home"` or a widget id, or null if no tabs. */
  activeTabId: string | null;
}

/**
 * Optional constructor options for WorkspaceTabManager.
 *
 * `onPersistChange` is invoked AFTER any state-mutating method (addTab,
 * closeTab, setActiveTab, clearAllTabs, and ensureHomeTab calls that create
 * the Home tab for the first time, only when there are non-Home tabs to
 * persist). The callback receives the current persistence snapshot — the
 * caller (WorkspacePane) is responsible for debouncing and dispatching the
 * BFF write-through. The manager itself never performs network I/O.
 */
/**
 * Snapshot of the currently active tab, surfaced via the optional
 * `onActiveTabChange` callback. Foundation for cross-pane coordination
 * (Round 4 Fix 4, 2026-05-21) — the Assistant and Context panes can
 * subscribe to this in a follow-up task to scope themselves to the active
 * workspace context.
 */
export interface ActiveTabSnapshot {
  /** The stable id of the now-active tab (or null if the active tab cleared). */
  tabId: string | null;
  /** Widget type string of the active tab (or null when tabId is null). */
  widgetType: string | null;
  /** Widget payload of the active tab (or null when tabId is null). */
  widgetData: unknown;
  /** Human-readable label of the active tab (or null when tabId is null). */
  displayName: string | null;
  /** Discriminant — distinguishes the Home tab from widget tabs. */
  kind: WorkspaceTabKind | null;
}

/** How {@link WorkspaceTabManager.restoreFromPersistence} treats tabs that are already open. */
export interface RestoreOptions {
  /** Add the returned tabs beside the open ones. Without it a restore does nothing while a widget tab is open. */
  addToOpenTabs?: boolean;
  /**
   * Whether an open tab shows the same thing as a returned one; the returned one is then left out. It is also asked for two
   * returned tabs. Ids say nothing about that: each browser window numbers its own tabs, so a returned tab whose id is in use gets
   * a new one.
   */
  isSameTab?: (open: WorkspaceTab, returned: SerializableWorkspaceTab) => boolean;
  /** Asked once the widgets are resolved: true leaves the tabs out, for example because another session was opened meanwhile. */
  isCancelled?: () => boolean;
}

/**
 * The number that tab ids are counted from: the clock, or `after` when that is higher, with a random part. Two browser windows do
 * not give their tabs the same ids, also when both have restored the same tab.
 */
export function newTabSequence(after = 0): number {
  return Math.max(Date.now() * 1000, after) + Math.floor(Math.random() * 1000);
}

/** Tab ids numbered by the clock (`firstSequence`) start here; a lower number can be the number of tabs in several sessions. */
const FIRST_CLOCK_SEQUENCE = 1e12;

/**
 * What stands for a tab across page loads and sessions: its id when that is numbered by the clock, otherwise its id within
 * `sessionId`. Null when neither tells it apart from other tabs.
 */
export function distinctTabId(tabId: string, sessionId: string | null | undefined): string | null {
  if (Number(/^wstab-(\d+)-/.exec(tabId)?.[1] ?? 0) >= FIRST_CLOCK_SEQUENCE) return tabId;
  return sessionId ? `${sessionId}:${tabId}` : null;
}

export interface WorkspaceTabManagerOptions {
  /** Whether the tab holds work of the person that is not saved. Such a tab is never evicted. Without it no tab holds any. */
  holdsUnsavedWork?: (tab: WorkspaceTab) => boolean;
  /** Called with a tab that is evicted, before the snapshot without it is emitted. */
  onTabEvicted?: (tab: WorkspaceTab) => void;
  /**
   * Tab ids are numbered from here (default 0). A host that restores saved tabs passes a number no earlier page load used, so a
   * tab opened before the saved ones arrive never has the id of one of them.
   */
  firstSequence?: number;
  /** Called after every state-mutating operation with the current snapshot. Optional. */
  onPersistChange?: (snapshot: WorkspaceTabPersistenceSnapshot) => void;
  /**
   * Called after every operation that changes which tab is active
   * (setActiveTab, addTab when the new tab auto-activates, closeTab when the
   * close advances the active id, clearAllTabs when it resets active). Round 4
   * Fix 4 (2026-05-21) — foundation signal for the future Assistant/Context
   * pane coordination contract. Not called during `restoreFromPersistence`
   * (restore is a read of an already-stored state, not a user-initiated
   * activation event).
   */
  onActiveTabChange?: (snapshot: ActiveTabSnapshot) => void;
}

/**
 * State record for a single workspace tab.
 *
 * `Component` is stored as `unknown` here because this is plain TS; the React
 * layer casts it to `React.ComponentType<WorkspaceWidgetProps>` before render.
 */
export interface WorkspaceTab {
  /** Stable unique id for this tab instance (generated by addTab / fixed for Home). */
  id: string;
  /** Discriminant — 'home' for the Home tab, 'widget' for all others. */
  kind: WorkspaceTabKind;
  /** Widget type string as sent by the server (e.g. "document-summary"). */
  widgetType: string;
  /** Widget payload delivered with the widget_load event. */
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  widgetData: any;
  /** Resolved React component — null while the registry promise is pending. */
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  Component: React.ComponentType<any> | null;
  /** True while resolveWorkspaceWidget() is still pending. */
  isLoading: boolean;
  /** Human-readable display label (falls back to widgetType if registry lacks displayName). */
  displayName: string;
  /**
   * Optional full-length hover tooltip (spaarkeai-assistant-enhancements-r2
   * Phase 0 Fix 2). Display-only, threaded through from `addTab`'s optional
   * 4th argument. `WorkspaceTabManagerComponent` renders `tooltip ??
   * displayName` as the tab's `title` — undefined here just falls back to
   * showing `displayName` twice (identical pre-existing behavior).
   */
  tooltip?: string;
  /**
   * R6 Pillar 9 visibility contract — when true, the tab's contents appear
   * in the per-turn agent prompt snapshot; when false, the tab is private
   * to the user. Defaults to `false` (user-created tabs); agent-created
   * tabs may default to `true`. Mutated by `setTabVisibility` (UI affordance
   * via AddToAssistantToggle).
   * @see Pillar 9 / FR-31 / task 098
   */
  visibleToAssistant: boolean;
  /** Set on a restored tab that has no content (see {@link WorkspaceTabState}). */
  state?: WorkspaceTabState;
  /** The tab came from a saved copy and has received no new data since. */
  restored?: boolean;
}

// ---------------------------------------------------------------------------
// WorkspaceTabManagerState — snapshot returned to callers
// ---------------------------------------------------------------------------

/**
 * Immutable snapshot of tab manager state, returned by getSnapshot().
 * WorkspacePane spreads this into React state on every mutation.
 *
 * `tabs` includes the Home tab when present (always at index 0 by convention).
 */
export interface WorkspaceTabManagerState {
  tabs: WorkspaceTab[];
  activeTabId: string | null;
}

// ---------------------------------------------------------------------------
// Internal constants
// ---------------------------------------------------------------------------

/** Stable id used for the Home tab. Reserved — addTab() will reject this id. */
const HOME_TAB_ID = "home";

/** Default widgetType marker for the Home tab. */
const HOME_TAB_WIDGET_TYPE = "home";

// ---------------------------------------------------------------------------
// WorkspaceTabManager
// ---------------------------------------------------------------------------

/**
 * Plain TypeScript tab state manager — NO React, NO side effects.
 *
 * WorkspacePane instantiates this once in a ref and calls the mutating methods
 * in event handlers. After each mutation, getSnapshot() is called and the
 * result is spread into React's useState to trigger a re-render.
 */
export class WorkspaceTabManager {
  private _tabs: WorkspaceTab[] = [];
  private _activeTabId: string | null = null;
  private _nextSeq = 0;
  private _options: WorkspaceTabManagerOptions;

  /**
   * Construct a WorkspaceTabManager.
   *
   * @param options - Optional configuration. Use `onPersistChange` to receive a
   *                  persistence snapshot after every state-mutating operation
   *                  (NFR-09 write-through). The manager performs NO network
   *                  I/O — the caller debounces and dispatches.
   */
  constructor(options: WorkspaceTabManagerOptions = {}) {
    this._options = options;
    this._nextSeq = options.firstSequence ?? 0;
  }

  /**
   * Emit a persistence snapshot to the onPersistChange callback if one is
   * registered. Centralised here so every mutation site has a single line of
   * write-through wiring.
   */
  private _notifyPersistChange(): void {
    if (!this._options.onPersistChange) return;
    this._options.onPersistChange(this.serializeForPersistence());
  }

  /**
   * Build an ActiveTabSnapshot for the current `_activeTabId`. Returns a
   * snapshot with all-null fields (except tabId) if there is no active tab.
   * Round 4 Fix 4 (2026-05-21) — kept private to centralise the snapshot shape
   * so consumers only ever see one canonical builder.
   */
  private _buildActiveTabSnapshot(): ActiveTabSnapshot {
    const id = this._activeTabId;
    if (!id) {
      return {
        tabId: null,
        widgetType: null,
        widgetData: null,
        displayName: null,
        kind: null,
      };
    }
    const tab = this._tabs.find((t) => t.id === id);
    if (!tab) {
      return {
        tabId: id,
        widgetType: null,
        widgetData: null,
        displayName: null,
        kind: null,
      };
    }
    return {
      tabId: tab.id,
      widgetType: tab.widgetType,
      widgetData: tab.widgetData,
      displayName: tab.displayName,
      kind: tab.kind,
    };
  }

  /**
   * Emit the active-tab snapshot to `onActiveTabChange` if a callback is
   * registered. Called by every mutation site that changes which tab is active.
   * Round 4 Fix 4 (2026-05-21).
   */
  private _notifyActiveTabChange(): void {
    if (!this._options.onActiveTabChange) return;
    this._options.onActiveTabChange(this._buildActiveTabSnapshot());
  }

  // -------------------------------------------------------------------------
  // ensureHomeTab — install / update the always-present Home tab
  // -------------------------------------------------------------------------

  /**
   * Install (or update) the always-present Home tab.
   *
   * - On first call, prepends a Home tab at index 0 of the tabs array. The
   *   Home tab is exempt from `MAX_WORKSPACE_TABS` and cannot be closed.
   * - On subsequent calls, updates the existing Home tab's displayName,
   *   widgetData, and resolved Component in place (no eviction, no reordering).
   * - The Home tab does not auto-activate when added; callers may call
   *   setActiveTab(homeTabId) explicitly if desired.
   *
   * @param displayName - Optional display label (defaults to 'Home').
   * @param widgetData  - Optional payload (e.g. layout metadata).
   * @param Component   - Optional resolved React component.
   * @returns The Home tab's stable id.
   */
  ensureHomeTab(
    displayName?: string,
    widgetData: unknown = null,
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    Component: React.ComponentType<any> | null = null,
  ): string {
    const existingIdx = this._tabs.findIndex((t) => t.kind === "home");

    if (existingIdx >= 0) {
      const existing = this._tabs[existingIdx];
      const updated: WorkspaceTab = {
        ...existing,
        widgetData,
        Component: Component ?? existing.Component,
        isLoading: Component != null ? false : existing.isLoading,
        displayName: displayName ?? existing.displayName,
      };
      this._tabs = [
        ...this._tabs.slice(0, existingIdx),
        updated,
        ...this._tabs.slice(existingIdx + 1),
      ];
      return existing.id;
    }

    const homeTab: WorkspaceTab = {
      id: HOME_TAB_ID,
      kind: "home",
      widgetType: HOME_TAB_WIDGET_TYPE,
      widgetData,
      Component,
      isLoading: Component == null,
      displayName: displayName ?? "Home",
      // R6 Pillar 9 — Home is a default canvas tab; private by default.
      visibleToAssistant: false,
    };

    // Home always sits at index 0 by convention.
    this._tabs = [homeTab, ...this._tabs];
    return HOME_TAB_ID;
  }

  /**
   * Make room for one more tab: at the cap, evict the oldest non-Home tab without unsaved work. False when there is none.
   */
  private _makeRoom(): boolean {
    const widgetTabs = this._tabs.filter((t) => t.kind === "widget");
    if (widgetTabs.length < MAX_WORKSPACE_TABS) return true;
    const evicted = widgetTabs.find((t) => !this._options.holdsUnsavedWork?.(t));
    if (!evicted) return false;
    this._tabs = this._tabs.filter((t) => t !== evicted);
    this._options.onTabEvicted?.(evicted);
    return true;
  }

  // -------------------------------------------------------------------------
  // addTab — add a widget tab (subject to eviction)
  // -------------------------------------------------------------------------

  /**
   * Add a new widget tab.
   *
   * If the count of existing non-Home tabs is at or above `MAX_WORKSPACE_TABS`,
   * the oldest non-Home tab (by insertion order) without unsaved work is evicted
   * first. The Home tab — if present — is excluded from eviction candidates
   * and remains untouched. When every tab holds unsaved work, nothing changes.
   *
   * The new tab becomes the active tab.
   *
   * @param widgetType  - Widget type string from the server event.
   * @param widgetData  - Arbitrary payload to pass to the widget component.
   * @param displayName - Optional display label; defaults to widgetType.
   * @param tooltip     - Optional full-length hover tooltip (spaarkeai-assistant-
   *                      enhancements-r2 Phase 0 Fix 2), e.g. the full Compose
   *                      document filename when `displayName` is a truncated
   *                      form of it. Omit when `displayName` is already complete.
   * @param ownId       - Optional id the tab had before; used when no open tab has it.
   * @returns The new tab's stable id, or null when there is no room for it.
   */
  addTab(
    widgetType: string,
    widgetData: unknown,
    displayName?: string,
    tooltip?: string,
    ownId?: string
  ): string | null {
    if (!this._makeRoom()) return null;

    const isOwnIdFree = !!ownId && !this._tabs.some((t) => t.id === ownId);
    const id = isOwnIdFree ? ownId : `wstab-${++this._nextSeq}-${widgetType}`;

    const newTab: WorkspaceTab = {
      id,
      kind: "widget",
      widgetType,
      widgetData,
      Component: null,
      isLoading: true,
      displayName: displayName ?? widgetType,
      tooltip,
      // R6 Pillar 9 default: user-created tabs are private by default.
      // The agent toggles to true via the "Add to Assistant" affordance.
      visibleToAssistant: false,
    };

    this._tabs = [...this._tabs, newTab];
    this._activeTabId = id;

    this._notifyPersistChange();
    // Round 4 Fix 4: addTab always auto-activates the new tab, so emit the
    // active-tab change signal too. Order matters — emit AFTER state is set.
    this._notifyActiveTabChange();
    return id;
  }

  // -------------------------------------------------------------------------
  // prependTab — add a widget tab at the FIRST position (R5 task 038)
  // -------------------------------------------------------------------------

  /**
   * Add a new widget tab AT THE FIRST POSITION (after the Home tab if one
   * exists). Used by R5 task 038 to install the always-leftmost "Summary"
   * tab that hosts `StructuredOutputStreamWidget` for chat-driven streaming
   * AI output.
   *
   * Like `addTab`, this enforces `MAX_WORKSPACE_TABS` by evicting the OLDEST
   * non-Home tab without unsaved work — the newly prepended tab itself is exempt
   * from the eviction-candidate set. Unlike `addTab`, the new tab does NOT auto-
   * activate. Callers that want it active call `setActiveTab(newId)` after.
   *
   * @param widgetType   - Widget type string (e.g. `"structured-output-stream"`).
   * @param widgetData   - Arbitrary payload to pass to the widget component.
   * @param displayName  - Optional display label; defaults to widgetType.
   * @returns The new tab's stable id, or null when there is no room for it.
   */
  prependTab(widgetType: string, widgetData: unknown, displayName?: string): string | null {
    if (!this._makeRoom()) return null;

    const id = `wstab-${++this._nextSeq}-${widgetType}`;

    const newTab: WorkspaceTab = {
      id,
      kind: "widget",
      widgetType,
      widgetData,
      Component: null,
      isLoading: true,
      displayName: displayName ?? widgetType,
      // R6 Pillar 9 default: user-created tabs are private by default.
      // The agent toggles to true via the "Add to Assistant" affordance.
      visibleToAssistant: false,
    };

    // Insert AFTER any Home tab (which by convention sits at index 0) so the
    // new tab is the FIRST widget tab. With no Home, it goes to index 0.
    const homeIdx = this._tabs.findIndex((t) => t.kind === "home");
    const insertAt = homeIdx >= 0 ? homeIdx + 1 : 0;
    this._tabs = [
      ...this._tabs.slice(0, insertAt),
      newTab,
      ...this._tabs.slice(insertAt),
    ];

    // Persist the new state. Unlike addTab, do NOT auto-activate — callers
    // (e.g. WorkspacePane's Summary-tab auto-install effect) decide whether
    // the prepended tab should also become active.
    this._notifyPersistChange();
    return id;
  }

  // -------------------------------------------------------------------------
  // resolveTabComponent
  // -------------------------------------------------------------------------

  /**
   * Set the resolved React component for a tab, clearing its loading state.
   *
   * Called by WorkspacePane after the WorkspaceWidgetRegistry promise resolves.
   * A no-op if the tab no longer exists (e.g. user closed it before resolution).
   *
   * @param tabId     - The tab id returned by addTab.
   * @param Component - The resolved React component type.
   * @param displayName - Optional updated display name from registry metadata.
   */
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  resolveTabComponent(tabId: string, Component: React.ComponentType<any>, displayName?: string): void {
    this._tabs = this._tabs.map((t) =>
      t.id === tabId
        ? { ...t, Component, isLoading: false, displayName: displayName ?? t.displayName }
        : t
    );
  }

  // -------------------------------------------------------------------------
  // updateTab
  // -------------------------------------------------------------------------

  /**
   * Update an existing tab's data payload (widget_update event).
   *
   * A no-op if the tab id is not found — callers do not need to guard against
   * stale updates.
   *
   * Task 025 (FR-09) fix: this method previously did NOT call
   * `_notifyPersistChange()` — the one mutating method that didn't, unlike
   * addTab/closeTab/setActiveTab/clearAllTabs. That meant a widget's live data
   * update (e.g. AnalysisEditorWidget's in-progress edit draft, propagated via a
   * `widget_update` PaneEventBus event) never reached the persisted tab
   * snapshot — the edit was visible in the live UI but silently lost on tab
   * close/reopen or page refresh. Emitting the persist-change signal here
   * closes that gap by reusing the SAME write-through pipeline every other
   * mutation already relies on (no new persistence mechanism).
   *
   * @param tabId      - The id of the tab to update.
   * @param widgetData - New data payload to pass to the widget component.
   */
  updateTab(tabId: string, widgetData: unknown): void {
    const exists = this._tabs.some((t) => t.id === tabId);
    if (!exists) return;

    this._tabs = this._tabs.map((t) =>
      t.id === tabId ? { ...t, widgetData, state: undefined, restored: undefined } : t
    );
    this._notifyPersistChange();
  }

  // -------------------------------------------------------------------------
  // setTabTitle
  // -------------------------------------------------------------------------

  /**
   * Set a tab's title once its content has loaded (a restored tab starts with a general one). The title is not part of a
   * saved copy, so nothing is persisted.
   */
  setTabTitle(tabId: string, displayName: string, tooltip?: string): void {
    this._tabs = this._tabs.map((t) =>
      t.id === tabId ? { ...t, displayName, tooltip } : t
    );
  }

  // -------------------------------------------------------------------------
  // replaceStateTab
  // -------------------------------------------------------------------------

  /**
   * Put the server's new answer in a tab that has no content. A tab that has content is left as it is, so an answer that
   * arrives late never replaces what the person has open. Not persisted: the server sent it. Content without a component to
   * show it leaves the tab with "Try again".
   */
  replaceStateTab(
    returned: SerializableWorkspaceTab,
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    Component: React.ComponentType<any> | null,
  ): void {
    const state = asWorkspaceTabState(returned.state);
    this._tabs = this._tabs.map((t) => {
      if (t.id !== returned.id || !t.state) return t;
      const shownBy = Component ?? t.Component;
      if (!state && !shownBy) return { ...t, state: "try-again" };
      return {
        ...t,
        widgetData: returned.widgetData,
        Component: shownBy,
        displayName: returned.displayName,
        state,
        restored: true,
      };
    });
  }

  // -------------------------------------------------------------------------
  // setTabVisibility (R6 Pillar 9 / task 098 — user "Add to Assistant" toggle)
  // -------------------------------------------------------------------------

  /**
   * Flip a tab's `visibleToAssistant` flag. Used by the per-tab
   * `AddToAssistantToggle` UI affordance + by future server-driven
   * visibility updates (workspace state restore).
   *
   * No-op if the tab id is not found — callers do not need to guard against
   * stale updates.
   *
   * @param tabId             - The id of the tab to update.
   * @param visibleToAssistant - New visibility value.
   */
  setTabVisibility(tabId: string, visibleToAssistant: boolean): void {
    this._tabs = this._tabs.map((t) =>
      t.id === tabId ? { ...t, visibleToAssistant } : t
    );
  }

  // -------------------------------------------------------------------------
  // closeTab
  // -------------------------------------------------------------------------

  /**
   * Remove a tab by id.
   *
   * The Home tab cannot be closed — callers passing the Home id receive the
   * current active tab id and no state change occurs.
   *
   * If the closed tab was the active one, the manager selects the next tab to
   * the right, or the previous tab if there is no right neighbour, or null if
   * the tab list becomes empty.
   *
   * @param tabId - The id of the tab to close.
   * @returns The id of the tab that became active after closing, or null.
   */
  closeTab(tabId: string): string | null {
    const idx = this._tabs.findIndex((t) => t.id === tabId);
    if (idx === -1) return this._activeTabId;

    // Home is non-closable.
    if (this._tabs[idx].kind === "home") return this._activeTabId;

    const wasActive = this._activeTabId === tabId;
    this._tabs = this._tabs.filter((t) => t.id !== tabId);

    if (!wasActive) {
      this._notifyPersistChange();
      return this._activeTabId;
    }

    // Select successor: prefer right neighbour, then left, then null.
    if (this._tabs.length === 0) {
      this._activeTabId = null;
    } else if (idx < this._tabs.length) {
      this._activeTabId = this._tabs[idx].id;
    } else {
      this._activeTabId = this._tabs[this._tabs.length - 1].id;
    }

    this._notifyPersistChange();
    // Round 4 Fix 4: closing the active tab always changes which tab is
    // active (to a successor or null), so emit the active-tab change signal.
    this._notifyActiveTabChange();
    return this._activeTabId;
  }

  // -------------------------------------------------------------------------
  // setActiveTab
  // -------------------------------------------------------------------------

  /**
   * Change the active tab.
   *
   * A no-op if the tab id is not in the current tab list.
   *
   * @param tabId - The id of the tab to activate.
   */
  setActiveTab(tabId: string): void {
    if (this._tabs.some((t) => t.id === tabId)) {
      const changed = this._activeTabId !== tabId;
      this._activeTabId = tabId;
      this._notifyPersistChange();
      // Round 4 Fix 4: only emit when the active id actually changed —
      // setActiveTab(currentActiveId) is a no-op for cross-pane subscribers.
      if (changed) this._notifyActiveTabChange();
    }
  }

  // -------------------------------------------------------------------------
  // getActiveTab
  // -------------------------------------------------------------------------

  /**
   * Return the currently active tab record, or null if no tabs exist.
   */
  getActiveTab(): WorkspaceTab | null {
    return this._tabs.find((t) => t.id === this._activeTabId) ?? null;
  }

  // -------------------------------------------------------------------------
  // clearAllTabs (AIPU2-102 — exclusive playbook selection)
  // -------------------------------------------------------------------------

  /**
   * Remove all **non-Home** tabs and reset active tab.
   *
   * Called by WorkspacePane when a `playbook-selected` event arrives with
   * `isExclusive === true`. Exclusive playbooks enforce a clean slate — the
   * workspace's widget tabs are reset before seeding the playbook's
   * defaultWidgets.
   *
   * The Home tab — if present — is preserved. If the Home tab was active
   * before this call, it remains active; otherwise activeTabId becomes the
   * Home tab id (if Home is present) or null.
   *
   * **No-collateral-teardown scoping (task 020 / FR-C2 / UC-4).** An
   * orchestrated action (e.g. an exclusive playbook selection triggered by, or
   * running alongside, a record delete) must NOT tear down UNRELATED live
   * surfaces. `options.preserveWidgetTypes` names widget types that hold live
   * user work-product (notably `'compose'`, whose editor carries an unsaved
   * draft/document) and are kept mounted across the clear. This keeps the
   * dispatcher a "conductor, not stage": side-effects stay scoped to their own
   * surface. Omitting the option preserves the original Home-only behavior.
   *
   * @param options.preserveWidgetTypes - widget types to KEEP (in addition to
   *   Home) instead of removing. Defaults to `[]` (remove every widget tab).
   * @returns The number of (non-Home, non-preserved) tabs that were removed.
   */
  clearAllTabs(options?: { preserveWidgetTypes?: readonly string[] }): number {
    const preserve = options?.preserveWidgetTypes ?? [];
    const previousActiveId = this._activeTabId;

    const isKept = (t: WorkspaceTab): boolean =>
      t.kind === "home" ||
      (t.kind === "widget" && preserve.includes(t.widgetType));

    const removedCount = this._tabs.filter(
      (t) => t.kind === "widget" && !preserve.includes(t.widgetType),
    ).length;

    this._tabs = this._tabs.filter(isKept);

    // Active-tab successor: keep the previously-active tab if it SURVIVED the
    // clear (e.g. a preserved Compose tab that was active); otherwise prefer
    // Home, then the first surviving tab, then null.
    if (!this._tabs.some((t) => t.id === previousActiveId)) {
      const homeTab = this._tabs.find((t) => t.kind === "home");
      this._activeTabId = homeTab?.id ?? this._tabs[0]?.id ?? null;
    }

    this._notifyPersistChange();
    // Round 4 Fix 4: emit only when the active id actually changed (e.g.
    // clearing while a widget tab was active drops back to Home / null).
    if (previousActiveId !== this._activeTabId) {
      this._notifyActiveTabChange();
    }
    return removedCount;
  }

  // -------------------------------------------------------------------------
  // serializeForPersistence — NFR-09 write-through (task 065)
  // -------------------------------------------------------------------------

  /**
   * Returns a serializable snapshot of NON-HOME tabs only.
   *
   * - The Home tab is excluded — it is recreated by ensureHomeTab() on every
   *   WorkspacePane mount and never round-trips through the persistence layer.
   * - React Component references are excluded — they are re-resolved through
   *   `resolveWorkspaceWidget(widgetType)` on restore.
   * - `activeTabId` passes through unchanged — it may be the Home tab id, a
   *   widget id, or null. On restore, WorkspacePane decides whether to honor
   *   it (it does only if the id matches one of the restored widget tabs).
   *
   * No side effects; safe to call from inside React render or effects.
   */
  serializeForPersistence(): WorkspaceTabPersistenceSnapshot {
    // A tab without content is left out: the server keeps what it has stored for such a tab until the person closes it.
    const tabs: SerializableWorkspaceTab[] = this._tabs
      .filter((t) => t.kind === "widget" && !t.state)
      .map((t) => ({
        id: t.id,
        widgetType: t.widgetType,
        widgetData: t.widgetData,
        displayName: t.displayName,
        ...(t.tooltip ? { tooltip: t.tooltip } : {}),
      }));

    return {
      tabs,
      activeTabId: this._activeTabId,
    };
  }

  // -------------------------------------------------------------------------
  // restoreFromPersistence — NFR-09 restore on mount (task 065)
  // -------------------------------------------------------------------------

  /**
   * Replace non-Home tabs from a persisted snapshot.
   *
   * Semantics:
   *   - No-op if the manager already has at least one non-Home tab (don't
   *     clobber an in-flight active session), unless `options.addToOpenTabs`.
   *   - A tab with a `state` is restored without content, whether or not its
   *     widget type resolves.
   *   - Each snapshot tab's `widgetType` is resolved via the provided
   *     `resolveWidget` factory. Tabs whose widget cannot be resolved
   *     (e.g. widget unregistered, lazy-import error) are skipped — restore
   *     degrades gracefully rather than throwing.
   *   - Restored tabs are added in insertion order via direct splice into
   *     `_tabs` (bypassing addTab so the FIFO eviction logic does NOT fire
   *     and so the onPersistChange callback does NOT re-emit during restore).
   *   - A returned tab whose id an open tab already has gets a new id, so
   *     both stay.
   *   - With `options.isSameTab`, a returned tab that shows the same thing as
   *     an earlier returned one, with the same data, is left out, unless it
   *     holds unsaved work.
   *   - `activeTabId` is set only if it matches one of the restored tab ids
   *     (or the existing Home tab) — otherwise the current active tab is
   *     preserved. When no tab is selected, the restored tab with unsaved
   *     work is selected, otherwise the last restored one.
   *   - This method does NOT call onPersistChange — restore is a read of an
   *     already-persisted snapshot; calling write-through would create a
   *     spurious save on mount.
   *
   * @param snapshot     The persisted snapshot, typically returned by GET
   *                     `/api/ai/chat/sessions/{sessionId}/tabs`.
   * @param resolveWidget Async factory that returns the React component for
   *                      a widgetType, or null if not registered. Typically
   *                      `resolveWorkspaceWidget` from `@spaarke/ai-widgets`.
   */
  async restoreFromPersistence(
    snapshot: WorkspaceTabPersistenceSnapshot,
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    resolveWidget: (widgetType: string) => Promise<React.ComponentType<any> | null>,
    options: RestoreOptions = {},
  ): Promise<void> {
    // Guard: don't clobber an active session.
    const hasNonHomeTab = this._tabs.some((t) => t.kind === "widget");
    if (hasNonHomeTab && !options.addToOpenTabs) return;

    if (!snapshot || !Array.isArray(snapshot.tabs)) return;

    // Resolve all widget components in parallel; preserve original order in result.
    const resolutions = await Promise.all(
      snapshot.tabs.map(async (t) => {
        try {
          // eslint-disable-next-line @typescript-eslint/no-explicit-any
          const Component = await resolveWidget(t.widgetType);
          return { t, Component };
          // eslint-disable-next-line @typescript-eslint/no-explicit-any
        } catch (_err) {
          // Unresolvable widget — skip gracefully (see method JSDoc).
          return { t, Component: null };
        }
      }),
    );

    if (options.isCancelled?.()) return;

    const restoredTabs: WorkspaceTab[] = [];
    let { activeTabId } = snapshot;
    for (const { t, Component } of resolutions) {
      const state = asWorkspaceTabState(t.state);
      if (Component == null && !state) continue; // skip unresolvable widgets
      const openTabs = this._tabs.filter((open) => open.kind === "widget");
      if (openTabs.some((open) => options.isSameTab?.(open, t) === true)) continue;
      // Bump _nextSeq so any subsequent addTab() generates a non-colliding id.
      // G-P3 UAT round-3 R3-3 follow-on (2026-07-07): restored tabs KEEP their
      // original `wstab-{seq}-{type}` ids, which may carry seq numbers HIGHER
      // than the restored-tab count (tabs closed before the save). A simple
      // per-tab increment left _nextSeq below those seqs, so the next addTab()
      // minted a DUPLICATE id (e.g. restored 'wstab-2-workspace' + fresh
      // 'wstab-2-workspace' → React key collision; close/activate then act on
      // the wrong tab). Advance _nextSeq past the restored id's own seq, to a
      // number of this window's own: another window can restore the same tab.
      const seqMatch = /^wstab-(\d+)-/.exec(t.id);
      if (seqMatch) {
        const seq = parseInt(seqMatch[1], 10);
        if (seq > this._nextSeq) this._nextSeq = newTabSequence(seq);
      } else {
        this._nextSeq++;
      }
      const isIdInUse = [...openTabs, ...restoredTabs].some((other) => other.id === t.id);
      const restored: WorkspaceTab = {
        id: isIdInUse ? `wstab-${++this._nextSeq}-${t.widgetType}` : t.id,
        kind: "widget",
        widgetType: t.widgetType,
        widgetData: t.widgetData,
        Component,
        isLoading: false,
        displayName: t.displayName,
        tooltip: t.tooltip,
        state,
        restored: true,
        // R6 Pillar 9 default: restored tabs default to private. Server-side
        // visibility state is reconciled by the workspace-state fetch path.
        visibleToAssistant: false,
      };
      const data = JSON.stringify(t.widgetData);
      const same = restoredTabs.find(
        (other) => options.isSameTab?.(other, t) === true && JSON.stringify(other.widgetData) === data,
      );
      if (same && !this._options.holdsUnsavedWork?.(restored)) {
        if (activeTabId === t.id) activeTabId = same.id;
        continue;
      }
      restoredTabs.push(restored);
    }

    const hasOpenWidgetTab = this._tabs.some((t) => t.kind === "widget");

    // Splice restored tabs in AFTER any existing Home tab so Home stays at idx 0.
    this._tabs = [...this._tabs, ...restoredTabs];
    // The person already works in an open tab: it stays the active one.
    if (hasOpenWidgetTab && this._tabs.some((t) => t.id === this._activeTabId)) return;

    // Honor snapshot.activeTabId only if it matches a tab now in the manager.
    if (activeTabId != null && this._tabs.some((t) => t.id === activeTabId)) {
      this._activeTabId = activeTabId;
    } else if (restoredTabs.length > 0 && !this._tabs.some((t) => t.id === this._activeTabId)) {
      // No tab is selected: the restored one with unsaved work is, otherwise the last one.
      const withWork = restoredTabs.find((t) => this._options.holdsUnsavedWork?.(t));
      this._activeTabId = (withWork ?? restoredTabs[restoredTabs.length - 1]).id;
    }
    // NOTE: intentionally NO _notifyPersistChange() — restore is a read.
  }

  // -------------------------------------------------------------------------
  // getSnapshot
  // -------------------------------------------------------------------------

  /**
   * Return an immutable state snapshot.
   *
   * WorkspacePane calls this after every mutation and spreads the result into
   * React state to trigger a re-render. The snapshot is a shallow copy —
   * mutating the returned arrays does not affect the manager's internal state.
   */
  getSnapshot(): WorkspaceTabManagerState {
    return {
      tabs: [...this._tabs],
      activeTabId: this._activeTabId,
    };
  }
}
