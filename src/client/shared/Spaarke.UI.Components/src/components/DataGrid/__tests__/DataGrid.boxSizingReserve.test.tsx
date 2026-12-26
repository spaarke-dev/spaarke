/**
 * DataGrid.boxSizingReserve.test — the per-column padding reserve follows the host's `box-sizing` (D-60, #4185).
 *
 * The defect: `columnSizingOptions` always took `visibleColumns.length * 24` px off the space shared by the columns, a
 * defensive reserve for hosts without `*, *::before, *::after { box-sizing: border-box }` (cells draw 24px wider than
 * their declared width there). On a border-box host (the external SPA, the Console) the declared width already includes
 * the padding, so the reserve was lost space: ~190px on eight columns, which squeezed the columns toward their floors
 * and cut dates such as "Dec 12, 2026" in the external SPA's record Events grid.
 *
 * The grid now reads the computed `box-sizing` of a rendered header cell and takes the reserve unless it is
 * `border-box`. jsdom has no layout, so the container width is mocked (as in DataGrid.columnResize.test) and the host's
 * reset is a `<style>` element in the document, which jsdom's `getComputedStyle` cascades. Widths are read from the
 * header cells' inline style, which is what the browser lays out.
 *
 * The grid below is the external SPA's record Events grid: eight columns of 240 / 140 / 120 / 100 / 120 / 160 / 260 / 120
 * and a 56px row-actions column, in a 1085px grid-scroll container (1280x720 window).
 */
