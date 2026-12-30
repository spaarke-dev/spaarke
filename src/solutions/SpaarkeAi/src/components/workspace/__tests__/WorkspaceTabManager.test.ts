/**
 * WorkspaceTabManager — unit tests
 *
 * Covers tab lifecycle and FR-13 acceptance criteria:
 *   - Adding tabs 1..MAX_WORKSPACE_TABS works normally (no eviction).
 *   - Adding the (MAX_WORKSPACE_TABS + 1)th tab evicts the oldest non-Home tab (FIFO).
 *   - Home tab (kind === 'home') is exempt from the cap and from FIFO eviction.
 *   - Home tab cannot be closed via closeTab.
 *   - clearAllTabs preserves Home.
 *   - closeTab removes the correct non-Home tab.
 *   - closeTab on the active tab selects a sensible successor.
 *   - updateTab updates data without changing identity or order.
 *   - setActiveTab and getActiveTab work correctly.
 *   - getSnapshot returns a shallow copy (mutations to result don't affect manager).
 */

import * as React from "react";
import {
  WorkspaceTabManager,
  MAX_WORKSPACE_TABS,
} from "../WorkspaceTabManager";
import type { WorkspaceTabPersistenceSnapshot } from "../WorkspaceTabManager";

// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------

function makeManager(): WorkspaceTabManager {
  return new WorkspaceTabManager();
}

// ---------------------------------------------------------------------------
// MAX_WORKSPACE_TABS constant — single source of truth (FR-13, ADR-012)
// ---------------------------------------------------------------------------

describe("MAX_WORKSPACE_TABS", () => {
  it("is exported as a numeric constant equal to 8", () => {
    expect(MAX_WORKSPACE_TABS).toBe(8);
  });

  it("is a number type at runtime", () => {
    expect(typeof MAX_WORKSPACE_TABS).toBe("number");
  });
});

// ---------------------------------------------------------------------------
// addTab — normal cases (under the cap)
// ---------------------------------------------------------------------------

describe("WorkspaceTabManager — addTab (normal, under limit)", () => {
  it("adds the first tab and makes it active", () => {
    const mgr = makeManager();
    const id = mgr.addTab("document-summary", { foo: 1 })!;

    const { tabs, activeTabId } = mgr.getSnapshot();
    expect(tabs).toHaveLength(1);
    expect(tabs[0].id).toBe(id);
    expect(tabs[0].kind).toBe("widget");
    expect(tabs[0].widgetType).toBe("document-summary");
    expect(tabs[0].widgetData).toEqual({ foo: 1 });
    expect(tabs[0].isLoading).toBe(true);
    expect(activeTabId).toBe(id);
  });

  it("adds tabs up to MAX_WORKSPACE_TABS without eviction", () => {
    const mgr = makeManager();
    const ids: string[] = [];

    for (let i = 1; i <= MAX_WORKSPACE_TABS; i++) {
      ids.push(mgr.addTab(`widget-${i}`, { index: i })!);
    }

    const { tabs } = mgr.getSnapshot();
    expect(tabs).toHaveLength(MAX_WORKSPACE_TABS);

    // All added tabs must be present.
    for (const id of ids) {
      expect(tabs.some((t) => t.id === id)).toBe(true);
    }
  });

  it("stores the correct widgetType and displayName", () => {
    const mgr = makeManager();
    mgr.addTab("clause-list", { clauses: [] }, "Clause List");

    const { tabs } = mgr.getSnapshot();
    expect(tabs[0].widgetType).toBe("clause-list");
    expect(tabs[0].displayName).toBe("Clause List");
  });

  it("falls back to widgetType when displayName is omitted", () => {
    const mgr = makeManager();
    mgr.addTab("redline-viewer", null);

    const { tabs } = mgr.getSnapshot();
    expect(tabs[0].displayName).toBe("redline-viewer");
  });

  it("makes the newly added tab active each time", () => {
    const mgr = makeManager();
    mgr.addTab("widget-1", null);
    const id2 = mgr.addTab("widget-2", null)!;
    const id3 = mgr.addTab("widget-3", null)!;

    expect(mgr.getSnapshot().activeTabId).toBe(id3);
    // Verify id2 was also set active when it was added (by re-checking via close).
    mgr.closeTab(id3);
    // After closing the last one, next-to-last should be active.
    expect(mgr.getSnapshot().activeTabId).toBe(id2);
  });
});

// ---------------------------------------------------------------------------
// addTab — overflow (FIFO eviction at MAX_WORKSPACE_TABS + 1)
// ---------------------------------------------------------------------------

