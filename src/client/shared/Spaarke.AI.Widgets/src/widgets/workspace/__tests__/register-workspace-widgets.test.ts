/**
 * register-workspace-widgets — integration tests
 *
 * Verifies that all 7 R1 output widgets are correctly registered in
 * WorkspaceWidgetRegistry with the expected metadata. These tests exercise
 * the registration layer only — rendering is covered by the wrapper tests.
 *
 * Covered assertions:
 *   - All 7 widget types are registered after importing the module.
 *   - Each registration carries the correct displayName and category.
 *   - allowMultiple and defaultOrder are set appropriately.
 *   - resolveWorkspaceWidget() returns a non-null component for each type
 *     (the lazy factory resolves to the WorkspaceWidgetWrapper HOC).
 *   - Unknown types still fall back to GenericTextWidget (registry contract
 *     is preserved after the registrations run).
 *
 * `communications-list` — upgrade-in-place identity (messaging-communication-app-r3
 * task 031, FR-14a / NFR-06): a dedicated describe block below asserts the
 * registered type string and section id are UNCHANGED after the
 * `CommunicationsWorkspaceWidget` body swap (Pattern D DataGrid →
 * `ConversationWorkspace`/`ConversationView`), that no second registration was
 * added, and that the factory resolves to the REAL upgraded widget export
 * (not the GenericTextWidget fallback and not a re-implementation). Full
 * render-mount coverage of the upgraded body lives in the widget package's
 * own test suite (see that describe block's comment for why).
 */

import React from 'react';
import type * as WorkspaceWidgetRegistryModule from '../../../registry/WorkspaceWidgetRegistry';

// ---------------------------------------------------------------------------
// Mock GenericTextWidget (required by WorkspaceWidgetRegistry fallback path)
// ---------------------------------------------------------------------------

const MockGenericText: React.FC = () => null;
MockGenericText.displayName = 'MockGenericTextWidget';

jest.mock('../../../widgets/GenericTextWidget', () => ({
  __esModule: true,
  default: MockGenericText,
}));

// ---------------------------------------------------------------------------
// Mock the src/outputs widget modules loaded by the wrapper factories.
// Each module must export a default React component.
// ---------------------------------------------------------------------------

const createMockWidget = (name: string): React.FC => {
  const comp: React.FC = () => null;
  comp.displayName = name;
  return comp;
};

// NOTE (test-repair task 021, 2026-07-08): these mock paths previously read
// '@spaarke/ai-outputs/src/output-widgets/...' — an extra '/src/' segment
// that does NOT match the literal specifier register-workspace-widgets.ts
// actually imports ('../../outputs/output-widgets/...', no '/src/').
// Because the paths never matched, none of these virtual mocks ever
// intercepted the real dynamic import; every factory call below silently
// failed to resolve and resolveWorkspaceWidget() caught the error and fell
// back to GenericTextWidget (see WorkspaceWidgetRegistry.ts's catch block).
// The "resolves to a non-null component" assertions were passing vacuously
// against the fallback, not the real widget. Corrected to the real import
// path so these tests exercise actual factory resolution. DEF-006 (2026-11-24):
// the widgets now live in src/outputs; jest.mock resolves relative to THIS file,
// hence '../../../outputs', and the mocks are no longer virtual, so a wrong path
// fails instead of silently matching nothing.
jest.mock('../../../outputs/output-widgets/BudgetDashboardWidget', () => ({
  __esModule: true,
  default: createMockWidget('BudgetDashboardWidget'),
}));
jest.mock('../../../outputs/output-widgets/SearchResultsWidget', () => ({
  __esModule: true,
  default: createMockWidget('SearchResultsWidget'),
}));
jest.mock('../../../outputs/output-widgets/AnalysisEditorWidget', () => ({
  __esModule: true,
  default: createMockWidget('AnalysisEditorWidget'),
}));
jest.mock('../../../outputs/output-widgets/ContractComparisonWidget', () => ({
  __esModule: true,
  default: createMockWidget('ContractComparisonWidget'),
}));
jest.mock('../../../outputs/output-widgets/StatusSummaryWidget', () => ({
  __esModule: true,
  default: createMockWidget('StatusSummaryWidget'),
}));
jest.mock('../../../outputs/output-widgets/RecommendationWidget', () => ({
  __esModule: true,
  default: createMockWidget('RecommendationWidget'),
}));
jest.mock('../../../outputs/output-widgets/ActionPlanWidget', () => ({
  __esModule: true,
  default: createMockWidget('ActionPlanWidget'),
}));

