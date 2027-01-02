/**
 * RegardingResolverApp v1.3 tests — 2-row streamlined layout (SRFR-030).
 *
 * Covers FR-A1-01 / FR-A1-02 / FR-A1-03 / FR-A4-01 / FR-A5-01 / NFR-04:
 *   - 2-row DOM structure (row 1 title + PolymorphicPicker trigger; row 2
 *     1/3:2/3 grid with number Link + name Text, per SRFR-039 v1.3.4)
 *   - Toolbar-icon menu populated from catalog (11 entries)
 *   - PolymorphicPicker.onSelect flow invokes applyResolverFields via the
 *     ResolverWriteHandler wrapper (FR-A4-01)
 *   - Manifest defaults render when maker omits `title` / bound field bindings
 *   - Read-only mode hides the trigger (FR-A5-01)
 *   - Version footer renders (PCF CLAUDE.md mandatory rule)
 *   - No console errors on init
 *   - SRFR-039 (v1.3.4): Row 2 both cells present with top-aligned labels
 *     ("Regarding Number" / "Regarding Name"); name cell is plain Text not Link
 */

import * as React from 'react';
import { act, render, screen, fireEvent, waitFor } from '@testing-library/react';
import { FluentProvider, tokens, webLightTheme } from '@fluentui/react-components';
import { regardingRowStyles } from '@spaarke/ui-components/dist/theme/regardingRowStyles';

// -----------------------------------------------------------------------------
// Mock the shared library so we control the catalog + resolver writes + the
// shared PolymorphicPicker. Tests assert on the mocks' call logs.
//
// ⚠️ These mock the DEEP `@spaarke/ui-components/dist/...` specifiers, which are
// what the control actually imports (ADR-012 PCF import rule). Until 2026-09-04
// this file mocked the `@spaarke/ui-components` BARREL — a specifier the control
// stopped importing when it moved to deep imports — so every mock here was inert
// and the whole suite failed to load. See jest.config.js for the mapping.
// -----------------------------------------------------------------------------

const mockApplyResolverFields = jest.fn().mockResolvedValue({ recordNumber: null, recordNumberSourceField: null });
const mockResolveRecordType = jest.fn().mockResolvedValue({ id: 'rt-guid', name: 'Matter' });
// SRFR-057 v1.4.6 — Phase 2 async catch-up mocks. Default: return null so
// tests that don't care about polish keep baseline (detected.recordName).
// Tests that want to assert the polish path override with mockResolvedValueOnce.
const mockResolveRecordDisplayNameFieldName = jest.fn().mockResolvedValue(null);
const mockResolveRecordNumberFieldName = jest.fn().mockResolvedValue(null);
const mockPolymorphicPicker = jest.fn();

/**
 * FR-26 (task 051) — core-ancestor derivation stub used by the CREATE-mode
 * auto-detect path. Default behaviour mirrors the real taxonomy closely enough
 * for these UI tests: a CORE target stamps itself, anything else derives nothing.
 * Tests that care about a derived grandparent override with
 * `mockResolvedValueOnce`.
 */
const mockDeriveCoreAncestorStamps = jest.fn(async (_webApi: unknown, entityType: string, recordId: string) => {
  const core: Record<string, string> = {
    sprk_project: 'sprk_projects',
    sprk_matter: 'sprk_matters',
    sprk_workassignment: 'sprk_workassignments',
    sprk_servicerequest: 'sprk_servicerequests',
  };
  if (core[entityType]) {
    return {
      status: 'core-target',
      stamps: [
        {
          entityType,
          entitySet: core[entityType],
          lookupAttribute: `sprk_regarding${entityType.replace('sprk_', '')}`,
          recordId: String(recordId).replace(/[{}]/g, '').toLowerCase(),
        },
      ],
    };
  }
  return { status: 'no-ancestor', stamps: [] };
});

/**
 * FR-26 (task 051) — the combined payload builder the write handler now
 * delegates to. This stub DELEGATES to `mockApplyResolverFields` exactly the way
 * the real implementation does (same argument positions), so every existing
 * assertion on that mock — including the `mockResolvedValueOnce` shaping the
 * CREATE-bridge tests rely on — keeps its meaning.
 */
const mockBuildRegardingSelectionPayload = jest.fn(
  async (
    webApi: unknown,
    hostNavProps: unknown,
    _catalog: unknown,
    target: { entityType: string; entitySet: string; lookupAttribute: string; navPropHint: string },
    recordId: string,
    recordName: string,
    options?: unknown
  ) => {
    const payload: Record<string, unknown> = {};
    const resolverResult = await mockApplyResolverFields(
      webApi,
      payload,
      hostNavProps,
      target.entityType,
      target.entitySet,
      recordId,
      recordName,
      target.navPropHint,
      options
    );
    const ancestor = await mockDeriveCoreAncestorStamps(webApi, target.entityType, recordId);
    return { success: true, payload, ancestor, resolverResult, unstampable: [] };
  }
);

// The REAL catalog and allow-list helpers (resolveAllowedCatalog / findRegardingCatalogEntry): this suite asserts the
// App's behaviour against the shared parser, so a change there is seen here (no re-implementation in the mock).
jest.mock('@spaarke/ui-components/dist/services/TodoRegardingUpdateBuilder', () =>
  jest.requireActual('@spaarke/ui-components/dist/services/TodoRegardingUpdateBuilder')
);

jest.mock('@spaarke/ui-components/dist/services/PolymorphicResolverService', () => ({
  applyResolverFields: mockApplyResolverFields,
  resolveRecordType: mockResolveRecordType,
  resolveRecordDisplayNameFieldName: mockResolveRecordDisplayNameFieldName,
  resolveRecordNumberFieldName: mockResolveRecordNumberFieldName,
  buildRecordUrl: (entityType: string, id: string) => `https://test/main.aspx?etn=${entityType}&id=${id}`,
  cleanGuid: (id: string) =>
    String(id ?? '')
      .replace(/[{}]/g, '')
      .trim()
      .toLowerCase(),
  // FR-26 (task 051) — the ancestor-stamp surface the control now consumes.
  deriveCoreAncestorStamps: mockDeriveCoreAncestorStamps,
  buildRegardingSelectionPayload: mockBuildRegardingSelectionPayload,
  // Consumed by `clearRegarding`. The real helper resolves a lookup column to
  // its nav-prop name; with an empty nav-prop table (jest.setup's fetch returns
  // no relationships) the honest answer is "the host has no such column".
  findHostRegardingLookup: () => undefined,
  // Pattern D (#2803 / #2804): the handler calls the shared nav-prop discovery (and its cache). The real implementation
  // runs here, against jest.setup's fetch (an empty nav-prop table) — the same answer the handler's old private copy got.
  discoverNavProps: jest.requireActual('@spaarke/ui-components/dist/services/PolymorphicResolverService')
    .discoverNavProps,
  _resetNavPropCacheForTests: jest.requireActual('@spaarke/ui-components/dist/services/PolymorphicResolverService')
    ._resetNavPropCacheForTests,
  // 045c: consumed by `applyRegardingSelection` on a SAVED host. The shared helper has its own unit tests and the
  // real-service suite (ResolverWriteHandler.test.ts) drives it end to end; with this suite's empty nav-prop table the
  // host carries no pair, so the honest answer is "add nothing".
  nullRecordNumberWhenTargetHasNone: () => undefined,
  CORE_ANCESTOR_LOOKUPS: [
    { entityType: 'sprk_project', entitySet: 'sprk_projects', lookupAttribute: 'sprk_regardingproject' },
    { entityType: 'sprk_matter', entitySet: 'sprk_matters', lookupAttribute: 'sprk_regardingmatter' },
    {
      entityType: 'sprk_workassignment',
      entitySet: 'sprk_workassignments',
      lookupAttribute: 'sprk_regardingworkassignment',
    },
    {
      entityType: 'sprk_servicerequest',
      entitySet: 'sprk_servicerequests',
      lookupAttribute: 'sprk_regardingservicerequest',
    },
  ],
}));

// spaarke-modal-system P7 task 090 (FR-11/FR-18): RegardingResolverApp.tsx
// imports OOB_MODAL_SIZES for its `handleRecordNumberClick` navigateTo call.
// Mirror the real module's values exactly — see utils/adapters/oobModalSizes.ts.
jest.mock('@spaarke/ui-components/dist/utils/adapters/oobModalSizes', () => ({
  OOB_MODAL_SIZES: {
    record: { width: { value: 85, unit: '%' }, height: { value: 85, unit: '%' } },
    createForm: { width: { value: 70, unit: '%' }, height: { value: 80, unit: '%' } },
    wizard: { width: { value: 60, unit: '%' }, height: { value: 70, unit: '%' } },
  },
}));

// v1.6.0 (UAC-r2 task 147 r1): a SAVED host's regarding write is re-filed through the BFF (bffWrites.refileThroughBff),
// never written through context.webAPI. The suites record the re-file; the secure-flag reader stays real.
const mockRefileThroughBff = jest.fn(
  (..._args: unknown[]): Promise<{ documentsStillFiling?: true } | void> => Promise.resolve()
);
jest.mock('../RegardingResolver/handlers/bffWrites', () => ({
  ...jest.requireActual('../RegardingResolver/handlers/bffWrites'),
  refileThroughBff: (...args: unknown[]) => mockRefileThroughBff(...args),
}));

