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
import { composeSectionToolbar } from '../control/RecordSectionView';
import { currencySymbolFrom } from '../control/SectionFieldCell';
import { SECTION_NOT_CONFIGURED_TEXT } from '../control/recordSectionConfig';
import { resetSectionAuthForTests } from '../control/authInit';
import { resolveSectionEntityContext } from '../control/entityContext';
import { CONTROL_VERSION } from '../control/version';
import {
  REFRESH_DIRTY_TOOLTIP,
  REFRESH_FAILED_MESSAGE,
  REFRESH_FORBIDDEN_MESSAGE,
  buildCollapseStorageKey,
  buildRefreshPath,
  parseEntityPathMap,
  parseSubgridNames,
} from '../control/sectionOptions';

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

  it('currencySymbolFrom reads the symbol text, including a negative amount', () => {
    expect(currencySymbolFrom('$12,500.00')).toBe('$');
    expect(currencySymbolFrom('-$5.00')).toBe('$');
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
    expect(CONTROL_VERSION).toBe('1.0.0');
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
    expect(mockAuthenticatedFetch).toHaveBeenCalledWith(`/api/finance/projects/${RECORD_ID}/recalculate`, {
      method: 'POST',
    });
    expect(retrieveRecord.mock.calls.length).toBeGreaterThan(readsBefore);
    expect(formRefresh).toHaveBeenCalledWith(false);
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('403: shows the plain forbidden message and leaves the values', async () => {
    mockAuthenticatedFetch.mockRejectedValue(new MockApiError(403));
    renderHost(REFRESH);
    await screen.findByText('12.50%');
    const readsBefore = retrieveRecord.mock.calls.length;

    fireEvent.click(await refreshButton());

    expect(await screen.findByRole('alert')).toHaveTextContent(REFRESH_FORBIDDEN_MESSAGE);
    expect(REFRESH_FORBIDDEN_MESSAGE).toBe("You can't refresh these figures.");
    expect(screen.getByText('12.50%')).toBeInTheDocument();
    expect(retrieveRecord.mock.calls.length).toBe(readsBefore);
    expect(formRefresh).not.toHaveBeenCalled();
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

  it('is disabled with the save-first tooltip while the form is dirty', async () => {
    formDirty = true;
    renderHost(REFRESH);
    const button = await refreshButton();
    expect(button).toBeDisabled();
    expect(button).toHaveAttribute('aria-label', REFRESH_DIRTY_TOOLTIP);
    fireEvent.click(button);
    expect(mockAuthenticatedFetch).not.toHaveBeenCalled();
  });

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
    act(() => {
      jest.advanceTimersByTime(2500);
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
});

// ── Pure helpers ────────────────────────────────────────────────────────────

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