// ---------------------------------------------------------------------------
// Setup / teardown
// ---------------------------------------------------------------------------
//
// NOTE (test-repair task 021, 2026-07-08): this file previously statically
// `import`-ed the registry accessor functions (getWorkspaceWidgetMetadata,
// hasWorkspaceWidget, resolveWorkspaceWidget, getAllWorkspaceWidgetTypes,
// clearWorkspaceRegistry) at the top of the file, while also calling
// `jest.resetModules()` in a top-level beforeEach before re-requiring
// '../register-workspace-widgets' via loadRegistrations(). Once
// jest.resetModules() clears the module registry, the NEXT require() of
// WorkspaceWidgetRegistry — the one register-workspace-widgets.ts performs
// internally — creates a FRESH module instance with its own empty `_registry`
// Map. But the test file's statically-imported accessor functions remain
// bound to the ORIGINAL (pre-reset) module instance forever, since ES
// `import` bindings are resolved once at file-load time and never
// re-evaluated. Every registration written by loadRegistrations() landed in
// the fresh instance; every assertion read from the stale original instance
// — so `getWorkspaceWidgetMetadata()` always returned undefined and
// `getAllWorkspaceWidgetTypes()` always returned []. This was a genuine test
// defect (a module-instance split caused by mixing jest.resetModules() with
// static imports of the module under test), not a production regression.
//
// Fix: re-require the registry module itself inside loadRegistrations() and
// route every assertion through the freshly-required `registry` reference so
// both the registration module and the accessor calls always share the same
// post-reset module instance.
let registry: typeof WorkspaceWidgetRegistryModule;

// Task 092, 2026-10-04 — OOM root cause + narrow fix (superseded an earlier,
// rejected `--max-old-space-size=8192` package.json change — see below).
//
// `register-workspace-widgets.ts` has exactly ONE top-level (non-lazy) import
// from `@spaarke/ui-components`: `safeRegister`. Because this package's
// jest.config.ts moduleNameMapper routes `@spaarke/ui-components` to SOURCE
// (not `dist`), that one static import forces ts-jest to evaluate the ENTIRE
// barrel — SprkChat, Lexical, pdfjs-adjacent code, every component — on every
// `require('../register-workspace-widgets')` call. `loadRegistrations()`
// calls `jest.resetModules()` + re-requires that graph in `beforeEach` across
// several `describe` blocks below, so the heavy barrel gets fully
// re-evaluated dozens of times in this one file despite `register-workspace-
// widgets.ts` needing exactly one small function from it.
//
// Verified empirically, in this order:
//   1. Reproduces 100% running this ONE file completely alone — rules out
//      jest-worker cross-FILE accumulation.
//   2. `afterEach(() => global.gc?.())` with `--expose-gc` did NOT prevent the
//      crash — ruled out "GC just isn't keeping up".
//   3. `--max-old-space-size=8192` ran the file to completion cleanly — this
//      was an initial fix, but a reviewer correctly pushed back: it treats
//      the SYMPTOM (heap ceiling) not the CAUSE (re-requiring the whole real
//      barrel for one function), could silently exceed a CI runner's RAM,
//      and masks the next leak in this package. Replaced by #4.
//   4. `jest.doMock('@spaarke/ui-components', factory)` inside
//      `loadRegistrations()`, AFTER `jest.resetModules()`, pointing at
//      `src/__mocks__/spaarke-ui-components-runtime.ts` — a runtime-values-
//      only stand-in (no real multi-thousand-module barrel) instead of the
//      real package. First attempt (just `safeRegister`, the only export
//      `register-workspace-widgets.ts` itself needs) ran clean at the
//      default heap for 63/65 tests, but 2 of the "communications-list"
//      tests broke — `resolveWorkspaceWidget('communications-list')`
//      dynamically imports the REAL `CommunicationsWorkspaceWidget` from
//      `@spaarke/communication-components` (deliberately NOT mocked — that's
//      what those tests are proving), and its own import graph needs much
//      more than `safeRegister`. The full list was already independently
//      discovered, file-by-file, fixing the same cross-package-mock problem
//      in `Spaarke.DailyBriefing.Components/test/__mocks__/spaarke-ui-
//      components.tsx` — this mock is that same list, reused. Runs to
//      completion at the DEFAULT heap, no package.json change needed. The
//      2026-07-08 module-instance-split fix this function exists for is
//      unaffected: `registry` is still re-`require`d fresh from the SAME
//      post-reset module registry on every call.
function loadRegistrations(): void {
  jest.resetModules();
  jest.doMock('@spaarke/ui-components', () => require('../../../__mocks__/spaarke-ui-components-runtime'));
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  registry = require('../../../registry/WorkspaceWidgetRegistry');
  // Re-requiring the registration module after resetModules() runs its
  // top-level registerWorkspaceWidget() side effects fresh, against the SAME
  // module instance `registry` now points to (Node's require cache resolves
  // both requires to the one instance created since the last resetModules()).
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  require('../register-workspace-widgets');
}

// ---------------------------------------------------------------------------
// Expected widget configuration
// ---------------------------------------------------------------------------

const EXPECTED_WIDGETS = [
  {
    type: 'BudgetDashboard',
    displayName: 'Budget Dashboard',
    category: 'financial',
    allowMultiple: false,
    defaultOrder: 10,
  },
  {
    type: 'SearchResults',
    displayName: 'Search Results',
    category: 'search',
    // #4237: one results tab; the Assistant's next search refreshes it (WorkspacePane widget_load reuse rule).
    allowMultiple: false,
    defaultOrder: 20,
  },
  {
    type: 'AnalysisEditor',
    displayName: 'Analysis Editor',
    category: 'analysis',
    allowMultiple: true,
    defaultOrder: 30,
  },
  {
    type: 'ContractComparison',
    displayName: 'Contract Comparison',
    category: 'document',
    allowMultiple: true,
    defaultOrder: 40,
  },
  {
    type: 'StatusSummary',
    displayName: 'Status Summary',
    category: 'status',
    allowMultiple: false,
    defaultOrder: 50,
  },
  {
    type: 'Recommendation',
    displayName: 'Recommendations',
    category: 'recommendation',
    allowMultiple: false,
    defaultOrder: 60,
  },
  {
    type: 'ActionPlan',
    displayName: 'Action Plan',
    category: 'planning',
    allowMultiple: false,
    defaultOrder: 70,
  },
] as const;

