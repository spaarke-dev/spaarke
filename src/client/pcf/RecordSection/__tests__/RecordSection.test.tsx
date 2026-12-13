/**
 * RecordSection control (ebilling-r1 task 200) — behaviour tests.
 *
 * Contract under test (projects/ebilling-r1/notes/200-record-section-pcf.md):
 *  - read-only cells from layoutJson: labels (layout, else metadata, else the
 *    logical name), percent ("%"), currency (symbol from the formatted value),
 *    timeline (chart rows; "No timeline" when empty or malformed);
 *  - an invalid layout shows one plain sentence and logs the details;
 *  - collapse: title button, aria-expanded, stored per user / table / instance,
 *    restored on remount, storage failure falls back to `initiallyCollapsed`;
 *  - refresh: POST of the configured route through `authenticatedFetch`; 2xx
 *    re-reads the values and refreshes the form data; 403 and other failures
 *    show plain text and leave the values; disabled while the form is dirty;
 *    no button without `refreshApiPath`; subgrid row-count change → debounced
 *    POST, detached on unmount;
 *  - slot toggles: showAiSummary / showTodos / showNotepad = false hide slots.
 *
 * The table is a NON-finance table (sprk_project with made-up fields): the
 * control works from layoutJson alone, with no table names in its code.
 */

import * as React from 'react';
import * as fs from 'fs';
import * as path from 'path';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';

// ── Module mocks (before importing the control) ─────────────────────────────

const mockRetrieveEntityMetadata = jest.fn();
jest.mock('@spaarke/ui-components/dist/services/XrmDataverseClient', () => ({
  XrmDataverseClient: class {
    retrieveEntityMetadata(entityName: string, attributes?: string[]): Promise<unknown> {
      return mockRetrieveEntityMetadata(entityName, attributes);
    }
  },
}));

class MockApiError extends Error {
  constructor(public status: number) {
    super(`HTTP ${status}`);
  }
}
const mockAuthenticatedFetch = jest.fn();
const mockInitAuth = jest.fn();
jest.mock('@spaarke/auth', () => ({
  authenticatedFetch: (...args: unknown[]) => mockAuthenticatedFetch(...args),
  initAuth: (...args: unknown[]) => mockInitAuth(...args),
  isValidTenant: (t: unknown) => typeof t === 'string' && t.length > 0,
  isApiError: (e: unknown) => e instanceof MockApiError,
}));

jest.mock('../../shared/utils/environmentVariables', () => ({
  getApiBaseUrl: jest.fn(() => Promise.resolve('https://bff.example.test')),
  resolveSignInIdentity: jest.fn(() =>
    Promise.resolve({ tenantId: 'tenant-1', clientAppId: 'client-1', bffAppId: 'bff-1' })
  ),
}));

import { RecordSectionHost } from '../control/RecordSectionHost';
import type { IRecordSectionOptions } from '../control/RecordSectionHost';
import { SECTION_LOAD_FAILED_TEXT, composeSectionToolbar } from '../control/RecordSectionView';
import { useSectionRefresh } from '../control/useRecordSection';
import { currencySymbolFrom } from '../control/SectionFieldCell';
import { SECTION_NOT_CONFIGURED_TEXT } from '../control/recordSectionConfig';
import { resetSectionAuthForTests } from '../control/authInit';
import { resolveSectionEntityContext } from '../control/entityContext';
import { CONTROL_VERSION } from '../control/version';
import { TIMELINE_STACK_COLORS, buildTimelineModel } from '../control/TimelineFieldCell';

interface IRecordSectionHostPropsLike {
  section?: { reloadOnChange?: number | null };
}
import {
  REFRESH_DIRTY_TOOLTIP,
  REFRESH_FAILED_MESSAGE,
  REFRESH_TIMEOUT_MS,
  REFRESH_FORBIDDEN_MESSAGE,
  buildCollapseStorageKey,
  buildRefreshPath,
  isSafeRefreshPath,
  parseEntityPathMap,
  parseSubgridNames,
  toReloadStamp,
} from '../control/sectionOptions';
import { RecordSection } from '../control/index';

// ── Fixtures ────────────────────────────────────────────────────────────────

const ENTITY = 'sprk_project';
const RECORD_ID = '11111111-2222-3333-4444-555555555555';
const USER_ID = '{AAAAAAAA-0000-0000-0000-000000000001}';
const FORMATTED = '@OData.Community.Display.V1.FormattedValue';

const ENTITY_METADATA = {
  primaryIdAttribute: 'sprk_projectid',
  primaryNameAttribute: 'sprk_projectnumber',
  attributes: {
    sprk_projectnumber: { attributeType: 'String', displayName: 'Project Number' },
    sprk_completion: { attributeType: 'Decimal', displayName: 'Completion' },
    sprk_budget: { attributeType: 'Money', displayName: 'Budget' },
    sprk_history: { attributeType: 'Memo', displayName: 'History' },
  },
};

const LAYOUT = JSON.stringify({
  _version: '1.0',
  title: 'Progress',
  columns: 3,
  fields: [
    { name: 'sprk_projectnumber' },
    { name: 'sprk_completion', label: 'Done', renderer: 'percent' },
    { name: 'sprk_budget' },
    { name: 'sprk_history', renderer: 'timeline', span: 3, timeline: { labelKey: 'week', valueKey: 'hours' } },
  ],
});

const HISTORY = JSON.stringify([
  { week: 'W1', hours: 4 },
  { week: 'W2', hours: 7.5 },
]);

let record: Record<string, unknown>;
let retrieveRecord: jest.Mock;
let setValue: jest.Mock;
let formDirty: boolean;
let formRefresh: jest.Mock;
let subgrids: Record<string, { count: number; handlers: Array<() => void>; removeOnLoad: jest.Mock }>;

function installXrm(): void {
  retrieveRecord = jest.fn(() => Promise.resolve({ ...record }));
  setValue = jest.fn();
  formRefresh = jest.fn(() => Promise.resolve());
  (window as unknown as { Xrm: unknown }).Xrm = {
    WebApi: { retrieveRecord, retrieveMultipleRecords: jest.fn(() => Promise.resolve({ entities: [] })) },
    Navigation: { navigateTo: jest.fn(() => Promise.resolve()) },
    Utility: { getGlobalContext: () => ({ getClientUrl: () => 'https://org.example.test' }) },
    Page: {
      getAttribute: () => ({ setValue, getIsDirty: () => false }),
      getControl: (n: string) => {
        const grid = subgrids[n];
        if (!grid) return null;
        return {
          getGrid: () => ({ getTotalRecordCount: () => grid.count }),
          addOnLoad: (h: () => void) => grid.handlers.push(h),
          removeOnLoad: grid.removeOnLoad,
        };
      },
      data: { entity: { getIsDirty: () => formDirty }, refresh: formRefresh },
    },
  };
}

const webApi = {} as ComponentFramework.WebApi;

/** Let the auth bootstrap and POST promise chain run (fake timers do not). */
async function flushMicrotasks(): Promise<void> {
  for (let i = 0; i < 20; i += 1) await Promise.resolve();
}