describe("WorkspaceTabManager — addTab overflow (FIFO at the cap)", () => {
  it("evicts the oldest non-Home tab when a (MAX_WORKSPACE_TABS + 1)th tab is added", () => {
    const mgr = makeManager();
    const oldestId = mgr.addTab("widget-1", null)!;
    // Fill to capacity.
    for (let i = 2; i <= MAX_WORKSPACE_TABS; i++) {
      mgr.addTab(`widget-${i}`, null);
    }
    // The overflow add — should evict oldestId.
    mgr.addTab("widget-overflow", null);

    const { tabs } = mgr.getSnapshot();
    expect(tabs).toHaveLength(MAX_WORKSPACE_TABS);
    expect(tabs.some((t) => t.id === oldestId)).toBe(false);
  });

  it("evicts the oldest tab without unsaved work, and reports it before the snapshot without it", () => {
    const calls: string[] = [];
    const mgr = new WorkspaceTabManager({
      holdsUnsavedWork: (tab) => tab.widgetData === "typed",
      onTabEvicted: (tab) => calls.push(tab.widgetType),
      onPersistChange: ({ tabs }) => calls.push(`${tabs.length} tabs`),
    });
    mgr.addTab("unsaved", "typed");
    for (let i = 2; i <= MAX_WORKSPACE_TABS; i++) mgr.addTab(`widget-${i}`, null);
    calls.length = 0;
    mgr.addTab("widget-9", null);
    mgr.prependTab("widget-10", null);
    expect(calls).toEqual(["widget-2", "8 tabs", "widget-3", "8 tabs"]);
    expect(mgr.getSnapshot().tabs[1].widgetType).toBe("unsaved");
  });

  it("adds no tab when every tab holds unsaved work", () => {
    const mgr = new WorkspaceTabManager({ holdsUnsavedWork: () => true });
    for (let i = 1; i <= MAX_WORKSPACE_TABS; i++) mgr.addTab(`widget-${i}`, null);
    const before = mgr.getSnapshot();
    expect(mgr.addTab("widget-9", null)).toBeNull();
    expect(mgr.prependTab("widget-9", null)).toBeNull();
    expect(mgr.getSnapshot()).toEqual(before);
  });

  it("FR-13 boundary: the 9th non-Home widget evicts the oldest non-Home tab", () => {
    // Direct boundary test for FR-13 acceptance using literal 9 to assert the
    // documented threshold — not the constant — so a future change to the
    // constant requires a deliberate test update.
    const mgr = makeManager();
    const widgetIds: string[] = [];

    for (let i = 1; i <= 8; i++) {
      widgetIds.push(mgr.addTab(`widget-${i}`, null)!);
    }
    expect(mgr.getSnapshot().tabs).toHaveLength(8);

    // 9th non-Home add — must evict widget-1 (oldest) and keep widgets 2..8 + new one.
    const ninthId = mgr.addTab("widget-9", null)!;

    const { tabs } = mgr.getSnapshot();
    expect(tabs).toHaveLength(8);
    expect(tabs.some((t) => t.id === widgetIds[0])).toBe(false); // oldest evicted
    expect(tabs.some((t) => t.id === ninthId)).toBe(true);       // newest present

    // Verify FIFO order is preserved (widgets 2..8 + 9).
    expect(tabs.map((t) => t.widgetType)).toEqual([
      "widget-2",
      "widget-3",
      "widget-4",
      "widget-5",
      "widget-6",
      "widget-7",
      "widget-8",
      "widget-9",
    ]);
  });

  it("the new (overflow) tab becomes active after eviction", () => {
    const mgr = makeManager();
    for (let i = 1; i <= MAX_WORKSPACE_TABS; i++) {
      mgr.addTab(`widget-${i}`, null);
    }
    const newestId = mgr.addTab("widget-overflow", null)!;

    expect(mgr.getSnapshot().activeTabId).toBe(newestId);
  });

  it("maintains MAX_WORKSPACE_TABS after multiple overflows", () => {
    const mgr = makeManager();
    for (let i = 1; i <= MAX_WORKSPACE_TABS + 10; i++) {
      mgr.addTab(`widget-${i}`, null);
    }

    expect(mgr.getSnapshot().tabs).toHaveLength(MAX_WORKSPACE_TABS);
  });

  it("preserves insertion order after overflow", () => {
    const mgr = makeManager();
    // First one will be evicted.
    mgr.addTab("widget-evicted", null);
    const survivorIds: string[] = [];
    for (let i = 2; i <= MAX_WORKSPACE_TABS; i++) {
      survivorIds.push(mgr.addTab(`widget-${i}`, null)!);
    }
    const newestId = mgr.addTab("widget-newest", null)!;

    const { tabs } = mgr.getSnapshot();
    expect(tabs.map((t) => t.id)).toEqual([...survivorIds, newestId]);
  });
});

// ---------------------------------------------------------------------------
// FR-13 Home-tab exemption — Home is never evicted; cap counts only non-Home tabs
// ---------------------------------------------------------------------------