// ---------------------------------------------------------------------------
// Tests: registration presence
// ---------------------------------------------------------------------------

describe('registerWorkspaceWidgets — registration presence', () => {
  beforeEach(() => {
    loadRegistrations();
  });

  it('registers all 7 R1 output widget types (subset of the full registry)', () => {
    // NOTE (test-repair task 021, 2026-07-08): register-workspace-widgets.ts
    // now also registers ~16 wizard/utility widgets (RedlineViewer,
    // CreateMatterWizard, DocumentUploadWizard, etc. — added by task 085,
    // "Round 4 Fix 2" per ContextPaneController.tsx's provenance comment) in
    // the SAME file this test covers. The registry total is no longer 7 (see
    // widget-serialize-restore.test.ts's "total registered widgets ... is 23"
    // for the current whole-registry count) — asserting an exact total here
    // was stale. This test's actual job is verifying the 7 R1 output widgets
    // are present, so assert subset containment instead of exact length.
    const types = registry.getAllWorkspaceWidgetTypes();
    for (const w of EXPECTED_WIDGETS) {
      expect(types).toContain(w.type);
    }
  });

  it.each(EXPECTED_WIDGETS)('registers $type', ({ type }) => {
    expect(registry.hasWorkspaceWidget(type)).toBe(true);
  });
});

// ---------------------------------------------------------------------------
// Tests: metadata correctness
// ---------------------------------------------------------------------------

describe('registerWorkspaceWidgets — metadata', () => {
  beforeEach(() => {
    loadRegistrations();
  });

  it.each(EXPECTED_WIDGETS)('$type has correct displayName and category', ({ type, displayName, category }) => {
    const meta = registry.getWorkspaceWidgetMetadata(type);
    expect(meta).toBeDefined();
    expect(meta!.displayName).toBe(displayName);
    expect(meta!.category).toBe(category);
  });

  it.each(EXPECTED_WIDGETS)(
    '$type has correct allowMultiple and defaultOrder',
    ({ type, allowMultiple, defaultOrder }) => {
      const meta = registry.getWorkspaceWidgetMetadata(type);
      expect(meta).toBeDefined();
      expect(meta!.allowMultiple).toBe(allowMultiple);
      expect(meta!.defaultOrder).toBe(defaultOrder);
    }
  );

  it('defaultOrder values are unique across all 7 widgets', () => {
    loadRegistrations();
    const orders = EXPECTED_WIDGETS.map(w => registry.getWorkspaceWidgetMetadata(w.type)!.defaultOrder);
    const unique = new Set(orders);
    expect(unique.size).toBe(EXPECTED_WIDGETS.length);
  });

  it('defaultOrder values are ordered correctly (10, 20, 30, ...)', () => {
    const orders = EXPECTED_WIDGETS.map(w => w.defaultOrder);
    for (let i = 1; i < orders.length; i++) {
      expect(orders[i]).toBeGreaterThan(orders[i - 1]);
    }
  });
});

// ---------------------------------------------------------------------------
// Tests: factory resolution
// ---------------------------------------------------------------------------

describe('registerWorkspaceWidgets — factory resolution', () => {
  beforeEach(() => {
    loadRegistrations();
  });

  it.each(EXPECTED_WIDGETS)('$type resolves to a non-null component (lazy factory works)', async ({ type }) => {
    const resolved = await registry.resolveWorkspaceWidget(type);
    expect(resolved).not.toBeNull();
    expect(resolved).not.toBeUndefined();
    // Must be the REAL registered factory's component, not the
    // GenericTextWidget fallback — a factory-resolution failure (e.g. a mock
    // path mismatch) would otherwise pass this test vacuously via the catch
    // block in WorkspaceWidgetRegistry.resolveWorkspaceWidget().
    expect(resolved).not.toBe(MockGenericText);
  });

  it('unknown widget type still falls back to GenericTextWidget', async () => {
    loadRegistrations();
    const resolved = await registry.resolveWorkspaceWidget('__not_a_real_widget__');
    expect(resolved).toBe(MockGenericText);
  });
});

// ---------------------------------------------------------------------------
// Tests: idempotency — calling registerWorkspaceWidgets() twice is safe
// ---------------------------------------------------------------------------