function deferred<T>(): { promise: Promise<T>; resolve: (v: T) => void; reject: (e: unknown) => void } {
  let resolve!: (v: T) => void;
  let reject!: (e: unknown) => void;
  const promise = new Promise<T>((res, rej) => {
    resolve = res;
    reject = rej;
  });
  return { promise, resolve, reject };
}

function renderHost(section?: IRecordSectionOptions, layoutJson: string | null = LAYOUT) {
  return render(
    <RecordSectionHost
      entityName={ENTITY}
      recordId={RECORD_ID}
      layoutJson={layoutJson}
      section={section}
      userId={USER_ID}
      webApi={webApi}
    />
  );
}

const REFRESH: IRecordSectionOptions = {
  refreshApiPath: '/api/finance/{entityPath}/{entityId}/recalculate',
  refreshEntityPathMap: '{"sprk_project":"projects"}',
};

beforeEach(() => {
  record = {
    sprk_projectnumber: 'PRJ-0001',
    sprk_completion: 12.5,
    sprk_budget: 12500,
    [`sprk_budget${FORMATTED}`]: '€12,500.00',
    sprk_history: HISTORY,
  };
  formDirty = false;
  subgrids = {};
  mockRetrieveEntityMetadata.mockReset();
  mockRetrieveEntityMetadata.mockResolvedValue(ENTITY_METADATA);
  mockAuthenticatedFetch.mockReset();
  mockInitAuth.mockReset();
  mockInitAuth.mockResolvedValue(undefined);
  resetSectionAuthForTests();
  window.localStorage.clear();
  installXrm();
});

afterEach(() => {
  delete (window as unknown as { Xrm?: unknown }).Xrm;
  jest.restoreAllMocks();
  jest.useRealTimers();
});

// ── Cells ───────────────────────────────────────────────────────────────────

describe('cells', () => {
  it('labels come from the layout, else the attribute display name', async () => {
    renderHost(undefined);
    await screen.findByText('PRJ-0001');
    expect(screen.getByText('Project Number')).toBeInTheDocument();
    expect(screen.getByText('Done')).toBeInTheDocument();
    expect(screen.queryByText('Completion')).toBeNull();
    expect(screen.getByText('Budget')).toBeInTheDocument();
    expect(screen.getByText('History')).toBeInTheDocument();
  });

  it('a label falls back to the logical name when metadata cannot be read', async () => {
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    mockRetrieveEntityMetadata.mockRejectedValue(new Error('no metadata'));
    renderHost(undefined);
    await screen.findByText('PRJ-0001');
    expect(screen.getByText('sprk_projectnumber')).toBeInTheDocument();
    expect(screen.getByText('Done')).toBeInTheDocument();
  });

  it('percent shows the stored value with a % suffix, read-only', async () => {
    renderHost(undefined);
    const value = await screen.findByText('12.50%');
    expect(value.closest('[data-testid="record-header-number-field"]')).toHaveAttribute('data-editable', 'false');
  });

  it('currency is derived from a Money attribute, with the record currency symbol, read-only', async () => {
    renderHost(undefined);
    const value = await screen.findByText('€12,500.00');
    expect(value.closest('[data-testid="record-header-number-field"]')).toHaveAttribute('data-editable', 'false');
  });

  it('currencySymbolFrom reads the symbol on either side, including negative amounts', () => {
    expect(currencySymbolFrom('$12,500.00')).toBe('$');
    expect(currencySymbolFrom('-$5.00')).toBe('$');
    expect(currencySymbolFrom('($5.00)')).toBe('$');
    expect(currencySymbolFrom('12.500,00 €')).toBe('€');
    expect(currencySymbolFrom('-12.500,00 €')).toBe('€');
    expect(currencySymbolFrom("CHF 1'000.00")).toBe('CHF');
    expect(currencySymbolFrom('12.00')).toBeUndefined();
    expect(currencySymbolFrom(undefined)).toBeUndefined();
  });

  it('hands the chart one row per timeline entry, using the configured keys', async () => {
    renderHost(undefined);
    await screen.findByTestId('visuals-bar-chart');
    const bars = screen.getAllByTestId('visuals-bar');
    expect(bars.map(b => [b.getAttribute('data-label'), b.getAttribute('data-value')])).toEqual([
      ['W1', '4'],
      ['W2', '7.5'],
    ]);
    expect(screen.queryByText(HISTORY)).toBeNull();
  });

  it('wraps the timeline chart in the v9 chart theme bridge', async () => {
    renderHost(undefined);
    const chart = await screen.findByTestId('visuals-bar-chart');
    expect(chart.closest('[data-testid="visuals-chart-theme-bridge"]')).not.toBeNull();
  });

  it.each([
    ['malformed JSON', '{oops'],
    ['an empty value', null],
    ['rows of the wrong shape', '[{"month":"2026-10","spend":1}]'],
  ])('shows "No timeline" for %s, never raw JSON', async (_name, stored) => {
    record.sprk_history = stored;
    renderHost(undefined);
    expect(await screen.findByText('No timeline')).toBeInTheDocument();
    expect(screen.queryByTestId('visuals-bar-chart')).toBeNull();
    if (typeof stored === 'string') expect(screen.queryByText(stored)).toBeNull();
  });

  it('reads only the layout fields and never writes to the form', async () => {
    renderHost(undefined);
    await screen.findByText('PRJ-0001');
    expect(retrieveRecord).toHaveBeenCalledWith(
      ENTITY,
      RECORD_ID,
      '?$select=sprk_projectnumber,sprk_completion,sprk_budget,sprk_history'
    );
    expect(setValue).not.toHaveBeenCalled();
  });

  it('shows the version footer', async () => {
    renderHost(undefined);
    expect(await screen.findByTestId('record-section-version')).toHaveTextContent(`v${CONTROL_VERSION}`);
    expect(CONTROL_VERSION).toBe('1.0.4');
  });

  it('a failed values read shows one plain line, not rows of dashes', async () => {
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    jest.spyOn(console, 'error').mockImplementation(() => undefined);
    retrieveRecord.mockImplementation(() => Promise.reject(new Error('HTTP 500 Internal Server Error')));
    renderHost(undefined);
    expect(await screen.findByTestId('record-section-load-failed')).toHaveTextContent(SECTION_LOAD_FAILED_TEXT);
    expect(SECTION_LOAD_FAILED_TEXT).toBe('The figures could not be loaded.');
    expect(screen.queryByText('—')).toBeNull();
    expect(screen.queryByText('Project Number')).toBeNull();
    expect(screen.queryByText(/500|Internal/)).toBeNull();
  });
});

// ── Invalid layout ──────────────────────────────────────────────────────────