describe("WorkspaceTabManager — Home tab exemption (FR-13)", () => {
  it("ensureHomeTab adds Home at index 0 with kind 'home'", () => {
    const mgr = makeManager();
    const homeId = mgr.ensureHomeTab("Home Workspace");

    const { tabs } = mgr.getSnapshot();
    expect(tabs).toHaveLength(1);
    expect(tabs[0].id).toBe(homeId);
    expect(tabs[0].kind).toBe("home");
    expect(tabs[0].displayName).toBe("Home Workspace");
  });

  it("ensureHomeTab is idempotent — second call updates rather than duplicates", () => {
    const mgr = makeManager();
    const firstId = mgr.ensureHomeTab("Home v1", { layout: "a" });
    const secondId = mgr.ensureHomeTab("Home v2", { layout: "b" });

    expect(firstId).toBe(secondId);
    const { tabs } = mgr.getSnapshot();
    expect(tabs.filter((t) => t.kind === "home")).toHaveLength(1);
    expect(tabs[0].displayName).toBe("Home v2");
    expect(tabs[0].widgetData).toEqual({ layout: "b" });
  });

  it("Home tab does not count against MAX_WORKSPACE_TABS — 8 non-Home tabs + Home = 9 total", () => {
    const mgr = makeManager();
    mgr.ensureHomeTab();
    for (let i = 1; i <= MAX_WORKSPACE_TABS; i++) {
      mgr.addTab(`widget-${i}`, null);
    }

    const { tabs } = mgr.getSnapshot();
    expect(tabs).toHaveLength(MAX_WORKSPACE_TABS + 1); // 8 widgets + 1 Home
    expect(tabs.filter((t) => t.kind === "home")).toHaveLength(1);
    expect(tabs.filter((t) => t.kind === "widget")).toHaveLength(MAX_WORKSPACE_TABS);
  });

  it("FR-13 boundary: 9th non-Home widget evicts the oldest non-Home — Home is preserved", () => {
    const mgr = makeManager();
    const homeId = mgr.ensureHomeTab();
    const oldestWidgetId = mgr.addTab("widget-1", null)!;
    for (let i = 2; i <= 8; i++) {
      mgr.addTab(`widget-${i}`, null);
    }

    // 9th non-Home add — must evict widget-1 (oldest non-Home), NOT Home.
    const ninthId = mgr.addTab("widget-9", null)!;

    const { tabs } = mgr.getSnapshot();
    expect(tabs).toHaveLength(9); // 8 widgets + Home
    expect(tabs.some((t) => t.id === oldestWidgetId)).toBe(false); // evicted
    expect(tabs.some((t) => t.id === ninthId)).toBe(true);         // newest present
    expect(tabs.some((t) => t.id === homeId)).toBe(true);          // Home preserved
    expect(tabs.find((t) => t.id === homeId)?.kind).toBe("home");
  });

  it("Home tab survives 20 sequential non-Home adds (NFR-09 stability)", () => {
    const mgr = makeManager();
    const homeId = mgr.ensureHomeTab();

    for (let i = 1; i <= 20; i++) {
      mgr.addTab(`widget-${i}`, null);
    }

    const { tabs } = mgr.getSnapshot();
    // After 20 non-Home adds: exactly MAX_WORKSPACE_TABS non-Home tabs + Home.
    expect(tabs.filter((t) => t.kind === "widget")).toHaveLength(MAX_WORKSPACE_TABS);
    expect(tabs.some((t) => t.id === homeId)).toBe(true);
    expect(tabs.find((t) => t.id === homeId)?.kind).toBe("home");
  });

  it("Home tab survives 50 adds and remains at index 0", () => {
    const mgr = makeManager();
    const homeId = mgr.ensureHomeTab();

    for (let i = 1; i <= 50; i++) {
      mgr.addTab(`widget-${i}`, null);
    }

    const { tabs } = mgr.getSnapshot();
    expect(tabs[0].id).toBe(homeId);
    expect(tabs[0].kind).toBe("home");
  });

  it("closeTab is a no-op for the Home tab", () => {
    const mgr = makeManager();
    const homeId = mgr.ensureHomeTab();
    mgr.addTab("widget-1", null);

    const result = mgr.closeTab(homeId);

    const { tabs } = mgr.getSnapshot();
    expect(tabs.some((t) => t.id === homeId)).toBe(true); // still present
    // closeTab returns the current active tab id when no change occurs.
    expect(result).toBe(mgr.getSnapshot().activeTabId);
  });

  it("clearAllTabs removes non-Home tabs but preserves Home", () => {
    const mgr = makeManager();
    const homeId = mgr.ensureHomeTab();
    mgr.addTab("widget-1", null);
    mgr.addTab("widget-2", null);

    const removed = mgr.clearAllTabs();

    const { tabs, activeTabId } = mgr.getSnapshot();
    expect(removed).toBe(2);
    expect(tabs).toHaveLength(1);
    expect(tabs[0].id).toBe(homeId);
    expect(activeTabId).toBe(homeId);
  });

  it("clearAllTabs returns 0 and leaves state empty when no Home and no widgets", () => {
    const mgr = makeManager();
    const removed = mgr.clearAllTabs();

    expect(removed).toBe(0);
    expect(mgr.getSnapshot().tabs).toHaveLength(0);
    expect(mgr.getSnapshot().activeTabId).toBeNull();
  });

  // ── No-collateral-teardown (task 020 / FR-C2 / UC-4) ─────────────────────
  //
  // An orchestrated action (e.g. an exclusive playbook selection running
  // alongside a record delete) must NOT tear down an unrelated live Compose
  // tab. clearAllTabs({ preserveWidgetTypes: ['compose'] }) keeps work-product
  // surfaces mounted while clearing the rest.

  it("clearAllTabs preserves a Compose tab when preserveWidgetTypes includes 'compose' (UC-4)", () => {
    const mgr = makeManager();
    const composeId = mgr.addTab("compose", { compose: { draft: { ledgerRef: "b1@t1" } } })!;
    mgr.addTab("workspace", { layoutId: "daily-briefing" });
    mgr.addTab("document-viewer", null);

    // The unrelated Compose tab is active — simulate the user working in it
    // when the orchestrated teardown fires.
    mgr.setActiveTab(composeId);

    const removed = mgr.clearAllTabs({ preserveWidgetTypes: ["compose"] });

    const { tabs, activeTabId } = mgr.getSnapshot();
    // Only the two non-compose widget tabs were removed.
    expect(removed).toBe(2);
    // The Compose tab SURVIVED — no collateral teardown.
    expect(tabs).toHaveLength(1);
    expect(tabs[0].id).toBe(composeId);
    expect(tabs[0].widgetType).toBe("compose");
    // ...and it stays active (it was active and survived).
    expect(activeTabId).toBe(composeId);
  });

  it("clearAllTabs still removes ALL widget tabs (incl. compose) when no preserve list is given", () => {
    const mgr = makeManager();
    mgr.addTab("compose", { compose: {} });
    mgr.addTab("workspace", null);

    const removed = mgr.clearAllTabs();

    expect(removed).toBe(2);
    expect(mgr.getSnapshot().tabs).toHaveLength(0);
    expect(mgr.getSnapshot().activeTabId).toBeNull();
  });

  it("clearAllTabs preserves Home AND a compose tab together", () => {
    const mgr = makeManager();
    const homeId = mgr.ensureHomeTab();
    const composeId = mgr.addTab("compose", { compose: {} })!;
    mgr.addTab("workspace", null);

    const removed = mgr.clearAllTabs({ preserveWidgetTypes: ["compose"] });

    const { tabs } = mgr.getSnapshot();
    expect(removed).toBe(1); // only the 'workspace' tab removed
    expect(tabs.map((t) => t.id).sort()).toEqual([composeId, homeId].sort());
  });
});

// ---------------------------------------------------------------------------
// closeTab
// ---------------------------------------------------------------------------

describe("WorkspaceTabManager — closeTab", () => {
  it("removes the correct tab by id", () => {
    const mgr = makeManager();
    const id1 = mgr.addTab("widget-1", null)!;
    const id2 = mgr.addTab("widget-2", null)!;
    const id3 = mgr.addTab("widget-3", null)!;

    mgr.closeTab(id2);

    const { tabs } = mgr.getSnapshot();
    expect(tabs).toHaveLength(2);
    expect(tabs.some((t) => t.id === id2)).toBe(false);
    expect(tabs.some((t) => t.id === id1)).toBe(true);
    expect(tabs.some((t) => t.id === id3)).toBe(true);
  });

  it("selects the right neighbour when the active tab is closed", () => {
    const mgr = makeManager();
    const id1 = mgr.addTab("widget-1", null)!;
    const id2 = mgr.addTab("widget-2", null)!;
    const id3 = mgr.addTab("widget-3", null)!;

    // id3 is active. Close it → id3 has no right neighbour → selects previous (id2).
    void id1; // suppress unused warning
    mgr.closeTab(id3);

    expect(mgr.getSnapshot().activeTabId).toBe(id2);
  });

  it("selects the right neighbour when a non-last active tab is closed", () => {
    const mgr = makeManager();
    const id1 = mgr.addTab("widget-1", null)!;
    const id2 = mgr.addTab("widget-2", null)!;
    const id3 = mgr.addTab("widget-3", null)!;

    // Activate the middle tab.
    mgr.setActiveTab(id2);
    mgr.closeTab(id2); // was at index 1 → right neighbour is now index 1 = id3

    expect(mgr.getSnapshot().activeTabId).toBe(id3);
    void id1;
  });

  it("sets activeTabId to null when the last tab is closed", () => {
    const mgr = makeManager();
    const id1 = mgr.addTab("widget-1", null)!;

    mgr.closeTab(id1);

    const { tabs, activeTabId } = mgr.getSnapshot();
    expect(tabs).toHaveLength(0);
    expect(activeTabId).toBeNull();
  });

  it("does not change active tab when a non-active tab is closed", () => {
    const mgr = makeManager();
    const id1 = mgr.addTab("widget-1", null)!;
    const id2 = mgr.addTab("widget-2", null)!;
    const id3 = mgr.addTab("widget-3", null)!;

    // id3 is active. Close id1 (not active).
    mgr.closeTab(id1);

    expect(mgr.getSnapshot().activeTabId).toBe(id3);
    void id2;
  });

  it("is a no-op for an unknown tab id", () => {
    const mgr = makeManager();
    const id1 = mgr.addTab("widget-1", null)!;

    mgr.closeTab("non-existent-tab-id");

    const { tabs } = mgr.getSnapshot();
    expect(tabs).toHaveLength(1);
    expect(tabs[0].id).toBe(id1);
  });
});