describe('registerWorkspaceWidgets — idempotency', () => {
  // NOTE (test-repair task 021, 2026-07-08): re-requiring
  // '../register-workspace-widgets' a second time WITHOUT jest.resetModules()
  // is a no-op under CommonJS's require cache — the module body (and its
  // registerWorkspaceWidget() calls) simply does not re-execute, so it never
  // actually exercised the "duplicate registration" branch this describe
  // block is meant to guard. These tests now call
  // registry.registerWorkspaceWidget() directly a second time for an
  // already-registered type, which is the real "double-import" scenario the
  // original comment described — see WorkspaceWidgetRegistry.ts's
  // `if (_registry.has(type)) { ...warn...; return; }` first-wins guard.
  beforeEach(() => {
    loadRegistrations();
  });

  it('second registration of an existing type does not throw (first-wins silently ignores duplicates)', () => {
    expect(() => {
      registry.registerWorkspaceWidget('BudgetDashboard', registry.getWorkspaceWidgetMetadata('BudgetDashboard')!, () =>
        Promise.resolve({ default: MockGenericText })
      );
    }).not.toThrow();
  });

  it('does not grow the registry after a duplicate registration attempt', () => {
    // NOTE (test-repair task 021): the full registry holds more than the 7
    // R1 output widgets (see the "registers all 7 R1 output widget types"
    // test above) — assert the count is unchanged by the duplicate attempt
    // rather than hardcoding a stale total.
    const before = registry.getAllWorkspaceWidgetTypes().length;
    registry.registerWorkspaceWidget('BudgetDashboard', registry.getWorkspaceWidgetMetadata('BudgetDashboard')!, () =>
      Promise.resolve({ default: MockGenericText })
    );
    expect(registry.getAllWorkspaceWidgetTypes()).toHaveLength(before);
  });

  it('keeps the original factory on a duplicate registration attempt (first-wins)', async () => {
    // Attempt to overwrite BudgetDashboard's factory with one that resolves
    // to MockGenericText — the first-wins guard should ignore this, so
    // resolving BudgetDashboard afterward still returns the ORIGINAL
    // (non-fallback) component, not MockGenericText.
    registry.registerWorkspaceWidget('BudgetDashboard', registry.getWorkspaceWidgetMetadata('BudgetDashboard')!, () =>
      Promise.resolve({ default: MockGenericText })
    );

    const resolved = await registry.resolveWorkspaceWidget('BudgetDashboard');
    expect(resolved).not.toBe(MockGenericText);
  });
});

// ---------------------------------------------------------------------------
// Tests: `communications-list` upgrade-in-place identity (messaging-communication-app-r3
// task 031, FR-14a / NFR-06)
// ---------------------------------------------------------------------------
//
// `@spaarke/communication-components` is mapped to SOURCE by this package's
// jest.config.ts moduleNameMapper (`'^@spaarke/communication-components$'`),
// so `resolveWorkspaceWidget('communications-list')` below loads the REAL
// (upgraded) `CommunicationsWorkspaceWidget`, not a mock — these assertions
// exercise the actual registered factory, the actual widget type/section
// identity, and the actual upgraded body.

describe('communications-list — upgrade in place (task 031, FR-14a / NFR-06)', () => {
  beforeEach(() => {
    loadRegistrations();
  });

  it('the registered type string is exactly "communications-list" (unchanged)', () => {
    expect(registry.hasWorkspaceWidget('communications-list')).toBe(true);
  });

  it('registers communications-list exactly ONCE — no second widget/registry entry was added', () => {
    const types = registry.getAllWorkspaceWidgetTypes();
    // Exact-match only (task 092, 2026-10-04) — the prior `/communication/i`
    // substring regex also caught `communications-reconciliation`, a
    // DIFFERENT, legitimately-registered widget (commit 0e5d0fafd9,
    // 2026-08-10, "dual host — reconciliation code page + SpaarkeAi widget"),
    // added after this test (2026-07-21) and never reconciled against it.
    // This test's own intent (per its title) is "no second entry for THIS
    // type", not "no other communication-related type exists at all".
    const communicationsEntries = types.filter(t => t === 'communications-list');
    expect(communicationsEntries).toEqual(['communications-list']);
  });

  it('metadata reflects the Messages relabel (messaging-r3 UAT 2026-07-27); category/allowMultiple unchanged', () => {
    const meta = registry.getWorkspaceWidgetMetadata('communications-list');
    expect(meta).toBeDefined();
    // Human-facing label is 'Messages' (the widget TYPE string stays 'communications-list').
    expect(meta!.displayName).toBe('Messages');
    expect(meta!.category).toBe('data');
    expect(meta!.allowMultiple).toBe(true);
  });

  it('resolves to the REAL upgraded CommunicationsWorkspaceWidget, not the GenericTextWidget fallback', async () => {
    const resolved = await registry.resolveWorkspaceWidget('communications-list');
    expect(resolved).not.toBeNull();
    expect(resolved).not.toBeUndefined();
    expect(resolved).not.toBe(MockGenericText);
  });

  it('resolves to the identical CommunicationsWorkspaceWidget component the upgraded widget package exports (identity, not a re-implementation)', async () => {
    // Full DOM-mount of the resolved component is intentionally NOT exercised
    // here: `@spaarke/communication-components` is mapped to SOURCE for this
    // package's Jest run, which pulls in its OWN `node_modules` copy of React/
    // Fluent — mounting it via THIS package's `react-dom` trips React's
    // single-instance invariant ("Invalid hook call") across the package
    // boundary. That full-mount coverage already exists, against the
    // package's OWN React instance, in
    // `Spaarke.Communication.Components/src/widgets/CommunicationsWorkspaceWidget/CommunicationsWorkspaceWidget.test.ts`
    // ("mounts the shared ConversationWorkspace two-pane shell"). This test's
    // job is narrower: prove the registry resolves to the SAME component
    // export the widget package publishes — not a stand-in, not the
    // GenericTextWidget fallback, and not a second/forked component.
    // eslint-disable-next-line @typescript-eslint/no-var-requires
    const widgetModule = require('@spaarke/communication-components');
    const resolved = await registry.resolveWorkspaceWidget('communications-list');

    expect(resolved).toBe(widgetModule.CommunicationsWorkspaceWidget);
    expect((resolved as React.ComponentType<unknown> & { displayName?: string }).displayName).toBe(
      'CommunicationsWorkspaceWidget'
    );
  });
});