import * as React from 'react';
import { act, render, screen, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { Open20Regular } from '@fluentui/react-icons';
import { DataGrid } from '../DataGrid';
import type { DataGridRowAction } from '../index';
import type {
  IDataverseClient,
  EntityMetadata,
  FetchMultipleResult,
  SavedQueryResult,
} from '../../../services/IDataverseClient';
import type { DataGridConfiguration } from '../../../types/DataGridConfiguration';

const CONFIG_ID = 'd60b0001-0000-4000-8000-000000000060';

const COLUMNS: ReadonlyArray<{ name: string; label: string; width: number }> = [
  { name: 'sprk_name', label: 'Event', width: 240 },
  { name: 'eventtypename', label: 'Type', width: 140 },
  { name: 'sprk_status', label: 'Status', width: 120 },
  { name: 'sprk_priority', label: 'Priority', width: 100 },
  { name: 'sprk_duedate', label: 'Due', width: 120 },
  { name: 'assignedtoname', label: 'Assigned to', width: 160 },
  { name: 'sprk_description', label: 'Description', width: 260 },
  { name: 'createdon', label: 'Added', width: 120 },
];
const CONFIGURED_SUM = COLUMNS.reduce((s, c) => s + c.width, 0); // 1260
const ACTIONS_WIDTH = 56; // one row action: 32px button + 24px cell padding
const PER_COLUMN_RESERVE = 24;
const CONTAINER = 1085;

const FETCH =
  "<fetch><entity name='sprk_event'><attribute name='sprk_eventid'/>" +
  COLUMNS.map(c => `<attribute name='${c.name}'/>`).join('') +
  '</entity></fetch>';
const LAYOUT =
  "<grid name='result' object='1' jump='sprk_name' select='1'><row name='result' id='sprk_eventid'>" +
  COLUMNS.map(c => `<cell name='${c.name}' width='${c.width}'/>`).join('') +
  '</row></grid>';

const CONFIG: DataGridConfiguration = {
  _version: '1.0',
  source: { type: 'inline', fetchXml: FETCH, layoutXml: LAYOUT },
  display: { title: 'Events' },
  behavior: { selectionMode: 'none', enableSorting: true, enableColumnResize: true },
};

const METADATA: EntityMetadata = {
  primaryIdAttribute: 'sprk_eventid',
  primaryNameAttribute: 'sprk_name',
  attributes: {
    sprk_eventid: { attributeType: 'String', isPrimaryId: true },
    ...Object.fromEntries(
      COLUMNS.map(c => [
        c.name,
        { attributeType: 'String', displayName: c.label, isPrimaryName: c.name === 'sprk_name' },
      ])
    ),
  },
};

const ROWS = [
  Object.fromEntries([['sprk_eventid', 'e-1'], ...COLUMNS.map(c => [c.name, `${c.label} one`])]),
  Object.fromEntries([['sprk_eventid', 'e-2'], ...COLUMNS.map(c => [c.name, `${c.label} two`])]),
];

const ACTIONS: DataGridRowAction[] = [{ id: 'open', label: 'Open', icon: <Open20Regular /> }];

function makeClient(): IDataverseClient {
  return {
    retrieveRecord: jest.fn(async () => ({ sprk_configjson: JSON.stringify(CONFIG) })),
    retrieveSavedQuery: jest.fn(
      async (): Promise<SavedQueryResult> => ({
        entityName: 'sprk_event',
        fetchXml: FETCH,
        layoutXml: LAYOUT,
        name: 'Events',
      })
    ),
    retrieveSavedQueriesForEntity: jest.fn(async () => []),
    retrieveEntityMetadata: jest.fn(async () => METADATA),
    retrieveMultipleRecords: jest.fn(
      async (): Promise<FetchMultipleResult> => ({
        entities: ROWS.map(r => ({ ...r })),
        moreRecords: false,
      })
    ),
  } as unknown as IDataverseClient;
}

// ─── Layout mocks ────────────────────────────────────────────────────────────

let containerWidth = CONTAINER;
const observers: Array<{ cb: ResizeObserverCallback; ro: ResizeObserver }> = [];

/** Tells every ResizeObserver the container changed size (the grid's own observer and Fluent's). */
function resizeContainer(width: number): void {
  containerWidth = width;
  act(() => {
    for (const { cb, ro } of observers) cb([], ro);
  });
}

const originalClientWidth = Object.getOwnPropertyDescriptor(HTMLElement.prototype, 'clientWidth');
const originalGetBoundingClientRect = Element.prototype.getBoundingClientRect;
const originalResizeObserver = globalThis.ResizeObserver;
const originalGetComputedStyle = window.getComputedStyle;
let hostStyle: HTMLStyleElement | null = null;

/** The host's `index.html` reset: `*, *::before, *::after { box-sizing: border-box }`. */
function installBorderBoxReset(): void {
  hostStyle = document.createElement('style');
  hostStyle.textContent = '*, *::before, *::after { box-sizing: border-box; }';
  document.head.appendChild(hostStyle);
}

beforeEach(() => {
  containerWidth = CONTAINER;
  observers.length = 0;
  Object.defineProperty(HTMLElement.prototype, 'clientWidth', { configurable: true, get: () => containerWidth });
  Element.prototype.getBoundingClientRect = function () {
    return {
      x: 0,
      y: 0,
      top: 0,
      left: 0,
      right: containerWidth,
      bottom: 40,
      width: containerWidth,
      height: 40,
      toJSON() {
        return this;
      },
    } as DOMRect;
  };
  globalThis.ResizeObserver = class {
    private readonly cb: ResizeObserverCallback;
    constructor(cb: ResizeObserverCallback) {
      this.cb = cb;
      observers.push({ cb, ro: this as unknown as ResizeObserver });
    }
    observe(): void {
      /* driven by resizeContainer */
    }
    unobserve(): void {
      /* noop */
    }
    disconnect(): void {
      const i = observers.findIndex(o => o.cb === this.cb);
      if (i >= 0) observers.splice(i, 1);
    }
  } as unknown as typeof ResizeObserver;
});

afterEach(() => {
  if (originalClientWidth) Object.defineProperty(HTMLElement.prototype, 'clientWidth', originalClientWidth);
  Element.prototype.getBoundingClientRect = originalGetBoundingClientRect;
  globalThis.ResizeObserver = originalResizeObserver;
  window.getComputedStyle = originalGetComputedStyle;
  hostStyle?.remove();
  hostStyle = null;
});

// ─── Helpers ─────────────────────────────────────────────────────────────────

function headerCell(label: string): HTMLElement {
  const cell = screen.getAllByRole('columnheader').find(c => within(c).queryByText(label) !== null);
  if (!cell) throw new Error(`no "${label}" column header`);
  return cell;
}

/** The width the browser lays the column out at (Fluent's inline style on the header cell). */
const widthOf = (label: string): number => parseFloat(headerCell(label).style.width);
const widths = (): number[] => {
  const w = COLUMNS.map(c => widthOf(c.label));
  return w;
};
const sum = (xs: number[]): number => xs.reduce((s, x) => s + x, 0);

async function flushFrames(): Promise<void> {
  await act(async () => {
    await new Promise(resolve => setTimeout(resolve, 40));
  });
}

async function renderLoaded() {
  const result = render(
    <FluentProvider theme={webLightTheme}>
      <DataGrid
        configId={CONFIG_ID}
        dataverseClient={makeClient()}
        showViewSelector={false}
        onRecordOpen={() => undefined}
        rowSource={async () => ({ rows: ROWS.map(r => ({ ...r })), hasMore: false })}
        rowSourceKey="k"
        rowActions={ACTIONS}
        onRecordAction={() => undefined}
      />
    </FluentProvider>
  );
  await screen.findByText('Event one', undefined, { timeout: 10000 });
  await flushFrames();
  return result;
}

/** The widths a content-box host (no reset) gets: the reference for "unchanged". */
async function contentBoxWidths(width = CONTAINER): Promise<number[]> {
  containerWidth = width;
  const grid = await renderLoaded();
  const fit = widths();
  grid.unmount();
  return fit;
}

// ─── Tests ───────────────────────────────────────────────────────────────────

// jsdom lays nothing out: the widths below are what Fluent's column state (fed by `columnSizingOptions`) writes on the
// header cells. At 1085px every column but "Event" sits on its label floor (88-144px), so the reserve shows in "Event".
const CONTENT_BOX_1085 = [96, 88, 104, 120, 80, 144, 144, 96];

describe('DataGrid per-column padding reserve follows the host box-sizing (D-60)', () => {
  it('control: the external SPA Events grid sums to more than the shared space, so the reserve matters', () => {
    expect(CONFIGURED_SUM).toBe(1260);
    expect(CONFIGURED_SUM).toBeGreaterThan(CONTAINER - 24 - 10 - ACTIONS_WIDTH);
  });

  it('border-box cells: the reserve is not taken, so the columns draw wider than on a content-box host', async () => {
    installBorderBoxReset();
    await renderLoaded();
    const borderBox = widths();

    // No column loses width and the 192px reserve (8 x 24) goes back to the columns that are above their floors.
    borderBox.forEach((w, i) => expect(w).toBeGreaterThanOrEqual(CONTENT_BOX_1085[i]));
    expect(widthOf('Event')).toBeGreaterThan(CONTENT_BOX_1085[0]);
    expect(sum(borderBox)).toBeGreaterThan(sum(CONTENT_BOX_1085));
  });

  it('border-box cells: the columns plus the actions column and the grid-scroll reserves fit the container', async () => {
    installBorderBoxReset();
    await renderLoaded();
    // No horizontal overflow: columns + actions + gridScroll padding (24) + scrollbar buffer (10) <= container.
    expect(sum(widths()) + ACTIONS_WIDTH + 24 + 10).toBeLessThanOrEqual(CONTAINER);
  });

  it('border-box cells: at 1400px the Due column fits "Dec 12, 2026" (about 107px) where the content-box grid cuts it', async () => {
    const contentBox = await contentBoxWidths(1400);
    installBorderBoxReset();
    containerWidth = 1400;
    await renderLoaded();
    const borderBox = widths();
    const due = COLUMNS.findIndex(c => c.name === 'sprk_duedate');
    // Content-box: 103px (the reserve eats 192px of the 1310px). Border-box: 123px, past the 107px a long date needs.
    expect(contentBox[due]).toBeLessThan(107);
    expect(borderBox[due]).toBeGreaterThanOrEqual(107);
    // The columns as a whole gain width and still fit: columns + actions + gridScroll padding (24) + buffer (10) <= container.
    expect(sum(borderBox)).toBeGreaterThan(sum(contentBox) + 50);
    expect(sum(borderBox) + ACTIONS_WIDTH + 24 + 10).toBeLessThanOrEqual(1400);
  });

  it('content-box cells (no reset): the widths are the ones the grid drew before, with the reserve taken', async () => {
    await renderLoaded();
    expect(widths()).toEqual(CONTENT_BOX_1085);
  });

  it('content-box cells: an explicit content-box declaration draws the same widths as no declaration', async () => {
    hostStyle = document.createElement('style');
    hostStyle.textContent = '*, *::before, *::after { box-sizing: content-box; }';
    document.head.appendChild(hostStyle);
    await renderLoaded();
    expect(widths()).toEqual(CONTENT_BOX_1085);
  });

  it('not measured: an environment that reports no computed box-sizing keeps the reserve (identical to content-box)', async () => {
    installBorderBoxReset();
    // A host whose computed styles are unavailable: the grid cannot tell, so it behaves as before.
    window.getComputedStyle = (() => ({ boxSizing: '' })) as unknown as typeof window.getComputedStyle;
    await renderLoaded();
    expect(widths()).toEqual(CONTENT_BOX_1085);
  });

  it('re-measures when the container changes: a reset that arrives after the first paint takes the reserve off', async () => {
    await renderLoaded();
    expect(widths()).toEqual(CONTENT_BOX_1085);

    installBorderBoxReset();
    resizeContainer(CONTAINER); // the grid's ResizeObserver fires and reads the computed box-sizing again
    await flushFrames();
    expect(widthOf('Event')).toBeGreaterThan(CONTENT_BOX_1085[0]);
  });
});