// ---------------------------------------------------------------------------
// updateTab
// ---------------------------------------------------------------------------

describe("WorkspaceTabManager — updateTab", () => {
  it("updates widgetData without changing the tab's id or order", () => {
    const mgr = makeManager();
    const id1 = mgr.addTab("widget-1", { v: 1 })!;
    const id2 = mgr.addTab("widget-2", { v: 2 })!;

    mgr.updateTab(id1, { v: 99 });

    const { tabs } = mgr.getSnapshot();
    expect(tabs[0].id).toBe(id1);
    expect(tabs[0].widgetData).toEqual({ v: 99 });
    expect(tabs[1].id).toBe(id2); // unchanged
  });

  it("is a no-op for an unknown tab id", () => {
    const mgr = makeManager();
    const id1 = mgr.addTab("widget-1", { v: 1 })!;

    mgr.updateTab("ghost-tab", { v: 99 });

    expect(mgr.getSnapshot().tabs[0].widgetData).toEqual({ v: 1 });
    void id1;
  });

  // Task 025 (FR-09): updateTab was the ONE mutating method that did not fire
  // onPersistChange — so a widget's live data update (e.g. AnalysisEditorWidget's
  // in-progress edit draft, propagated via a widget_update event) never reached the
  // persisted snapshot and was silently lost on tab close/reopen or page refresh.
  it("onPersistChange_calledAfterUpdateTab_carriesUpdatedWidgetData", () => {
    const onPersistChange = jest.fn();
    const mgr = new WorkspaceTabManager({ onPersistChange });
    const id1 = mgr.addTab("widget-1", { v: 1 })!;
    onPersistChange.mockClear(); // clear the addTab call

    mgr.updateTab(id1, { v: 99 });

    expect(onPersistChange).toHaveBeenCalledTimes(1);
    const snap = onPersistChange.mock.calls[0][0];
    expect(snap.tabs.find((t: { id: string }) => t.id === id1)?.widgetData).toEqual({ v: 99 });
  });

  it("onPersistChange_notCalledOnUpdateTab_unknownId", () => {
    const onPersistChange = jest.fn();
    const mgr = new WorkspaceTabManager({ onPersistChange });
    mgr.addTab("widget-1", { v: 1 });
    onPersistChange.mockClear();

    mgr.updateTab("ghost-tab", { v: 99 });

    expect(onPersistChange).not.toHaveBeenCalled();
  });
});

// ---------------------------------------------------------------------------
// resolveTabComponent
// ---------------------------------------------------------------------------

describe("WorkspaceTabManager — resolveTabComponent", () => {
  it("clears isLoading and sets the Component reference", () => {
    const mgr = makeManager();
    const id1 = mgr.addTab("widget-1", null)!;

    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    const FakeComponent = (): null => null as any;
    mgr.resolveTabComponent(id1, FakeComponent as never);

    const { tabs } = mgr.getSnapshot();
    expect(tabs[0].isLoading).toBe(false);
    expect(tabs[0].Component).toBe(FakeComponent);
  });

  it("updates the displayName when provided", () => {
    const mgr = makeManager();
    const id1 = mgr.addTab("widget-1", null, "widget-1")!;

    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    const FakeComponent = (): null => null as any;
    mgr.resolveTabComponent(id1, FakeComponent as never, "Pretty Name");

    expect(mgr.getSnapshot().tabs[0].displayName).toBe("Pretty Name");
  });
});

// ---------------------------------------------------------------------------
// setActiveTab / getActiveTab
// ---------------------------------------------------------------------------

describe("WorkspaceTabManager — setActiveTab / getActiveTab", () => {
  it("sets the active tab to the given id", () => {
    const mgr = makeManager();
    const id1 = mgr.addTab("widget-1", null)!;
    const id2 = mgr.addTab("widget-2", null)!;

    mgr.setActiveTab(id1);

    expect(mgr.getSnapshot().activeTabId).toBe(id1);
    void id2;
  });

  it("is a no-op for an unknown id", () => {
    const mgr = makeManager();
    const id1 = mgr.addTab("widget-1", null)!;
    mgr.addTab("widget-2", null);

    mgr.setActiveTab(id1);        // set to id1
    mgr.setActiveTab("ghost");    // should not change

    expect(mgr.getSnapshot().activeTabId).toBe(id1);
  });

  it("getActiveTab returns the active tab record", () => {
    const mgr = makeManager();
    mgr.addTab("widget-1", null);
    const id2 = mgr.addTab("widget-2", { payload: true })!;

    const active = mgr.getActiveTab();
    expect(active?.id).toBe(id2);
    expect(active?.widgetData).toEqual({ payload: true });
  });

  it("getActiveTab returns null when no tabs exist", () => {
    const mgr = makeManager();
    expect(mgr.getActiveTab()).toBeNull();
  });
});

// ---------------------------------------------------------------------------
// getSnapshot — immutability
// ---------------------------------------------------------------------------

describe("WorkspaceTabManager — getSnapshot immutability", () => {
  it("mutations to the snapshot array do not affect the manager", () => {
    const mgr = makeManager();
    mgr.addTab("widget-1", null);

    const snapshot = mgr.getSnapshot();
    // Mutate the snapshot array.
    snapshot.tabs.pop();

    // The manager's internal state must be unchanged.
    expect(mgr.getSnapshot().tabs).toHaveLength(1);
  });
});

// ---------------------------------------------------------------------------
// serializeForPersistence — NFR-09 (task 065)
// ---------------------------------------------------------------------------