// ---------------------------------------------------------------------------
// Tests: `contextType` closed set (FR-B1 + FR-C3, task 020)
// ---------------------------------------------------------------------------
//
// Covers the task-020 acceptance criteria:
//   - The union has exactly the six values (compile-time exhaustiveness guard
//     below — widening the union without updating the switch fails `tsc`).
//   - The email widget resolves to 'email' (FR-C3, BINDING).
//   - A widget with no honest fit (e.g. BudgetDashboard) resolves to none
//     (`undefined`), proving the field is additive/backward-compatible.

describe('contextType — closed set (task 020, FR-B1 + FR-C3)', () => {
  beforeEach(() => {
    loadRegistrations();
  });

  it('the WidgetContextType union has exactly these six values (compile-time exhaustiveness)', () => {
    // If a 7th value is ever added to WidgetContextType without updating this
    // switch, TypeScript fails to compile (the `default: assertNever(value)`
    // branch requires `value` to be typed `never`) — the closed-set
    // invariant is enforced at build time, not just documented here.
    function assertNever(x: never): never {
      throw new Error(`Unexpected WidgetContextType value: ${String(x)}`);
    }
    function exhaustiveCheck(value: import('../../../types/shared').WidgetContextType): string {
      switch (value) {
        case 'email':
          return 'email';
        case 'document':
          return 'document';
        case 'compose-doc':
          return 'compose-doc';
        case 'matter-grid':
          return 'matter-grid';
        case 'dashboard':
          return 'dashboard';
        case 'calendar':
          return 'calendar';
        default:
          return assertNever(value);
      }
    }
    const allSix: import('../../../types/shared').WidgetContextType[] = [
      'email',
      'document',
      'compose-doc',
      'matter-grid',
      'dashboard',
      'calendar',
    ];
    expect(allSix.map(exhaustiveCheck)).toEqual(allSix);
    expect(new Set(allSix).size).toBe(6);
  });

  it("the email widget's registered contextType is 'email' (FR-C3, BINDING)", () => {
    const meta = registry.getWorkspaceWidgetMetadata('email');
    expect(meta).toBeDefined();
    expect(meta!.contextType).toBe('email');
  });

  it('a widget with no honest fit (BudgetDashboard) resolves to none (undefined)', () => {
    const meta = registry.getWorkspaceWidgetMetadata('BudgetDashboard');
    expect(meta).toBeDefined();
    expect(meta!.contextType).toBeUndefined();
  });

  it("matters-list (a Dataverse entity-view grid) resolves to 'matter-grid'", () => {
    const meta = registry.getWorkspaceWidgetMetadata('matters-list');
    expect(meta).toBeDefined();
    expect(meta!.contextType).toBe('matter-grid');
  });

  it("workspace (the workspace-layout dispatcher) resolves to 'dashboard'", () => {
    const meta = registry.getWorkspaceWidgetMetadata('workspace');
    expect(meta).toBeDefined();
    expect(meta!.contextType).toBe('dashboard');
  });

  it('every registered widget carries either a valid contextType or none (undefined) — never an invalid string', () => {
    const validValues = new Set(['email', 'document', 'compose-doc', 'matter-grid', 'dashboard', 'calendar']);
    for (const type of registry.getAllWorkspaceWidgetTypes()) {
      const meta = registry.getWorkspaceWidgetMetadata(type);
      const contextType = meta?.contextType;
      if (contextType !== undefined) {
        expect(validValues.has(contextType)).toBe(true);
      }
    }
  });
});

// ---------------------------------------------------------------------------
// Tests: assistantContract — Assistant-contract metadata SHAPE
// (FR-08 + FR-15 SHAPE, R3 task 022)
// ---------------------------------------------------------------------------
//
// Covers task 022's acceptance criteria:
//   - Every overview-only surface (grids + 'workspace' dashboard, hosting
//     Daily Briefing/Calendar) declares an overview tool and NO per-item
//     cards.
//   - The 'email' widget declares per-item cards Reply/Reply All/Forward/
//     Summarize the thread.
//   - A widget with no declared contract resolves deterministically to
//     `undefined` (the default/none case) — never a partial/garbage value.
//   - No card label/tool/landing carries item content (a static string set,
//     never data pulled from a live record).