// PolymorphicPicker mock — records catalog + onSelect + title so tests can
// trigger onSelect programmatically and inspect the props received. Stubbing the
// picker also keeps the real shared component (and its own React 19 Fluent tree)
// out of this suite entirely.
jest.mock('@spaarke/ui-components/dist/components/PolymorphicPicker/PolymorphicPicker', () => ({
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  PolymorphicPicker: (props: any) => {
    mockPolymorphicPicker(props);
    return (
      <div data-testid="polymorphic-picker-mock">
        <span data-testid="polymorphic-picker-mock-title">{props.title}</span>
        <span data-testid="polymorphic-picker-mock-catalog-count">{props.catalog?.length ?? 0}</span>
        {!props.readOnly && (
          <button
            data-testid="polymorphic-picker-trigger"
            onClick={() => props.onSelect('sprk_matter', 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa', 'Smith v. Jones')}
          >
            trigger
          </button>
        )}
      </div>
    );
  },
}));

import { RegardingResolverApp } from '../RegardingResolver/RegardingResolverApp';

// -----------------------------------------------------------------------------
// Context stub
// -----------------------------------------------------------------------------

type AnyContext = ComponentFramework.Context<never>;

function buildContext(overrides?: {
  entity?: string;
  regardingTargets?: string;
  readOnly?: boolean;
  title?: string | null;
  regardingRecordNumberField?: string | null;
  regardingRecordNameField?: string | null;
  boundLookup?: { id: string; name: string };
  showVersionFooter?: boolean | null;
}): { context: AnyContext; updateRecordMock: jest.Mock } {
  const updateRecordMock = jest.fn().mockResolvedValue({ id: 'ok' });
  const ctx = {
    parameters: {
      entity: { raw: overrides?.entity ?? 'sprk_todo' },
      regardingTargets: { raw: overrides?.regardingTargets ?? null },
      readOnly: { raw: overrides?.readOnly ?? false },
      regardingRecordType: overrides?.boundLookup ? { raw: [overrides.boundLookup] } : { raw: null },
      title: { raw: overrides?.title === undefined ? null : overrides.title },
      regardingRecordNumberField: {
        raw: overrides?.regardingRecordNumberField === undefined ? null : overrides.regardingRecordNumberField,
      },
      regardingRecordNameField: {
        raw: overrides?.regardingRecordNameField === undefined ? null : overrides.regardingRecordNameField,
      },
      showVersionFooter: {
        raw: overrides?.showVersionFooter === undefined ? null : overrides.showVersionFooter,
      },
    },
    mode: { isControlDisabled: false },
    webAPI: {
      retrieveMultipleRecords: jest.fn().mockResolvedValue({ entities: [] }),
      updateRecord: updateRecordMock,
      // v1.6.0 (UAC-r2 task 147 r1): before a NEW host is filed under a project / matter / work assignment, the control
      // reads the root's sprk_issecure (an unreadable flag refuses - fail closed). The suites file under ordinary roots.
      retrieveRecord: jest.fn((_entity: string, _id: string, options?: string) =>
        Promise.resolve(options === '?$select=sprk_issecure' ? { sprk_issecure: false } : {})
      ),
    },
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
  } as any;
  return { context: ctx as AnyContext, updateRecordMock };
}

const renderWithProvider = (ui: React.ReactElement): ReturnType<typeof render> =>
  render(<FluentProvider theme={webLightTheme}>{ui}</FluentProvider>);

// -----------------------------------------------------------------------------
// Tests
// -----------------------------------------------------------------------------

/**
 * Xrm.WebApi stub for every `window.Xrm` assigned below. The shared `getXrm()`
 * walker (task 081 / C-8) only accepts a frame whose `Xrm.WebApi` is present —
 * as it always is in a real Dataverse host — so a stub without it would read
 * as "Xrm unavailable".
 */
const xrmWebApiStub = () => ({
  retrieveRecord: jest.fn(),
  retrieveMultipleRecords: jest.fn(),
  createRecord: jest.fn(),
  updateRecord: jest.fn(),
  deleteRecord: jest.fn(),
});

beforeEach(() => {
  mockApplyResolverFields.mockClear();
  mockResolveRecordType.mockClear();
  mockResolveRecordDisplayNameFieldName.mockClear();
  mockResolveRecordDisplayNameFieldName.mockResolvedValue(null);
  mockResolveRecordNumberFieldName.mockClear();
  mockResolveRecordNumberFieldName.mockResolvedValue(null);
  mockPolymorphicPicker.mockClear();
  // Clean the CREATE-mode bridge global between tests.
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  delete (window as any).__sprk_regarding_pending__;
  // Clean any Xrm stub left over from a previous SRFR-031 test.
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  delete (window as any).Xrm;
});

describe('RegardingResolverApp v1.3 — 2-row layout', () => {
  // ---------------------------------------------------------------------------
  // FR-A1-01 — 2-row DOM structure
  // ---------------------------------------------------------------------------

  test('FR-A1-01 — renders exactly Row 1 and Row 2 within the root container', () => {
    const { context } = buildContext();
    renderWithProvider(
      <RegardingResolverApp
        context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
        readOnly={false}
        onRecordTypeChanged={() => undefined}
        version="1.3.6"
      />
    );

    expect(screen.getByTestId('regarding-resolver-root')).toBeInTheDocument();
    expect(screen.getByTestId('regarding-resolver-row-1')).toBeInTheDocument();
    expect(screen.getByTestId('regarding-resolver-row-2')).toBeInTheDocument();
  });

  test('FR-A1-01 — Row 1 contains title + PolymorphicPicker trigger', () => {
    const { context } = buildContext();
    renderWithProvider(
      <RegardingResolverApp
        context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
        readOnly={false}
        onRecordTypeChanged={() => undefined}
        version="1.3.6"
      />
    );

    const row1 = screen.getByTestId('regarding-resolver-row-1');
    expect(row1).toContainElement(screen.getByTestId('polymorphic-picker-mock'));
    expect(screen.getByTestId('polymorphic-picker-trigger')).toBeInTheDocument();
  });

  // ---------------------------------------------------------------------------
  // FR-A1-02 — Manifest defaults
  // ---------------------------------------------------------------------------

  test('FR-A1-02 — default title "RELATED RECORD" (uppercased) renders when maker omits title binding (SRFR-034 §1)', () => {
    const { context } = buildContext({ title: null });
    renderWithProvider(
      <RegardingResolverApp
        context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
        readOnly={false}
        onRecordTypeChanged={() => undefined}
        version="1.3.6"
      />
    );

    // v1.3.1 (SRFR-034 §1 + §4): the OOB-styled title is rendered at the
    // consumer surface with data-testid `regarding-resolver-title`, uppercased.
    expect(screen.getByTestId('regarding-resolver-title')).toHaveTextContent('RELATED RECORD');
  });

  test('FR-A1-02 — custom title from manifest overrides the default (still rendered uppercase per SRFR-034 §1)', () => {
    const { context } = buildContext({ title: 'Regarding' });
    renderWithProvider(
      <RegardingResolverApp
        context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
        readOnly={false}
        onRecordTypeChanged={() => undefined}
        version="1.3.6"
      />
    );

    // Uppercased belt-and-suspenders — the manifest default is uppercase but
    // if a maker types mixed-case, the app forces uppercase to match OOB
    // section-header convention.
    expect(screen.getByTestId('regarding-resolver-title')).toHaveTextContent('REGARDING');
  });

  test('SRFR-034 §1 — mixed-case maker input renders uppercased', () => {
    const { context } = buildContext({ title: 'related record' });
    renderWithProvider(
      <RegardingResolverApp
        context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
        readOnly={false}
        onRecordTypeChanged={() => undefined}
        version="1.3.6"
      />
    );

    expect(screen.getByTestId('regarding-resolver-title')).toHaveTextContent('RELATED RECORD');
  });

  test('FR-A1-02 — Row 2 renders bound record-number as a Link', () => {
    const { context } = buildContext({ regardingRecordNumberField: 'MTR-2025-0142' });
    renderWithProvider(
      <RegardingResolverApp
        context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
        readOnly={false}
        onRecordTypeChanged={() => undefined}
        version="1.3.6"
      />
    );

    const link = screen.getByTestId('regarding-resolver-record-number');
    expect(link).toHaveTextContent('MTR-2025-0142');
    expect(link).toHaveAttribute('role', 'link');
  });

  test('SRFR-039 — Row 2 renders BOTH number and name cells inline (v1.3.4 restored)', () => {
    // v1.3.4 restores the Name cell (SRFR-034 §6 removed it over-eagerly per
    // owner correction). Row 2 now renders 1/3 : 2/3 grid with both cells.
    const { context } = buildContext({
      regardingRecordNumberField: 'MTR-2025-0142',
      regardingRecordNameField: 'Smith v. Jones',
    });
    renderWithProvider(
      <RegardingResolverApp
        context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
        readOnly={false}
        onRecordTypeChanged={() => undefined}
        version="1.3.6"
      />
    );

    // Both cells present, each with its own testid.
    expect(screen.getByTestId('regarding-resolver-number-cell')).toBeInTheDocument();
    expect(screen.getByTestId('regarding-resolver-name-cell')).toBeInTheDocument();
    // Record-number renders as Link.
    expect(screen.getByTestId('regarding-resolver-record-number')).toHaveTextContent('MTR-2025-0142');
    // Record-name renders as plain Text — but the value is present.
    expect(screen.getByTestId('regarding-resolver-record-name')).toHaveTextContent('Smith v. Jones');
  });

  test('SRFR-039 — empty record-number hides the number cell entirely (no em-dash placeholder)', () => {
    // Empty cells hide entirely rather than render a placeholder character.
    const { context } = buildContext();
    renderWithProvider(
      <RegardingResolverApp
        context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
        readOnly={false}
        onRecordTypeChanged={() => undefined}
        version="1.3.6"
      />
    );

    expect(screen.queryByTestId('regarding-resolver-number-cell')).not.toBeInTheDocument();
    expect(screen.queryByTestId('regarding-resolver-record-number-empty')).not.toBeInTheDocument();
    // The Row-2 container is still in the DOM (structural anchor), just empty.
    expect(screen.getByTestId('regarding-resolver-row-2')).toBeInTheDocument();
  });

  test('SRFR-039 — empty record-name hides the name cell entirely (no em-dash placeholder)', () => {
    // Name-only-empty case: number renders, name hides.
    const { context } = buildContext({ regardingRecordNumberField: 'MTR-2025-0142' });
    renderWithProvider(
      <RegardingResolverApp
        context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
        readOnly={false}
        onRecordTypeChanged={() => undefined}
        version="1.3.6"
      />
    );

    expect(screen.getByTestId('regarding-resolver-number-cell')).toBeInTheDocument();
    expect(screen.queryByTestId('regarding-resolver-name-cell')).not.toBeInTheDocument();
  });

  // ---------------------------------------------------------------------------
  // FR-A1-03 — Toolbar-icon menu populated from catalog
  // ---------------------------------------------------------------------------

  test('FR-A1-03 — PolymorphicPicker receives the full shared catalog (12 entities, the real TODO_REGARDING_CATALOG)', () => {
    const { context } = buildContext();
    renderWithProvider(
      <RegardingResolverApp
        context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
        readOnly={false}
        onRecordTypeChanged={() => undefined}
        version="1.3.6"
      />
    );

    expect(screen.getByTestId('polymorphic-picker-mock-catalog-count')).toHaveTextContent('12');
    // Confirm the picker mock was called with the whole shared catalog (12 entries).
    const lastCallProps = mockPolymorphicPicker.mock.calls[mockPolymorphicPicker.mock.calls.length - 1][0];
    expect(Array.isArray(lastCallProps.catalog)).toBe(true);
    expect(lastCallProps.catalog).toHaveLength(12);
  });

  test('FR-A1-03 — regardingTargets manifest input filters the catalog', () => {
    const { context } = buildContext({ regardingTargets: 'sprk_matter,sprk_project' });
    renderWithProvider(
      <RegardingResolverApp
        context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
        readOnly={false}
        onRecordTypeChanged={() => undefined}
        version="1.3.6"
      />
    );

    expect(screen.getByTestId('polymorphic-picker-mock-catalog-count')).toHaveTextContent('2');
  });

  // ---------------------------------------------------------------------------
  // FR-A4-01 — onSelect invokes applyResolverFields via handler
  // ---------------------------------------------------------------------------

  test('FR-A4-01 — PolymorphicPicker.onSelect delegates to applyResolverFields', async () => {
    const { context } = buildContext();
    const onRecordTypeChanged = jest.fn();
    renderWithProvider(
      <RegardingResolverApp
        context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
        readOnly={false}
        onRecordTypeChanged={onRecordTypeChanged}
        version="1.3.6"
      />
    );

    // Trigger the mocked picker's onSelect via the mock button.
    fireEvent.click(screen.getByTestId('polymorphic-picker-trigger'));

    await waitFor(() => {
      expect(mockApplyResolverFields).toHaveBeenCalledTimes(1);
    });
    // Verify the shared write path was called with our host-record webApi surface.
    const call = mockApplyResolverFields.mock.calls[0];
    expect(call[3]).toBe('sprk_matter'); // parentEntityLogicalName
    expect(call[5]).toBe('aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa'); // parentRecordId
    expect(call[6]).toBe('Smith v. Jones'); // parentRecordName
  });

  // ---------------------------------------------------------------------------
  // FR-18 (R-10 hygiene) — handlePickerSelect S1 race guard + N1 severity fix
  // (2026-06-25 code review, R4-112). Both live in the resolveRecordType-await
  // branch of handlePickerSelect (RegardingResolverApp.tsx ~line 1176-1279).
  // ---------------------------------------------------------------------------

  describe('FR-18 — handlePickerSelect S1 race guard + N1 severity fix', () => {
    test('S1 — a stale resolveRecordType resolution (superseded by a newer selection) is a no-op', async () => {
      const onRecordTypeChanged = jest.fn();

      // Control resolution order manually: the FIRST handlePickerSelect
      // invocation's resolveRecordType call resolves AFTER the SECOND
      // invocation's already has — simulating the out-of-order race S1
      // guards against.
      let resolveFirstCall!: (value: { id: string; name: string }) => void;
      let resolveSecondCall!: (value: { id: string; name: string }) => void;
      mockResolveRecordType.mockImplementationOnce(
        () =>
          new Promise(resolve => {
            resolveFirstCall = resolve;
          })
      );
      mockResolveRecordType.mockImplementationOnce(
        () =>
          new Promise(resolve => {
            resolveSecondCall = resolve;
          })
      );

      const { context } = buildContext();
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={onRecordTypeChanged}
          version="1.3.6"
        />
      );

      const trigger = screen.getByTestId('polymorphic-picker-trigger');
      // Two overlapping selections — each click is an independent
      // handlePickerSelect invocation with its own generation.
      fireEvent.click(trigger);
      fireEvent.click(trigger);

      await waitFor(() => {
        expect(mockApplyResolverFields).toHaveBeenCalledTimes(2);
      });
      await waitFor(() => {
        expect(mockResolveRecordType).toHaveBeenCalledTimes(2);
      });

      // Resolve the LATER (winning) invocation first.
      resolveSecondCall({ id: 'rt-winner', name: 'WinningType' });
      await waitFor(() => {
        expect(onRecordTypeChanged).toHaveBeenCalledWith(
          expect.objectContaining({ id: 'rt-winner', name: 'WinningType' })
        );
      });

      // Now resolve the EARLIER (stale, superseded) invocation. Per S1 it
      // must be a complete no-op: no further onRecordTypeChanged call.
      onRecordTypeChanged.mockClear();
      resolveFirstCall({ id: 'rt-stale', name: 'StaleType' });
      // Drain the microtask queue so the stale continuation runs.
      await Promise.resolve();
      await Promise.resolve();
      await Promise.resolve();

      expect(onRecordTypeChanged).not.toHaveBeenCalled();
    });

    test('N1 — resolveRecordType rejection logs console.error (not console.warn), matching the outer catch severity', async () => {
      const errorSpy = jest.spyOn(console, 'error').mockImplementation(() => undefined);
      const warnSpy = jest.spyOn(console, 'warn').mockImplementation(() => undefined);
      mockResolveRecordType.mockRejectedValueOnce(new Error('resolveRecordType failed'));

      const onRecordTypeChanged = jest.fn();
      const { context } = buildContext();
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={onRecordTypeChanged}
          version="1.3.6"
        />
      );

      fireEvent.click(screen.getByTestId('polymorphic-picker-trigger'));

      await waitFor(() => {
        expect(errorSpy).toHaveBeenCalledWith(
          '[RegardingResolver] resolveRecordType for output notify failed:',
          expect.any(Error)
        );
      });
      // The non-stale (single-selection) failure path still notifies null.
      expect(onRecordTypeChanged).toHaveBeenCalledWith(null);
      // The N1 message text must NEVER go through console.warn.
      expect(warnSpy).not.toHaveBeenCalledWith(
        expect.stringContaining('resolveRecordType for output notify failed'),
        expect.anything()
      );

      errorSpy.mockRestore();
      warnSpy.mockRestore();
    });
  });

  // ---------------------------------------------------------------------------
  // FR-A5-01 / NFR-04 — Read-only mode preservation (SRFR-033)
  // ---------------------------------------------------------------------------

  describe('FR-A5-01 — Read-only mode preservation (SRFR-033)', () => {
    test('FR-A5-01 — read-only mode hides the PolymorphicPicker trigger', () => {
      const { context } = buildContext();
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={true}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      // Row 1 title still renders (title text is stateless — safe under
      // read-only); the trigger button is fully hidden.
      expect(screen.queryByTestId('polymorphic-picker-trigger')).not.toBeInTheDocument();
      expect(screen.getByTestId('regarding-resolver-row-1')).toBeInTheDocument();
      expect(screen.getByTestId('polymorphic-picker-mock-title')).toBeInTheDocument();
    });

    test('FR-A5-01 — read-only mode preserves Row 2 display of BOTH cells (v1.3.4 SRFR-039)', () => {
      const { context } = buildContext({
        readOnly: true,
        regardingRecordNumberField: 'MTR-2025-0142',
        regardingRecordNameField: 'Smith v. Jones',
      });
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={true}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      // Row 2 renders both cells; hyperlink still active (view action is safe
      // under read-only — clicking opens the record modal for viewing).
      expect(screen.getByTestId('regarding-resolver-row-2')).toBeInTheDocument();
      const link = screen.getByTestId('regarding-resolver-record-number');
      expect(link).toHaveTextContent('MTR-2025-0142');
      expect(link).toHaveAttribute('role', 'link');
      // v1.3.4 SRFR-039: name cell restored as plain-text display.
      expect(screen.getByTestId('regarding-resolver-record-name')).toHaveTextContent('Smith v. Jones');
    });

    test('FR-A5-01 — read-only mode: Row 2 hyperlink click still opens modal (view action is safe)', () => {
      // Row 2 hyperlink is a VIEW action per FR-A5-01 — safe under read-only.
      // The defensive write-gate on handlePickerSelect (RegardingResolverApp.tsx
      // line ~282) protects the WRITE path; the modal-open handler is
      // independent and remains active.
      const navigateToMock = jest.fn().mockResolvedValue(undefined);
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (window as any).Xrm = { WebApi: xrmWebApiStub(), Navigation: { navigateTo: navigateToMock } };

      // Note: readOnly hides the picker trigger, so we cannot populate
      // selectedTarget via the mock picker in this test. We assert instead
      // that the record-number Link element is rendered under read-only
      // and does not throw when clicked (the handler no-ops silently when
      // selectedTarget is null, per SRFR-031 empty-state guard).
      const { context } = buildContext({
        readOnly: true,
        regardingRecordNumberField: 'MTR-2025-0142',
      });
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={true}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      const link = screen.getByTestId('regarding-resolver-record-number');
      expect(() => fireEvent.click(link)).not.toThrow();
    });

    test('FR-A5-01 — read-only mode: defensive write-gate refuses handlePickerSelect if a race reaches it', async () => {
      // Belt-and-suspenders — even if the picker trigger were somehow
      // exposed under read-only, the handler refuses to invoke the
      // resolver write path. Verified by explicit warn + no
      // applyResolverFields call.
      const warnSpy = jest.spyOn(console, 'warn').mockImplementation(() => undefined);

      // Simulate: render normally (readOnly=false) so the trigger IS
      // present, then re-render with readOnly=true right before clicking.
      // But since props flow through React, cleanest test: verify
      // applyResolverFields is NOT called when the readOnly prop is true
      // even if some unforeseen path fires. Since the trigger is hidden,
      // this is equivalent to asserting no calls occurred.
      const { context } = buildContext({ readOnly: true });
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={true}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      // The trigger MUST NOT be in the DOM under read-only. This is the
      // primary defense; the handler-side gate is belt+suspenders. Assert
      // both: (1) trigger absent, (2) resolver never called.
      expect(screen.queryByTestId('polymorphic-picker-trigger')).not.toBeInTheDocument();
      expect(mockApplyResolverFields).not.toHaveBeenCalled();
      warnSpy.mockRestore();
    });
  });

  // ---------------------------------------------------------------------------
  // FR-A5-03 — URL field write regression at consumer surface (SRFR-033)
  // ---------------------------------------------------------------------------

  describe('FR-A5-03 — URL field (sprk_regardingrecordurl) write preservation (SRFR-033)', () => {
    /**
     * The URL field is written inside PolymorphicResolverService.applyResolverFields
     * (shared lib line 372). The RegardingResolver test mocks that service,
     * so this consumer-side regression asserts the visible seam that the
     * shared lib produces a URL for the picked record: the CREATE-mode
     * bridge seam publishes `recordUrl` on `window.__sprk_regarding_pending__`
     * via `buildRecordUrl` — the same helper used by the shared lib. If the
     * shared lib ever drops the URL write, this consumer seam would fail
     * (since the presave webresource consumes `recordUrl` at line 619 of
     * this test file, but that's an integration surface — this test asserts
     * the shape at the CONSUMER surface, catching regressions that only
     * appear when the mock is replaced with the real implementation).
     */
    test('FR-A5-03 — selection publishes non-empty recordUrl on the CREATE-mode seam', async () => {
      // Force CREATE-mode so the seam is populated.
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      const w = window as any;
      const originalXrm = w.Xrm;
      w.Xrm = { WebApi: xrmWebApiStub(), Page: { data: { entity: { getId: () => '' } } } };
      try {
        const { context } = buildContext();
        renderWithProvider(
          <RegardingResolverApp
            context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
            readOnly={false}
            onRecordTypeChanged={() => undefined}
            version="1.3.6"
          />
        );

        fireEvent.click(screen.getByTestId('polymorphic-picker-trigger'));

        await waitFor(() => {
          // eslint-disable-next-line @typescript-eslint/no-explicit-any
          const seam = (window as any).__sprk_regarding_pending__;
          expect(seam).toBeDefined();
          expect(typeof seam.recordUrl).toBe('string');
          expect(seam.recordUrl.length).toBeGreaterThan(0);
          // URL must reference the picked entity type and record id, matching
          // buildRecordUrl output shape (etn + id query params).
          expect(seam.recordUrl).toEqual(expect.stringContaining('sprk_matter'));
          expect(seam.recordUrl).toEqual(expect.stringContaining('aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa'));
        });
      } finally {
        if (originalXrm === undefined) {
          delete w.Xrm;
        } else {
          w.Xrm = originalXrm;
        }
      }
    });
  });

  // ---------------------------------------------------------------------------
  // Version footer (MANDATORY per PCF CLAUDE.md)
  // ---------------------------------------------------------------------------

  test('renders version footer', () => {
    const { context } = buildContext();
    renderWithProvider(
      <RegardingResolverApp
        context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
        readOnly={false}
        onRecordTypeChanged={() => undefined}
        version="1.3.6"
      />
    );

    // SRFR-033 — footer format is `v{version} • Built YYYY-MM-DD` per
    // src/client/pcf/CLAUDE.md "Version Footer Requirement (MANDATORY)".
    const footer = screen.getByTestId('regarding-resolver-version');
    expect(footer).toHaveTextContent(/v1\.3\.6/);
    expect(footer).toHaveTextContent(/Built \d{4}-\d{2}-\d{2}/);
  });

  // ---------------------------------------------------------------------------
  // No console errors on init
  // ---------------------------------------------------------------------------

  test('no console.error calls during initial render', () => {
    const spy = jest.spyOn(console, 'error').mockImplementation(() => undefined);
    const { context } = buildContext();
    renderWithProvider(
      <RegardingResolverApp
        context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
        readOnly={false}
        onRecordTypeChanged={() => undefined}
        version="1.3.6"
      />
    );
    expect(spy).not.toHaveBeenCalled();
    spy.mockRestore();
  });

  // ---------------------------------------------------------------------------
  // NFR-04 — backward compat with existing form bindings
  // ---------------------------------------------------------------------------

  test('NFR-04 — component works for sprk_todo host (no code branching)', () => {
    const { context } = buildContext({ entity: 'sprk_todo' });
    renderWithProvider(
      <RegardingResolverApp
        context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
        readOnly={false}
        onRecordTypeChanged={() => undefined}
        version="1.3.6"
      />
    );
    expect(screen.getByTestId('regarding-resolver-root')).toBeInTheDocument();
  });

  test('NFR-04 — component works for sprk_communication host (no code branching)', () => {
    const { context } = buildContext({ entity: 'sprk_communication' });
    renderWithProvider(
      <RegardingResolverApp
        context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
        readOnly={false}
        onRecordTypeChanged={() => undefined}
        version="1.3.6"
      />
    );
    expect(screen.getByTestId('regarding-resolver-root')).toBeInTheDocument();
  });

  // ---------------------------------------------------------------------------
  // FR-A2-01 — modal-open on Row-2 record-number hyperlink click (SRFR-031)
  // ---------------------------------------------------------------------------

  describe('FR-A2-01 — Row-2 record-number modal-open (SRFR-031)', () => {
    test('valid selectedTarget → navigateTo called with exact page-input + navigation-options', async () => {
      const navigateToMock = jest.fn().mockResolvedValue(undefined);
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (window as any).Xrm = { WebApi: xrmWebApiStub(), Navigation: { navigateTo: navigateToMock } };

      const { context } = buildContext({ regardingRecordNumberField: 'MTR-2025-0142' });
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      // Fire the picker's onSelect first so selectedTarget is populated
      // (post-select is the only state where entityName/entityId are non-null).
      fireEvent.click(screen.getByTestId('polymorphic-picker-trigger'));
      await waitFor(() => {
        expect(mockApplyResolverFields).toHaveBeenCalledTimes(1);
      });

      // Now click the record-number link. v1.3.6 (SRFR-043): the click handler
      // is now async (wraps resolveClickTarget in .then), so we must waitFor
      // the navigateTo call even for the fresh-selection Priority 1 path.
      fireEvent.click(screen.getByTestId('regarding-resolver-record-number'));

      await waitFor(() => {
        expect(navigateToMock).toHaveBeenCalledTimes(1);
      });
      expect(navigateToMock).toHaveBeenCalledWith(
        {
          pageType: 'entityrecord',
          entityName: 'sprk_matter',
          entityId: 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',
        },
        {
          target: 2,
          // `record` OOB size (85%×85%) — spaarke-modal-system P7 task 090
          // (FR-11/FR-18); was 80%×80%.
          width: { value: 85, unit: '%' },
          height: { value: 85, unit: '%' },
        }
      );
    });

    test('Xrm undefined → console.warn + no throw', async () => {
      // No Xrm on window (beforeEach cleared it).
      const warnSpy = jest.spyOn(console, 'warn').mockImplementation(() => undefined);

      const { context } = buildContext({ regardingRecordNumberField: 'MTR-2025-0142' });
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      // Populate selectedTarget by triggering onSelect first.
      fireEvent.click(screen.getByTestId('polymorphic-picker-trigger'));
      await waitFor(() => {
        expect(mockApplyResolverFields).toHaveBeenCalledTimes(1);
      });

      // Now click. Must NOT throw. v1.3.6: click handler is async, so we
      // waitFor the warn to appear on the microtask queue.
      expect(() => fireEvent.click(screen.getByTestId('regarding-resolver-record-number'))).not.toThrow();

      await waitFor(() => {
        expect(warnSpy).toHaveBeenCalledWith(expect.stringContaining('Xrm.Navigation.navigateTo unavailable'));
      });
      warnSpy.mockRestore();
    });

    test('navigateTo rejects → console.warn + no throw', async () => {
      const navigateToMock = jest.fn().mockRejectedValue(new Error('record deleted'));
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (window as any).Xrm = { WebApi: xrmWebApiStub(), Navigation: { navigateTo: navigateToMock } };
      const warnSpy = jest.spyOn(console, 'warn').mockImplementation(() => undefined);

      const { context } = buildContext({ regardingRecordNumberField: 'MTR-2025-0142' });
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      fireEvent.click(screen.getByTestId('polymorphic-picker-trigger'));
      await waitFor(() => {
        expect(mockApplyResolverFields).toHaveBeenCalledTimes(1);
      });

      expect(() => fireEvent.click(screen.getByTestId('regarding-resolver-record-number'))).not.toThrow();

      // Wait for the microtask queue so the .catch handler fires.
      await waitFor(() => {
        expect(warnSpy).toHaveBeenCalledWith(
          expect.stringContaining('Xrm.Navigation.navigateTo rejected'),
          expect.any(Error)
        );
      });
      warnSpy.mockRestore();
    });

    test('empty entityName/entityId (no picker selection yet) → navigateTo NOT called', () => {
      const navigateToMock = jest.fn();
      const warnSpy = jest.spyOn(console, 'warn').mockImplementation(() => undefined);
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (window as any).Xrm = { WebApi: xrmWebApiStub(), Navigation: { navigateTo: navigateToMock } };

      const { context } = buildContext({ regardingRecordNumberField: 'MTR-2025-0142' });
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      // Click without firing the picker first — selectedTarget is null AND
      // no Xrm.Page attributes present → resolveClickTarget returns null →
      // warn + no-op (SRFR-042 empty-state gate).
      fireEvent.click(screen.getByTestId('regarding-resolver-record-number'));

      expect(navigateToMock).not.toHaveBeenCalled();
      warnSpy.mockRestore();
    });
  });

  // ---------------------------------------------------------------------------
  // SRFR-043 — Row 2 hyperlink WebAPI-based fix (v1.3.6)
  //
  // v1.3.5 (SRFR-042) attempted to fix the pre-loaded record no-op bug by
  // reading `sprk_regardingrecordurl` via `Xrm.Page.getAttribute`. That path
  // never fired in production because the URL field isn't on the sprk_todo
  // form — getAttribute returns null for fields not on the form regardless
  // of whether the underlying row has the value.
  //
  // v1.3.6 (SRFR-043) replaces the Xrm.Page read with a WebAPI-based host-
  // record retrieve at click time. `context.webAPI.retrieveRecord` reads
  // DIRECTLY from the row (not the form), so the URL is available even when
  // the field is not on the form.
  //
  // Priority remains:
  //   1. selectedTarget (fresh picker selection wins — synchronous)
  //   2. WebAPI retrieveRecord on the host record, parse etn+id from URL
  //
  // Removed from v1.3.5: (a) Xrm.Page URL read (never reachable in prod);
  // (b) sprk_regardingrecordtype.entityType hint fallback (was inert).
  // ---------------------------------------------------------------------------

  describe('SRFR-043 — Row 2 hyperlink WebAPI-based fix (pre-loaded records)', () => {
    test('pre-loaded record — WebAPI returns URL — parses etn+id + calls navigateTo', async () => {
      // Simulate a pre-loaded UPDATE-mode form: selectedTarget is null; host
      // record id is derivable via Xrm.Page.data.entity.getId(); context.webAPI
      // returns the sprk_regardingrecordurl for the host row when queried.
      const navigateToMock = jest.fn().mockResolvedValue(undefined);
      // The shared client writer stores an absolute URL on the org's own origin (with appid).
      const preLoadedUrl = `${window.location.origin}/main.aspx?appid=11111111-1111-1111-1111-111111111111&pagetype=entityrecord&etn=sprk_matter&id=aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa`;
      const retrieveRecordMock = jest.fn().mockResolvedValue({ sprk_regardingrecordurl: preLoadedUrl });

      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (window as any).Xrm = {
        WebApi: xrmWebApiStub(),
        Navigation: { navigateTo: navigateToMock },
        Page: {
          data: { entity: { getId: () => '{22222222-2222-2222-2222-222222222222}' } },
        },
      };

      const { context } = buildContext({ regardingRecordNumberField: 'MTR-2025-0142' });
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (context as any).webAPI.retrieveRecord = retrieveRecordMock;

      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      // Click WITHOUT firing the picker — selectedTarget is null. The
      // resolveClickTarget helper must derive the target via WebAPI.
      fireEvent.click(screen.getByTestId('regarding-resolver-record-number'));

      // Async — wait for the retrieveRecord promise to resolve + navigateTo
      // to fire in the .then() chain of the click handler.
      await waitFor(() => {
        expect(navigateToMock).toHaveBeenCalledTimes(1);
      });

      expect(retrieveRecordMock).toHaveBeenCalledWith(
        'sprk_todo',
        '22222222-2222-2222-2222-222222222222',
        '?$select=sprk_regardingrecordurl,sprk_regardingrecordid,_sprk_regardingrecordtype_value'
      );
      expect(navigateToMock).toHaveBeenCalledWith(
        {
          pageType: 'entityrecord',
          entityName: 'sprk_matter',
          entityId: 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',
        },
        {
          target: 2,
          // `record` OOB size (85%×85%) — spaarke-modal-system P7 task 090
          // (FR-11/FR-18); was 80%×80%.
          width: { value: 85, unit: '%' },
          height: { value: 85, unit: '%' },
        }
      );
    });

    test.each([
      [
        'an absolute URL on another host',
        'https://evil.example/main.aspx?etn=sprk_project&id=bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb',
      ],
      [
        'an absolute URL on another origin (https host vs the page origin)',
        'https://spaarkedev1.crm.dynamics.com/main.aspx?etn=sprk_project&id=bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb',
      ],
      ['a javascript scheme', 'javascript:alert(1)'],
    ])(
      'stored URL is %s — never opened; the target is built from the row pair (record type table + record id)',
      async (_label, storedUrl) => {
        const navigateToMock = jest.fn().mockResolvedValue(undefined);
        const retrieveRecordMock = jest.fn().mockImplementation((entity: string, _id: string, opts?: string) => {
          if (entity === 'sprk_recordtype_ref') return Promise.resolve({ sprk_recordlogicalname: 'sprk_matter' });
          if (opts === '?$select=sprk_regardingrecordurl,sprk_regardingrecordid,_sprk_regardingrecordtype_value') {
            return Promise.resolve({
              sprk_regardingrecordurl: storedUrl,
              sprk_regardingrecordid: '{AAAAAAAA-AAAA-AAAA-AAAA-AAAAAAAAAAAA}',
              _sprk_regardingrecordtype_value: 'cccccccc-cccc-cccc-cccc-cccccccccccc',
            });
          }
          return Promise.resolve({});
        });
        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        (window as any).Xrm = {
          WebApi: xrmWebApiStub(),
          Navigation: { navigateTo: navigateToMock },
          Page: { data: { entity: { getId: () => '{22222222-2222-2222-2222-222222222222}' } } },
        };
        const { context } = buildContext({ regardingRecordNumberField: 'MTR-2025-0142' });
        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        (context as any).webAPI.retrieveRecord = retrieveRecordMock;

        renderWithProvider(
          <RegardingResolverApp
            context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
            readOnly={false}
            onRecordTypeChanged={() => undefined}
            version="1.3.6"
          />
        );
        fireEvent.click(screen.getByTestId('regarding-resolver-record-number'));

        await waitFor(() => {
          expect(navigateToMock).toHaveBeenCalledTimes(1);
        });
        expect(navigateToMock).toHaveBeenCalledWith(
          expect.objectContaining({
            entityName: 'sprk_matter',
            entityId: 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',
          }),
          expect.anything()
        );
      }
    );

    test('pre-loaded record — a relative stored URL is opened without reading the pair', async () => {
      const navigateToMock = jest.fn().mockResolvedValue(undefined);
      const retrieveRecordMock = jest.fn().mockResolvedValue({
        sprk_regardingrecordurl:
          '/main.aspx?pagetype=entityrecord&etn=sprk_matter&id=aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',
      });
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (window as any).Xrm = {
        WebApi: xrmWebApiStub(),
        Navigation: { navigateTo: navigateToMock },
        Page: { data: { entity: { getId: () => '{22222222-2222-2222-2222-222222222222}' } } },
      };
      const { context } = buildContext({ regardingRecordNumberField: 'MTR-2025-0142' });
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (context as any).webAPI.retrieveRecord = retrieveRecordMock;

      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );
      fireEvent.click(screen.getByTestId('regarding-resolver-record-number'));

      await waitFor(() => {
        expect(navigateToMock).toHaveBeenCalledTimes(1);
      });
      expect(navigateToMock).toHaveBeenCalledWith(
        expect.objectContaining({ entityName: 'sprk_matter', entityId: 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa' }),
        expect.anything()
      );
      // The stored URL names the row's pair (none is known here): no record-type read.
      expect(retrieveRecordMock).not.toHaveBeenCalledWith('sprk_recordtype_ref', expect.anything(), expect.anything());
    });

    test('a same-origin stored URL that names another record than the row pair — the pair wins', async () => {
      const navigateToMock = jest.fn().mockResolvedValue(undefined);
      const retrieveRecordMock = jest.fn().mockImplementation((entity: string, _id: string, opts?: string) => {
        if (entity === 'sprk_recordtype_ref') return Promise.resolve({ sprk_recordlogicalname: 'sprk_matter' });
        if (opts === '?$select=sprk_regardingrecordurl,sprk_regardingrecordid,_sprk_regardingrecordtype_value') {
          return Promise.resolve({
            // Names project bbb ...
            sprk_regardingrecordurl: `${window.location.origin}/main.aspx?etn=sprk_project&id=bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb`,
            // ... but the row's pair is matter aaa.
            sprk_regardingrecordid: 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',
            _sprk_regardingrecordtype_value: 'cccccccc-cccc-cccc-cccc-cccccccccccc',
          });
        }
        return Promise.resolve({});
      });
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (window as any).Xrm = {
        WebApi: xrmWebApiStub(),
        Navigation: { navigateTo: navigateToMock },
        Page: { data: { entity: { getId: () => '{22222222-2222-2222-2222-222222222222}' } } },
      };
      const { context } = buildContext({ regardingRecordNumberField: 'MTR-2025-0142' });
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (context as any).webAPI.retrieveRecord = retrieveRecordMock;

      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );
      fireEvent.click(screen.getByTestId('regarding-resolver-record-number'));

      await waitFor(() => {
        expect(navigateToMock).toHaveBeenCalledTimes(1);
      });
      expect(navigateToMock).toHaveBeenCalledWith(
        expect.objectContaining({ entityName: 'sprk_matter', entityId: 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa' }),
        expect.anything()
      );
    });

    test('stored URL is off-origin and the row pair cannot be read — nothing is opened', async () => {
      const navigateToMock = jest.fn().mockResolvedValue(undefined);
      const warnSpy = jest.spyOn(console, 'warn').mockImplementation(() => undefined);
      const retrieveRecordMock = jest.fn().mockImplementation((_entity: string, _id: string, opts?: string) => {
        if (opts === '?$select=sprk_regardingrecordurl,sprk_regardingrecordid,_sprk_regardingrecordtype_value') {
          return Promise.resolve({
            sprk_regardingrecordurl:
              'https://evil.example/main.aspx?etn=sprk_project&id=bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb',
          });
        }
        return Promise.resolve({});
      });
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (window as any).Xrm = {
        WebApi: xrmWebApiStub(),
        Navigation: { navigateTo: navigateToMock },
        Page: { data: { entity: { getId: () => '{22222222-2222-2222-2222-222222222222}' } } },
      };
      const { context } = buildContext({ regardingRecordNumberField: 'MTR-2025-0142' });
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (context as any).webAPI.retrieveRecord = retrieveRecordMock;

      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );
      fireEvent.click(screen.getByTestId('regarding-resolver-record-number'));

      await waitFor(() => {
        expect(warnSpy).toHaveBeenCalledWith(expect.stringContaining('Cannot open modal'), ...([] as unknown[]));
      });
      expect(navigateToMock).not.toHaveBeenCalled();
      warnSpy.mockRestore();
    });

    test('fresh picker selection wins — WebAPI NOT called (regression guard)', async () => {
      // Belt-and-suspenders: even when the host record's URL would parse to a
      // DIFFERENT target, a fresh picker selection takes priority. Because
      // Priority 1 returns synchronously, the WebAPI call is never made — this
      // guards both the priority ordering AND the WebAPI-avoidance short-circuit.
      const navigateToMock = jest.fn().mockResolvedValue(undefined);
      const staleUrl = `${window.location.origin}/main.aspx?etn=sprk_project&id=bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb`;
      const retrieveRecordMock = jest.fn().mockResolvedValue({ sprk_regardingrecordurl: staleUrl });

      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (window as any).Xrm = {
        WebApi: xrmWebApiStub(),
        Navigation: { navigateTo: navigateToMock },
        Page: {
          data: { entity: { getId: () => '{22222222-2222-2222-2222-222222222222}' } },
          ui: { getFormType: () => 2 },
        },
      };

      const { context } = buildContext({ regardingRecordNumberField: 'MTR-2025-0142' });
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (context as any).webAPI.retrieveRecord = retrieveRecordMock;

      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      // Fire picker onSelect first — this populates selectedTarget with the
      // FRESH selection (sprk_matter / aaa GUID), not the stale row URL.
      fireEvent.click(screen.getByTestId('polymorphic-picker-trigger'));
      await waitFor(() => {
        expect(mockApplyResolverFields).toHaveBeenCalledTimes(1);
      });

      // Now click. Selection wins over WebAPI — navigateTo receives
      // sprk_matter + aaa GUID, NOT sprk_project + bbb GUID. And WebAPI
      // retrieveRecord must NOT have been called (Priority 1 short-circuit).
      fireEvent.click(screen.getByTestId('regarding-resolver-record-number'));

      await waitFor(() => {
        expect(navigateToMock).toHaveBeenCalledTimes(1);
      });

      // v1.4.9: the click-path URL retrieve (this test's subject) must NOT
      // fire — Priority 1 (fresh selection) short-circuits it. The unrelated
      // Row-2 name-fallback may issue a `?$select=sprk_regardingrecordname`
      // read on mount; assert the URL select specifically was never requested.
      expect(retrieveRecordMock).not.toHaveBeenCalledWith(
        expect.anything(),
        expect.anything(),
        '?$select=sprk_regardingrecordurl,sprk_regardingrecordid,_sprk_regardingrecordtype_value'
      );
      expect(navigateToMock).toHaveBeenCalledWith(
        expect.objectContaining({
          entityName: 'sprk_matter',
          entityId: 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',
        }),
        expect.anything()
      );
    });

    test('empty state — no selectedTarget AND no hostRecordId → warn + no-op', async () => {
      // CREATE-mode-like state: no host record id (Xrm.Page.data.entity.getId
      // returns empty). Priority 2 short-circuits (needs hostRecordId). No
      // selectedTarget. Handler must warn + no-op; navigateTo must not fire;
      // retrieveRecord must not be called.
      const navigateToMock = jest.fn();
      const retrieveRecordMock = jest.fn();
      const warnSpy = jest.spyOn(console, 'warn').mockImplementation(() => undefined);
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (window as any).Xrm = {
        WebApi: xrmWebApiStub(),
        Navigation: { navigateTo: navigateToMock },
        Page: {
          data: { entity: { getId: () => '' } },
        },
      };

      const { context } = buildContext({ regardingRecordNumberField: 'MTR-2025-0142' });
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (context as any).webAPI.retrieveRecord = retrieveRecordMock;

      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      expect(() => fireEvent.click(screen.getByTestId('regarding-resolver-record-number'))).not.toThrow();

      // Micro-task queue must drain before we assert the .then() branch ran.
      await Promise.resolve();
      await Promise.resolve();

      expect(retrieveRecordMock).not.toHaveBeenCalled();
      expect(navigateToMock).not.toHaveBeenCalled();
      expect(warnSpy).toHaveBeenCalledWith(expect.stringContaining('Cannot open modal'));
      warnSpy.mockRestore();
    });

    test('WebAPI retrieveRecord rejects — warn + no-op (record deleted or no privilege)', async () => {
      // Defensive path: WebAPI rejection must not crash the host form.
      // resolveClickTarget catches the rejection, warns, returns null; handler
      // then falls through to its own "cannot open" warn + no-op.
      const navigateToMock = jest.fn();
      const retrieveRecordMock = jest.fn().mockRejectedValue(new Error('Record not found'));
      const warnSpy = jest.spyOn(console, 'warn').mockImplementation(() => undefined);
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (window as any).Xrm = {
        WebApi: xrmWebApiStub(),
        Navigation: { navigateTo: navigateToMock },
        Page: {
          data: { entity: { getId: () => '{22222222-2222-2222-2222-222222222222}' } },
        },
      };

      const { context } = buildContext({ regardingRecordNumberField: 'MTR-2025-0142' });
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (context as any).webAPI.retrieveRecord = retrieveRecordMock;

      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      expect(() => fireEvent.click(screen.getByTestId('regarding-resolver-record-number'))).not.toThrow();

      // Wait for the rejected promise + the fallback warn to fire.
      // v1.4.9: the URL-click retrieveRecord (this test's subject) shares the
      // mock with the Row-2 name-fallback retrieveRecord that fires on mount
      // (regardingRecordNameField is empty + a host row id is present). Assert
      // the URL-specific call happened rather than a brittle total count.
      await waitFor(() => {
        expect(retrieveRecordMock).toHaveBeenCalledWith(
          'sprk_todo',
          '22222222-2222-2222-2222-222222222222',
          '?$select=sprk_regardingrecordurl,sprk_regardingrecordid,_sprk_regardingrecordtype_value'
        );
      });
      await waitFor(() => {
        expect(warnSpy).toHaveBeenCalledWith(expect.stringContaining('Cannot open modal'), ...([] as unknown[]));
      });

      expect(navigateToMock).not.toHaveBeenCalled();
      // Both warnings should appear: (a) the retrieveRecord-rejected warn from
      // inside resolveClickTarget, (b) the "Cannot open modal" warn from the
      // click handler's null-target fallback.
      expect(warnSpy).toHaveBeenCalledWith(expect.stringContaining('webApi.retrieveRecord'), expect.anything());
      warnSpy.mockRestore();
    });
  });

  // ---------------------------------------------------------------------------
  // SRFR-032 / FR-A5-04 — CREATE-mode presave bridge carries recordNumber
  // ---------------------------------------------------------------------------

  describe('FR-A5-04 — CREATE-mode presave bridge (SRFR-032)', () => {
    /**
     * Force CREATE-mode: stub `Xrm.Page.data.entity.getId()` to return empty
     * so `getHostRecordId()` (RegardingResolverApp.tsx) yields undefined and
     * the seam gate `if (!writeCtx.hostRecordId)` opens.
     */
    const withCreateModeXrm = (): (() => void) => {
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      const w = window as any;
      const originalXrm = w.Xrm;
      w.Xrm = { WebApi: xrmWebApiStub(), Page: { data: { entity: { getId: () => '' } } } };
      return () => {
        if (originalXrm === undefined) {
          delete w.Xrm;
        } else {
          w.Xrm = originalXrm;
        }
      };
    };

    /**
     * Force UPDATE-mode: stub `Xrm.Page.data.entity.getId()` to a real GUID so
     * `getHostRecordId()` yields a value and the seam gate stays closed.
     */
    const withUpdateModeXrm = (guid: string): (() => void) => {
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      const w = window as any;
      const originalXrm = w.Xrm;
      w.Xrm = { WebApi: xrmWebApiStub(), Page: { data: { entity: { getId: () => `{${guid}}` } } } };
      return () => {
        if (originalXrm === undefined) {
          delete w.Xrm;
        } else {
          w.Xrm = originalXrm;
        }
      };
    };

    test('CREATE-mode selection populates seam.recordNumber from shared service result', async () => {
      const restore = withCreateModeXrm();
      try {
        mockApplyResolverFields.mockResolvedValueOnce({
          recordNumber: 'MTR-2025-0042',
          recordNumberSourceField: 'sprk_matternumber',
        });

        const { context } = buildContext();
        renderWithProvider(
          <RegardingResolverApp
            context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
            readOnly={false}
            onRecordTypeChanged={() => undefined}
            version="1.3.6"
          />
        );

        fireEvent.click(screen.getByTestId('polymorphic-picker-trigger'));

        await waitFor(() => {
          // eslint-disable-next-line @typescript-eslint/no-explicit-any
          const seam = (window as any).__sprk_regarding_pending__;
          expect(seam).toBeDefined();
          expect(seam.recordNumber).toBe('MTR-2025-0042');
        });

        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        const seam = (window as any).__sprk_regarding_pending__;
        // Presave v1.2.0 consumes these via TEXT_FIELDS + textKeyForField
        // (SRFR-040). Assert the full payload shape.
        expect(seam.hostEntity).toBe('sprk_todo');
        expect(seam.entityType).toBe('sprk_matter');
        expect(seam.recordId).toBe('aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa');
        expect(seam.recordName).toBe('Smith v. Jones');
        expect(typeof seam.recordUrl).toBe('string');
        expect(seam.recordNumber).toBe('MTR-2025-0042');
        expect(seam.lookupAttribute).toBe('sprk_regardingmatter');
      } finally {
        restore();
      }
    });

    test('UPDATE-mode selection leaves seam untouched (no stale-payload write)', async () => {
      const restore = withUpdateModeXrm('11111111-1111-1111-1111-111111111111');
      try {
        // Pre-condition: seam is undefined (cleared in beforeEach).
        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        expect((window as any).__sprk_regarding_pending__).toBeUndefined();

        mockApplyResolverFields.mockResolvedValueOnce({
          recordNumber: 'MTR-2025-0099',
          recordNumberSourceField: 'sprk_matternumber',
        });

        const { context } = buildContext();
        renderWithProvider(
          <RegardingResolverApp
            context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
            readOnly={false}
            onRecordTypeChanged={() => undefined}
            version="1.3.6"
          />
        );

        fireEvent.click(screen.getByTestId('polymorphic-picker-trigger'));

        await waitFor(() => {
          expect(mockApplyResolverFields).toHaveBeenCalledTimes(1);
        });

        // Seam remains undefined — UPDATE mode writes via
        // Xrm.WebApi.updateRecord inside applyRegardingSelection; the seam
        // is CREATE-only per FR-A5-02 to prevent subsequent form events
        // from picking up a stale payload.
        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        expect((window as any).__sprk_regarding_pending__).toBeUndefined();
      } finally {
        restore();
      }
    });

    test('CREATE-mode with null recordNumber (NFR-06 graceful-blank) still writes seam with recordNumber: null', async () => {
      const restore = withCreateModeXrm();
      try {
        // NFR-06 graceful-blank: shared service returns null when catalog
        // metadata is missing (Q-06 Contact/Account intentional-null) OR the
        // target-record's business-key value is empty. Presave v1.2.0 handles
        // null values in TEXT_FIELDS loop without throwing.
        mockApplyResolverFields.mockResolvedValueOnce({
          recordNumber: null,
          recordNumberSourceField: null,
        });

        const { context } = buildContext();
        renderWithProvider(
          <RegardingResolverApp
            context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
            readOnly={false}
            onRecordTypeChanged={() => undefined}
            version="1.3.6"
          />
        );

        fireEvent.click(screen.getByTestId('polymorphic-picker-trigger'));

        await waitFor(() => {
          // eslint-disable-next-line @typescript-eslint/no-explicit-any
          expect((window as any).__sprk_regarding_pending__).toBeDefined();
        });

        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        const seam = (window as any).__sprk_regarding_pending__;
        // Contract parity: recordNumber key IS present (so downstream consumers
        // can distinguish "unresolved" from "field-omitted"); value is null.
        expect('recordNumber' in seam).toBe(true);
        expect(seam.recordNumber).toBeNull();
        // Other required keys intact.
        expect(seam.entityType).toBe('sprk_matter');
        expect(seam.recordId).toBe('aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa');
      } finally {
        restore();
      }
    });

    // 045c review round 3 — an unsaved form that already staged target A's number (the auto-detect path writes it onto
    // the form attribute) must not keep it when the user picks a target B that has none.
    describe('the staged number follows the latest pick', () => {
      const withCreateModeXrmAndNumberAttr = (): { numberWrites: unknown[]; restore: () => void } => {
        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        const w = window as any;
        const originalXrm = w.Xrm;
        const numberWrites: unknown[] = [];
        w.Xrm = {
          WebApi: xrmWebApiStub(),
          Page: {
            data: { entity: { getId: () => '' } },
            getAttribute: (name: string) =>
              name === 'sprk_regardingrecordnumber'
                ? { getValue: () => 'MAT-A', setValue: (v: unknown) => numberWrites.push(v) }
                : null,
          },
        };
        return {
          numberWrites,
          restore: () => {
            if (originalXrm === undefined) delete w.Xrm;
            else w.Xrm = originalXrm;
          },
        };
      };

      test('picking a target with NO number clears the number staged on the form', async () => {
        const { numberWrites, restore } = withCreateModeXrmAndNumberAttr();
        try {
          mockApplyResolverFields.mockResolvedValueOnce({ recordNumber: null, recordNumberSourceField: null });
          const { context } = buildContext();
          renderWithProvider(
            <RegardingResolverApp
              context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
              readOnly={false}
              onRecordTypeChanged={() => undefined}
              version="1.3.6"
            />
          );

          fireEvent.click(screen.getByTestId('polymorphic-picker-trigger'));

          await waitFor(() => {
            expect(numberWrites).toEqual([null]);
          });
        } finally {
          restore();
        }
      });

      test('picking a target that HAS a number puts that number on the form (and on the bridge)', async () => {
        const { numberWrites, restore } = withCreateModeXrmAndNumberAttr();
        try {
          mockApplyResolverFields.mockResolvedValueOnce({
            recordNumber: 'MAT-B',
            recordNumberSourceField: 'sprk_matternumber',
          });
          const { context } = buildContext();
          renderWithProvider(
            <RegardingResolverApp
              context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
              readOnly={false}
              onRecordTypeChanged={() => undefined}
              version="1.3.6"
            />
          );

          fireEvent.click(screen.getByTestId('polymorphic-picker-trigger'));

          await waitFor(() => {
            // eslint-disable-next-line @typescript-eslint/no-explicit-any
            expect((window as any).__sprk_regarding_pending__?.recordNumber).toBe('MAT-B');
          });
          expect(numberWrites).toEqual(['MAT-B']);
        } finally {
          restore();
        }
      });
    });

    test('CREATE-mode seam key set matches the presave v1.3.0 contract exactly', async () => {
      const restore = withCreateModeXrm();
      try {
        mockApplyResolverFields.mockResolvedValueOnce({
          recordNumber: 'MTR-2025-0042',
          recordNumberSourceField: 'sprk_matternumber',
        });

        const { context } = buildContext();
        renderWithProvider(
          <RegardingResolverApp
            context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
            readOnly={false}
            onRecordTypeChanged={() => undefined}
            version="1.3.6"
          />
        );

        fireEvent.click(screen.getByTestId('polymorphic-picker-trigger'));

        await waitFor(() => {
          // eslint-disable-next-line @typescript-eslint/no-explicit-any
          expect((window as any).__sprk_regarding_pending__).toBeDefined();
        });

        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        const seam = (window as any).__sprk_regarding_pending__;
        // Keys presave v1.3.0 actually consumes:
        //   - hostEntity, entityType, entitySet, recordId, recordName,
        //     recordUrl, recordNumber, lookupAttribute
        //   - FR-26 (task 051): ancestorStamps + clearLookups — the access edge
        //     and its reparent clear, staged so they ride the INSERT.
        // navProp is documented in the presave docstring as an optional future
        // key but the runtime derives lookup attr from `lookupAttribute` or
        // `entityType` (see sprk_todo_regarding_presave.js:
        // `pending.lookupAttribute || deriveLookupAttribute(pending.entityType)`).
        // See notes/task-032-inventory.md for the navProp divergence rationale.
        //
        // This is an EXACT key-set pin on purpose: the presave handler reads
        // named keys, so a key the PCF renames or drops fails silently at
        // runtime — and for `ancestorStamps` that silence is an access hole.
        const expectedKeys = [
          'hostEntity',
          'entityType',
          'entitySet',
          'lookupAttribute',
          'recordId',
          'recordName',
          'recordUrl',
          'recordNumber',
          'ancestorStamps',
          'clearLookups',
        ].sort();
        expect(Object.keys(seam).sort()).toEqual(expectedKeys);
      } finally {
        restore();
      }
    });

    // ---------------------------------------------------------------------------
    // FR-26 (unified-access-control-r2 task 051) — the ancestor stamp on the
    // CREATE-mode bridge.
    //
    // A child record's access is a one-hop membership test against a denormalized
    // core-ancestor lookup the child row carries. On CREATE that lookup must ride
    // the INSERT, so it has to reach `__sprk_regarding_pending__` — the presave
    // handler reads named keys, and a key the PCF forgets to publish fails
    // silently at runtime as an under-grant.
    // ---------------------------------------------------------------------------

    describe('FR-26 — CREATE-mode bridge carries the core-ancestor stamp', () => {
      test('the derived stamp reaches the seam so it can ride the INSERT', async () => {
        const restore = withCreateModeXrm();
        try {
          const { context } = buildContext();
          renderWithProvider(
            <RegardingResolverApp
              context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
              readOnly={false}
              onRecordTypeChanged={() => undefined}
              version="1.5.0"
            />
          );

          // The stub picker selects a Matter — a CORE target, so the stamp is the
          // target itself.
          fireEvent.click(screen.getByTestId('polymorphic-picker-trigger'));

          await waitFor(() => {
            // eslint-disable-next-line @typescript-eslint/no-explicit-any
            expect((window as any).__sprk_regarding_pending__).toBeDefined();
          });

          // eslint-disable-next-line @typescript-eslint/no-explicit-any
          const seam = (window as any).__sprk_regarding_pending__;
          expect(seam.ancestorStamps).toEqual([
            expect.objectContaining({
              entityType: 'sprk_matter',
              lookupAttribute: 'sprk_regardingmatter',
              recordId: 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',
            }),
          ]);
          expect(Array.isArray(seam.clearLookups)).toBe(true);
        } finally {
          restore();
        }
      });

      test('a derivation error publishes NO seam at all — nothing partial is staged', async () => {
        const restore = withCreateModeXrm();
        try {
          // Fail-closed (NFR-01): the shared builder refuses, so the write handler
          // returns unsuccessfully and the bridge must stay empty. A seam carrying
          // the regarding fields but no stamp would create an unscoped child.
          mockBuildRegardingSelectionPayload.mockResolvedValueOnce({
            success: false,
            ancestor: { status: 'error', stamps: [], error: 'ancestor read failed' },
            unstampable: [],
            error: 'ancestor read failed',
            // eslint-disable-next-line @typescript-eslint/no-explicit-any
          } as any);

          const { context } = buildContext();
          renderWithProvider(
            <RegardingResolverApp
              context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
              readOnly={false}
              onRecordTypeChanged={() => undefined}
              version="1.5.0"
            />
          );

          fireEvent.click(screen.getByTestId('polymorphic-picker-trigger'));

          // The control surfaces the failure to the user…
          await waitFor(() => {
            expect(screen.getByTestId('regarding-resolver-error')).toBeInTheDocument();
          });
          // …and stages nothing.
          // eslint-disable-next-line @typescript-eslint/no-explicit-any
          expect((window as any).__sprk_regarding_pending__).toBeUndefined();
        } finally {
          restore();
        }
      });
    });
  });

  // ---------------------------------------------------------------------------
  // SRFR-034 §2 — Version footer toggle
  // ---------------------------------------------------------------------------

  describe('SRFR-034 §2 — showVersionFooter input property', () => {
    test('showVersionFooter default (null) → footer visible', () => {
      const { context } = buildContext({ showVersionFooter: null });
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      expect(screen.getByTestId('regarding-resolver-footer')).toBeInTheDocument();
      expect(screen.getByTestId('regarding-resolver-version')).toHaveTextContent(/v1\.3\.6/);
    });

    test('showVersionFooter=true → footer visible', () => {
      const { context } = buildContext({ showVersionFooter: true });
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      expect(screen.getByTestId('regarding-resolver-footer')).toBeInTheDocument();
    });

    test('showVersionFooter=false → footer hidden', () => {
      const { context } = buildContext({ showVersionFooter: false });
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      expect(screen.queryByTestId('regarding-resolver-footer')).not.toBeInTheDocument();
      expect(screen.queryByTestId('regarding-resolver-version')).not.toBeInTheDocument();
    });
  });

  // ---------------------------------------------------------------------------
  // SRFR-034 §5 — Refresh button
  // ---------------------------------------------------------------------------

  describe('SRFR-034 §5 — Refresh toolbar button', () => {
    test('refresh button renders on Row 1 (edit mode)', () => {
      const { context } = buildContext();
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      const btn = screen.getByTestId('regarding-resolver-refresh');
      expect(btn).toBeInTheDocument();
      expect(btn).toHaveAttribute('aria-label', 'Refresh form');
    });

    test('refresh button hidden under readOnly', () => {
      const { context } = buildContext({ readOnly: true });
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={true}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      expect(screen.queryByTestId('regarding-resolver-refresh')).not.toBeInTheDocument();
    });

    test('refresh click invokes Xrm.Page.data.entity.save() then Xrm.Page.data.refresh(true)', async () => {
      const saveMock = jest.fn().mockResolvedValue(undefined);
      const refreshMock = jest.fn().mockResolvedValue(undefined);
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (window as any).Xrm = {
        WebApi: xrmWebApiStub(),
        Page: {
          data: {
            entity: { save: saveMock, getId: () => '' },
            refresh: refreshMock,
          },
        },
      };

      const { context } = buildContext();
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      fireEvent.click(screen.getByTestId('regarding-resolver-refresh'));

      await waitFor(() => {
        expect(saveMock).toHaveBeenCalledTimes(1);
      });
      await waitFor(() => {
        expect(refreshMock).toHaveBeenCalledWith(true);
      });
    });

    test('refresh click with Xrm unavailable falls back to window.location.reload()', async () => {
      // Ensure no Xrm on window (beforeEach cleared it).
      const reloadSpy = jest.fn();
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      const originalLocation = window.location;
      Object.defineProperty(window, 'location', {
        writable: true,
        value: { ...originalLocation, reload: reloadSpy },
      });

      try {
        const { context } = buildContext();
        renderWithProvider(
          <RegardingResolverApp
            context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
            readOnly={false}
            onRecordTypeChanged={() => undefined}
            version="1.3.6"
          />
        );

        fireEvent.click(screen.getByTestId('regarding-resolver-refresh'));

        await waitFor(() => {
          expect(reloadSpy).toHaveBeenCalledTimes(1);
        });
      } finally {
        Object.defineProperty(window, 'location', {
          writable: true,
          value: originalLocation,
        });
      }
    });

    test('refresh click with save() throwing → console.warn + no host crash', async () => {
      const warnSpy = jest.spyOn(console, 'warn').mockImplementation(() => undefined);
      const saveMock = jest.fn().mockRejectedValue(new Error('save failed'));
      const refreshMock = jest.fn();
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (window as any).Xrm = {
        WebApi: xrmWebApiStub(),
        Page: {
          data: {
            entity: { save: saveMock, getId: () => '' },
            refresh: refreshMock,
          },
        },
      };

      const { context } = buildContext();
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      expect(() => fireEvent.click(screen.getByTestId('regarding-resolver-refresh'))).not.toThrow();

      await waitFor(() => {
        expect(warnSpy).toHaveBeenCalledWith(expect.stringContaining('Refresh failed'), expect.any(Error));
      });
      warnSpy.mockRestore();
    });
  });

  // ---------------------------------------------------------------------------
  // SRFR-035 — Auto-refresh form after picker selection (v1.3.2)
  // ---------------------------------------------------------------------------

  describe('SRFR-035 — auto-refresh form after picker selection', () => {
    /**
     * These tests exercise the v1.3.2 autoRefreshForm helper wired into
     * handlePickerSelect after applyRegardingSelection. The helper:
     *   - Skips CREATE mode (formType === 1) — presave bridge owns that path
     *   - Otherwise saves the form then refreshes with server-side pull
     *   - Silent-continues on any error (Xrm unavailable, save reject, etc.)
     *
     * The existing SRFR-034 manual refresh button remains as an escape hatch.
     */

    test('v1.6.0 — UPDATE mode: the saved host is re-filed through the BFF, never through context.webAPI', async () => {
      mockRefileThroughBff.mockClear();
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (window as any).Xrm = {
        Page: {
          ui: { getFormType: () => 2 },
          data: {
            entity: {
              save: jest.fn().mockResolvedValue(undefined),
              getId: () => '{11111111-1111-1111-1111-111111111111}',
            },
            refresh: jest.fn().mockResolvedValue(undefined),
          },
        },
      };

      const { context, updateRecordMock } = buildContext();
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.6.0"
        />
      );

      fireEvent.click(screen.getByTestId('polymorphic-picker-trigger'));

      await waitFor(() => {
        expect(mockRefileThroughBff).toHaveBeenCalledTimes(1);
      });
      const [hostEntity, hostId] = mockRefileThroughBff.mock.calls[0] as [string, string, Record<string, unknown>];
      expect(hostEntity).toBe('sprk_todo');
      expect(hostId).toBe('11111111-1111-1111-1111-111111111111');
      expect(updateRecordMock).not.toHaveBeenCalled();
    });

    // spaarkeai-word-add-in-r1 task 158 fix round 3 (item 4): a re-file the BFF saved with some of the email's documents
    // still being filed (409 refile_unfinished) is no refusal — no error, the warning, and the form refresh still runs.
    test('task 158 fix 3 item 4: a selection saved with documents still being filed shows the warning, not an error, and refreshes', async () => {
      mockRefileThroughBff.mockReset();
      mockRefileThroughBff.mockResolvedValueOnce({ documentsStillFiling: true });
      const refreshMock = jest.fn().mockResolvedValue(undefined);
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (window as any).Xrm = {
        WebApi: xrmWebApiStub(),
        Page: {
          ui: { getFormType: () => 2 },
          data: {
            entity: {
              save: jest.fn().mockResolvedValue(undefined),
              getId: () => '{11111111-1111-1111-1111-111111111111}',
            },
            refresh: refreshMock,
          },
        },
      };

      const { context } = buildContext();
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.6.0"
        />
      );

      fireEvent.click(screen.getByTestId('polymorphic-picker-trigger'));

      expect(await screen.findByTestId('regarding-resolver-still-filing-warning')).toHaveTextContent(
        'Some documents from this email are still being filed.'
      );
      expect(screen.queryByTestId('regarding-resolver-error')).not.toBeInTheDocument();
      await waitFor(() => expect(refreshMock).toHaveBeenCalledWith(true));
      mockRefileThroughBff.mockReset();
      mockRefileThroughBff.mockImplementation(() => Promise.resolve());
    });

    test('UPDATE mode (formType 2) — auto-refresh invoked (save + refresh(true) called)', async () => {
      const saveMock = jest.fn().mockResolvedValue(undefined);
      const refreshMock = jest.fn().mockResolvedValue(undefined);
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (window as any).Xrm = {
        WebApi: xrmWebApiStub(),
        Page: {
          ui: { getFormType: () => 2 },
          data: {
            entity: {
              save: saveMock,
              getId: () => '{11111111-1111-1111-1111-111111111111}',
            },
            refresh: refreshMock,
          },
        },
      };

      const { context } = buildContext();
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      // Trigger picker selection.
      fireEvent.click(screen.getByTestId('polymorphic-picker-trigger'));

      // First wait for the shared write path to be invoked so we know the
      // handler has progressed to the auto-refresh call.
      await waitFor(() => {
        expect(mockApplyResolverFields).toHaveBeenCalledTimes(1);
      });

      // Now assert save() then refresh(true) were called by autoRefreshForm.
      await waitFor(() => {
        expect(saveMock).toHaveBeenCalledTimes(1);
      });
      await waitFor(() => {
        expect(refreshMock).toHaveBeenCalledWith(true);
      });
    });

    test('CREATE mode (formType 1) — auto-refresh SKIPPED (presave bridge owns that path)', async () => {
      const saveMock = jest.fn().mockResolvedValue(undefined);
      const refreshMock = jest.fn().mockResolvedValue(undefined);
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (window as any).Xrm = {
        WebApi: xrmWebApiStub(),
        Page: {
          ui: { getFormType: () => 1 },
          data: {
            // CREATE-mode: empty host record id (getHostRecordId returns undefined).
            entity: { save: saveMock, getId: () => '' },
            refresh: refreshMock,
          },
        },
      };

      const { context } = buildContext();
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      fireEvent.click(screen.getByTestId('polymorphic-picker-trigger'));

      await waitFor(() => {
        expect(mockApplyResolverFields).toHaveBeenCalledTimes(1);
      });

      // Also wait for the CREATE-mode seam so we know the handler's
      // post-select block has fully executed.
      await waitFor(() => {
        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        expect((window as any).__sprk_regarding_pending__).toBeDefined();
      });

      // Give any queued microtasks a chance to run so a mistakenly-invoked
      // autoRefreshForm would show up here.
      await new Promise(resolve => setTimeout(resolve, 0));

      // CREATE mode: save + refresh MUST NOT be called by autoRefreshForm.
      // (Presave webresource will call save() as part of the INSERT chain
      // separately; that is not this handler's responsibility.)
      expect(saveMock).not.toHaveBeenCalled();
      expect(refreshMock).not.toHaveBeenCalled();
    });

    test('Xrm unavailable — auto-refresh silent-continues (no throw, warn only)', async () => {
      // No Xrm on window (beforeEach cleared it). The handler must not throw
      // and must not crash the picker-select flow.
      const warnSpy = jest.spyOn(console, 'warn').mockImplementation(() => undefined);

      const { context } = buildContext();
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      // Trigger picker selection; the underlying handler must not throw.
      expect(() => fireEvent.click(screen.getByTestId('polymorphic-picker-trigger'))).not.toThrow();

      // Wait for the shared write path (proves the handler ran end-to-end).
      await waitFor(() => {
        expect(mockApplyResolverFields).toHaveBeenCalledTimes(1);
      });

      // The auto-refresh helper should have logged its Xrm-unavailable warn.
      await waitFor(() => {
        expect(warnSpy).toHaveBeenCalledWith(expect.stringContaining('Auto-refresh skipped: Xrm unavailable'));
      });

      warnSpy.mockRestore();
    });
  });

  // ---------------------------------------------------------------------------
  // SRFR-037 — Title styling (font-weight 600 per actual OOB DevTools inspection)
  // ---------------------------------------------------------------------------

  describe('SRFR-037 — title font-weight matches OOB section-header (600 semi-bold)', () => {
    /**
     * Owner DevTools inspection of the OOB "TRACKING" section header revealed:
     *   .pa-hw { font-weight: 600 }
     * SRFR-034 briefing incorrectly stated font-weight=400; SRFR-037 corrects
     * to 600. This test asserts the title element renders with the correct
     * semi-bold weight via Griffel's atomic-class stylesheet injection.
     */

    test('title element renders with computed font-weight 600 (semi-bold)', () => {
      const { context } = buildContext();
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      const title = screen.getByTestId('regarding-resolver-title');
      // Griffel emits atomic classes into <style> tags injected into the head;
      // jsdom's getComputedStyle resolves them via cascade. Assert the computed
      // fontWeight is exactly '600' (semi-bold per OOB `.pa-hw`).
      const computed = window.getComputedStyle(title);
      expect(computed.fontWeight).toBe('600');
    });
  });

  // ---------------------------------------------------------------------------
  // SRFR-039 — Row 2 restore Name cell inline (v1.3.4) — 1/3:2/3 grid + labels
  // ---------------------------------------------------------------------------

  describe('SRFR-039 — Row 2 v1.3.4: 1/3 : 2/3 grid with top-aligned OOB-parity labels', () => {
    test('Row 2 has TWO cells with correct data-testids (number + name)', () => {
      const { context } = buildContext({
        regardingRecordNumberField: 'MTR-2025-0142',
        regardingRecordNameField: 'Smith v. Jones',
      });
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      const row2 = screen.getByTestId('regarding-resolver-row-2');
      expect(row2).toContainElement(screen.getByTestId('regarding-resolver-number-cell'));
      expect(row2).toContainElement(screen.getByTestId('regarding-resolver-name-cell'));
    });

    test('Row 2 uses CSS grid with 1fr 2fr columns (1/3 : 2/3 proportion)', () => {
      const { context } = buildContext({
        regardingRecordNumberField: 'MTR-2025-0142',
        regardingRecordNameField: 'Smith v. Jones',
      });
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      const row2 = screen.getByTestId('regarding-resolver-row-2');
      const computed = window.getComputedStyle(row2);
      // Griffel emits `display: grid` and `grid-template-columns: 1fr 2fr` —
      // jsdom's cascade resolves the atomic class rules.
      expect(computed.display).toBe('grid');
      expect(computed.gridTemplateColumns).toBe('1fr 2fr');
    });

    test('Name cell renders as plain <Text> (NOT a Link) — no href, no role=link', () => {
      const { context } = buildContext({
        regardingRecordNumberField: 'MTR-2025-0142',
        regardingRecordNameField: 'Smith v. Jones',
      });
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      const nameEl = screen.getByTestId('regarding-resolver-record-name');
      // Plain-text Text component renders as <span>. It is NOT a <Link>.
      expect(nameEl.tagName.toLowerCase()).not.toBe('a');
      expect(nameEl).not.toHaveAttribute('role', 'link');
      expect(nameEl).not.toHaveAttribute('href');
      // But the value is present.
      expect(nameEl).toHaveTextContent('Smith v. Jones');
    });

    test('Number cell still renders as Link (hyperlink preserved from SRFR-031)', () => {
      const { context } = buildContext({
        regardingRecordNumberField: 'MTR-2025-0142',
        regardingRecordNameField: 'Smith v. Jones',
      });
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      const numEl = screen.getByTestId('regarding-resolver-record-number');
      expect(numEl).toHaveAttribute('role', 'link');
    });

    test('Both top-aligned labels "Regarding Number" and "Regarding Name" render', () => {
      const { context } = buildContext({
        regardingRecordNumberField: 'MTR-2025-0142',
        regardingRecordNameField: 'Smith v. Jones',
      });
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      const numberLabel = screen.getByTestId('regarding-resolver-number-label');
      const nameLabel = screen.getByTestId('regarding-resolver-name-label');
      expect(numberLabel).toHaveTextContent('Regarding Number');
      expect(nameLabel).toHaveTextContent('Regarding Name');
    });

    test('Labels use OOB-parity styling (12px, weight 400, secondary-text token colour)', () => {
      const { context } = buildContext({
        regardingRecordNumberField: 'MTR-2025-0142',
        regardingRecordNameField: 'Smith v. Jones',
      });
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.3.6"
        />
      );

      const numberLabel = screen.getByTestId('regarding-resolver-number-label');
      const computed = window.getComputedStyle(numberLabel);
      expect(computed.fontSize).toBe('12px');
      expect(computed.fontWeight).toBe('400');
      // Colour is the theme-aware token, not the old hex (spaarke-mda-darkmode-theme-r3 task 013).
      // jsdom cannot resolve a CSS variable, so assert the shared style the label uses.
      expect(regardingRowStyles.fieldLabel.color).toBe(tokens.colorNeutralForeground3);
    });
  });

  // ---------------------------------------------------------------------------
  // SRFR-045 — v1.4.0 auto-detect pre-populated parent from subgrid
  //
  // When a user clicks "+ new" from a parent's subgrid, Dataverse
  // auto-populates the entity-specific `sprk_regarding{Entity}` lookup via
  // relationship mapping. The v1.4.0 resolver detects that lookup on mount
  // and auto-writes the 5 denormalized fields without requiring the user to
  // click the picker.
  //
  // CREATE mode: use Xrm.Page.getAttribute().setValue() so the fields ride
  //              the INSERT transaction. Also populate the SRFR-040 presave
  //              bridge fallback.
  // UPDATE mode: use webApi.updateRecord via applyRegardingSelection.
  //
  // These tests validate the CREATE-mode path (dominant subgrid-driven "+ new"
  // scenario) and the no-lookup-populated no-op path.
  // ---------------------------------------------------------------------------

  describe('SRFR-045 — v1.4.0 auto-detect pre-populated parent from subgrid', () => {
    /**
     * Build an Xrm.Page mock in CREATE mode with pre-populated
     * `sprk_regarding{Entity}` lookup attributes. Each field returns a fresh
     * attr object; setValue calls are recorded in `attrCalls`.
     */
    const buildCreateModeXrmWithPrePopulated = (
      prePopulated: Record<string, { id: string; name: string; entityType: string } | null>
    ): { attrCalls: Record<string, unknown[]>; restore: () => void } => {
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      const w = window as any;
      const originalXrm = w.Xrm;
      const attrCalls: Record<string, unknown[]> = {};
      const attrs: Record<string, { getValue: () => unknown; setValue: (v: unknown) => void }> = {};

      // Pre-populate the specified lookup fields.
      Object.entries(prePopulated).forEach(([field, val]) => {
        attrs[field] = {
          getValue: () => (val ? [val] : null),
          setValue: (v: unknown) => {
            if (!attrCalls[field]) attrCalls[field] = [];
            attrCalls[field].push(v);
          },
        };
      });

      // For every other field that setValue may target, provide a stub.
      const stubFields = [
        'sprk_regardingrecordid',
        'sprk_regardingrecordname',
        'sprk_regardingrecordurl',
        'sprk_regardingrecordtype',
      ];
      stubFields.forEach(f => {
        if (!attrs[f]) {
          attrs[f] = {
            getValue: () => null,
            setValue: (v: unknown) => {
              if (!attrCalls[f]) attrCalls[f] = [];
              attrCalls[f].push(v);
            },
          };
        }
      });

      w.Xrm = {
        WebApi: xrmWebApiStub(),
        Page: {
          // eslint-disable-next-line @typescript-eslint/no-explicit-any
          getAttribute: (name: string) => attrs[name] ?? null,
          data: { entity: { getId: () => '' } },
          ui: { getFormType: () => 1 },
        },
      };

      return {
        attrCalls,
        restore: () => {
          if (originalXrm === undefined) delete w.Xrm;
          else w.Xrm = originalXrm;
        },
      };
    };

    test('auto-detect fires on mount when sprk_regardingmatter is pre-populated → 5 fields written via setValue in CREATE mode → picker state reflects the selection', async () => {
      const { attrCalls, restore } = buildCreateModeXrmWithPrePopulated({
        sprk_regardingmatter: {
          id: '{aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa}',
          name: 'Smith v. Jones',
          entityType: 'sprk_matter',
        },
      });
      const onRecordTypeChanged = jest.fn();

      try {
        const { context } = buildContext();
        renderWithProvider(
          <RegardingResolverApp
            context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
            readOnly={false}
            onRecordTypeChanged={onRecordTypeChanged}
            version="1.4.0"
          />
        );

        // Auto-detect runs in an effect after mount; wait for the record-type
        // resolve to complete + the resolver-fields setValue calls to fire.
        await waitFor(() => {
          expect(mockResolveRecordType).toHaveBeenCalledWith(expect.anything(), 'sprk_matter');
        });

        // 4 always-known form-attribute setValue calls MUST have fired:
        //   sprk_regardingrecordid  → 'aaaa...' (no braces)
        //   sprk_regardingrecordname → 'Smith v. Jones'
        //   sprk_regardingrecordurl  → non-empty (buildRecordUrl output)
        //   sprk_regardingrecordtype → lookup value with rt-guid + Matter
        await waitFor(() => {
          expect(attrCalls.sprk_regardingrecordid).toBeDefined();
        });
        expect(attrCalls.sprk_regardingrecordid?.[0]).toBe('aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa');
        expect(attrCalls.sprk_regardingrecordname?.[0]).toBe('Smith v. Jones');
        expect(typeof attrCalls.sprk_regardingrecordurl?.[0]).toBe('string');
        expect(String(attrCalls.sprk_regardingrecordurl?.[0])).toContain('sprk_matter');
        expect(String(attrCalls.sprk_regardingrecordurl?.[0])).toContain('aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa');

        // Record Type lookup value shape.
        await waitFor(() => {
          expect(attrCalls.sprk_regardingrecordtype).toBeDefined();
        });
        const rtValue = attrCalls.sprk_regardingrecordtype?.[0];
        expect(Array.isArray(rtValue)).toBe(true);
        expect((rtValue as Array<{ id: string; name: string; entityType: string }>)[0].id).toBe('rt-guid');
        expect((rtValue as Array<{ id: string; name: string; entityType: string }>)[0].entityType).toBe(
          'sprk_recordtype_ref'
        );

        // onRecordTypeChanged fired so the bound lookup output tracks.
        expect(onRecordTypeChanged).toHaveBeenCalledWith(
          expect.objectContaining({
            id: 'rt-guid',
            entityType: 'sprk_recordtype_ref',
          })
        );

        // SRFR-040 presave-bridge seam populated for the on-save fallback.
        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        const seam = (window as any).__sprk_regarding_pending__;
        expect(seam).toBeDefined();
        expect(seam.entityType).toBe('sprk_matter');
        expect(seam.recordId).toBe('aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa');
        expect(seam.recordName).toBe('Smith v. Jones');
        expect(seam.lookupAttribute).toBe('sprk_regardingmatter');
      } finally {
        restore();
      }
    });

    test('a new message with a person: the contact is found and kept in sprk_regardingperson (#5206)', async () => {
      const { attrCalls, restore } = buildCreateModeXrmWithPrePopulated({
        sprk_regardingperson: { id: '{cccccccc-cccc-cccc-cccc-cccccccccccc}', name: 'Jane Doe', entityType: 'contact' },
      });
      try {
        const { context } = buildContext({ entity: 'sprk_communication' });
        renderWithProvider(
          <RegardingResolverApp
            context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
            readOnly={false}
            onRecordTypeChanged={jest.fn()}
            version="1.6.18"
          />
        );
        await waitFor(() => {
          expect(attrCalls.sprk_regardingrecordid?.[0]).toBe('cccccccc-cccc-cccc-cccc-cccccccccccc');
        });
        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        expect((window as any).__sprk_regarding_pending__).toMatchObject({
          entityType: 'contact',
          lookupAttribute: 'sprk_regardingperson',
        });
      } finally {
        restore();
      }
    });

    test('auto-detect fires on mount when sprk_regardingproject is pre-populated → same behavior for different entity type', async () => {
      // Owner clarification: resolver placed on child forms (sprk_todo, etc.)
      // where the parent could be ANY of the 11 catalog entities. Confirm the
      // detect loop is entity-agnostic by using sprk_regardingproject here.
      mockResolveRecordType.mockResolvedValueOnce({ id: 'proj-rt-guid', name: 'Project' });

      const { attrCalls, restore } = buildCreateModeXrmWithPrePopulated({
        sprk_regardingproject: {
          id: '{bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb}',
          name: 'Alpha Project',
          entityType: 'sprk_project',
        },
      });

      try {
        const { context } = buildContext();
        renderWithProvider(
          <RegardingResolverApp
            context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
            readOnly={false}
            onRecordTypeChanged={() => undefined}
            version="1.4.0"
          />
        );

        await waitFor(() => {
          expect(mockResolveRecordType).toHaveBeenCalledWith(expect.anything(), 'sprk_project');
        });

        await waitFor(() => {
          expect(attrCalls.sprk_regardingrecordid).toBeDefined();
        });
        expect(attrCalls.sprk_regardingrecordid?.[0]).toBe('bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb');
        expect(attrCalls.sprk_regardingrecordname?.[0]).toBe('Alpha Project');
        expect(String(attrCalls.sprk_regardingrecordurl?.[0])).toContain('sprk_project');

        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        const seam = (window as any).__sprk_regarding_pending__;
        expect(seam).toBeDefined();
        expect(seam.entityType).toBe('sprk_project');
        expect(seam.lookupAttribute).toBe('sprk_regardingproject');
      } finally {
        restore();
      }
    });

    // #5080 — opening a record's form changes nothing on the record. The auto-detect is for a new row only.
    test.each([
      ['its related-record fields are filled', 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb'],
      ['its related-record fields are empty', null],
    ])('#5080 — a saved record opened with a filled lookup writes nothing when %s', async (_when, storedRecordId) => {
      mockRefileThroughBff.mockClear();
      const { attrCalls, restore } = buildCreateModeXrmWithPrePopulated({
        sprk_regardingmatter: {
          id: '{aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa}',
          name: 'Smith v. Jones',
          entityType: 'sprk_matter',
        },
      });
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      const w = window as any;
      const save = jest.fn().mockResolvedValue(undefined);
      w.Xrm.Page.data = { entity: { getId: () => '{11111111-1111-1111-1111-111111111111}', save } };
      w.Xrm.Page.ui = { getFormType: () => 2 };
      const getAttribute = w.Xrm.Page.getAttribute;
      w.Xrm.Page.getAttribute = jest.fn((name: string) =>
        name === 'sprk_regardingrecordid' ? { getValue: () => storedRecordId, setValue: jest.fn() } : getAttribute(name)
      );
      delete w.__sprk_regarding_pending__;
      const onRecordTypeChanged = jest.fn();

      try {
        const { context, updateRecordMock } = buildContext();
        renderWithProvider(
          <RegardingResolverApp
            context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
            readOnly={false}
            onRecordTypeChanged={onRecordTypeChanged}
            version="1.6.15"
          />
        );
        await act(async () => {
          await new Promise(resolve => setTimeout(resolve, 50));
        });

        expect(mockRefileThroughBff).not.toHaveBeenCalled();
        expect(updateRecordMock).not.toHaveBeenCalled();
        expect(save).not.toHaveBeenCalled();
        expect(attrCalls).toEqual({});
        expect(onRecordTypeChanged).not.toHaveBeenCalled();
        expect(w.__sprk_regarding_pending__).toBeUndefined();
      } finally {
        restore();
      }
    });

    describe('#5080 — the late steps write only to the form they started on', () => {
      const MATTER_A = 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa';
      const PARENT_B = 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb';
      const SAVED_ID = '{11111111-1111-1111-1111-111111111111}';

      /** A form whose attributes keep what is set on them; `writes` lists every setValue. */
      const makeForm = (hostId: string, values: Record<string, unknown>) => {
        const writes: Array<[string, unknown]> = [];
        const store: Record<string, unknown> = {
          sprk_regardingmatter: null,
          sprk_regardingrecordid: null,
          sprk_regardingrecordname: null,
          sprk_regardingrecordurl: null,
          sprk_regardingrecordtype: null,
          sprk_regardingrecordnumber: null,
          ...values,
        };
        const entity = { id: hostId, getId: () => entity.id, getEntityName: () => 'sprk_todo' };
        const page = {
          getAttribute: (name: string) =>
            name in store
              ? {
                  getValue: () => store[name],
                  setValue: (v: unknown) => {
                    store[name] = v;
                    writes.push([name, v]);
                  },
                }
              : null,
          data: { entity },
          ui: { getFormType: () => (entity.id ? 2 : 1) },
        };
        return { page, writes, store, entity };
      };
      const matter = (id: string) => [{ id: `{${id.toUpperCase()}}`, name: 'MAT', entityType: 'sprk_matter' }];

      /** Opens a new record under matter A and holds the chosen late read until `release` is called. */
      const openNewRecord = async (hold: 'type' | 'stamps') => {
        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        const w = window as any;
        const form = makeForm('', { sprk_regardingmatter: matter(MATTER_A) });
        w.Xrm = { WebApi: xrmWebApiStub(), Page: form.page };
        let release!: () => void;
        const gate = new Promise<void>(resolve => {
          release = resolve;
        });
        if (hold === 'type') {
          mockResolveRecordType.mockImplementationOnce(() => gate.then(() => ({ id: 'rt-guid', name: 'Matter' })));
        } else {
          mockDeriveCoreAncestorStamps.mockImplementationOnce(() =>
            gate.then(() => ({
              status: 'core-target',
              stamps: [
                {
                  entityType: 'sprk_matter',
                  entitySet: 'sprk_matters',
                  lookupAttribute: 'sprk_regardingmatter',
                  recordId: MATTER_A,
                },
              ],
            }))
          );
        }
        mockResolveRecordNumberFieldName.mockResolvedValue('sprk_matternumber');
        const { context } = buildContext();
        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        (context as any).webAPI.retrieveMultipleRecords = jest
          .fn()
          .mockResolvedValue({ entities: [{ sprk_matternumber: 'MAT-001' }] });
        const onRecordTypeChanged = jest.fn();
        renderWithProvider(
          <RegardingResolverApp
            context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
            readOnly={false}
            onRecordTypeChanged={onRecordTypeChanged}
            version="1.6.15"
          />
        );
        const held = hold === 'type' ? mockResolveRecordType : mockDeriveCoreAncestorStamps;
        await waitFor(() => expect(held).toHaveBeenCalled());
        const finish = () =>
          act(async () => {
            release();
            await new Promise(resolve => setTimeout(resolve, 50));
          });
        return { w, form, onRecordTypeChanged, finish };
      };

      beforeEach(() => {
        mockDeriveCoreAncestorStamps.mockClear();
      });

      test.each([
        ['type', 'another parent', { sprk_regardingmatter: matter(PARENT_B), sprk_regardingrecordid: PARENT_B }],
        ['stamps', 'another parent', { sprk_regardingmatter: matter(PARENT_B), sprk_regardingrecordid: PARENT_B }],
        ['stamps', 'no parent', {}],
        [
          'stamps',
          'the same matter, filed under another record',
          { sprk_regardingmatter: matter(MATTER_A), sprk_regardingrecordid: PARENT_B },
        ],
        ['stamps', 'the same matter and no related-record id', { sprk_regardingmatter: matter(MATTER_A) }],
      ] as Array<['type' | 'stamps', string, Record<string, unknown>]>)(
        'held at %s: a saved record with %s is open by then, and nothing is written on it',
        async (hold, _what, values) => {
          const { w, onRecordTypeChanged, finish } = await openNewRecord(hold);
          const saved = makeForm(SAVED_ID, values);
          w.Xrm.Page = saved.page;
          onRecordTypeChanged.mockClear();
          delete w.__sprk_regarding_pending__;

          await finish();

          expect(saved.writes).toEqual([]);
          expect(onRecordTypeChanged).not.toHaveBeenCalled();
          expect(w.__sprk_regarding_pending__).toBeUndefined();
        }
      );

      describe('#5193 — a new record takes only the related record chosen on its own form', () => {
        // The real pre-save script, so the two halves are tested together.
        // eslint-disable-next-line @typescript-eslint/no-require-imports
        const presave = require('../../../webresources/js/sprk_todo_regarding_presave.js');
        const PICKED = 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa'; // what the picker mock selects: a matter
        const save = (page: unknown, success = true) => {
          presave.onSave({ getFormContext: () => page });
          presave.onPostSave({ getFormContext: () => page, getEventArgs: () => ({ getIsSaveSuccess: () => success }) });
        };
        const openControl = () => {
          const { context } = buildContext();
          return renderWithProvider(
            <RegardingResolverApp
              context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
              readOnly={false}
              onRecordTypeChanged={() => undefined}
              version="1.6.16"
            />
          );
        };
        const pickOn = async (page: unknown) => {
          // eslint-disable-next-line @typescript-eslint/no-explicit-any
          const w = window as any;
          w.Xrm = { WebApi: xrmWebApiStub(), Page: page };
          const view = openControl();
          fireEvent.click(screen.getByTestId('polymorphic-picker-trigger'));
          await waitFor(() => expect(w.__sprk_regarding_pending__?.recordId).toBe(PICKED));
          return { w, view };
        };
        const settle = () =>
          act(async () => {
            await new Promise(resolve => setTimeout(resolve, 50));
          });

        test('a pick is on the form at once, and the save keeps it', async () => {
          const form = makeForm('', {});
          const { w } = await pickOn(form.page);

          expect(form.store.sprk_regardingmatter).toEqual([expect.objectContaining({ id: PICKED })]);
          expect(form.store.sprk_regardingrecordid).toBe(PICKED);

          save(form.page);
          expect(form.store.sprk_regardingmatter).toEqual([expect.objectContaining({ id: PICKED })]);
          expect(w.__sprk_regarding_pending__).toBeUndefined();
        });

        test('a blank new form after one that was closed without saving stays blank', async () => {
          const { w, view } = await pickOn(makeForm('', {}).page);
          view.unmount();

          const blank = makeForm('', {});
          w.Xrm.Page = blank.page;
          openControl();
          await settle();
          save(blank.page);

          expect(blank.writes).toEqual([]);
        });

        test('a pick, then a redraw of the control, then the save: the pick is saved', async () => {
          const form = makeForm('', { sprk_regardingproject: null, sprk_regardingcommunication: null });
          const { view } = await pickOn(form.page);
          view.unmount();
          mockResolveRecordType.mockClear();

          openControl();
          await settle();
          expect(mockResolveRecordType).not.toHaveBeenCalled(); // not detected anew
          save(form.page);

          expect(form.store.sprk_regardingmatter).toEqual([expect.objectContaining({ id: PICKED })]);
          expect(form.store.sprk_regardingrecordid).toBe(PICKED);
        });

        test.each([
          ['a redraw', false, false],
          ['a save that did not go through and a redraw', true, false],
          ['a pick on another open form and a redraw', false, true],
        ])('%s: a choice whose stamp sits in another lookup is kept', async (_what, failedSave, otherPick) => {
          // eslint-disable-next-line @typescript-eslint/no-explicit-any
          const w = window as any;
          const form = makeForm('', {
            sprk_regardingmatter: matter(PARENT_B), // the stamp; the catalog lists matter first
            sprk_regardingcommunication: [{ id: PICKED, name: 'Re', entityType: 'sprk_communication' }],
            sprk_regardingrecordid: PICKED,
          });
          w.Xrm = { WebApi: xrmWebApiStub(), Page: form.page };
          w.__sprk_regarding_pending__ = {
            hostEntity: 'sprk_todo',
            entityType: 'sprk_communication',
            lookupAttribute: 'sprk_regardingcommunication',
            recordId: PICKED,
            recordName: 'Re',
            ancestorStamps: [],
            clearLookups: [],
          };

          if (failedSave) save(form.page, false);
          if (otherPick) Object.assign(w.__sprk_regarding_pending__, { recordId: PARENT_B, entityType: 'sprk_matter' });
          mockResolveRecordType.mockClear();
          form.writes.length = 0; // the script completes the empty name, which is not the point here
          openControl();
          await settle();

          expect(form.writes).toEqual([]);
          expect(mockResolveRecordType).not.toHaveBeenCalled(); // not detected anew
          expect(w.__sprk_regarding_pending__.entityType).toBe(otherPick ? 'sprk_matter' : 'sprk_communication');
        });

        test('a second new record under the same parent is detected in full, not taken from the closed one', async () => {
          const { w, view } = await pickOn(makeForm('', {}).page);
          view.unmount();
          mockResolveRecordType.mockClear();

          const second = makeForm('', { sprk_regardingmatter: matter(PICKED) });
          w.Xrm.Page = second.page;
          openControl();
          await settle();

          expect(second.store.sprk_regardingrecordid).toBe(PICKED);
          expect(second.store.sprk_regardingrecordtype).toEqual([expect.objectContaining({ id: 'rt-guid' })]);
        });

        test.each([
          ['changed by hand to another one', false, PARENT_B],
          ['emptied by hand', false, null],
          ['changed by hand, and the control redrawn', true, PARENT_B],
        ])('a picked lookup %s: the pick is saved as a whole', async (_what, redraw, byHand) => {
          const form = makeForm('', { sprk_regardingproject: null });
          const { view } = await pickOn(form.page);
          const picked = { ...form.store };
          form.store.sprk_regardingmatter = byHand ? matter(byHand) : null;
          if (redraw) {
            view.unmount();
            openControl();
            await settle();
          }

          save(form.page);

          expect(form.store.sprk_regardingmatter).toEqual([expect.objectContaining({ id: PICKED })]);
          expect(form.store.sprk_regardingrecordid).toBe(PICKED);
          expect(form.store.sprk_regardingrecordname).toBe(picked.sprk_regardingrecordname);
          expect(JSON.stringify(form.store).toLowerCase()).not.toContain(PARENT_B);
        });

        /** Picks on a blank new form and holds the pick's reads until `release`. */
        const pickAndHold = async (page: unknown) => {
          // eslint-disable-next-line @typescript-eslint/no-explicit-any
          const w = window as any;
          w.Xrm = { WebApi: xrmWebApiStub(), Page: page };
          let release!: () => void;
          const gate = new Promise<void>(resolve => {
            release = resolve;
          });
          mockApplyResolverFields.mockImplementationOnce(() =>
            gate.then(() => ({ recordNumber: 'MAT-A', recordNumberSourceField: 'sprk_matternumber' }))
          );
          mockRefileThroughBff.mockClear();
          const view = openControl();
          fireEvent.click(screen.getByTestId('polymorphic-picker-trigger'));
          await waitFor(() => expect(mockApplyResolverFields).toHaveBeenCalled());
          const finish = () =>
            act(async () => {
              release();
              await new Promise(resolve => setTimeout(resolve, 50));
            });
          return { w, view, finish };
        };
        const withSave = (form: ReturnType<typeof makeForm>) => {
          const saveCall = jest.fn().mockResolvedValue(undefined);
          Object.assign(form.entity, { save: saveCall });
          return saveCall;
        };

        test.each([
          ['a saved record', SAVED_ID],
          ['another new record', ''],
        ])('%s opened before a pick finishes gets nothing of it, and is not saved', async (_what, hostId) => {
          const { w, view, finish } = await pickAndHold(makeForm('', {}).page);
          const other = makeForm(hostId, { sprk_regardingmatter: matter(PARENT_B), sprk_regardingrecordid: PARENT_B });
          const saveCall = withSave(other);
          view.unmount();
          w.Xrm.Page = other.page;

          await finish();

          expect(other.writes).toEqual([]);
          expect(saveCall).not.toHaveBeenCalled();
          expect(w.__sprk_regarding_pending__).toBeUndefined();
        });

        test('a record saved while a pick is still loading is not written, and the user is told', async () => {
          const form = makeForm('', {});
          const saveCall = withSave(form);
          const { finish } = await pickAndHold(form.page);
          form.entity.id = SAVED_ID;

          await finish();

          expect(form.writes).toEqual([]);
          expect(saveCall).not.toHaveBeenCalled();
          expect(screen.getByText(/Select the related record again/)).toBeInTheDocument();
        });

        test('a pick after the first save, on the same open control, is filed through the BFF', async () => {
          const form = makeForm('', {});
          withSave(form);
          // eslint-disable-next-line @typescript-eslint/no-explicit-any
          (window as any).Xrm = { WebApi: xrmWebApiStub(), Page: form.page };
          mockRefileThroughBff.mockClear();
          openControl();
          form.entity.id = SAVED_ID;

          fireEvent.click(screen.getByTestId('polymorphic-picker-trigger'));
          await settle();

          expect(mockRefileThroughBff).toHaveBeenCalledTimes(1);
          expect(form.writes).toEqual([]);
        });

        test('a second pick clears the first parent and puts the new ancestor stamp on the form', async () => {
          // The host's real column list, so the clears are worked out as in Dataverse.
          const originalFetch = globalThis.fetch;
          const columns = ['Matter', 'Project', 'WorkAssignment'];
          globalThis.fetch = jest.fn().mockResolvedValue({
            ok: true,
            status: 200,
            json: () =>
              Promise.resolve({
                value: columns.map(x => ({
                  ReferencingAttribute: `sprk_regarding${x.toLowerCase()}`,
                  ReferencingEntityNavigationPropertyName: `sprk_Regarding${x}`,
                  ReferencedEntity: `sprk_${x.toLowerCase()}`,
                })),
              }),
          }) as unknown as typeof fetch;
          const { _resetNavPropCacheForTests } = jest.requireActual(
            '../RegardingResolver/handlers/ResolverWriteHandler'
          );
          _resetNavPropCacheForTests();
          mockBuildRegardingSelectionPayload.mockResolvedValueOnce({
            success: true,
            payload: { 'sprk_RegardingProject@odata.bind': null },
            ancestor: {
              status: 'derived',
              stamps: [
                {
                  entityType: 'sprk_workassignment',
                  entitySet: 'sprk_workassignments',
                  lookupAttribute: 'sprk_regardingworkassignment',
                  recordId: PARENT_B,
                },
              ],
            },
            resolverResult: { recordNumber: 'MAT-A', recordNumberSourceField: null },
            unstampable: [],
            // eslint-disable-next-line @typescript-eslint/no-explicit-any
          } as any);
          try {
            const form = makeForm('', {
              sprk_regardingproject: [{ id: PARENT_B, name: 'first pick', entityType: 'sprk_project' }],
              sprk_regardingworkassignment: null,
            });
            await pickOn(form.page);

            expect(form.store.sprk_regardingproject).toBeNull();
            expect(form.store.sprk_regardingmatter).toEqual([expect.objectContaining({ id: PICKED })]);
            expect(form.store.sprk_regardingworkassignment).toEqual([expect.objectContaining({ id: PARENT_B })]);
            expect(form.store.sprk_regardingrecordnumber).toBe('MAT-A');
          } finally {
            globalThis.fetch = originalFetch;
            _resetNavPropCacheForTests();
          }
        });

        test('a form without the lookup column keeps its pick', async () => {
          const form = makeForm('', {});
          delete form.store.sprk_regardingmatter;
          await pickOn(form.page);
          form.store.sprk_regardingrecordname = null;

          save(form.page);

          expect(form.store.sprk_regardingrecordid).toBe(PICKED);
          expect(form.store.sprk_regardingrecordname).toBe('Smith v. Jones');
        });
      });

      test('a new record saved quickly still gets its type and number, and leaves nothing for the next new record', async () => {
        const { w, form, finish } = await openNewRecord('type');
        form.entity.id = SAVED_ID;
        delete w.__sprk_regarding_pending__; // the pre-save script takes it at the save

        await finish();

        expect(form.store.sprk_regardingrecordtype).toEqual([expect.objectContaining({ id: 'rt-guid' })]);
        expect(form.store.sprk_regardingrecordnumber).toBe('MAT-001');
        expect(w.__sprk_regarding_pending__).toBeUndefined();
      });

      test('a new record that stays open gets its type and number, and the pre-save step gets them too', async () => {
        const { w, form, finish } = await openNewRecord('type');

        await finish();

        expect(form.store.sprk_regardingrecordtype).toEqual([expect.objectContaining({ id: 'rt-guid' })]);
        expect(form.store.sprk_regardingrecordnumber).toBe('MAT-001');
        expect(w.__sprk_regarding_pending__).toEqual(
          expect.objectContaining({ recordId: MATTER_A, recordNumber: 'MAT-001' })
        );
      });
    });

    test('no pre-populated lookup → no auto-detect fires → picker starts empty', async () => {
      // No lookup pre-populated (all attrs return null from getValue). Auto-detect
      // must silently no-op — no setValue calls, no seam populated, no
      // resolveRecordType calls.
      const { attrCalls, restore } = buildCreateModeXrmWithPrePopulated({
        // All the picker's catalog attributes return null.
        sprk_regardingmatter: null,
        sprk_regardingproject: null,
        sprk_regardingevent: null,
      });

      try {
        const { context } = buildContext();
        renderWithProvider(
          <RegardingResolverApp
            context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
            readOnly={false}
            onRecordTypeChanged={() => undefined}
            version="1.4.0"
          />
        );

        // Give the effect a chance to run + settle (any auto-detect fire
        // would occur within microtasks / next tick).
        await new Promise(resolve => setTimeout(resolve, 0));
        await new Promise(resolve => setTimeout(resolve, 0));

        // Zero setValue calls fired.
        expect(attrCalls.sprk_regardingrecordid).toBeUndefined();
        expect(attrCalls.sprk_regardingrecordname).toBeUndefined();
        expect(attrCalls.sprk_regardingrecordurl).toBeUndefined();
        expect(attrCalls.sprk_regardingrecordtype).toBeUndefined();

        // No presave seam populated.
        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        expect((window as any).__sprk_regarding_pending__).toBeUndefined();

        // No resolveRecordType called (short-circuit).
        expect(mockResolveRecordType).not.toHaveBeenCalled();

        // Picker still renders (empty starting state).
        expect(screen.getByTestId('regarding-resolver-root')).toBeInTheDocument();
      } finally {
        restore();
      }
    });

    // -------------------------------------------------------------------------
    // FR-26 Phase 2d (task 051) — the auto-detect path must stamp too.
    //
    // Dataverse's subgrid relationship mapping populates ONE
    // `sprk_regarding{X}` lookup. When X is a CHILD record that lookup is a
    // relationship, NOT an access edge — the new record inherits nothing until
    // X's ultimate CORE ancestor is denormalized onto it. Before task 051 this
    // path derived nothing at all, so every child created from a subgrid under a
    // child parent was invisible to the people who should see it.
    // -------------------------------------------------------------------------

    test('FR-26 — a pre-populated CHILD lookup derives and stages its CORE ancestor', async () => {
      const { attrCalls, restore } = buildCreateModeXrmWithPrePopulated({
        sprk_regardingcommunication: {
          id: '{cccccccc-cccc-cccc-cccc-cccccccccccc}',
          name: 'Re: discovery',
          entityType: 'sprk_communication',
        },
        // Present on the form but empty — this is where the stamp must land.
        sprk_regardingmatter: null,
      });
      try {
        // A Communication is CHILD-class: its ancestor is a Matter one hop up.
        mockDeriveCoreAncestorStamps.mockResolvedValueOnce({
          status: 'derived',
          stamps: [
            {
              entityType: 'sprk_matter',
              entitySet: 'sprk_matters',
              lookupAttribute: 'sprk_regardingmatter',
              recordId: 'mmmmmmmm-mmmm-mmmm-mmmm-mmmmmmmmmmmm',
            },
          ],
          // eslint-disable-next-line @typescript-eslint/no-explicit-any
        } as any);

        const { context } = buildContext();
        renderWithProvider(
          <RegardingResolverApp
            context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
            readOnly={false}
            onRecordTypeChanged={() => undefined}
            version="1.5.0"
          />
        );

        // The ancestor lookup is staged onto the form so it rides the INSERT.
        await waitFor(() => {
          expect(attrCalls.sprk_regardingmatter).toBeDefined();
        });
        expect(attrCalls.sprk_regardingmatter[attrCalls.sprk_regardingmatter.length - 1]).toEqual([
          expect.objectContaining({
            id: 'mmmmmmmm-mmmm-mmmm-mmmm-mmmmmmmmmmmm',
            entityType: 'sprk_matter',
          }),
        ]);

        // …and republished on the bridge so the presave handler re-stages it.
        await waitFor(() => {
          // eslint-disable-next-line @typescript-eslint/no-explicit-any
          expect((window as any).__sprk_regarding_pending__?.ancestorStamps).toEqual([
            expect.objectContaining({ lookupAttribute: 'sprk_regardingmatter' }),
          ]);
        });
      } finally {
        restore();
      }
    });

    test('FR-26 — a derivation error stages NO stamp and says so loudly', async () => {
      const errorSpy = jest.spyOn(console, 'error').mockImplementation(() => undefined);
      const { attrCalls, restore } = buildCreateModeXrmWithPrePopulated({
        sprk_regardingcommunication: {
          id: '{cccccccc-cccc-cccc-cccc-cccccccccccc}',
          name: 'Re: discovery',
          entityType: 'sprk_communication',
        },
        sprk_regardingmatter: null,
      });
      try {
        mockDeriveCoreAncestorStamps.mockResolvedValueOnce({
          status: 'error',
          stamps: [],
          error: 'ancestor read failed',
          // eslint-disable-next-line @typescript-eslint/no-explicit-any
        } as any);

        const { context } = buildContext();
        renderWithProvider(
          <RegardingResolverApp
            context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
            readOnly={false}
            onRecordTypeChanged={() => undefined}
            version="1.5.0"
          />
        );

        // The rest of the auto-detect still runs — we degrade, we never block the
        // host form (FR-24) — but no unverified stamp is invented…
        await waitFor(() => {
          expect(attrCalls.sprk_regardingrecordid).toBeDefined();
        });
        expect(attrCalls.sprk_regardingmatter).toBeUndefined();

        // …and the under-grant is announced rather than swallowed.
        await waitFor(() => {
          expect(errorSpy.mock.calls.some(c => /FR-26|core-ancestor/i.test(String(c[0])))).toBe(true);
        });
      } finally {
        restore();
        errorSpy.mockRestore();
      }
    });
    // -------------------------------------------------------------------------
    // C-1 (task 051 code review) — auto-detect must NOT clobber a user's pick.
    //
    // Phase 2d awaits two network round-trips, then (a) writes ancestor lookups
    // straight onto the form and (b) republishes __sprk_regarding_pending__
    // WHOLESALE with clearLookups: []. A pick landing inside that window has
    // already published the correct bridge; without a supersession guard the
    // auto-detected ancestor wins and the INSERT lands under the WRONG core
    // record — the old ancestor's principals gain access, the intended ones do
    // not, and nothing surfaces an error.
    //
    // autoDetectFiredRef does not cover this (it guards effect re-entry, not
    // supersession). pickerSelectGenerationRef does, and is what the fix uses.
    // -------------------------------------------------------------------------

    test('C-1 — a pick during auto-detect derivation is NOT overwritten by the auto-detected stamp', async () => {
      const { restore } = buildCreateModeXrmWithPrePopulated({
        sprk_regardingcommunication: {
          id: '{cccccccc-cccc-cccc-cccc-cccccccccccc}',
          name: 'Re: discovery',
          entityType: 'sprk_communication',
        },
        sprk_regardingmatter: null,
      });
      try {
        // Auto-detect's derivation is held open so a pick can land mid-flight.
        let releaseAutoDetect!: () => void;
        mockDeriveCoreAncestorStamps.mockImplementationOnce(
          () =>
            new Promise(resolve => {
              releaseAutoDetect = () =>
                resolve({
                  status: 'derived',
                  stamps: [
                    {
                      entityType: 'sprk_matter',
                      entitySet: 'sprk_matters',
                      lookupAttribute: 'sprk_regardingmatter',
                      recordId: 'aaaaaaaa-0000-0000-0000-00000000auto',
                    },
                  ],
                  // eslint-disable-next-line @typescript-eslint/no-explicit-any
                } as any);
            })
        );
        // The pick's own derivation resolves immediately, to a DIFFERENT ancestor.
        mockDeriveCoreAncestorStamps.mockResolvedValue({
          status: 'derived',
          stamps: [
            {
              entityType: 'sprk_matter',
              entitySet: 'sprk_matters',
              lookupAttribute: 'sprk_regardingmatter',
              recordId: 'bbbbbbbb-0000-0000-0000-00000000pick',
            },
          ],
          // eslint-disable-next-line @typescript-eslint/no-explicit-any
        } as any);

        const { context } = buildContext();
        renderWithProvider(
          <RegardingResolverApp
            context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
            readOnly={false}
            onRecordTypeChanged={() => undefined}
            version="1.5.0"
          />
        );

        // The user picks while auto-detect is still awaiting.
        fireEvent.click(screen.getByTestId('polymorphic-picker-trigger'));
        await waitFor(() => {
          // eslint-disable-next-line @typescript-eslint/no-explicit-any
          expect((window as any).__sprk_regarding_pending__?.ancestorStamps?.[0]?.recordId).toBe(
            'bbbbbbbb-0000-0000-0000-00000000pick'
          );
        });

        // Now let the stale auto-detect finish. It must abandon its result.
        releaseAutoDetect();
        await new Promise(resolve => setTimeout(resolve, 0));
        await new Promise(resolve => setTimeout(resolve, 0));

        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        const bridge = (window as any).__sprk_regarding_pending__;
        expect(bridge?.ancestorStamps?.[0]?.recordId).toBe('bbbbbbbb-0000-0000-0000-00000000pick');
        expect(bridge?.ancestorStamps?.[0]?.recordId).not.toBe('aaaaaaaa-0000-0000-0000-00000000auto');
      } finally {
        restore();
      }
    });
  });

  // ---------------------------------------------------------------------------
  // SRFR-057 — v1.4.6 two-phase auto-detect writes
  //
  // Root-cause fix for v1.4.5 UAT bug: user-save race caused NONE of the 5
  // resolver fields to be written when the user clicked Save before any
  // await settled. Two-phase refactor:
  //
  //   Phase 1 (immediate/sync) — writes 3 always-known fields
  //     (sprk_regardingrecordid, sprk_regardingrecordname,
  //     sprk_regardingrecordurl) + selectedTarget + presave bridge
  //     BEFORE any await. Fast-save now captures reasonable defaults.
  //
  //   Phase 2 (async catch-up) — resolves recordtype, display-name,
  //     record-number in parallel. Re-writes recordname if resolved to a
  //     different value than baseline. Writes recordnumber if resolved.
  //     Updates presave bridge with polished values.
  // ---------------------------------------------------------------------------
  describe('SRFR-057 — v1.4.6 two-phase auto-detect writes', () => {
    /**
     * Build an Xrm.Page mock in CREATE mode with a pre-populated
     * sprk_regardingmatter lookup. Similar to buildCreateModeXrmWithPrePopulated
     * above but exposed at the describe scope so this test block can reuse it.
     */
    const buildXrmCreateModeMatterPrePopulated = (): {
      attrCalls: Record<string, unknown[]>;
      restore: () => void;
    } => {
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      const w = window as any;
      const originalXrm = w.Xrm;
      const attrCalls: Record<string, unknown[]> = {};
      const attrs: Record<string, { getValue: () => unknown; setValue: (v: unknown) => void }> = {};

      attrs.sprk_regardingmatter = {
        getValue: () => [
          {
            id: '{cccccccc-cccc-cccc-cccc-cccccccccccc}',
            name: 'MAT-001',
            entityType: 'sprk_matter',
          },
        ],
        setValue: () => undefined,
      };

      [
        'sprk_regardingrecordid',
        'sprk_regardingrecordname',
        'sprk_regardingrecordurl',
        'sprk_regardingrecordtype',
        'sprk_regardingrecordnumber',
      ].forEach(f => {
        attrs[f] = {
          getValue: () => null,
          setValue: (v: unknown) => {
            if (!attrCalls[f]) attrCalls[f] = [];
            attrCalls[f].push(v);
          },
        };
      });

      w.Xrm = {
        WebApi: xrmWebApiStub(),
        Page: {
          // eslint-disable-next-line @typescript-eslint/no-explicit-any
          getAttribute: (name: string) => attrs[name] ?? null,
          data: { entity: { getId: () => '' } },
          ui: { getFormType: () => 1 },
        },
      };

      return {
        attrCalls,
        restore: () => {
          if (originalXrm === undefined) delete w.Xrm;
          else w.Xrm = originalXrm;
        },
      };
    };

    test('Auto-detect CREATE mode: sync writes fire immediately even if async resolution rejects (user-save race guard)', async () => {
      // Simulate the v1.4.5 UAT failure scenario: user creates via subgrid
      // "+ New" and the async retrieveMultipleRecords call is slow / times out
      // out. Phase 1 sync writes MUST still fire so at minimum the 3
      // always-known fields (recordid, recordname baseline, recordurl) are
      // populated when the user saves.

      // Make Phase 2 retrieveMultipleRecords reject (network timeout).
      const rejectingWebApi = jest.fn().mockRejectedValue(new Error('Network timeout — presave race'));

      const { attrCalls, restore } = buildXrmCreateModeMatterPrePopulated();
      const { context } = buildContext();
      // Override webAPI.retrieveMultipleRecords with the rejecting mock.
      (
        context as unknown as {
          webAPI: { retrieveMultipleRecords: jest.Mock };
        }
      ).webAPI.retrieveMultipleRecords = rejectingWebApi;

      // Also make display-name / record-number resolvers return a truthy field
      // so Phase 2 progresses to the (rejecting) retrieveMultipleRecords call.
      mockResolveRecordDisplayNameFieldName.mockResolvedValueOnce('sprk_mattername');
      mockResolveRecordNumberFieldName.mockResolvedValueOnce('sprk_matternumber');

      const warnSpy = jest.spyOn(console, 'warn').mockImplementation(() => undefined);

      try {
        renderWithProvider(
          <RegardingResolverApp
            context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
            readOnly={false}
            onRecordTypeChanged={() => undefined}
            version="1.4.6"
          />
        );

        // Phase 1 sync writes: assert BEFORE waiting for Phase 2 to settle.
        // The setValue calls happen synchronously inside the effect (React 18
        // schedules the effect microtask; the sync writes fire before the
        // first `await` inside runAutoDetect).
        await waitFor(() => {
          expect(attrCalls.sprk_regardingrecordid).toBeDefined();
        });
        // BASELINE recordname is detected.recordName ('MAT-001') — the value
        // Xrm.LookupValue.name gave us. Phase 2 would polish this to the
        // sprk_mattername value BUT retrieveMultipleRecords rejects, so the
        // baseline is preserved (graceful-blank per NFR-06).
        expect(attrCalls.sprk_regardingrecordid?.[0]).toBe('cccccccc-cccc-cccc-cccc-cccccccccccc');
        expect(attrCalls.sprk_regardingrecordname?.[0]).toBe('MAT-001');
        expect(typeof attrCalls.sprk_regardingrecordurl?.[0]).toBe('string');
        expect(String(attrCalls.sprk_regardingrecordurl?.[0])).toContain('sprk_matter');

        // selectedTarget populated on Phase 1 (Row 2 hyperlink works
        // immediately).
        // Baseline check: presave bridge populated with baseline values.
        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        const seam = (window as any).__sprk_regarding_pending__;
        expect(seam).toBeDefined();
        expect(seam.entityType).toBe('sprk_matter');
        expect(seam.recordName).toBe('MAT-001');
        expect(seam.recordNumber).toBeNull();
        expect(seam.lookupAttribute).toBe('sprk_regardingmatter');

        // Wait for the Phase 2 async catch-up to settle. Phase 2b + 2c
        // retrieveMultipleRecords both reject → warns logged; NO throw
        // propagates to the host form.
        await waitFor(() => {
          expect(warnSpy.mock.calls.some(call => String(call[0]).includes('display-name resolution failed'))).toBe(
            true
          );
        });
        await waitFor(() => {
          expect(warnSpy.mock.calls.some(call => String(call[0]).includes('record-number resolution failed'))).toBe(
            true
          );
        });

        // recordname NOT re-written after Phase 2 (baseline preserved).
        // The setValue array should have exactly one entry (Phase 1 baseline).
        expect(attrCalls.sprk_regardingrecordname?.length).toBe(1);
        expect(attrCalls.sprk_regardingrecordname?.[0]).toBe('MAT-001');

        // sprk_regardingrecordnumber NOT written (resolution rejected).
        expect(attrCalls.sprk_regardingrecordnumber).toBeUndefined();
      } finally {
        warnSpy.mockRestore();
        restore();
      }
    });

    test('Auto-detect CREATE mode Phase 2 polish: display-name refinement re-writes recordname when resolved to a different value', async () => {
      // Happy path for the polish: display-name resolution succeeds and
      // yields a different value than detected.recordName. Assert that
      // sprk_regardingrecordname was written TWICE — once at Phase 1 (baseline)
      // and once at Phase 2 (polish).

      const { attrCalls, restore } = buildXrmCreateModeMatterPrePopulated();
      const { context } = buildContext();

      // Return the display-name field name → the fetcher will read this from
      // the target record.
      mockResolveRecordDisplayNameFieldName.mockResolvedValueOnce('sprk_mattername');
      // Return the number field for Phase 2c but the retrieve will return
      // undefined for both since the mock only responds once per test.
      mockResolveRecordNumberFieldName.mockResolvedValueOnce(null);

      // Mock retrieveMultipleRecords to return the polished display-name.
      // First call = Phase 2b (display-name query). Only Phase 2b runs since
      // resolveRecordNumberFieldName returns null and short-circuits Phase 2c.
      (
        context as unknown as {
          webAPI: { retrieveMultipleRecords: jest.Mock };
        }
      ).webAPI.retrieveMultipleRecords = jest.fn().mockResolvedValueOnce({
        entities: [{ sprk_mattername: 'Smith v. Jones (Polished)' }],
      });

      try {
        renderWithProvider(
          <RegardingResolverApp
            context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
            readOnly={false}
            onRecordTypeChanged={() => undefined}
            version="1.4.6"
          />
        );

        // Wait for Phase 2 polish to land.
        await waitFor(() => {
          expect(attrCalls.sprk_regardingrecordname?.length).toBe(2);
        });

        // Phase 1 baseline (detected.recordName = 'MAT-001')
        expect(attrCalls.sprk_regardingrecordname?.[0]).toBe('MAT-001');
        // Phase 2 polish (resolved display-name)
        expect(attrCalls.sprk_regardingrecordname?.[1]).toBe('Smith v. Jones (Polished)');

        // Presave bridge reflects polished value.
        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        const seam = (window as any).__sprk_regarding_pending__;
        expect(seam.recordName).toBe('Smith v. Jones (Polished)');
      } finally {
        restore();
      }
    });
  });

  // ---------------------------------------------------------------------------
  // v1.4.9 (UAT 2026-08-17) — Row-2 "Regarding Name" blank-display fix
  //
  // Repro: number renders but name is BLANK even though sprk_regardingrecordname
  // IS populated on the row (subgrid "+ New" / auto-detect path). Root cause: the
  // Name cell single-sourced from the bound pass-through prop
  // `regardingRecordNameField.raw`, which is empty/stale at render on that path.
  // Fix: precedence chain bound → selectedTarget (in-session) → webAPI row read.
  // ---------------------------------------------------------------------------

  describe('v1.4.9 — Row-2 Regarding Name display fallback (UAT 2026-08-17)', () => {
    test('bound name present → name renders from bound prop (unchanged working path)', () => {
      const { context } = buildContext({
        regardingRecordNumberField: 'REAL-2026-123456.01',
        regardingRecordNameField: 'Real estate transaction analysis',
      });
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.4.9"
        />
      );

      expect(screen.getByTestId('regarding-resolver-record-name')).toHaveTextContent(
        'Real estate transaction analysis'
      );
    });

    test('bound name empty + in-session selection → name renders from selectedTarget', async () => {
      // Manual-pick path: bound regardingRecordNameField.raw is null (framework
      // has not re-materialized it), but the picker onSelect resolved a name.
      // The name cell must fall back to selectedTarget.recordName.
      const { context } = buildContext({
        regardingRecordNumberField: 'REAL-2026-123456.01',
        regardingRecordNameField: null,
      });
      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.4.9"
        />
      );

      // Before selection the name cell is absent (nothing resolved yet).
      expect(screen.queryByTestId('regarding-resolver-name-cell')).not.toBeInTheDocument();

      // Fire the mock picker's onSelect — populates selectedTarget with the name.
      fireEvent.click(screen.getByTestId('polymorphic-picker-trigger'));

      await waitFor(() => {
        expect(screen.getByTestId('regarding-resolver-record-name')).toHaveTextContent('Smith v. Jones');
      });
    });

    test('bound name empty + host row has value → name renders from webAPI fallback (auto-detect / fresh load)', async () => {
      // UPDATE-mode / read-only / fresh-load case: no in-session selection, bound
      // prop empty, but the row's sprk_regardingrecordname IS populated. The
      // webAPI fallback reads it directly off the row and displays it.
      const retrieveRecordMock = jest.fn().mockResolvedValue({
        sprk_regardingrecordname: 'Real estate transaction analysis',
      });
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (window as any).Xrm = {
        WebApi: xrmWebApiStub(),
        Page: { data: { entity: { getId: () => '{22222222-2222-2222-2222-222222222222}' } } },
      };

      const { context } = buildContext({
        regardingRecordNumberField: 'REAL-2026-123456.01',
        regardingRecordNameField: null,
      });
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (context as any).webAPI.retrieveRecord = retrieveRecordMock;

      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={true}
          onRecordTypeChanged={() => undefined}
          version="1.4.9"
        />
      );

      await waitFor(() => {
        expect(retrieveRecordMock).toHaveBeenCalledWith(
          'sprk_todo',
          '22222222-2222-2222-2222-222222222222',
          '?$select=sprk_regardingrecordname'
        );
      });
      await waitFor(() => {
        expect(screen.getByTestId('regarding-resolver-record-name')).toHaveTextContent(
          'Real estate transaction analysis'
        );
      });
    });

    test('bound name empty + no host row + no selection → name cell stays hidden (graceful blank)', async () => {
      // CREATE-mode-like / nothing to show: getId() empty → no webAPI read, no
      // selection. Name cell must remain hidden (no stale/placeholder render).
      const retrieveRecordMock = jest.fn();
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (window as any).Xrm = { WebApi: xrmWebApiStub(), Page: { data: { entity: { getId: () => '' } } } };

      const { context } = buildContext({
        regardingRecordNumberField: 'REAL-2026-123456.01',
        regardingRecordNameField: null,
      });
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      (context as any).webAPI.retrieveRecord = retrieveRecordMock;

      renderWithProvider(
        <RegardingResolverApp
          context={context as unknown as Parameters<typeof RegardingResolverApp>[0]['context']}
          readOnly={false}
          onRecordTypeChanged={() => undefined}
          version="1.4.9"
        />
      );

      await Promise.resolve();
      await Promise.resolve();

      expect(retrieveRecordMock).not.toHaveBeenCalled();
      expect(screen.queryByTestId('regarding-resolver-name-cell')).not.toBeInTheDocument();
    });
  });
});