describe("WorkspaceTabManager — serializeForPersistence (NFR-09)", () => {
  it("serializeForPersistence_emptyManager_returnsEmptyTabsArray", () => {
    const mgr = makeManager();
    const snap = mgr.serializeForPersistence();

    expect(snap.tabs).toEqual([]);
    expect(snap.activeTabId).toBeNull();
  });

  it("serializeForPersistence_homeOnly_excludesHomeTab", () => {
    const mgr = makeManager();
    const homeId = mgr.ensureHomeTab("Home", { layout: "default" });
    // Activate Home — activeTabId passes through unchanged but tabs excludes home.
    mgr.setActiveTab(homeId);

    const snap = mgr.serializeForPersistence();

    expect(snap.tabs).toEqual([]); // Home is not in the persisted tabs list
    expect(snap.activeTabId).toBe(homeId); // activeTabId passes through
  });

  it("serializeForPersistence_threeWidgetTabs_returnsAllInOrder_withActiveTabId", () => {
    const mgr = makeManager();
    mgr.ensureHomeTab(); // Home should still be excluded from the serialized tabs.

    const id1 = mgr.addTab("widget-1", { v: 1 }, "Widget One")!;
    const id2 = mgr.addTab("widget-2", { v: 2 }, "Widget Two")!;
    const id3 = mgr.addTab("widget-3", { v: 3 }, "Widget Three")!;

    // Make the middle tab active to verify activeTabId carries through.
    mgr.setActiveTab(id2);

    const snap = mgr.serializeForPersistence();

    expect(snap.tabs).toHaveLength(3);
    expect(snap.tabs[0]).toEqual({
      id: id1,
      widgetType: "widget-1",
      widgetData: { v: 1 },
      displayName: "Widget One",
    });
    expect(snap.tabs[1]).toEqual({
      id: id2,
      widgetType: "widget-2",
      widgetData: { v: 2 },
      displayName: "Widget Two",
    });
    expect(snap.tabs[2]).toEqual({
      id: id3,
      widgetType: "widget-3",
      widgetData: { v: 3 },
      displayName: "Widget Three",
    });
    expect(snap.activeTabId).toBe(id2);

    // The serialized objects MUST NOT include the Component field.
    for (const t of snap.tabs) {
      expect(t).not.toHaveProperty("Component");
      expect(t).not.toHaveProperty("kind");
      expect(t).not.toHaveProperty("isLoading");
    }
  });
});

// ---------------------------------------------------------------------------
// restoreFromPersistence — NFR-09 (task 065)
// ---------------------------------------------------------------------------