describe('assistantContract — Assistant-contract metadata SHAPE (task 022, FR-08 + FR-15)', () => {
  beforeEach(() => {
    loadRegistrations();
  });

  const OVERVIEW_ONLY_WIDGETS = [
    'workspace',
    'documents-list',
    'matters-list',
    'projects-list',
    'invoices-list',
    'work-assignments-list',
    'my-tasks-list',
    'communications-list',
  ] as const;

  it.each(OVERVIEW_ONLY_WIDGETS)('%s declares ONE overview tool and NO per-item cards (respond pattern)', type => {
    const meta = registry.getWorkspaceWidgetMetadata(type);
    expect(meta).toBeDefined();
    const contract = meta!.assistantContract;
    expect(contract).toBeDefined();
    expect(contract!.overviewTools).toEqual(['overview_query']);
    expect(contract!.perItemCards).toEqual([]);
    expect(contract!.interactionPattern).toBe('respond');
  });

  it('every overview-only widget references the SAME overview tool name (NFR-06 — one parameterized tool, not N handlers)', () => {
    const toolNames = new Set(
      OVERVIEW_ONLY_WIDGETS.map(type => registry.getWorkspaceWidgetMetadata(type)!.assistantContract!.overviewTools[0])
    );
    expect(toolNames.size).toBe(1);
  });

  it("the 'email' widget declares per-item cards Reply/Reply All/Forward/Summarize the thread (FR-09/FR-10)", () => {
    const meta = registry.getWorkspaceWidgetMetadata('email');
    expect(meta).toBeDefined();
    const contract = meta!.assistantContract;
    expect(contract).toBeDefined();
    expect(contract!.overviewTools).toEqual([]);
    expect(contract!.perItemCards.map(c => c.label)).toEqual(['Reply', 'Reply All', 'Forward', 'Summarize the thread']);
    expect(contract!.interactionPattern).toBe('hybrid');
  });

  it("email's Reply/Reply All/Forward cards land on the composer; Summarize lands in chat", () => {
    const contract = registry.getWorkspaceWidgetMetadata('email')!.assistantContract!;
    const byLabel = new Map(contract.perItemCards.map(c => [c.label, c]));
    expect(byLabel.get('Reply')!.landing).toBe('composer');
    expect(byLabel.get('Reply All')!.landing).toBe('composer');
    expect(byLabel.get('Forward')!.landing).toBe('composer');
    expect(byLabel.get('Summarize the thread')!.landing).toBe('chat');
  });

  it('Reply and Reply All invoke the SAME catalog tool (draft_reply — mode is a call-time argument, not a separate tool)', () => {
    const contract = registry.getWorkspaceWidgetMetadata('email')!.assistantContract!;
    const byLabel = new Map(contract.perItemCards.map(c => [c.label, c.tool]));
    expect(byLabel.get('Reply')).toBe('draft_reply');
    expect(byLabel.get('Reply All')).toBe('draft_reply');
    expect(byLabel.get('Forward')).toBe('draft_forward');
    expect(byLabel.get('Summarize the thread')).toBe('summarize_thread');
  });

  it('a widget with no Assistant contract declares an EXPLICIT opt-out marker (FR-15/task 050) and getWidgetAssistantContract() still resolves it to undefined — e.g. BudgetDashboard', () => {
    const meta = registry.getWorkspaceWidgetMetadata('BudgetDashboard');
    expect(meta).toBeDefined();
    // Post-050 the field is REQUIRED: instead of silent absence it now carries
    // an explicit opt-out marker with a documented reason.
    const declared = meta!.assistantContract as { optOut?: boolean; reason?: string };
    expect(declared).toBeDefined();
    expect(declared.optOut).toBe(true);
    expect(typeof declared.reason).toBe('string');
    expect(declared.reason!.length).toBeGreaterThan(0);
    // The opt-out is transparent to every downstream consumer: the accessor
    // still reports "no contract" (undefined), exactly as it did pre-050 for an
    // omitted field.
    expect(registry.getWidgetAssistantContract('BudgetDashboard')).toBeUndefined();
    expect(registry.getWidgetInteractionPattern('BudgetDashboard')).toBeUndefined();
  });

  it('no per-item card label, tool name, or landing tag carries item content (ADR-015) — every value is a static, non-empty string from a small closed set', () => {
    for (const type of registry.getAllWorkspaceWidgetTypes()) {
      // Read via the accessor (FR-15/task 050): it returns `undefined` for
      // opt-out widgets, so this loop only walks REAL contracts' per-item cards.
      const contract = registry.getWidgetAssistantContract(type);
      if (!contract) continue;
      for (const card of contract.perItemCards) {
        // Labels/tool names are short, static UI strings — never a GUID,
        // email subject, or free-text snippet (which would indicate live
        // record content leaking into registration metadata).
        expect(card.label.length).toBeGreaterThan(0);
        expect(card.label.length).toBeLessThan(60);
        expect(card.tool).toMatch(/^[a-z_]+$/);
        expect(['chat', 'composer', 'compose']).toContain(card.landing);
      }
    }
  });

  it('the shape is type-safe: a WidgetAssistantContract object literal missing a required field fails to typecheck', () => {
    // Compile-time proof (not a runtime assertion) — this function body is
    // never called; it exists so `tsc`/ts-jest fails the FILE if the
    // @ts-expect-error directives below stop being errors (i.e. if the
    // fields they annotate ever become optional by accident).
    function _typeSafetyFixture(): void {
      // @ts-expect-error — overviewTools is a required member.
      const _missingOverviewTools: import('../../../types/shared').WidgetAssistantContract = {
        perItemCards: [],
        interactionPattern: 'respond',
      };
      // @ts-expect-error — perItemCards is a required member.
      const _missingPerItemCards: import('../../../types/shared').WidgetAssistantContract = {
        overviewTools: [],
        interactionPattern: 'respond',
      };
      // @ts-expect-error — interactionPattern is a required member.
      const _missingInteractionPattern: import('../../../types/shared').WidgetAssistantContract = {
        overviewTools: [],
        perItemCards: [],
      };
      // @ts-expect-error — interactionPattern must be one of the closed set.
      const _invalidPattern: import('../../../types/shared').WidgetAssistantContract = {
        overviewTools: [],
        perItemCards: [],
        interactionPattern: 'not-a-real-pattern',
      };
      void _missingOverviewTools;
      void _missingPerItemCards;
      void _missingInteractionPattern;
      void _invalidPattern;
    }
    expect(typeof _typeSafetyFixture).toBe('function');
  });
});