describe('invalid layout', () => {
  it.each([
    ['blank', null],
    ['malformed', '{oops'],
    ['wrong version', JSON.stringify({ _version: '2.0', fields: [{ name: 'sprk_projectnumber' }] })],
  ])('%s: one plain sentence, details only in the console, no record read', async (_name, layout) => {
    const error = jest.spyOn(console, 'error').mockImplementation(() => undefined);
    renderHost(undefined, layout);
    expect(await screen.findByTestId('record-section-not-configured')).toHaveTextContent(SECTION_NOT_CONFIGURED_TEXT);
    expect(error).toHaveBeenCalledWith('[RecordSection] layoutJson is not valid:', expect.any(Array));
    expect(retrieveRecord).not.toHaveBeenCalled();
  });

  it('an unknown renderer still shows the field, with the attribute-type renderer', async () => {
    const warn = jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    renderHost(
      undefined,
      JSON.stringify({ _version: '1.0', fields: [{ name: 'sprk_completion', renderer: 'gauge' }] })
    );
    expect(await screen.findByText('12.50')).toBeInTheDocument();
    expect(screen.queryByTestId('record-section-not-configured')).toBeNull();
    expect(warn).toHaveBeenCalledWith('[RecordSection] layoutJson:', [expect.stringMatching(/gauge/)]);
  });
});

// ── Default toolbar ─────────────────────────────────────────────────────────

describe('default toolbar (no section properties)', () => {
  it('no collapse button, no Refresh slot, the to-do and Notepad slots, and never starts auth', async () => {
    renderHost(undefined);
    expect(await screen.findByText('PRJ-0001')).toBeInTheDocument();

    const title = screen.getByTestId('header-toolbar-title');
    expect(title).toHaveTextContent('Progress');
    expect(title.querySelector('button')).toBeNull();
    expect(screen.queryByTestId('header-toolbar-collapse')).toBeNull();
    expect(screen.queryByTestId('header-toolbar-slot-refresh')).toBeNull();
    expect(screen.getByTestId('header-toolbar-slot-checkmark')).toBeInTheDocument();
    expect(screen.getByTestId('header-toolbar-slot-annotation')).toBeInTheDocument();
    expect(mockInitAuth).not.toHaveBeenCalled();
    expect(mockAuthenticatedFetch).not.toHaveBeenCalled();
  });

  it('composeSectionToolbar returns the toolbar props untouched without refresh or collapse', () => {
    const base = { title: 'T', iconSlots: [] };
    expect(composeSectionToolbar(base, null, null, 'id')).toBe(base);
    expect(composeSectionToolbar(base, undefined, undefined, 'id')).toBe(base);
  });
});

// ── Slot toggles ────────────────────────────────────────────────────────────

describe('toolbar slot toggles', () => {
  it('showTodos and showNotepad false remove those slots', async () => {
    renderHost({ showTodos: false, showNotepad: false });
    await screen.findByText('PRJ-0001');
    expect(screen.queryByTestId('header-toolbar-slot-checkmark')).toBeNull();
    expect(screen.queryByTestId('header-toolbar-slot-annotation')).toBeNull();
  });

  it('the AI summary shows only when the column exists, and showAiSummary false hides it', async () => {
    const { unmount: unmountNoColumn } = renderHost(undefined);
    await screen.findByText('PRJ-0001');
    expect(screen.queryByRole('button', { name: 'View AI summary' })).toBeNull();
    unmountNoColumn();

    mockRetrieveEntityMetadata.mockResolvedValue({
      ...ENTITY_METADATA,
      attributes: { ...ENTITY_METADATA.attributes, sprk_recordsummary: { attributeType: 'Memo' } },
    });
    const { unmount } = renderHost(undefined);
    expect(await screen.findByRole('button', { name: 'View AI summary' })).toBeInTheDocument();
    unmount();

    renderHost({ showAiSummary: false });
    await screen.findByText('PRJ-0001');
    expect(screen.queryByRole('button', { name: 'View AI summary' })).toBeNull();
  });
});

// ── Collapse ────────────────────────────────────────────────────────────────

describe('collapse', () => {
  const storageKey = buildCollapseStorageKey(USER_ID, ENTITY, 'Progress');

  it('the title toggles the body; aria-expanded follows; the toolbar stays', async () => {
    renderHost({ collapsible: true });
    await screen.findByText('PRJ-0001');
    const toggle = screen.getByTestId('header-toolbar-collapse');
    expect(toggle).toHaveAttribute('aria-expanded', 'true');
    const body = screen.getByTestId('record-header-shell-body');
    expect(toggle).toHaveAttribute('aria-controls', body.id);

    fireEvent.click(toggle);
    expect(toggle).toHaveAttribute('aria-expanded', 'false');
    expect(screen.getByTestId('record-header-shell-body')).toHaveAttribute('hidden');
    expect(screen.queryByText('PRJ-0001')).toBeNull();
    expect(screen.getByTestId('header-toolbar-slot-annotation')).toBeInTheDocument();
  });

  it('the version footer shows only when expanded, so it never sits over the collapsed toolbar', async () => {
    renderHost({ collapsible: true });
    await screen.findByText('PRJ-0001');
    expect(screen.getByTestId('record-section-version')).toHaveTextContent(`v${CONTROL_VERSION}`);
    fireEvent.click(screen.getByTestId('header-toolbar-collapse'));
    expect(screen.queryByTestId('record-section-version')).toBeNull();
    fireEvent.click(screen.getByTestId('header-toolbar-collapse'));
    expect(screen.getByTestId('record-section-version')).toBeInTheDocument();
  });

  it('remembers the choice per user, table and instance across a remount', async () => {
    const { unmount } = renderHost({ collapsible: true });
    await screen.findByText('PRJ-0001');
    fireEvent.click(screen.getByTestId('header-toolbar-collapse'));
    expect(storageKey).toBe(
      'spaarke.recordSection.collapsed.aaaaaaaa-0000-0000-0000-000000000001.sprk_project.Progress'
    );
    expect(window.localStorage.getItem(storageKey)).toBe('true');
    unmount();

    renderHost({ collapsible: true });
    expect(await screen.findByTestId('header-toolbar-collapse')).toHaveAttribute('aria-expanded', 'false');
    expect(window.localStorage.getItem(buildCollapseStorageKey(USER_ID, ENTITY, 'Other'))).toBeNull();
  });

  it('uses sectionKey as the instance part of the key', async () => {
    renderHost({ collapsible: true, sectionKey: 'fin' });
    fireEvent.click(await screen.findByTestId('header-toolbar-collapse'));
    expect(window.localStorage.getItem(buildCollapseStorageKey(USER_ID, ENTITY, 'fin'))).toBe('true');
  });

  it('starts collapsed with initiallyCollapsed and nothing stored', async () => {
    renderHost({ collapsible: true, initiallyCollapsed: true });
    expect(await screen.findByTestId('header-toolbar-collapse')).toHaveAttribute('aria-expanded', 'false');
  });

  it('falls back to initiallyCollapsed when storage throws, and still toggles', async () => {
    jest.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
      throw new Error('SecurityError');
    });
    jest.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('QuotaExceededError');
    });
    renderHost({ collapsible: true, initiallyCollapsed: true });
    const toggle = await screen.findByTestId('header-toolbar-collapse');
    expect(toggle).toHaveAttribute('aria-expanded', 'false');
    fireEvent.click(toggle);
    expect(toggle).toHaveAttribute('aria-expanded', 'true');
  });
});

// ── Refresh ─────────────────────────────────────────────────────────────────