describe("WorkspaceTabManager — restoreFromPersistence (NFR-09)", () => {
  // A no-op React component used as the resolved widget Component.
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const FakeComponent: React.ComponentType<any> = (): null => null;

  /** Resolver that returns FakeComponent for any widgetType. */
  function makeResolveAll(): jest.Mock {
    return jest.fn(async (_widgetType: string) => FakeComponent);
  }

  /** Resolver that returns null for a specific widgetType (simulating unregistered widget). */
  function makeResolveExcept(missingType: string): jest.Mock {
    return jest.fn(async (widgetType: string) =>
      widgetType === missingType ? null : FakeComponent,
    );
  }

  it("restoreFromPersistence_emptyManager_addsAllTabs_inOrder", async () => {
    const mgr = makeManager();
    const snap: WorkspaceTabPersistenceSnapshot = {
      tabs: [
        { id: "t1", widgetType: "widget-a", widgetData: { a: 1 }, displayName: "A" },
        { id: "t2", widgetType: "widget-b", widgetData: { b: 2 }, displayName: "B" },
        { id: "t3", widgetType: "widget-c", widgetData: { c: 3 }, displayName: "C" },
      ],
      activeTabId: null,
    };

    await mgr.restoreFromPersistence(snap, makeResolveAll());

    const { tabs } = mgr.getSnapshot();
    expect(tabs).toHaveLength(3);
    expect(tabs.map((t) => t.id)).toEqual(["t1", "t2", "t3"]);
    expect(tabs.map((t) => t.widgetType)).toEqual([
      "widget-a",
      "widget-b",
      "widget-c",
    ]);
    expect(tabs.map((t) => t.displayName)).toEqual(["A", "B", "C"]);
    expect(tabs.map((t) => t.widgetData)).toEqual([
      { a: 1 },
      { b: 2 },
      { c: 3 },
    ]);
    // All tabs should be hydrated with the resolved Component (not loading).
    for (const t of tabs) {
      expect(t.isLoading).toBe(false);
      expect(t.Component).toBe(FakeComponent);
      expect(t.kind).toBe("widget");
    }
  });

  it("restoreFromPersistence_restoredIdsWithHighSeq_neverCollideWithSubsequentAddTab", async () => {
    // G-P3 UAT round-3 R3-3 follow-on (2026-07-07): restored tabs keep their
    // original `wstab-{seq}-{type}` ids, whose seq can exceed the restored-tab
    // COUNT (earlier tabs were closed before the save). The old per-tab
    // increment left _nextSeq below the restored seq, so the next addTab()
    // minted a DUPLICATE id (React key collision; close/activate acted on the
    // wrong tab). _nextSeq must advance past the highest restored seq.
    const mgr = makeManager();
    const snap: WorkspaceTabPersistenceSnapshot = {
      tabs: [
        {
          id: "wstab-2-workspace",
          widgetType: "workspace",
          widgetData: { layoutId: "layout-compose" },
          displayName: "Compose",
        },
      ],
      activeTabId: "wstab-2-workspace",
    };

    await mgr.restoreFromPersistence(snap, makeResolveAll());
    const newId = mgr.addTab("workspace", { layoutId: "layout-default" }, "Daily Briefing")!;

    expect(newId).not.toBe("wstab-2-workspace");
    const ids = mgr.getSnapshot().tabs.map((t) => t.id);
    expect(new Set(ids).size).toBe(ids.length); // all ids unique
  });

  it.each([
    ["a tab that is not restored", "gone"],
    ["no tab", null],
  ])("selects the restored tab with unsaved work when the snapshot names %s", async (_name, activeTabId) => {
    const mgr = new WorkspaceTabManager({ holdsUnsavedWork: (tab) => tab.id === "t1" });
    const tab = (id: string) => ({ id, widgetType: "widget-a", widgetData: null, displayName: id });

    await mgr.restoreFromPersistence({ tabs: [tab("t1"), tab("t2")], activeTabId }, makeResolveAll());

    expect(mgr.getSnapshot().activeTabId).toBe("t1");
  });

  it("restoreFromPersistence_selectsTheLastRestoredTab_whenTheNamedOneIsMissing_andNoneHasUnsavedWork", async () => {
    const mgr = makeManager();
    const tab = (id: string) => ({ id, widgetType: "widget-a", widgetData: null, displayName: id });

    await mgr.restoreFromPersistence({ tabs: [tab("t1"), tab("t2")], activeTabId: "gone" }, makeResolveAll());

    expect(mgr.getSnapshot().activeTabId).toBe("t2");
  });

  it("restoreFromPersistence_managerWithExistingNonHomeTabs_noOps", async () => {
    const mgr = makeManager();
    const existingId = mgr.addTab("existing-widget", { v: 1 }, "Existing")!;

    const snap: WorkspaceTabPersistenceSnapshot = {
      tabs: [
        { id: "t1", widgetType: "widget-a", widgetData: null, displayName: "A" },
        { id: "t2", widgetType: "widget-b", widgetData: null, displayName: "B" },
      ],
      activeTabId: "t1",
    };

    const resolve = makeResolveAll();
    await mgr.restoreFromPersistence(snap, resolve);

    // Manager state should be unchanged — restore is a no-op when a non-Home
    // tab already exists.
    const { tabs, activeTabId } = mgr.getSnapshot();
    expect(tabs).toHaveLength(1);
    expect(tabs[0].id).toBe(existingId);
    expect(activeTabId).toBe(existingId); // unchanged
    // resolveWidget must NOT have been called when we no-op.
    expect(resolve).not.toHaveBeenCalled();
  });

  it("restoreFromPersistence_managerWithOnlyHomeTab_proceedsWithRestore", async () => {
    // Home is exempt from the no-op guard (it's not a 'widget' kind tab).
    const mgr = makeManager();
    const homeId = mgr.ensureHomeTab("Home");

    const snap: WorkspaceTabPersistenceSnapshot = {
      tabs: [
        { id: "t1", widgetType: "widget-a", widgetData: null, displayName: "A" },
      ],
      activeTabId: "t1",
    };

    await mgr.restoreFromPersistence(snap, makeResolveAll());

    const { tabs, activeTabId } = mgr.getSnapshot();
    expect(tabs).toHaveLength(2); // Home + restored widget
    expect(tabs[0].id).toBe(homeId); // Home stays at index 0
    expect(tabs[1].id).toBe("t1");
    expect(activeTabId).toBe("t1");
  });

  it("restoreFromPersistence_setsActiveTabId_ifInRestoredSet", async () => {
    const mgr = makeManager();
    const snap: WorkspaceTabPersistenceSnapshot = {
      tabs: [
        { id: "t1", widgetType: "widget-a", widgetData: null, displayName: "A" },
        { id: "t2", widgetType: "widget-b", widgetData: null, displayName: "B" },
      ],
      activeTabId: "t2",
    };

    await mgr.restoreFromPersistence(snap, makeResolveAll());

    expect(mgr.getSnapshot().activeTabId).toBe("t2");
  });

  it("restoreFromPersistence_invalidWidgetType_gracefullySkips", async () => {
    const mgr = makeManager();
    const snap: WorkspaceTabPersistenceSnapshot = {
      tabs: [
        { id: "t1", widgetType: "widget-a", widgetData: null, displayName: "A" },
        { id: "t2", widgetType: "widget-bad", widgetData: null, displayName: "Bad" },
        { id: "t3", widgetType: "widget-c", widgetData: null, displayName: "C" },
      ],
      activeTabId: null,
    };

    // The resolver returns null for "widget-bad" (e.g. widget was unregistered).
    await mgr.restoreFromPersistence(snap, makeResolveExcept("widget-bad"));

    const { tabs } = mgr.getSnapshot();
    expect(tabs).toHaveLength(2); // bad tab is skipped, good tabs survive
    expect(tabs.map((t) => t.id)).toEqual(["t1", "t3"]);
  });

  it("restoreFromPersistence_handlesEmptySnapshot", async () => {
    const mgr = makeManager();
    const snap: WorkspaceTabPersistenceSnapshot = { tabs: [], activeTabId: null };

    await mgr.restoreFromPersistence(snap, makeResolveAll());

    expect(mgr.getSnapshot().tabs).toHaveLength(0);
    expect(mgr.getSnapshot().activeTabId).toBeNull();
  });

  it("restoreFromPersistence_doesNotCallOnPersistChange", async () => {
    // Restore is a read of an already-persisted snapshot — it must NOT
    // re-emit a write-through (would cause a spurious save on mount).
    const onPersistChange = jest.fn();
    const mgr = new WorkspaceTabManager({ onPersistChange });

    const snap: WorkspaceTabPersistenceSnapshot = {
      tabs: [
        { id: "t1", widgetType: "widget-a", widgetData: null, displayName: "A" },
      ],
      activeTabId: "t1",
    };

    await mgr.restoreFromPersistence(snap, makeResolveAll());

    expect(onPersistChange).not.toHaveBeenCalled();
  });
});

// ---------------------------------------------------------------------------
// onPersistChange callback — NFR-09 write-through (task 065)
// ---------------------------------------------------------------------------