// ---------------------------------------------------------------------------
// Tests: getWidgetContextTypeMap / getWidgetAssistantContract — derived
// registry accessors (FR-08, task 022)
// ---------------------------------------------------------------------------

describe('getWidgetContextTypeMap / getWidgetAssistantContract (task 022 registry accessors)', () => {
  beforeEach(() => {
    loadRegistrations();
  });

  it('getWidgetContextTypeMap() is derived from the live registry — matches getWorkspaceWidgetMetadata() per type', () => {
    const map = registry.getWidgetContextTypeMap();
    for (const type of registry.getAllWorkspaceWidgetTypes()) {
      expect(map[type]).toBe(registry.getWorkspaceWidgetMetadata(type)?.contextType);
    }
  });

  it("getWidgetContextTypeMap() reports 'email' → 'email' and 'matters-list' → 'matter-grid'", () => {
    const map = registry.getWidgetContextTypeMap();
    expect(map['email']).toBe('email');
    expect(map['matters-list']).toBe('matter-grid');
  });

  it('getWidgetAssistantContract() returns the same object as metadata.assistantContract', () => {
    expect(registry.getWidgetAssistantContract('email')).toBe(
      registry.getWorkspaceWidgetMetadata('email')?.assistantContract
    );
  });

  it('getWidgetAssistantContract() returns undefined for an unregistered type', () => {
    expect(registry.getWidgetAssistantContract('__not_a_real_widget__')).toBeUndefined();
  });
});

// ---------------------------------------------------------------------------
// Tests: worklist — the Console's Worklist tab (spaarke-ontology-platform-r1 task 059)
// ---------------------------------------------------------------------------

describe('worklist — registration (task 059)', () => {
  beforeEach(() => {
    loadRegistrations();
  });

  it('is registered once, as a single-instance Worklist tab', () => {
    expect(registry.getAllWorkspaceWidgetTypes().filter((t: string) => t === 'worklist')).toEqual(['worklist']);
    const meta = registry.getWorkspaceWidgetMetadata('worklist');
    expect(meta).toBeDefined();
    expect(meta!.displayName).toBe('Worklist');
    expect(meta!.allowMultiple).toBe(false);
    expect(meta!.contextType).toBe('dashboard');
  });

  it('its defaultOrder does not collide with any other registration', () => {
    const order = registry.getWorkspaceWidgetMetadata('worklist')!.defaultOrder;
    const same = registry
      .getAllWorkspaceWidgetTypes()
      .filter((t: string) => registry.getWorkspaceWidgetMetadata(t)?.defaultOrder === order);
    expect(same).toEqual(['worklist']);
  });

  it('declares an explicit Assistant-contract opt-out with a reason (FR-15), not an overview tool over its lists', () => {
    const declared = registry.getWorkspaceWidgetMetadata('worklist')!.assistantContract as {
      optOut?: boolean;
      reason?: string;
    };
    expect(declared.optOut).toBe(true);
    expect(declared.reason).toMatch(/Signal read route/);
    expect(registry.getWidgetAssistantContract('worklist')).toBeUndefined();
  });

  it('resolves to the real WorklistWorkspaceWidget, not the GenericTextWidget fallback', async () => {
    const resolved = await registry.resolveWorkspaceWidget('worklist');
    expect(resolved).not.toBe(MockGenericText);
    expect(resolved).toBe(require('../WorklistWorkspaceWidget').WorklistWorkspaceWidget);
  });
});

// ---------------------------------------------------------------------------
// Tests: docket-timeline - the docket timeline of an IP right or family (spaarke-rules-engine-r1 task 601)
// ---------------------------------------------------------------------------