describe('refresh', () => {
  const refreshButton = async (): Promise<HTMLElement> => screen.findByTestId('header-toolbar-button-refresh');

  it('POSTs the configured route through authenticatedFetch, then re-reads the values and refreshes the form', async () => {
    mockAuthenticatedFetch.mockResolvedValue({ ok: true, status: 204 });
    renderHost(REFRESH);
    await screen.findByText('12.50%');
    const readsBefore = retrieveRecord.mock.calls.length;

    record.sprk_completion = 40;
    fireEvent.click(await refreshButton());

    expect(await screen.findByText('40.00%')).toBeInTheDocument();
    expect(mockInitAuth).toHaveBeenCalledTimes(1);
    expect(mockAuthenticatedFetch).toHaveBeenCalledWith(
      `/api/finance/projects/${RECORD_ID}/recalculate`,
      expect.objectContaining({ method: 'POST' })
    );
    expect(retrieveRecord.mock.calls.length).toBeGreaterThan(readsBefore);
    expect(formRefresh).toHaveBeenCalledWith(false);
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it.each([403, 404])('%s: shows the plain no-access message and leaves the values', async status => {
    const warn = jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    mockAuthenticatedFetch.mockRejectedValue(new MockApiError(status));
    renderHost(REFRESH);
    await screen.findByText('12.50%');
    const readsBefore = retrieveRecord.mock.calls.length;

    fireEvent.click(await refreshButton());

    expect(await screen.findByRole('alert')).toHaveTextContent(REFRESH_FORBIDDEN_MESSAGE);
    expect(REFRESH_FORBIDDEN_MESSAGE).toBe("You can't refresh these figures.");
    expect(screen.getByText('12.50%')).toBeInTheDocument();
    expect(retrieveRecord.mock.calls.length).toBe(readsBefore);
    expect(formRefresh).not.toHaveBeenCalled();
    // The status goes to the console only.
    expect(warn).toHaveBeenCalledWith(`[RecordSection] refresh refused (HTTP ${status})`);
    expect(screen.getByRole('alert').textContent).not.toMatch(/\d{3}/);
  });

  it.each([
    ['a 500', () => mockAuthenticatedFetch.mockRejectedValue(new MockApiError(500))],
    ['a network failure', () => mockAuthenticatedFetch.mockRejectedValue(new TypeError('Failed to fetch'))],
    ['an auth bootstrap failure', () => mockInitAuth.mockRejectedValue(new Error('no tenant'))],
  ])('%s: shows the plain failure message with no status code, values kept', async (_name, arrange) => {
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    jest.spyOn(console, 'error').mockImplementation(() => undefined);
    arrange();
    renderHost(REFRESH);
    await screen.findByText('12.50%');

    fireEvent.click(await refreshButton());

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent(REFRESH_FAILED_MESSAGE);
    expect(alert.textContent).not.toMatch(/\d{3}|fetch|tenant/i);
    expect(screen.getByText('12.50%')).toBeInTheDocument();
    expect(formRefresh).not.toHaveBeenCalled();
  });

  it('a successful Refresh after a failed first read shows the figures, not the failure line', async () => {
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    jest.spyOn(console, 'error').mockImplementation(() => undefined);
    let failReads = true;
    retrieveRecord.mockImplementation(() =>
      failReads ? Promise.reject(new Error('HTTP 503')) : Promise.resolve({ ...record })
    );
    mockAuthenticatedFetch.mockResolvedValue({ ok: true, status: 204 });
    renderHost(REFRESH);
    await screen.findByTestId('record-section-load-failed');

    failReads = false;
    fireEvent.click(await refreshButton());

    expect(await screen.findByText('12.50%')).toBeInTheDocument();
    expect(screen.queryByTestId('record-section-load-failed')).toBeNull();
  });

  it('a refresh that never settles is aborted after the timeout: plain failure message, button usable again', async () => {
    jest.useFakeTimers();
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    jest.spyOn(console, 'error').mockImplementation(() => undefined);
    mockAuthenticatedFetch.mockReturnValue(new Promise(() => undefined)); // hangs
    renderHost(REFRESH);
    await screen.findByText('12.50%');
    const button = await refreshButton();

    fireEvent.click(button);
    await act(async () => {
      await flushMicrotasks();
    });
    expect(button).toHaveAttribute('aria-disabled', 'true');
    const init = mockAuthenticatedFetch.mock.calls[0][1] as RequestInit;
    expect(init.signal).toBeDefined();

    await act(async () => {
      jest.advanceTimersByTime(REFRESH_TIMEOUT_MS);
      await flushMicrotasks();
    });

    expect(init.signal?.aborted).toBe(true);
    expect(screen.getByRole('alert')).toHaveTextContent(REFRESH_FAILED_MESSAGE);
    expect(button).not.toHaveAttribute('aria-disabled');
  });

  it('is unavailable (but focusable) with the save-first tooltip while the form is dirty', async () => {
    formDirty = true;
    renderHost(REFRESH);
    const button = await refreshButton();
    expect(button).toHaveAttribute('aria-disabled', 'true');
    expect(button).not.toHaveAttribute('disabled');
    expect(button).toHaveAttribute('aria-label', REFRESH_DIRTY_TOOLTIP);
    button.focus();
    expect(document.activeElement).toBe(button);
    fireEvent.click(button);
    expect(mockAuthenticatedFetch).not.toHaveBeenCalled();
  });

  it.each([
    ['a successful refresh', 'ok'],
    ['a failed refresh', 'failed'],
  ])('focus stays on the Refresh button through %s, with no remount', async (_name, kind) => {
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    const call = deferred<unknown>();
    mockAuthenticatedFetch.mockReturnValue(call.promise);
    renderHost(REFRESH);
    await screen.findByText('12.50%');
    const button = await refreshButton();
    button.focus();
    record.sprk_completion = 40;
    fireEvent.click(button);

    // Busy: still the same focused element, announced unavailable, clicks ignored.
    await waitFor(() => expect(button).toHaveAttribute('aria-disabled', 'true'));
    expect(document.activeElement).toBe(button);
    fireEvent.click(button);
    expect(mockAuthenticatedFetch).toHaveBeenCalledTimes(1);

    await act(async () => {
      if (kind === 'ok') call.resolve({ ok: true, status: 204 });
      else call.reject(new MockApiError(500));
      await Promise.resolve();
    });
    if (kind === 'ok') expect(await screen.findByText('40.00%')).toBeInTheDocument();
    else expect(await screen.findByRole('alert')).toHaveTextContent(REFRESH_FAILED_MESSAGE);

    expect(screen.getByTestId('header-toolbar-button-refresh')).toBe(button);
    expect(document.activeElement).toBe(button);
    expect(button).not.toHaveAttribute('aria-disabled');
  });

  it('a 2xx while the form is dirty re-reads only once the form is clean', async () => {
    const call = deferred<unknown>();
    mockAuthenticatedFetch.mockReturnValue(call.promise);
    renderHost(REFRESH);
    await screen.findByText('12.50%');
    fireEvent.click(await refreshButton());
    await waitFor(() => expect(mockAuthenticatedFetch).toHaveBeenCalledTimes(1));
    const readsBefore = retrieveRecord.mock.calls.length;

    formDirty = true; // the user edits while the POST is in flight
    record.sprk_completion = 40;
    await act(async () => {
      call.resolve({ ok: true, status: 204 });
      await Promise.resolve();
    });
    await act(async () => {
      await new Promise(r => setTimeout(r, 1200));
    });
    expect(retrieveRecord.mock.calls.length).toBe(readsBefore);
    expect(formRefresh).not.toHaveBeenCalled();
    expect(screen.getByText('12.50%')).toBeInTheDocument();

    formDirty = false; // saved
    expect(await screen.findByText('40.00%', undefined, { timeout: 3000 })).toBeInTheDocument();
    expect(formRefresh).toHaveBeenCalledTimes(1);
    expect(formRefresh).toHaveBeenCalledWith(false);
  });

  it.each(['//evil.example/x', '/\\evil.example/x', 'http://evil.example/x', 'https://evil.example/x', 'api/x'])(
    'a refreshApiPath of %s counts as not configured: no button, no auth, a console warning',
    async badPath => {
      const warn = jest.spyOn(console, 'warn').mockImplementation(() => undefined);
      subgrids.subgrid_lines = { count: 2, handlers: [], removeOnLoad: jest.fn() };
      renderHost({ ...REFRESH, refreshApiPath: badPath, refreshOnSubgrids: 'subgrid_lines' });
      await screen.findByText('PRJ-0001');
      expect(screen.queryByTestId('header-toolbar-button-refresh')).toBeNull();
      expect(subgrids.subgrid_lines.handlers).toHaveLength(0);
      expect(warn).toHaveBeenCalledWith(expect.stringMatching(/refreshApiPath .* is not a relative path/));
      expect(mockInitAuth).not.toHaveBeenCalled();
      expect(mockAuthenticatedFetch).not.toHaveBeenCalled();
    }
  );

  it('there is no Refresh button without refreshApiPath', async () => {
    renderHost({ refreshEntityPathMap: '{"sprk_project":"projects"}', refreshOnSubgrids: 'subgrid_lines' });
    await screen.findByText('PRJ-0001');
    expect(screen.queryByTestId('header-toolbar-button-refresh')).toBeNull();
    expect(screen.queryByTestId('header-toolbar-slot-refresh')).toBeNull();
  });

  it('a subgrid row-count change POSTs once after the debounce; an unchanged count does not; unmount detaches', async () => {
    jest.useFakeTimers();
    mockAuthenticatedFetch.mockResolvedValue({ ok: true, status: 204 });
    subgrids.subgrid_lines = { count: 2, handlers: [], removeOnLoad: jest.fn() };
    const { unmount } = renderHost({ ...REFRESH, refreshOnSubgrids: ' subgrid_lines , ' });
    await act(async () => {
      await Promise.resolve();
    });
    const grid = subgrids.subgrid_lines;
    expect(grid.handlers).toHaveLength(1);

    act(() => grid.handlers[0]()); // same count → nothing
    await act(async () => {
      jest.advanceTimersByTime(2500);
      await flushMicrotasks();
    });
    expect(mockAuthenticatedFetch).not.toHaveBeenCalled();

    grid.count = 3;
    act(() => grid.handlers[0]());
    act(() => grid.handlers[0]()); // repeated load event, same new count → still one POST
    act(() => {
      jest.advanceTimersByTime(1999);
    });
    expect(mockAuthenticatedFetch).not.toHaveBeenCalled();
    await act(async () => {
      jest.advanceTimersByTime(1);
      await Promise.resolve();
    });
    await waitFor(() => expect(mockAuthenticatedFetch).toHaveBeenCalledTimes(1));

    unmount();
    expect(grid.removeOnLoad).toHaveBeenCalledWith(grid.handlers[0]);
  });

  it('the first row added to an empty subgrid refreshes the figures', async () => {
    jest.useFakeTimers();
    mockAuthenticatedFetch.mockResolvedValue({ ok: true, status: 204 });
    subgrids.subgrid_lines = { count: 0, handlers: [], removeOnLoad: jest.fn() }; // empty matter
    renderHost({ ...REFRESH, refreshOnSubgrids: 'subgrid_lines' });
    await act(async () => {
      await Promise.resolve();
    });
    const grid = subgrids.subgrid_lines;

    grid.count = 1; // the first invoice is added
    act(() => grid.handlers[0]());
    await act(async () => {
      jest.advanceTimersByTime(2000);
      await Promise.resolve();
    });
    await waitFor(() => expect(mockAuthenticatedFetch).toHaveBeenCalledTimes(1));
  });

  it('an already loaded subgrid: the first user change refreshes, a reload with the same count does not', async () => {
    jest.useFakeTimers();
    mockAuthenticatedFetch.mockResolvedValue({ ok: true, status: 204 });
    subgrids.subgrid_lines = { count: 5, handlers: [], removeOnLoad: jest.fn() }; // loaded before the watch attached
    renderHost({ ...REFRESH, refreshOnSubgrids: 'subgrid_lines' });
    await act(async () => {
      await Promise.resolve();
    });
    const grid = subgrids.subgrid_lines;

    act(() => grid.handlers[0]()); // a reload with the same count
    await act(async () => {
      jest.advanceTimersByTime(2500);
      await flushMicrotasks();
    });
    expect(mockAuthenticatedFetch).not.toHaveBeenCalled();

    grid.count = 6; // the user adds a row
    act(() => grid.handlers[0]());
    await act(async () => {
      jest.advanceTimersByTime(2000);
      await Promise.resolve();
    });
    await waitFor(() => expect(mockAuthenticatedFetch).toHaveBeenCalledTimes(1));
  });

  it('unmount clears a pending debounce: no POST afterwards', async () => {
    jest.useFakeTimers();
    subgrids.subgrid_lines = { count: 2, handlers: [], removeOnLoad: jest.fn() };
    const { unmount } = renderHost({ ...REFRESH, refreshOnSubgrids: 'subgrid_lines' });
    await act(async () => {
      await Promise.resolve();
    });
    const grid = subgrids.subgrid_lines;
    act(() => grid.handlers[0]()); // baseline
    grid.count = 3;
    act(() => grid.handlers[0]()); // change → debounce armed
    unmount();
    act(() => {
      jest.advanceTimersByTime(5000);
    });
    expect(mockAuthenticatedFetch).not.toHaveBeenCalled();
  });

  it('unmount during an in-flight POST causes no state update and no error', async () => {
    const error = jest.spyOn(console, 'error').mockImplementation(() => undefined);
    const call = deferred<unknown>();
    mockAuthenticatedFetch.mockReturnValue(call.promise);
    const { unmount } = renderHost(REFRESH);
    await screen.findByText('12.50%');
    fireEvent.click(await refreshButton());
    await waitFor(() => expect(mockAuthenticatedFetch).toHaveBeenCalledTimes(1));
    unmount();
    await act(async () => {
      call.resolve({ ok: true, status: 204 });
      await Promise.resolve();
      await Promise.resolve();
    });
    expect(error).not.toHaveBeenCalled();
    expect(formRefresh).not.toHaveBeenCalled();
  });
});

// ── useSectionRefresh, driven directly ──────────────────────────────────────

const RefreshHarness: React.FC<{ recordId: string; onReloaded: () => void }> = ({ recordId, onReloaded }) => {
  const state = useSectionRefresh({
    apiPathTemplate: '/api/x/{entityPath}/{entityId}/recalculate',
    entityPathMapJson: null,
    subgridNames: [],
    entityName: ENTITY,
    recordId,
    webApi,
    onReloaded,
  });
  return (
    <div>
      <button type="button" data-testid="go" onClick={() => state?.refresh()} />
      <span data-testid="busy">{String(state?.busy)}</span>
      <span data-testid="message">{state?.message ?? ''}</span>
    </div>
  );
};

describe('useSectionRefresh', () => {
  it('a refresh asked for while one is in flight runs exactly once more afterwards', async () => {
    const first = deferred<unknown>();
    const second = deferred<unknown>();
    mockAuthenticatedFetch.mockReturnValueOnce(first.promise).mockReturnValueOnce(second.promise);
    const onReloaded = jest.fn();
    render(<RefreshHarness recordId={RECORD_ID} onReloaded={onReloaded} />);

    fireEvent.click(screen.getByTestId('go'));
    await waitFor(() => expect(mockAuthenticatedFetch).toHaveBeenCalledTimes(1));
    fireEvent.click(screen.getByTestId('go')); // e.g. a subgrid change while busy
    fireEvent.click(screen.getByTestId('go'));

    await act(async () => {
      first.resolve({ ok: true, status: 204 });
      await Promise.resolve();
    });
    await waitFor(() => expect(mockAuthenticatedFetch).toHaveBeenCalledTimes(2));
    await act(async () => {
      second.resolve({ ok: true, status: 204 });
      await Promise.resolve();
    });
    await waitFor(() => expect(screen.getByTestId('busy')).toHaveTextContent('false'));
    expect(mockAuthenticatedFetch).toHaveBeenCalledTimes(2);
    expect(onReloaded).toHaveBeenCalledTimes(2);
  });

  it('a record change clears busy and the message, and ignores the old call outcome', async () => {
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    const failing = deferred<unknown>();
    mockAuthenticatedFetch.mockRejectedValueOnce(new MockApiError(500)).mockReturnValueOnce(failing.promise);
    const onReloaded = jest.fn();
    const { rerender } = render(<RefreshHarness recordId={RECORD_ID} onReloaded={onReloaded} />);

    fireEvent.click(screen.getByTestId('go'));
    await waitFor(() => expect(screen.getByTestId('message')).toHaveTextContent(REFRESH_FAILED_MESSAGE));
    fireEvent.click(screen.getByTestId('go'));
    await waitFor(() => expect(screen.getByTestId('busy')).toHaveTextContent('true'));

    rerender(<RefreshHarness recordId="99999999-0000-0000-0000-000000000000" onReloaded={onReloaded} />);
    expect(screen.getByTestId('busy')).toHaveTextContent('false');
    expect(screen.getByTestId('message')).toHaveTextContent('');

    await act(async () => {
      failing.reject(new MockApiError(403));
      await Promise.resolve();
      await Promise.resolve();
    });
    expect(screen.getByTestId('message')).toHaveTextContent('');
    expect(screen.getByTestId('busy')).toHaveTextContent('false');
    expect(onReloaded).not.toHaveBeenCalled();
  });
});

// ── Pure helpers ────────────────────────────────────────────────────────────

// ── Reload on change (task 206) ─────────────────────────────────────────────

describe('reloadOnChange (bound Modified On)', () => {
  const T1 = Date.UTC(2026, 11, 11, 9, 0, 0);
  const T2 = Date.UTC(2026, 11, 11, 9, 5, 0);

  /** Render the host and return a rerender that keeps every other prop. */
  function renderWithStamp(stamp: number | null | undefined) {
    const element = (value: number | null | undefined): React.ReactElement => (
      <RecordSectionHost
        entityName={ENTITY}
        recordId={RECORD_ID}
        layoutJson={LAYOUT}
        section={value === undefined ? undefined : { reloadOnChange: value }}
        userId={USER_ID}
        webApi={webApi}
      />
    );
    const view = render(element(stamp));
    return { ...view, setStamp: (value: number | null | undefined) => view.rerender(element(value)) };
  }

  it('re-reads the values in place when the value changes from one non-null value to another', async () => {
    const view = renderWithStamp(T1);
    await screen.findByText('12.50%');
    const readsBefore = retrieveRecord.mock.calls.length;

    record.sprk_completion = 40;
    view.setStamp(T2);

    expect(await screen.findByText('40.00%')).toBeInTheDocument();
    expect(retrieveRecord.mock.calls.length).toBe(readsBefore + 1);
  });

  it('does not reload for the first value seen at mount: the same number of reads as an unbound section', async () => {
    const unbound = renderWithStamp(undefined);
    await screen.findByText('12.50%');
    await act(async () => {
      await flushMicrotasks();
    });
    const unboundReads = retrieveRecord.mock.calls.length;
    unbound.unmount();
    retrieveRecord.mockClear();

    renderWithStamp(T1);
    await screen.findByText('12.50%');
    await act(async () => {
      await flushMicrotasks();
    });
    expect(retrieveRecord.mock.calls.length).toBe(unboundReads);
  });

  it('does not reload while the value is unchanged, however often updateView re-renders', async () => {
    const view = renderWithStamp(T1);
    await screen.findByText('12.50%');
    await act(async () => {
      await flushMicrotasks();
    });
    const readsBefore = retrieveRecord.mock.calls.length;

    record.sprk_completion = 99;
    view.setStamp(T1);
    view.setStamp(T1);
    view.setStamp(T1);
    await act(async () => {
      await flushMicrotasks();
    });

    expect(retrieveRecord.mock.calls.length).toBe(readsBefore);
    expect(screen.getByText('12.50%')).toBeInTheDocument();
  });

  it('reloads once per change, not again on later renders with the new value', async () => {
    const view = renderWithStamp(T1);
    await screen.findByText('12.50%');
    const readsBefore = retrieveRecord.mock.calls.length;

    record.sprk_completion = 40;
    view.setStamp(T2);
    await screen.findByText('40.00%');
    view.setStamp(T2);
    view.setStamp(T2);
    await act(async () => {
      await flushMicrotasks();
    });

    expect(retrieveRecord.mock.calls.length).toBe(readsBefore + 1);
  });

  it("unbound (no value, or null) never reloads, whatever else changes: today's behaviour", async () => {
    const view = renderWithStamp(undefined);
    await screen.findByText('12.50%');
    await act(async () => {
      await flushMicrotasks();
    });
    const readsBefore = retrieveRecord.mock.calls.length;

    view.setStamp(null);
    view.setStamp(undefined);
    view.setStamp(null);
    await act(async () => {
      await flushMicrotasks();
    });

    expect(retrieveRecord.mock.calls.length).toBe(readsBefore);
  });

  it('a first value after null (or a gap of null) is not a change', async () => {
    const view = renderWithStamp(null);
    await screen.findByText('12.50%');
    await act(async () => {
      await flushMicrotasks();
    });
    const readsBefore = retrieveRecord.mock.calls.length;

    view.setStamp(T1);
    await act(async () => {
      await flushMicrotasks();
    });
    expect(retrieveRecord.mock.calls.length).toBe(readsBefore);

    // A transient null between two real values keeps the last value as the baseline.
    view.setStamp(null);
    view.setStamp(T1);
    await act(async () => {
      await flushMicrotasks();
    });
    expect(retrieveRecord.mock.calls.length).toBe(readsBefore);

    view.setStamp(null);
    view.setStamp(T2);
    await waitFor(() => expect(retrieveRecord.mock.calls.length).toBe(readsBefore + 1));
  });

  it('toReloadStamp turns a DateAndTime value into a comparable number, and anything else into null', () => {
    expect(toReloadStamp(new Date(T1))).toBe(T1);
    // A new Date object for the same instant is the same stamp: an unchanged column never looks changed.
    expect(toReloadStamp(new Date(T1))).toBe(toReloadStamp(new Date(T1)));
    expect(toReloadStamp(new Date(T2))).not.toBe(toReloadStamp(new Date(T1)));
    expect(toReloadStamp(new Date(T1).toISOString())).toBe(T1);
    expect(toReloadStamp(T1)).toBe(T1);
    for (const empty of [null, undefined, '', 'not a date', new Date('invalid'), {}]) {
      expect(toReloadStamp(empty)).toBeNull();
    }
  });

  it('the control passes the bound value through to the host, and an unbound property as null', () => {
    const control = new RecordSection();
    const contextWith = (raw: unknown): ComponentFramework.Context<never> =>
      ({
        parameters: { layoutJson: { raw: LAYOUT }, reloadOnChange: raw === 'unbound' ? undefined : { raw } },
        mode: { contextInfo: { entityTypeName: ENTITY, entityId: RECORD_ID } },
        userSettings: { userId: USER_ID },
        webAPI: webApi,
      }) as unknown as ComponentFramework.Context<never>;
    const stampOf = (raw: unknown): unknown =>
      (control.updateView(contextWith(raw) as never) as React.ReactElement<IRecordSectionHostPropsLike>).props.section
        ?.reloadOnChange;

    expect(stampOf(new Date(T1))).toBe(T1);
    expect(stampOf(null)).toBeNull();
    expect(stampOf('unbound')).toBeNull();
  });
});

describe('section option helpers', () => {
  it('buildRefreshPath maps the table, strips braces, and falls back to the logical name', () => {
    const map = parseEntityPathMap('{"sprk_project":"projects"}');
    expect(buildRefreshPath('/api/x/{entityPath}/{entityId}/go', 'sprk_project', '{ABC}', map)).toBe(
      '/api/x/projects/ABC/go'
    );
    expect(buildRefreshPath('/api/x/{entityPath}/{entityId}/go', 'sprk_other', 'id', map)).toBe(
      '/api/x/sprk_other/id/go'
    );
  });

  it('buildRefreshPath URL-encodes both substitutions, so neither adds a segment or a query', () => {
    expect(buildRefreshPath('/api/{entityPath}/{entityId}/go', 'e', 'id/../x?y', { e: 'a/b?c#d' })).toBe(
      '/api/a%2Fb%3Fc%23d/id%2F..%2Fx%3Fy/go'
    );
  });

  it('isSafeRefreshPath accepts only a path starting with a single "/"', () => {
    expect(isSafeRefreshPath('/api/finance/{entityPath}/{entityId}/recalculate')).toBe(true);
    for (const bad of ['//evil.example/x', '/\\evil.example/x', 'http://evil/x', 'https://evil/x', 'api/x', '', null]) {
      expect(isSafeRefreshPath(bad)).toBe(false);
    }
  });

  it('parseEntityPathMap returns {} for malformed or non-object JSON', () => {
    expect(parseEntityPathMap('{oops')).toEqual({});
    expect(parseEntityPathMap('["a"]')).toEqual({});
    expect(parseEntityPathMap(null)).toEqual({});
  });

  it('parseSubgridNames trims and drops blanks', () => {
    expect(parseSubgridNames(' a, ,b ,')).toEqual(['a', 'b']);
    expect(parseSubgridNames('')).toEqual([]);
  });

  it('resolveSectionEntityContext reads contextInfo, then page, and strips braces', () => {
    expect(resolveSectionEntityContext({ mode: { contextInfo: { entityTypeName: 'a', entityId: '{ID-1}' } } })).toEqual(
      { entityName: 'a', recordId: 'ID-1' }
    );
    expect(resolveSectionEntityContext({ page: { entityTypeName: 'b', entityId: 'id-2' } })).toEqual({
      entityName: 'b',
      recordId: 'id-2',
    });
    expect(resolveSectionEntityContext(null)).toEqual({ entityName: '', recordId: '' });
  });
});

// ── Source guards ───────────────────────────────────────────────────────────

describe('source guard', () => {
  const controlDir = path.join(__dirname, '..', 'control');
  const files = fs.readdirSync(controlDir).filter(f => /\.(ts|tsx)$/.test(f));

  const code = (file: string): string =>
    // Code only: comments may cite the design note and the replaced form script.
    fs
      .readFileSync(path.join(controlDir, file), 'utf8')
      .replace(/\/\*[\s\S]*?\*\//g, '')
      .replace(/^\s*\/\/.*$/gm, '');

  it.each(files)('%s names no table or finance field', file => {
    expect(code(file)).not.toMatch(/sprk_[a-z]/);
    expect(code(file)).not.toMatch(/\b(matters?|projects?)\b/);
  });

  it.each(files)('%s is read-only and does not reach into the RecordHeader control', file => {
    const source = code(file);
    expect(source).not.toMatch(/pcf\/RecordHeader|\.\.\/RecordHeader/);
    expect(source).not.toMatch(/useRecordHeaderFields|useHeaderFormMetadata|HeaderFieldCell/);
    expect(source).not.toMatch(/\.setValue\(|updateRecord|onSave=/);
  });
});

// ── Stacked timeline (task 207) ─────────────────────────────────────────────

describe('stacked timeline (layout series and a record-based series)', () => {
  const STACKED_LAYOUT = JSON.stringify({
    _version: '1.0',
    fields: [
      {
        name: 'sprk_history',
        renderer: 'timeline',
        span: 3,
        timeline: {
          series: [
            { key: 'spend', label: 'Approved' },
            { key: 'pending', label: 'Pending' },
          ],
          fieldSeries: [{ label: 'Accrued', valueField: 'sprk_accrued', dateField: 'sprk_accrueddate' }],
          emptyText: 'No spend in the last 12 months',
        },
      },
    ],
  });

  const T1 = Date.UTC(2026, 11, 11, 9, 0, 0);
  const T2 = Date.UTC(2026, 11, 11, 9, 5, 0);

  function renderStacked(stamp?: number) {
    const element = (value: number | undefined): React.ReactElement => (
      <RecordSectionHost
        entityName={ENTITY}
        recordId={RECORD_ID}
        layoutJson={STACKED_LAYOUT}
        section={value === undefined ? undefined : { reloadOnChange: value }}
        userId={USER_ID}
        webApi={webApi}
      />
    );
    const view = render(element(stamp));
    return { ...view, setStamp: (value: number) => view.rerender(element(value)) };
  }

  const stacks = () =>
    screen.getAllByTestId('visuals-stack').map(s => [s.getAttribute('data-label'), s.getAttribute('data-values')]);
  const legend = () => screen.getAllByTestId('visuals-stack-series').map(s => s.getAttribute('data-label'));

  it('stacks approved 100, pending 50 and an accrual of 25 dated that month into one bar of three segments', async () => {
    record.sprk_history = JSON.stringify([
      { month: '2026-11', spend: 100, pending: 50 },
      { month: '2026-12', spend: 0, pending: 0 },
    ]);
    record.sprk_accrued = 25;
    record.sprk_accrueddate = '2026-11-30';
    renderStacked();

    const chart = await screen.findByTestId('visuals-stacked-bar-chart');
    expect(chart.closest('[data-testid="visuals-chart-theme-bridge"]')).not.toBeNull();
    expect(legend()).toEqual(['Approved', 'Pending', 'Accrued']);
    expect(stacks()).toEqual([
      ['2026-11', '100|50|25'],
      ['2026-12', '0|0|0'],
    ]);
    expect(retrieveRecord).toHaveBeenCalledWith(
      ENTITY,
      RECORD_ID,
      '?$select=sprk_history,sprk_accrued,sprk_accrueddate'
    );
  });

  it('draws an old-shape value (spend only, no accrual) as one series', async () => {
    record.sprk_history = JSON.stringify([{ month: '2026-11', spend: 100 }]);
    record.sprk_accrued = null;
    record.sprk_accrueddate = null;
    renderStacked();

    await screen.findByTestId('visuals-stacked-bar-chart');
    expect(legend()).toEqual(['Approved']);
    expect(stacks()).toEqual([['2026-11', '100']]);
  });

  it('keeps each series colour by layout position when an earlier series has nothing to show', async () => {
    record.sprk_history = JSON.stringify([{ month: '2026-11', spend: 0, pending: 50 }]);
    renderStacked();

    await screen.findByTestId('visuals-stacked-bar-chart');
    const pending = screen.getAllByTestId('visuals-stack-series')[0];
    expect(pending.getAttribute('data-label')).toBe('Pending');
    expect(pending.getAttribute('data-color')).toBe(TIMELINE_STACK_COLORS[1]);
  });

  it.each([
    ['every month 0', JSON.stringify([{ month: '2026-11', spend: 0, pending: 0 }]), 25, '2025-01-15'],
    ['an accrual dated outside the months', JSON.stringify([{ month: '2026-11', spend: 0 }]), 25, '2025-01-15'],
    ['an accrual with no date', JSON.stringify([{ month: '2026-11', spend: 0 }]), 25, null],
    ['no stored value', null, null, null],
  ])('shows the one-line empty text, not an empty chart, for %s', async (_name, stored, accrued, date) => {
    record.sprk_history = stored;
    record.sprk_accrued = accrued;
    record.sprk_accrueddate = date;
    renderStacked();

    expect(await screen.findByText('No spend in the last 12 months')).toBeInTheDocument();
    expect(screen.queryByTestId('visuals-stacked-bar-chart')).toBeNull();
  });

  it('shows a changed accrual after the form saves (reload on change), with no roll-up', async () => {
    record.sprk_history = JSON.stringify([{ month: '2026-11', spend: 100, pending: 0 }]);
    record.sprk_accrued = 25;
    record.sprk_accrueddate = '2026-11-30';
    const view = renderStacked(T1);
    await screen.findByTestId('visuals-stacked-bar-chart');
    expect(stacks()).toEqual([['2026-11', '100|25']]);

    record.sprk_accrued = 40;
    view.setStamp(T2);

    await waitFor(() => expect(stacks()).toEqual([['2026-11', '100|40']]));
    expect(mockAuthenticatedFetch).not.toHaveBeenCalled();
  });
});

describe('single-series timeline with nothing to plot (task 207)', () => {
  it('shows "No timeline" rather than a chart of empty bars when every value is 0', async () => {
    record.sprk_history = JSON.stringify([
      { week: 'W1', hours: 0 },
      { week: 'W2', hours: 0 },
    ]);
    renderHost(undefined);
    expect(await screen.findByText('No timeline')).toBeInTheDocument();
    expect(screen.queryByTestId('visuals-bar-chart')).toBeNull();
  });
});

describe('buildTimelineModel: a stale or missing month window (task 207 review)', () => {
  const TIMELINE = {
    series: [
      { key: 'spend', label: 'Approved' },
      { key: 'pending', label: 'Pending' },
    ],
    fieldSeries: [{ label: 'Accrued', valueField: 'acc', dateField: 'accdate' }],
  };
  const NOW = new Date(Date.UTC(2026, 11, 12, 10, 0, 0)); // 2026-12-12

  it('adds the months after the last roll-up up to an accrual dated this month, keeping 12 bars', () => {
    const stored = JSON.stringify(
      Array.from({ length: 12 }, (_, i) => ({
        month: `${i < 1 ? '2025-12' : `2026-${String(i).padStart(2, '0')}`}`,
        spend: 10,
        pending: 0,
      }))
    );
    const model = buildTimelineModel(stored, TIMELINE, { acc: 25, accdate: '2026-12-31' }, NOW);
    expect(model.kind).toBe('stacked');
    if (model.kind !== 'stacked') return;
    expect(model.series.map(s => s.label)).toEqual(['Approved', 'Accrued']);
    expect(model.points).toHaveLength(12);
    expect(model.points[0].label).toBe('2026-01');
    expect(model.points[11]).toEqual({ label: '2026-12', values: [0, 25] });
  });

  it('draws an accrual on a record with no stored timeline, in the last 12 months ending now', () => {
    const model = buildTimelineModel(null, TIMELINE, { acc: 25, accdate: '2026-12-01' }, NOW);
    expect(model.kind).toBe('stacked');
    if (model.kind !== 'stacked') return;
    expect(model.series.map(s => s.label)).toEqual(['Accrued']);
    expect(model.points.map(p => p.label)).toEqual([
      '2026-01',
      '2026-02',
      '2026-03',
      '2026-04',
      '2026-05',
      '2026-06',
      '2026-07',
      '2026-08',
      '2026-09',
      '2026-10',
      '2026-11',
      '2026-12',
    ]);
    expect(model.points[11].values).toEqual([25]);
  });

  it('does not draw an accrual dated after the current month, and shows the empty text if nothing else is there', () => {
    expect(buildTimelineModel(null, TIMELINE, { acc: 25, accdate: '2027-01-15' }, NOW)).toEqual({ kind: 'empty' });
  });

  it('crosses a year end when filling the months', () => {
    const stored = JSON.stringify([{ month: '2026-11', spend: 10, pending: 5 }]);
    const model = buildTimelineModel(
      stored,
      TIMELINE,
      { acc: 7, accdate: '2027-01-03' },
      new Date(Date.UTC(2027, 0, 20))
    );
    expect(model.kind === 'stacked' && model.points.map(p => [p.label, p.values.join('|')])).toEqual([
      ['2026-11', '10|5|0'],
      ['2026-12', '0|0|0'],
      ['2027-01', '0|0|7'],
    ]);
  });
});