describe("WorkspaceTabManager — onPersistChange callback (NFR-09)", () => {
  it("onPersistChange_calledAfterAddTab", () => {
    const onPersistChange = jest.fn();
    const mgr = new WorkspaceTabManager({ onPersistChange });

    mgr.addTab("widget-a", { v: 1 }, "A");

    expect(onPersistChange).toHaveBeenCalledTimes(1);
    const snap = onPersistChange.mock.calls[0][0];
    expect(snap.tabs).toHaveLength(1);
    expect(snap.tabs[0].widgetType).toBe("widget-a");
  });

  it("onPersistChange_calledAfterCloseTab", () => {
    const onPersistChange = jest.fn();
    const mgr = new WorkspaceTabManager({ onPersistChange });

    const id1 = mgr.addTab("widget-a", null, "A")!;
    onPersistChange.mockClear(); // clear the addTab call

    mgr.closeTab(id1);

    expect(onPersistChange).toHaveBeenCalledTimes(1);
    const snap = onPersistChange.mock.calls[0][0];
    expect(snap.tabs).toHaveLength(0);
  });

  it("onPersistChange_calledAfterCloseTab_evenForInactiveTab", () => {
    const onPersistChange = jest.fn();
    const mgr = new WorkspaceTabManager({ onPersistChange });

    const id1 = mgr.addTab("widget-a", null, "A")!;
    mgr.addTab("widget-b", null, "B"); // id2 becomes active
    onPersistChange.mockClear();

    mgr.closeTab(id1); // close the inactive tab

    expect(onPersistChange).toHaveBeenCalledTimes(1);
    const snap = onPersistChange.mock.calls[0][0];
    expect(snap.tabs).toHaveLength(1);
    expect(snap.tabs[0].widgetType).toBe("widget-b");
  });

  it("onPersistChange_calledAfterSetActiveTab", () => {
    const onPersistChange = jest.fn();
    const mgr = new WorkspaceTabManager({ onPersistChange });

    const id1 = mgr.addTab("widget-a", null, "A")!;
    mgr.addTab("widget-b", null, "B"); // id2 becomes active
    onPersistChange.mockClear();

    mgr.setActiveTab(id1);

    expect(onPersistChange).toHaveBeenCalledTimes(1);
    const snap = onPersistChange.mock.calls[0][0];
    expect(snap.activeTabId).toBe(id1);
  });

  it("onPersistChange_notCalledOnSetActiveTab_unknownId", () => {
    // No state change → no persist event.
    const onPersistChange = jest.fn();
    const mgr = new WorkspaceTabManager({ onPersistChange });

    mgr.addTab("widget-a", null, "A");
    onPersistChange.mockClear();

    mgr.setActiveTab("non-existent-id");

    expect(onPersistChange).not.toHaveBeenCalled();
  });

  it("onPersistChange_calledAfterClearAllTabs", () => {
    const onPersistChange = jest.fn();
    const mgr = new WorkspaceTabManager({ onPersistChange });

    mgr.addTab("widget-a", null, "A");
    mgr.addTab("widget-b", null, "B");
    onPersistChange.mockClear();

    mgr.clearAllTabs();

    expect(onPersistChange).toHaveBeenCalledTimes(1);
    const snap = onPersistChange.mock.calls[0][0];
    expect(snap.tabs).toHaveLength(0);
  });

  it("onPersistChange_omitted_doesNotThrow", () => {
    // The callback is optional — manager must not throw when it's absent.
    const mgr = new WorkspaceTabManager(); // no options
    expect(() => {
      const id = mgr.addTab("widget-a", null, "A")!;
      mgr.setActiveTab(id);
      mgr.closeTab(id);
      mgr.clearAllTabs();
    }).not.toThrow();
  });
});

// ---------------------------------------------------------------------------
// R5 task 038 — prependTab (Summary tab installs at first position)
// ---------------------------------------------------------------------------

describe("WorkspaceTabManager — prependTab (R5 task 038)", () => {
  it("inserts the tab at index 0 when there are no other tabs", () => {
    const mgr = makeManager();
    const id = mgr.prependTab("structured-output-stream", { foo: 1 }, "Summary")!;

    const { tabs } = mgr.getSnapshot();
    expect(tabs).toHaveLength(1);
    expect(tabs[0].id).toBe(id);
    expect(tabs[0].widgetType).toBe("structured-output-stream");
    expect(tabs[0].displayName).toBe("Summary");
    expect(tabs[0].kind).toBe("widget");
    expect(tabs[0].isLoading).toBe(true);
  });

  it("inserts the tab BEFORE other widget tabs (leftmost position)", () => {
    const mgr = makeManager();
    const layoutId = mgr.addTab("workspace", { layoutId: "abc" }, "Layout A")!;
    const summaryId = mgr.prependTab(
      "structured-output-stream",
      { mode: "streaming" },
      "Summary",
    )!;

    const { tabs } = mgr.getSnapshot();
    expect(tabs).toHaveLength(2);
    expect(tabs[0].id).toBe(summaryId);     // FIRST = Summary
    expect(tabs[0].displayName).toBe("Summary");
    expect(tabs[1].id).toBe(layoutId);      // SECOND = pre-existing layout
    expect(tabs[1].displayName).toBe("Layout A");
  });

  it("inserts AFTER the Home tab when one is present (Home stays at index 0)", () => {
    const mgr = makeManager();
    const homeId = mgr.ensureHomeTab("Home");
    const summaryId = mgr.prependTab(
      "structured-output-stream",
      null,
      "Summary",
    )!;

    const { tabs } = mgr.getSnapshot();
    expect(tabs).toHaveLength(2);
    expect(tabs[0].id).toBe(homeId);       // Home stays at idx 0
    expect(tabs[0].kind).toBe("home");
    expect(tabs[1].id).toBe(summaryId);    // Summary at idx 1 (first WIDGET)
  });

  it("does NOT auto-activate the prepended tab (unlike addTab)", () => {
    const mgr = makeManager();
    const layoutId = mgr.addTab("workspace", null, "Layout")!;
    // addTab made layoutId active.
    expect(mgr.getSnapshot().activeTabId).toBe(layoutId);

    const summaryId = mgr.prependTab("structured-output-stream", null, "Summary")!;
    expect(summaryId).toBeDefined();
    // Active tab must NOT change just because we prepended.
    expect(mgr.getSnapshot().activeTabId).toBe(layoutId);
  });

  it("respects MAX_WORKSPACE_TABS by evicting the oldest non-Home tab when at cap", () => {
    const mgr = makeManager();
    const widgetIds: string[] = [];
    for (let i = 1; i <= MAX_WORKSPACE_TABS; i++) {
      widgetIds.push(mgr.addTab(`widget-${i}`, null)!);
    }
    // The cap is hit; prepending should evict widget-1 (the oldest non-Home).
    const summaryId = mgr.prependTab("structured-output-stream", null, "Summary")!;

    const { tabs } = mgr.getSnapshot();
    expect(tabs).toHaveLength(MAX_WORKSPACE_TABS);
    expect(tabs[0].id).toBe(summaryId); // Summary is first
    expect(tabs.some((t) => t.id === widgetIds[0])).toBe(false); // oldest evicted
  });

  it("falls back to widgetType when displayName is omitted", () => {
    const mgr = makeManager();
    mgr.prependTab("structured-output-stream", null);
    const { tabs } = mgr.getSnapshot();
    expect(tabs[0].displayName).toBe("structured-output-stream");
  });

  it("fires onPersistChange after prepend", () => {
    const onPersistChange = jest.fn();
    const mgr = new WorkspaceTabManager({ onPersistChange });
    mgr.prependTab("structured-output-stream", null, "Summary");
    expect(onPersistChange).toHaveBeenCalledTimes(1);
    const snap = onPersistChange.mock.calls[0][0];
    expect(snap.tabs).toHaveLength(1);
    expect(snap.tabs[0].widgetType).toBe("structured-output-stream");
  });
});