describe('docket-timeline - registration (rules-engine task 601)', () => {
  beforeEach(() => {
    loadRegistrations();
  });

  it('is registered once, one tab per right or family', () => {
    expect(registry.getAllWorkspaceWidgetTypes().filter((t: string) => t === 'docket-timeline')).toEqual([
      'docket-timeline',
    ]);
    const meta = registry.getWorkspaceWidgetMetadata('docket-timeline');
    expect(meta).toBeDefined();
    expect(meta!.displayName).toBe('Docket timeline');
    expect(meta!.allowMultiple).toBe(true);
  });

  it('its defaultOrder does not collide with any other registration', () => {
    const order = registry.getWorkspaceWidgetMetadata('docket-timeline')!.defaultOrder;
    const same = registry
      .getAllWorkspaceWidgetTypes()
      .filter((t: string) => registry.getWorkspaceWidgetMetadata(t)?.defaultOrder === order);
    expect(same).toEqual(['docket-timeline']);
  });

  it('declares an explicit Assistant-contract opt-out with a reason (FR-15)', () => {
    const declared = registry.getWorkspaceWidgetMetadata('docket-timeline')!.assistantContract as {
      optOut?: boolean;
      reason?: string;
    };
    expect(declared.optOut).toBe(true);
    expect(declared.reason).toMatch(/rules timeline route/);
    expect(registry.getWidgetAssistantContract('docket-timeline')).toBeUndefined();
  });

  it('resolves to the real DocketTimelineWidget, not the GenericTextWidget fallback', async () => {
    const resolved = await registry.resolveWorkspaceWidget('docket-timeline');
    expect(resolved).not.toBe(MockGenericText);
    expect(resolved).toBe(require('../DocketTimelineWidget').DocketTimelineWidget);
  });
});

// ---------------------------------------------------------------------------
// Tests: docket-review-queue - the docket review queue (spaarke-rules-engine-r1 task 600)
// ---------------------------------------------------------------------------

describe('docket-review-queue - registration (rules-engine task 600)', () => {
  beforeEach(() => {
    loadRegistrations();
  });

  it('is registered once, one tab for the queue', () => {
    expect(registry.getAllWorkspaceWidgetTypes().filter((t: string) => t === 'docket-review-queue')).toEqual([
      'docket-review-queue',
    ]);
    const meta = registry.getWorkspaceWidgetMetadata('docket-review-queue');
    expect(meta).toBeDefined();
    expect(meta!.displayName).toBe('Docket review queue');
    expect(meta!.allowMultiple).toBe(false);
  });

  it('its defaultOrder does not collide with any other registration', () => {
    const order = registry.getWorkspaceWidgetMetadata('docket-review-queue')!.defaultOrder;
    const same = registry
      .getAllWorkspaceWidgetTypes()
      .filter((t: string) => registry.getWorkspaceWidgetMetadata(t)?.defaultOrder === order);
    expect(same).toEqual(['docket-review-queue']);
  });

  it('declares an explicit Assistant-contract opt-out with a reason (FR-15)', () => {
    const declared = registry.getWorkspaceWidgetMetadata('docket-review-queue')!.assistantContract as {
      optOut?: boolean;
      reason?: string;
    };
    expect(declared.optOut).toBe(true);
    expect(declared.reason).toMatch(/a person decides each suggestion/);
    expect(registry.getWidgetAssistantContract('docket-review-queue')).toBeUndefined();
  });

  it('resolves to the real DocketReviewQueueWidget, not the GenericTextWidget fallback', async () => {
    const resolved = await registry.resolveWorkspaceWidget('docket-review-queue');
    expect(resolved).not.toBe(MockGenericText);
    expect(resolved).toBe(require('../DocketReviewQueueWidget').DocketReviewQueueWidget);
  });
});

// ---------------------------------------------------------------------------
// Tests: docketing - the Docketing tab (spaarke-rules-engine-r1 task 609)
// ---------------------------------------------------------------------------

describe('docketing - registration (rules-engine task 609)', () => {
  beforeEach(() => {
    loadRegistrations();
  });

  it('is registered under the type the header button opens, as one tab with an order of its own', () => {
    expect(require('../docketingEntry').DOCKETING_WIDGET_TYPE).toBe('docketing');
    const meta = registry.getWorkspaceWidgetMetadata('docketing')!;
    expect(meta.displayName).toBe('Docketing');
    expect(meta.allowMultiple).toBe(false);
    const same = registry
      .getAllWorkspaceWidgetTypes()
      .filter((t: string) => registry.getWorkspaceWidgetMetadata(t)?.defaultOrder === meta.defaultOrder);
    expect(same).toEqual(['docketing']);
  });

  it('declares an explicit Assistant-contract opt-out with a reason (FR-15)', () => {
    const declared = registry.getWorkspaceWidgetMetadata('docketing')!.assistantContract as {
      optOut?: boolean;
      reason?: string;
    };
    expect(declared.optOut).toBe(true);
    expect(declared.reason).toMatch(/end only when the person dismisses them/);
  });

  it('resolves to the real DocketingWidget, not the GenericTextWidget fallback', async () => {
    const resolved = await registry.resolveWorkspaceWidget('docketing');
    expect(resolved).toBe(require('../DocketingWidget').DocketingWidget);
  });
});