// ---------------------------------------------------------------------------
// Returned tabs beside open ones, and tabs returned without content
// ---------------------------------------------------------------------------

describe("restoreFromPersistence with addToOpenTabs", () => {
  const FakeComponent = (): null => null;
  const makeResolveAll = () => async () => FakeComponent;
  const returned = (id: string, extra: object = {}) => ({
    id,
    widgetType: "worklist",
    widgetData: {},
    displayName: "Worklist",
    ...extra,
  });

  it("adds the returned tabs beside the open one, which stays active, with a new id where the id is in use", async () => {
    const mgr = makeManager();
    const openId = mgr.addTab("compose", null, "Compose")!;

    await mgr.restoreFromPersistence(
      { tabs: [returned(openId), returned("wstab-9-worklist")], activeTabId: "wstab-9-worklist" },
      makeResolveAll(),
      { addToOpenTabs: true },
    );

    const { tabs, activeTabId } = mgr.getSnapshot();
    expect(tabs).toHaveLength(3);
    expect(new Set(tabs.map((t) => t.id)).size).toBe(3);
    expect(tabs[0]).toMatchObject({ id: openId, widgetType: "compose" });
    expect(tabs[2].id).toBe("wstab-9-worklist");
    expect(activeTabId).toBe(openId);
  });

  it("leaves out a tab that shows the same as an open one, and every tab once it is cancelled", async () => {
    const mgr = makeManager();
    mgr.addTab("compose", null, "Compose");
    const snapshot = { tabs: [returned("a"), returned("b")], activeTabId: null };

    await mgr.restoreFromPersistence(snapshot, makeResolveAll(), { addToOpenTabs: true, isCancelled: () => true });
    expect(mgr.getSnapshot().tabs).toHaveLength(1);

    await mgr.restoreFromPersistence(snapshot, makeResolveAll(), {
      addToOpenTabs: true,
      isSameTab: (_open, tab) => tab.id === "a",
    });
    expect(mgr.getSnapshot().tabs.map((t) => t.id)).toContain("b");
    expect(mgr.getSnapshot().tabs).toHaveLength(2);
  });

  it("leaves out a type without a registered widget and restores the others", async () => {
    const mgr = makeManager();
    await mgr.restoreFromPersistence(
      { tabs: [returned("d", { widgetType: "docketing" }), returned("w")], activeTabId: "d" },
      async (type) => {
        if (type === "docketing") throw new Error("no widget");
        return FakeComponent;
      },
      { addToOpenTabs: true },
    );
    expect(mgr.getSnapshot().tabs.map((t) => t.id)).toEqual(["w"]);
  });

  it("shows a tab with a state, leaves it out of a save, and takes its content when the server returns it", async () => {
    const onPersistChange = jest.fn();
    const mgr = new WorkspaceTabManager({ onPersistChange });
    await mgr.restoreFromPersistence(
      { tabs: [returned("w", { widgetData: null, state: "try-again" })], activeTabId: "w" },
      makeResolveAll(),
    );
    expect(mgr.getSnapshot().tabs[0].state).toBe("try-again");
    expect(mgr.serializeForPersistence().tabs).toEqual([]);

    mgr.replaceStateTab(returned("w", { widgetData: { kind: "Table" } }), FakeComponent);
    expect(mgr.getSnapshot().tabs[0]).toMatchObject({ state: undefined, widgetData: { kind: "Table" } });
    expect(mgr.serializeForPersistence().tabs).toHaveLength(1);

    // A late answer does not replace what is open.
    mgr.replaceStateTab(returned("w", { widgetData: null, state: "unavailable" }), FakeComponent);
    expect(mgr.getSnapshot().tabs[0].state).toBeUndefined();
    expect(onPersistChange).not.toHaveBeenCalled();
  });

  it('keeps "Try again" on a tab whose content came without a component to show it', async () => {
    const mgr = makeManager();
    await mgr.restoreFromPersistence(
      { tabs: [returned("w", { widgetData: null, state: "unavailable" })], activeTabId: "w" },
      async () => {
        throw new Error("not loaded");
      },
    );
    mgr.replaceStateTab(returned("w", { widgetData: { kind: "Table" } }), null);
    expect(mgr.getSnapshot().tabs[0]).toMatchObject({ state: "try-again", widgetData: null, Component: null });

    mgr.replaceStateTab(returned("w", { widgetData: { kind: "Table" } }), FakeComponent);
    expect(mgr.getSnapshot().tabs[0]).toMatchObject({ state: undefined, widgetData: { kind: "Table" } });
  });

  it.each([
    ["lower than the clock", 5_000],
    ["higher than the clock", 9e15],
  ])("two windows that restore the same tab, with a number %s, give other ids to their next tabs", async (_name, n) => {
    const random = jest.spyOn(Math, "random").mockReturnValueOnce(0.1).mockReturnValueOnce(0.2);
    try {
      const ids: string[] = [];
      for (const firstSequence of [1_000, 2_000]) {
        const mgr = new WorkspaceTabManager({ firstSequence });
        await mgr.restoreFromPersistence({ tabs: [returned(`wstab-${n}-worklist`)], activeTabId: null }, makeResolveAll());
        ids.push(mgr.addTab("worklist", {}, "Worklist")!);
      }
      expect(new Set([...ids, `wstab-${n}-worklist`]).size).toBe(3);
    } finally {
      random.mockRestore();
    }
  });

  it("restores a tab once that was returned twice, and selects it, but leaves out none with unsaved work or other data", async () => {
    const mgr = new WorkspaceTabManager({ holdsUnsavedWork: (tab) => tab.id === "c" });
    await mgr.restoreFromPersistence(
      {
        tabs: [
          returned("a"),
          returned("b"),
          returned("c"),
          returned("d", { widgetType: "docketing" }),
          returned("e", { widgetData: { kind: "Table" } }),
        ],
        activeTabId: "b",
      },
      makeResolveAll(),
      { isSameTab: (open, tab) => open.widgetType === tab.widgetType },
    );
    expect(mgr.getSnapshot().tabs.map((t) => t.id)).toEqual(["a", "c", "d", "e"]);
    expect(mgr.getSnapshot().activeTabId).toBe("a");
  });

  it("numbers its tabs from firstSequence, so two windows do not use the same ids", () => {
    const mgr = new WorkspaceTabManager({ firstSequence: 1_000 });
    expect(mgr.addTab("compose", null, "Compose")).toBe("wstab-1001-compose");
  });
});
