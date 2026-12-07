/**
 * R4 D-25 (#2960): the record Events list is the shared grid. The hand-rolled `event-row` list is gone, so the contract is now
 * the grid's own over the SAME events route: the default layout of three columns (Event, Status, Due) plus the Delete action
 * column (owner decision 2026-12-06; those four need 345px against the 295-326px the record's right column gives the table, and the
 * width describe below measures that; the SPA still draws
 * Type, Priority, Assigned to, Description and Added when a wider layout is served), ellipsis with the full text kept, the grid's loading / empty / incomplete-list states, the
 * SPA's failure states, the title link that opens the event over the record, focus returning to its row, Delete as a gated row
 * action, and the Add event create path.
 *
 * Real: `EventsCalendar`, the shared `ExternalDataGrid` / `DataGrid` over a stub Dataverse client that serves the COMMITTED
 * configuration (`config/external-record-events.gridconfiguration.json`) and the REAL host column metadata
 * (`api/hostGridMetadata.ts`, see `documentsGridHarness`), `useChildRecordRowTags`, `delete-own`. Substituted: the network seam
 * (`bffApiCall`). Each must-fire check has a must-not-fire pair.
 */
import * as React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import {
  EVENTS_GRID_FILE,
  EVENTS_GRID_ID,
  WIDE_EVENTS_CONFIG,
  documentRow,
  eventsConfigOf,
  gridQueries,
  reportCutOff,
  serveEventsConfig,
} from './documentsGridHarness';
import { EVENT_TYPES, eventGuid, eventRow } from './eventFixtures';

const { bffApiCall, gridProps } = vi.hoisted(() => ({
  bffApiCall: vi.fn(),
  // The props the real grid was last rendered with (the race test calls its `rowSource` itself, as the grid does on a key change).
  gridProps: {} as { rowSource?: unknown },
}));

vi.mock('../src/widgets/ExternalDataGrid', async () => {
  const actual = await vi.importActual<typeof import('../src/widgets/ExternalDataGrid')>(
    '../src/widgets/ExternalDataGrid'
  );
  const Real = actual.ExternalDataGrid;
  return {
    ...actual,
    ExternalDataGrid: (props: React.ComponentProps<typeof Real>) => {
      gridProps.rowSource = props.rowSource;
      return <Real {...props} />;
    },
  };
});

vi.mock('../src/auth/bff-client', async () => {
  const actual = await vi.importActual<typeof import('../src/auth/bff-client')>('../src/auth/bff-client');
  return { ...actual, bffApiCall };
});
vi.mock('../src/services/gridDataverseClient', async () => (await import('./documentsGridHarness')).gridClientModule());
vi.mock('@azure/msal-react', () => ({
  useMsal: () => ({ instance: { loginRedirect: vi.fn() }, accounts: [], inProgress: 'none' }),
}));

import type { CallerIdentity } from '../src/api/delete-own';
import type { ODataEvent } from '../src/api/web-api-client';
import { EventsCalendar, RECORD_EVENTS_GRID } from '../src/components/EventsCalendar';
import { ChildRecordContext, type OpenChildRecord } from '../src/components/record/childRecord';
import { eventRowDeleteVisible } from '../src/components/events/eventGridRows';
import { RECORD_TEMPLATES } from '../src/components/record/recordTemplates';
import { formatDetailValue, getRecordDetailEntity } from '../src/components/detail/RecordDetailFields';
import { ApiError } from '../src/types';

const SLOW = { timeout: 60000 };
const LOAD = { timeout: 15000 };
const PROJECT = '00000000-0000-4000-8000-000000000101';
const ME = '00000000-0000-4000-8000-000000000007';
const OTHER = '00000000-0000-4000-8000-000000000008';
const caller: CallerIdentity = { contactId: ME, systemUserId: null };
// The default layout (owner decision 2026-12-06): Event, Status and Due.
const COLUMN_NAMES = ['Event', 'Status', 'Due'];
// The grid draws its own trailing row-actions column whenever the host passes rowActions (Delete).
const DRAWN_HEADERS = [...COLUMN_NAMES, 'Actions'];
// A wider layout (test data, `WIDE_EVENTS_CONFIG`): every member of the DTO as a column.
const WIDE_COLUMN_NAMES = ['Event', 'Type', 'Status', 'Priority', 'Due', 'Assigned to', 'Description', 'Added'];
const WIDE_DRAWN_HEADERS = [...WIDE_COLUMN_NAMES, 'Actions'];

interface ListAnswer {
  value?: ODataEvent[];
  canDelete?: boolean;
  canCreate?: boolean;
  creatableEventTypes?: typeof EVENT_TYPES;
  truncated?: boolean;
  throws?: ApiError | Error;
}

const problem = (status: number): string => JSON.stringify({ status, title: 'refused' });

interface Net {
  list: ListAnswer | ((read: number) => ListAnswer);
  onDelete?: () => unknown;
  onPost?: (body: unknown) => unknown;
}

let listReads = 0;

/** The events route answers `net.list`; a DELETE and a POST are answered by the test; any other path fails loudly. */
function install(net: Net): void {
  listReads = 0;
  bffApiCall.mockImplementation(async (path: string, options?: RequestInit) => {
    if (options?.method === 'DELETE') return net.onDelete ? net.onDelete() : undefined;
    if (options?.method === 'POST' && /\/events$/.test(path)) {
      return net.onPost ? net.onPost(JSON.parse(String(options.body))) : { sprk_eventid: eventGuid(999) };
    }
    if (/\/assignable-people$/.test(path)) return { value: [] };
    if (/\/projects\/[^/]+\/events$/.test(path)) {
      listReads += 1;
      const answer = typeof net.list === 'function' ? net.list(listReads) : net.list;
      if (answer.throws) throw answer.throws;
      return {
        value: answer.value ?? [],
        ...(answer.canDelete === undefined ? {} : { canDelete: answer.canDelete }),
        ...(answer.canCreate === undefined ? {} : { canCreate: answer.canCreate }),
        ...(answer.creatableEventTypes === undefined ? {} : { creatableEventTypes: answer.creatableEventTypes }),
        ...(answer.truncated === undefined ? {} : { truncated: answer.truncated }),
      };
    }
    throw new Error(`unexpected BFF call ${options?.method ?? 'GET'} ${path}`);
  });
}

const eventListReads = (): number =>
  bffApiCall.mock.calls.filter(
    c => /\/events$/.test(String(c[0])) && (c[1] as RequestInit | undefined)?.method === undefined
  ).length;

interface RenderOptions {
  opener?: OpenChildRecord | null;
  callerIdentity?: CallerIdentity | null;
  onCreateActionChange?: React.ComponentProps<typeof EventsCalendar>['onCreateActionChange'];
  accessLevel?: React.ComponentProps<typeof EventsCalendar>['accessLevel'];
}

function renderList(o: RenderOptions = {}) {
  const props: React.ComponentProps<typeof EventsCalendar> = {
    projectId: PROJECT,
    recordTitle: 'Project P',
    caller: o.callerIdentity === undefined ? caller : o.callerIdentity,
    onCreateActionChange: o.onCreateActionChange,
    accessLevel: o.accessLevel,
  };
  return render(
    <FluentProvider theme={webLightTheme}>
      <ChildRecordContext.Provider value={o.opener ?? null}>
        <EventsCalendar {...props} />
      </ChildRecordContext.Provider>
    </FluentProvider>
  );
}

beforeEach(() => {
  bffApiCall.mockReset();
  gridQueries.length = 0;
  localStorage.clear();
  vi.spyOn(console, 'error').mockImplementation(() => undefined);
});

afterEach(() => {
  cleanup();
  serveEventsConfig(null);
  delete (HTMLElement.prototype as unknown as Record<string, unknown>).clientWidth;
  delete (HTMLElement.prototype as unknown as Record<string, unknown>).scrollWidth;
  delete (HTMLElement.prototype as unknown as Record<string, unknown>).getBoundingClientRect;
  vi.restoreAllMocks();
});

const MINE = { _sprk_createdbycontact_value: ME };
// A row the BFF says the caller may delete carries an explicit `canDelete: true` (the only value that offers Delete).
const MINE_CAN = { ...MINE, canDelete: true };
const THEIRS_CAN = { _sprk_createdbycontact_value: OTHER, canDelete: true };
const THEIRS = { _sprk_createdbycontact_value: OTHER };

describe('the Events list is the shared grid on the committed configuration', () => {
  it('names the grid the committed configuration file defines (no drift between the constant and the file)', () => {
    expect(RECORD_EVENTS_GRID).toBe(EVENTS_GRID_ID);
    expect(EVENTS_GRID_FILE.id).toBe(EVENTS_GRID_ID);
    expect(EVENTS_GRID_FILE.entity).toBe('sprk_event');
  });

  it('the configuration carries the three default columns at their widths, truncation, sorting and no default command', () => {
    const config = EVENTS_GRID_FILE.configJson as {
      source: { layoutXml: string };
      columns: Record<string, { label?: string; width?: number }>;
      display: { truncateWithTooltip?: boolean; emptyStateMessage?: string };
      behavior: { enableSorting?: boolean; enableColumnResize?: boolean; selectionMode?: string };
      commandBar: { showDefaultCommands: Record<string, boolean> };
    };
    const cells = ['sprk_name', 'sprk_status', 'sprk_duedate'];
    // Exactly three columns: the layout's cells and the per-column settings name no other (the hidden five are NOT carried).
    expect(Array.from(config.source.layoutXml.matchAll(/<cell name="([^"]+)"/g), m => m[1])).toEqual(cells);
    expect(Object.keys(config.columns)).toEqual(cells);
    expect(cells.map(c => config.columns[c].label)).toEqual(COLUMN_NAMES);
    // Status and Due are at their minimum widths (104 and 80); Event is the wide one that takes what is left.
    expect(cells.map(c => config.columns[c].width)).toEqual([300, 104, 80]);
    expect(config.display.truncateWithTooltip).toBe(true);
    expect(config.behavior.enableSorting).toBe(true);
    expect(config.behavior.enableColumnResize).toBe(true);
    expect(config.behavior.selectionMode).toBe('none');
    expect(Object.values(config.commandBar.showDefaultCommands).every(on => on === false)).toBe(true);
  });

  it('the wide test layout is NOT the committed one (the default does not carry the hidden five)', () => {
    const wide = WIDE_EVENTS_CONFIG as { columns: Record<string, unknown> };
    expect(Object.keys(wide.columns)).toHaveLength(8);
    expect(Object.keys((EVENTS_GRID_FILE.configJson as { columns: Record<string, unknown> }).columns)).toHaveLength(3);
  });

  it(
    'a wider layout draws every column of the DTO with the route values, and reads once per load with no FetchXML of its own',
    async () => {
      serveEventsConfig(WIDE_EVENTS_CONFIG);
      install({
        list: {
          value: [
            eventRow(1, 'Signing call', {
              eventTypeName: 'Meeting',
              sprk_status: 659490001,
              sprk_priority: 100000002,
              sprk_duedate: '2026-03-05',
              assignedToName: 'Pat Doe',
              sprk_description: 'Sign the engagement letter',
              createdon: '2026-02-01T12:00:00Z',
            }),
          ],
        },
      });
      renderList();

      const body = await documentRow('Signing call');
      const grid = body.closest('[role="grid"]') as HTMLElement;
      expect(
        within(grid)
          .getAllByRole('columnheader')
          .map(h => h.textContent)
      ).toEqual(WIDE_DRAWN_HEADERS);
      expect(within(body).getByTestId('event-type-badge').textContent).toBe('Meeting');
      expect(within(body).getByTestId('event-status').textContent).toBe('Open');
      expect(within(body).getByTestId('event-priority').textContent).toBe('High');
      expect(within(body).getByTestId('event-due').textContent).toBe('Mar 5, 2026');
      expect(within(body).getByText('Pat Doe')).toBeTruthy();
      expect(within(body).getByText('Sign the engagement letter')).toBeTruthy();
      // Added is the local DAY of the DTO's `createdon`, as the old list showed it (no time of day).
      expect(within(body).getByTestId('event-added').textContent).toBe('February 1, 2026');
      expect(within(body).getAllByRole('gridcell')[7].textContent).toBe('February 1, 2026');
      // One read of the events route, nothing else: the grid's configuration and metadata come from the stubbed client.
      expect(eventListReads()).toBe(1);
      expect(bffApiCall).toHaveBeenCalledTimes(1);
      expect(gridQueries).toEqual([]);
    },
    SLOW
  );

  it(
    'must-not-fire pair: a row with no type, no priority and no due date draws no badge for them and says "No date"',
    async () => {
      serveEventsConfig(WIDE_EVENTS_CONFIG);
      install({
        list: {
          value: [
            eventRow(2, 'Bare event', {
              eventTypeName: null,
              sprk_priority: null,
              sprk_duedate: null,
              sprk_status: null,
              createdon: null,
            }),
          ],
        },
      });
      renderList();

      const body = await documentRow('Bare event');
      expect(within(body).queryByTestId('event-type-badge')).toBeNull();
      expect(within(body).queryByTestId('event-priority')).toBeNull();
      // No createdon: an empty Added cell, not a date or a dash.
      expect(within(body).queryByTestId('event-added')).toBeNull();
      expect(within(body).getAllByRole('gridcell')[7].textContent).toBe('');
      expect(within(body).getByTestId('event-due').textContent).toBe('No date');
      // An unknown status is shown as such, never defaulted to "Open".
      expect(within(body).getByTestId('event-status').textContent).toBe('Unknown');
    },
    SLOW
  );

  it(
    'the Task type is a type badge like any other (the old list drew no separate Task badge from isTask), and isTask draws nothing extra',
    async () => {
      serveEventsConfig(WIDE_EVENTS_CONFIG);
      install({
        list: { value: [eventRow(3, 'Task one', { isTask: true }), eventRow(4, 'Plain', { isTask: false })] },
      });
      renderList();

      const task = await documentRow('Task one');
      const plain = await documentRow('Plain');
      expect(within(task).getByTestId('event-type-badge').textContent).toBe('Task');
      expect(within(plain).getByTestId('event-type-badge').textContent).toBe('Task');
      // Must-not-fire: nothing in either row names a Task badge of its own.
      expect(task.querySelector('[data-testid*="task"]')).toBeNull();
      expect(plain.querySelector('[data-testid*="task"]')).toBeNull();
    },
    SLOW
  );
});

describe("the host-drawn cells are the grid's own truncated cell: an ellipsis, and the full text in the themed tooltip only when cut off (D-25 review F1)", () => {
  const LONG_TYPE = 'A very long event type name that cannot fit in a one hundred and forty pixel column';
  const LONG_DESCRIPTION = 'x'.repeat(400);
  // The Type, Priority and Added cells are not in the default layout: these tests draw them in a wide one.
  beforeEach(() => serveEventsConfig(WIDE_EVENTS_CONFIG));

  async function longTypeCell(): Promise<{ body: HTMLElement; cell: HTMLElement }> {
    install({ list: { value: [eventRow(5, 'Long type', { eventTypeName: LONG_TYPE })] } });
    renderList();
    const body = await documentRow('Long type');
    const cell = within(body).getByTestId('event-type-badge').querySelector('[data-truncate-cell]') as HTMLElement;
    return { body, cell };
  }

  it(
    'must-fire: a long type, status, priority and due date are truncated cells holding their full text and clipping overflow',
    async () => {
      const { body, cell } = await longTypeCell();
      expect(cell).not.toBeNull();
      expect(cell.textContent).toBe(LONG_TYPE);
      const style = getComputedStyle(cell);
      expect(style.textOverflow).toBe('ellipsis');
      expect(style.whiteSpace).toBe('nowrap');
      expect(style.overflow).toBe('hidden');
      for (const id of ['event-due', 'event-status', 'event-priority', 'event-added']) {
        expect(within(body).getByTestId(id).querySelector('[data-truncate-cell]'), id).not.toBeNull();
      }
    },
    SLOW
  );

  it(
    'must-fire: a cut-off cell shows the full text in the tooltip on hover, and on keyboard focus of its grid cell',
    async () => {
      const { cell } = await longTypeCell();
      reportCutOff(cell);

      fireEvent.pointerEnter(cell);
      fireEvent.mouseEnter(cell);
      expect((await screen.findByRole('tooltip', undefined, LOAD)).textContent).toBe(LONG_TYPE);
      fireEvent.pointerLeave(cell);
      fireEvent.mouseLeave(cell);
      await waitFor(() => expect(screen.queryByRole('tooltip')).toBeNull(), LOAD);

      // The grid uses composite focus: the focus lands on the grid cell, not on the text.
      fireEvent.focusIn(cell.closest('[role="gridcell"]') as HTMLElement);
      expect((await screen.findByRole('tooltip', undefined, LOAD)).textContent).toBe(LONG_TYPE);
    },
    SLOW
  );

  it(
    'must-not-fire: a cell that fits shows no tooltip on hover or on focus of its grid cell',
    async () => {
      const { cell } = await longTypeCell();
      fireEvent.pointerEnter(cell);
      fireEvent.mouseEnter(cell);
      fireEvent.focusIn(cell.closest('[role="gridcell"]') as HTMLElement);
      await new Promise(resolve => setTimeout(resolve, 700));
      expect(screen.queryByRole('tooltip')).toBeNull();
    },
    SLOW
  );

  it(
    "must-not-fire pair: a row with no type has no type cell, and the grid-drawn Description is the grid's own truncated cell",
    async () => {
      install({
        list: { value: [eventRow(6, 'No type', { eventTypeName: null, sprk_description: LONG_DESCRIPTION })] },
      });
      renderList();

      const body = await documentRow('No type');
      expect(within(body).queryByTestId('event-type-badge')).toBeNull();
      const description = within(body).getAllByRole('gridcell')[6];
      expect(description.querySelector('[data-truncate-cell]')).not.toBeNull();
    },
    SLOW
  );
});

describe('column sizing and resize', () => {
  const widthOf = (el: Element): number => parseInt((el as HTMLElement).style.width, 10);

  it(
    'a wide layout at 1400px: the eight columns are sized, header and body cells of a column agree, and every column but the last resizes',
    async () => {
      serveEventsConfig(WIDE_EVENTS_CONFIG);
      Object.defineProperty(HTMLElement.prototype, 'clientWidth', { configurable: true, get: () => 1400 });
      install({ list: { value: [eventRow(1, 'Signing call')] } });
      renderList();

      const grid = (await documentRow('Signing call')).closest('[role="grid"]') as HTMLElement;
      const sized = (role: 'columnheader' | 'gridcell'): HTMLElement[] =>
        within(grid)
          .getAllByRole(role)
          .filter(c => c.style.width !== '') as HTMLElement[];
      const headers = sized('columnheader');
      const cells = sized('gridcell');
      expect(headers.map(h => h.textContent)).toEqual(WIDE_DRAWN_HEADERS);
      expect(cells).toHaveLength(headers.length);
      headers.forEach((h, i) => {
        expect(widthOf(cells[i])).toBe(widthOf(h));
        // The eight configured columns keep at least 80px; the grid's own trailing Actions column is narrower by design.
        if (i < WIDE_COLUMN_NAMES.length) expect(widthOf(h)).toBeGreaterThanOrEqual(80);
      });
      expect(headers.reduce((sum, h) => sum + widthOf(h), 0)).toBeLessThanOrEqual(1400);
      const handles = within(grid)
        .getAllByRole('columnheader')
        .map(h => h.querySelectorAll('.fui-TableResizeHandle').length);
      // Every configured column resizes; the trailing Actions column (the last) does not.
      expect(handles).toEqual([1, 1, 1, 1, 1, 1, 1, 1, 0]);
    },
    SLOW
  );
});

/**
 * The width the grid REALLY gets, from the styles in the code path (not the right column alone): SprkModal `lg` is `min(1280px,
 * 94vw)` inside a 1px transparent surface border, `RecordTemplateModal` pads its content 16px each side and splits it in a 16px
 * gap into `minmax(0,66fr) minmax(0,34fr)`, `RecordSectionCard` takes 2px border + 32px padding, the DataGrid root pads 16px each
 * side and its inner card has a 1px border each side - that is `gridScroll.clientWidth`, the width the grid measures - and the
 * table sits inside `gridScroll`'s 12px padding, so it gets 24px less. A thin scrollbar is 8px: the modal body reserves one
 * (`scrollbar-gutter: stable`) and the record content may add a second, so 0 and 16 bracket the real case.
 */
function gridScrollClientWidth(viewport: number, scrollbars: number): number {
  const modal = Math.min(1280, 0.94 * viewport);
  const content = modal - 2 - scrollbars - 32;
  const rightColumn = ((content - 16) * 34) / 100;
  return Math.round(rightColumn - 34 - 32 - 2);
}
const TABLE_INSET = 24;
const VIEWPORTS: ReadonlyArray<readonly [number, number]> = [
  [1280, 0],
  [1280, 16],
  [1440, 0],
  [1440, 16],
];

/** The layouts the owner is choosing between (test data built on the committed configuration's columns and widths). */
const EVENT_COL: readonly [string, string, number] = ['sprk_name', 'Event', 300];
const STATUS_COL: readonly [string, string, number] = ['sprk_status', 'Status', 104];
const DUE_COL: readonly [string, string, number] = ['sprk_duedate', 'Due', 80];
// The width the grid gives Event in each (viewport / scrollbars) case: [Event, Due, Actions] flexes, [Event, Status, Due] sits at the minimum.
const EVENT_ED: Readonly<Record<string, number>> = { '1280/0': 106, '1280/16': 105, '1440/0': 132, '1440/16': 127 };
const EVENT_ESD: Readonly<Record<string, number>> = { '1280/0': 105, '1280/16': 105, '1440/0': 105, '1440/16': 105 };

describe('the default layout against the width the grid really gets (owner decision pending, 2026-12-07)', () => {
  const widthOf = (el: Element): number => parseInt((el as HTMLElement).style.width, 10);
  const WIDE_ROW = {
    eventTypeName: 'Meeting',
    sprk_priority: 100000002,
    sprk_duedate: '2026-03-05',
    assignedToName: 'Pat Doe',
    sprk_description: 'Sign the engagement letter',
    createdon: '2026-02-01T12:00:00Z',
  };

  /**
   * Only the element both the DataGrid and Fluent's column sizing measure (`gridScroll`: the one whose first child is the grid)
   * reports a width; jsdom has no layout. The DataGrid reads its `clientWidth` (its own fit) and Fluent reads its
   * `getBoundingClientRect().width` (its auto-fit of the columns to that width, 16px of handle padding per column included), so
   * both are given the same number and the header widths are what a browser draws.
   */
  async function drawnAt(
    clientWidth: number,
    o: RenderOptions = {}
  ): Promise<{ body: HTMLElement; headers: HTMLElement[]; widths: number[]; sum: number }> {
    const isGridScroll = (el: Element): boolean => el.firstElementChild?.getAttribute('role') === 'grid';
    const realRect = Element.prototype.getBoundingClientRect;
    Object.defineProperty(HTMLElement.prototype, 'clientWidth', {
      configurable: true,
      get(this: HTMLElement) {
        return isGridScroll(this) ? clientWidth : 0;
      },
    });
    Object.defineProperty(HTMLElement.prototype, 'getBoundingClientRect', {
      configurable: true,
      value(this: HTMLElement) {
        const rect = realRect.call(this);
        if (!isGridScroll(this)) return rect;
        return {
          x: 0,
          y: 0,
          top: 0,
          left: 0,
          bottom: 0,
          height: 0,
          width: clientWidth,
          right: clientWidth,
          toJSON: () => ({}),
        };
      },
    });
    install({ list: { value: [eventRow(1, 'Signing call', WIDE_ROW)] } });
    renderList(o);
    const body = await documentRow('Signing call');
    const grid = body.closest('[role="grid"]') as HTMLElement;
    const headers = within(grid).getAllByRole('columnheader');
    const widths = headers.map(widthOf);
    return { body, headers, widths, sum: widths.reduce((s, w) => s + w, 0) };
  }

  it(
    'must-fire: the committed default draws exactly Event, Status, Due and the trailing Actions column, and no cell of the five left out',
    async () => {
      const { body, headers } = await drawnAt(gridScrollClientWidth(1440, 0));

      expect(headers.map(h => h.textContent)).toEqual(DRAWN_HEADERS);
      expect(within(body).getAllByRole('gridcell')).toHaveLength(DRAWN_HEADERS.length);
      expect(within(body).getByTestId('event-status').textContent).toBe('Open');
      expect(within(body).getByTestId('event-due').textContent).toBe('Mar 5, 2026');
      // Must-not-fire: nothing of Type, Priority, Assigned to, Description or Added is drawn, though the row carries them all.
      for (const id of ['event-type-badge', 'event-priority', 'event-added']) {
        expect(within(body).queryByTestId(id), id).toBeNull();
      }
      expect(within(body).queryByText('Pat Doe')).toBeNull();
      expect(within(body).queryByText('Sign the engagement letter')).toBeNull();
      for (const name of ['Type', 'Priority', 'Assigned to', 'Description', 'Added']) {
        expect(
          headers.some(h => h.textContent === name),
          name
        ).toBe(false);
      }
    },
    SLOW
  );

  it('the measured widths: gridScroll.clientWidth is 319-350px (the table inside it 295-326px), not the 359 / 385px of the right column alone', () => {
    // 1280x720 with 0 and 16px of scrollbars, then 1440x900 with 0 and 16px.
    expect(VIEWPORTS.map(([vp, sb]) => gridScrollClientWidth(vp, sb))).toEqual([324, 319, 350, 345]);
  });

  it.each(VIEWPORTS)(
    'KNOWN OVERFLOW (owner decision pending): [Event, Status, Due, Actions] needs 345px and does not fit the table at %ipx with %i px of scrollbars',
    async (vp, sb) => {
      const c = gridScrollClientWidth(vp, sb);
      const { widths, sum } = await drawnAt(c);

      // The grid's own minimums for these labels: Event max(80, 0.35 x 300, 8 x 5 + 56) = 105, Status 104, Due 80, the fixed 56 Actions.
      expect(widths).toEqual([105, 104, 80, 56]);
      expect(sum).toBe(345);
      expect(sum).toBeGreaterThan(c - TABLE_INSET);
    },
    SLOW
  );

  it.each(VIEWPORTS)(
    'must-fire: [Event, Due, Actions] fits the table at %ipx with %i px of scrollbars, and Event keeps its minimum or more',
    async (vp, sb) => {
      serveEventsConfig(eventsConfigOf([EVENT_COL, DUE_COL]));
      const c = gridScrollClientWidth(vp, sb);
      const { headers, widths, sum } = await drawnAt(c);

      expect(headers.map(h => h.textContent)).toEqual(['Event', 'Due', 'Actions']);
      expect(sum).toBeLessThanOrEqual(c - TABLE_INSET);
      expect(widths[0]).toBeGreaterThanOrEqual(105);
      expect(widths[0]).toBe(EVENT_ED[`${vp}/${sb}`]);
    },
    SLOW
  );

  it.each(VIEWPORTS)(
    'must-fire: [Event, Status, Due] without the Actions column (Delete on the opened event only) fits the table at %ipx with %i px of scrollbars',
    async (vp, sb) => {
      serveEventsConfig(eventsConfigOf([EVENT_COL, STATUS_COL, DUE_COL]));
      const c = gridScrollClientWidth(vp, sb);
      const { headers, widths, sum } = await drawnAt(c, { callerIdentity: null });

      expect(headers.map(h => h.textContent)).toEqual(['Event', 'Status', 'Due']);
      expect(sum).toBeLessThanOrEqual(c - TABLE_INSET);
      expect(widths[0]).toBeGreaterThanOrEqual(105);
      expect(widths[0]).toBe(EVENT_ESD[`${vp}/${sb}`]);
    },
    SLOW
  );

  it(
    'must-not-fire pair: with the wide test layout the same row draws all eight columns, which do NOT fit',
    async () => {
      serveEventsConfig(WIDE_EVENTS_CONFIG);
      const c = gridScrollClientWidth(1280, 0);
      const { body, headers, sum } = await drawnAt(c);

      expect(headers.map(h => h.textContent)).toEqual(WIDE_DRAWN_HEADERS);
      expect(within(body).getByTestId('event-type-badge').textContent).toBe('Meeting');
      expect(sum).toBeGreaterThan(c - TABLE_INSET);
    },
    SLOW
  );
});

describe('the Type stays reachable: the opened event shows it (owner decision 2026-12-06, the Type column is not in the default list)', () => {
  it(
    "a click on the title opens the event with its Type, Priority, assignee, description and date, and the event record's header and fields name them",
    async () => {
      const opener = vi.fn<OpenChildRecord>();
      install({
        list: {
          value: [
            eventRow(1, 'Signing call', {
              eventTypeName: 'Meeting',
              sprk_priority: 100000002,
              assignedToName: 'Pat Doe',
              sprk_description: 'Sign the engagement letter',
              createdon: '2026-02-01T12:00:00Z',
            }),
          ],
        },
      });
      renderList({ opener });
      fireEvent.click(within(await documentRow('Signing call')).getByRole('button', { name: 'Signing call' }));

      const seed = opener.mock.calls[0][4]!.seed!;
      const entity = getRecordDetailEntity('sprk_event')!;
      const shown = (attribute: string, kind?: 'lookup' | 'date'): string =>
        formatDetailValue(seed, { attribute, kind });
      expect(shown('sprk_eventtype', 'lookup')).toBe('Meeting');
      expect(shown('sprk_priority')).toBe('High');
      expect(shown('sprk_assignedto', 'lookup')).toBe('Pat Doe');
      expect(shown('sprk_description')).toBe('Sign the engagement letter');
      // The event's own template names the Type as a header fact and the detail names every field that was a column.
      expect(RECORD_TEMPLATES.sprk_event.headerFacts).toContainEqual({ attribute: 'sprk_eventtype', label: 'Type' });
      for (const attribute of ['sprk_eventtype', 'sprk_priority', 'sprk_assignedto', 'sprk_description', 'createdon']) {
        expect(
          entity.fields.some(f => f.attribute === attribute),
          attribute
        ).toBe(true);
      }
    },
    SLOW
  );

  it(
    'must-not-fire pair: an event with no type opens with no Type shown (an empty value, never a guess)',
    async () => {
      const opener = vi.fn<OpenChildRecord>();
      install({ list: { value: [eventRow(2, 'Untyped', { eventTypeName: null })] } });
      renderList({ opener });
      fireEvent.click(within(await documentRow('Untyped')).getByRole('button', { name: 'Untyped' }));

      const seed = opener.mock.calls[0][4]!.seed!;
      expect(formatDetailValue(seed, { attribute: 'sprk_eventtype', kind: 'lookup' })).not.toBe('Meeting');
      expect((seed['@formattedValues'] as Record<string, string> | undefined)?.sprk_eventtype).toBeUndefined();
    },
    SLOW
  );
});

describe('sorting', () => {
  it(
    "the rows are drawn in the order the route lists them, and a header click sorts them (the grid's own sort)",
    async () => {
      install({
        list: {
          value: [
            eventRow(1, 'Charlie', { sprk_duedate: '2026-03-01' }),
            eventRow(2, 'Alpha', { sprk_duedate: '2026-04-01' }),
            eventRow(3, 'Bravo', { sprk_duedate: '2026-05-01' }),
          ],
        },
      });
      renderList();

      await documentRow('Charlie');
      const names = (): string[] =>
        screen
          .getAllByRole('row')
          .filter(r => r.querySelector('[role="gridcell"]') !== null)
          .map(r => r.querySelector('button')?.textContent ?? '');
      expect(names()).toEqual(['Charlie', 'Alpha', 'Bravo']);

      fireEvent.click(screen.getByRole('columnheader', { name: /Event/ }));
      await waitFor(() => expect(names()).toEqual(['Alpha', 'Bravo', 'Charlie']), LOAD);
    },
    SLOW
  );
});

describe('the Status column (and Priority, in a wide layout) sorts by the label it shows, not by the option code (D-25 review item 10)', () => {
  const namesInOrder = (): string[] =>
    screen
      .getAllByRole('row')
      .filter(r => r.querySelector('[role="gridcell"]') !== null)
      .map(r => r.querySelector('button')?.textContent ?? '');

  it(
    'must-fire: a click on Status orders by label (Cancelled, Draft, No Further Action, Open), where the codes would give Draft, No Further Action, Open, Cancelled',
    async () => {
      install({
        list: {
          value: [
            eventRow(1, 'Open one', { sprk_status: 659490001 }),
            eventRow(2, 'Cancelled one', { sprk_status: 659490004 }),
            eventRow(3, 'Draft one', { sprk_status: 1 }),
            eventRow(4, 'No further one', { sprk_status: 2 }),
          ],
        },
      });
      renderList();

      await documentRow('Open one');
      fireEvent.click(screen.getByRole('columnheader', { name: /Status/ }));
      await waitFor(
        () => expect(namesInOrder()).toEqual(['Cancelled one', 'Draft one', 'No further one', 'Open one']),
        LOAD
      );
    },
    SLOW
  );

  it(
    'must-fire: a click on Priority orders by label (High, Low, Normal), where the codes would give Low, Normal, High',
    async () => {
      serveEventsConfig(WIDE_EVENTS_CONFIG);
      install({
        list: {
          value: [
            eventRow(1, 'Normal one', { sprk_priority: 100000001 }),
            eventRow(2, 'Low one', { sprk_priority: 100000000 }),
            eventRow(3, 'High one', { sprk_priority: 100000002 }),
          ],
        },
      });
      renderList();

      await documentRow('Normal one');
      fireEvent.click(screen.getByRole('columnheader', { name: /Priority/ }));
      await waitFor(() => expect(namesInOrder()).toEqual(['High one', 'Low one', 'Normal one']), LOAD);
    },
    SLOW
  );

  it(
    'must-not-fire: before any click the rows are in the order the route listed them',
    async () => {
      install({
        list: {
          value: [
            eventRow(1, 'Open one', { sprk_status: 659490001 }),
            eventRow(2, 'Cancelled one', { sprk_status: 659490004 }),
          ],
        },
      });
      renderList();

      await documentRow('Open one');
      expect(namesInOrder()).toEqual(['Open one', 'Cancelled one']);
    },
    SLOW
  );
});

describe("the grid's loading, empty, error and incomplete-list states", () => {
  it(
    'a cut-short list says so once, with the noun; a complete list shows no notice',
    async () => {
      install({ list: { value: [eventRow(1, 'Signing call')], truncated: true } });
      renderList();

      await documentRow('Signing call');
      const notice = await screen.findByTestId('datagrid-truncated-notice', undefined, LOAD);
      expect(notice.textContent).toContain('only 1 event could be shown');
      expect(screen.getAllByTestId('datagrid-truncated-notice')).toHaveLength(1);
      expect(screen.queryByTestId('truncated-list-notice')).toBeNull();
      cleanup();

      install({ list: { value: [eventRow(1, 'Signing call')] } });
      renderList();
      await documentRow('Signing call');
      expect(screen.queryByTestId('datagrid-truncated-notice')).toBeNull();
    },
    SLOW
  );

  it(
    'a cut-short empty list says it could not be loaded, not that there are none',
    async () => {
      install({ list: { value: [], truncated: true } });
      renderList();

      const notice = await screen.findByTestId('datagrid-truncated-notice', undefined, LOAD);
      expect(notice.textContent).toContain('could not be loaded just now');
      expect(screen.queryByText('No events yet')).toBeNull();
    },
    SLOW
  );

  it(
    'a complete empty list is the shared empty state, and its sentence follows the create right (the Add event pointer only where it is offered)',
    async () => {
      install({ list: { value: [] } });
      renderList();
      const heading = await screen.findByText('No events yet', undefined, LOAD);
      const region = heading.closest('[role="status"]');
      expect(region?.getAttribute('data-size')).toBe('compact');
      expect(region?.textContent).toContain('No events have been added to this project yet.');
      expect(region?.textContent).not.toContain('Create Event');
      cleanup();

      install({ list: { value: [], canCreate: true, creatableEventTypes: EVENT_TYPES } });
      renderList();
      const headingB = await screen.findByText('No events yet', undefined, LOAD);
      expect(headingB.closest('[role="status"]')?.textContent).toContain(
        'Use the Create Event button to add the first event.'
      );
      cleanup();

      install({ list: { value: [], canCreate: true, creatableEventTypes: EVENT_TYPES } });
      renderList({ onCreateActionChange: vi.fn() });
      const headingC = await screen.findByText('No events yet', undefined, LOAD);
      expect(headingC.closest('[role="status"]')?.textContent).toContain('Use Add event above');
    },
    SLOW
  );

  it(
    'must-not-fire pair: a list with rows shows no empty state and no error',
    async () => {
      install({ list: { value: [eventRow(1, 'Signing call')] } });
      renderList();

      await documentRow('Signing call');
      expect(screen.queryByText('No events yet')).toBeNull();
      expect(screen.queryByRole('alert')).toBeNull();
      expect(screen.queryByText('Try again')).toBeNull();
    },
    SLOW
  );

  it(
    "a failed read (5xx) replaces the grid with the server's message and Try again, which re-reads and lists the rows",
    async () => {
      install({
        list: read =>
          read === 1
            ? {
                throws: new ApiError(
                  500,
                  JSON.stringify({ status: 500, title: 'x', detail: 'The events service is down.' })
                ),
              }
            : { value: [eventRow(1, 'Signing call')] },
      });
      renderList();

      expect(await screen.findByText('The events service is down.', undefined, LOAD)).toBeTruthy();
      expect(screen.queryByRole('grid')).toBeNull();
      expect(screen.queryByText('No events yet')).toBeNull();
      fireEvent.click(screen.getByRole('button', { name: 'Try again' }));

      await documentRow('Signing call');
      expect(screen.queryByText('The events service is down.')).toBeNull();
      expect(eventListReads()).toBe(2);
    },
    SLOW
  );

  it(
    'a 401 is the shared sign-in state and a 403 the denied state naming the record kind; neither is an error message with Try again',
    async () => {
      install({ list: { throws: new ApiError(401, '') } });
      renderList();
      expect(await screen.findByTestId('bff-access-signin', undefined, LOAD)).toBeTruthy();
      expect(screen.queryByText('Try again')).toBeNull();
      cleanup();

      install({ list: { throws: new ApiError(403, problem(403)) } });
      renderList();
      expect(await screen.findByText(/permission to view events on this project/, undefined, LOAD)).toBeTruthy();
      expect(screen.queryByTestId('bff-access-signin')).toBeNull();
    },
    SLOW
  );
});

describe('opening an event, and focus returning to its row', () => {
  it(
    "a click on the title opens that event's record over this one from this row's data, and names the Tasks and events section",
    async () => {
      const opener = vi.fn<OpenChildRecord>();
      install({ list: { value: [eventRow(1, 'First'), eventRow(2, 'Second', { sprk_description: 'Seeded text' })] } });
      renderList({ opener });

      const link = within(await documentRow('Second')).getByRole('button', { name: 'Second' });
      link.focus();
      fireEvent.click(link);

      expect(opener).toHaveBeenCalledTimes(1);
      const [entity, id, trigger, section, source] = opener.mock.calls[0];
      expect(entity).toBe('sprk_event');
      expect(id).toBe(eventGuid(2));
      expect(trigger).toBe(link);
      expect(section).toBe('tasksEvents');
      // The child opens from THIS row's data (a seed), and reads again through the list, never `GET /events/{id}`.
      expect(source?.seed?.sprk_name).toBe('Second');
      expect(source?.seed?.sprk_description).toBe('Seeded text');
      expect(typeof source?.read).toBe('function');
      expect(bffApiCall.mock.calls.some(c => /\/events\/[^/]+$/.test(String(c[0])))).toBe(false);
    },
    SLOW
  );

  it(
    'its Refresh read finds the row by id in the list, and a row no longer listed is the not-found state',
    async () => {
      const opener = vi.fn<OpenChildRecord>();
      install({ list: { value: [eventRow(1, 'First')], canDelete: true } });
      renderList({ opener });
      fireEvent.click(within(await documentRow('First')).getByRole('button', { name: 'First' }));
      const source = opener.mock.calls[0][4]!;

      await expect(source.read!(eventGuid(1))).resolves.toBeDefined();
      await expect(source.read!(eventGuid(404))).rejects.toThrow();
    },
    SLOW
  );

  it(
    'must-not-fire pair: with no opener (outside a template, or inside a child record) a click opens nothing, throws nothing and no row carries a focus key',
    async () => {
      install({ list: { value: [eventRow(1, 'First')] } });
      renderList({ opener: null });

      const link = within(await documentRow('First')).getByRole('button', { name: 'First' });
      expect(() => fireEvent.click(link)).not.toThrow();
      await new Promise(resolve => setTimeout(resolve, 100));
      expect(document.querySelector('[data-child-record]')).toBeNull();
      expect(screen.queryByRole('dialog')).toBeNull();
    },
    SLOW
  );

  it(
    'marks each title link with its event key, and again after the list re-reads',
    async () => {
      install({ list: { value: [eventRow(1, 'First'), eventRow(2, 'Second')] } });
      renderList({ opener: vi.fn() });

      await documentRow('First');
      const key = (n: number): HTMLElement | null =>
        document.querySelector<HTMLElement>(`[data-child-record="sprk_event:${eventGuid(n)}"]`);
      await waitFor(() => expect(key(1)?.textContent).toBe('First'), LOAD);
      expect(key(2)?.textContent).toBe('Second');
      expect(key(1)?.tagName).toBe('BUTTON');
      expect(document.querySelectorAll('[data-child-record]')).toHaveLength(2);
    },
    SLOW
  );
});

describe('after a successful delete a failed re-read says the event WAS deleted (D-25 review item 9)', () => {
  async function deleteMyHearing(reads: (n: number) => ListAnswer): Promise<void> {
    install({ list: reads });
    renderList();
    await documentRow('My hearing');
    fireEvent.click(await screen.findByRole('button', { name: 'Delete event My hearing' }, LOAD));
    const heading = await screen.findByText('Delete event');
    const confirm = heading.closest('[role="dialog"], [role="alertdialog"]') as HTMLElement;
    await new Promise(resolve => setTimeout(resolve, 350));
    fireEvent.click(within(confirm).getByRole('button', { name: 'Delete' }));
  }

  it(
    'must-fire: the re-read after the 204 fails, so the error says the event was deleted; Try again lists the rest and clears it',
    async () => {
      await deleteMyHearing(read => {
        if (read === 1)
          return {
            canDelete: true,
            value: [eventRow(1, 'My hearing', MINE_CAN), eventRow(2, 'Their hearing', THEIRS)],
          };
        if (read === 2) return { throws: new ApiError(500, problem(500)) };
        return { canDelete: true, value: [eventRow(2, 'Their hearing', THEIRS)] };
      });

      const bar = await screen.findByTestId('events-refresh-error', undefined, LOAD);
      expect(bar.textContent).toContain('The event was deleted, but the list could not be reloaded.');
      expect(bar.textContent).not.toContain('Events could not be loaded just now.');

      await waitFor(() => expect(document.querySelector('[role="dialog"], [role="alertdialog"]')).toBeNull(), LOAD);
      fireEvent.click(await screen.findByRole('button', { name: 'Try again' }, LOAD));
      expect(await screen.findByRole('button', { name: 'Their hearing' }, LOAD)).toBeTruthy();
      expect(screen.queryByTestId('events-refresh-error')).toBeNull();
    },
    SLOW
  );

  it(
    'must-fire: a late, aborted read that succeeds does not clear the message a later failed reload still needs',
    async () => {
      // Read 2 (right after the delete) fails and the bar says so. Then the grid's row source is called twice by the test, as
      // the grid does when its key changes: read 3 is superseded (its signal aborted) and read 4 is the one still wanted. Read 3
      // answers late with a success, then read 4 fails.
      let lists = 0;
      let releaseRead3!: () => void;
      let failRead4!: () => void;
      const read3 = new Promise<void>(resolve => (releaseRead3 = resolve));
      const read4 = new Promise<void>(
        (_resolve, reject) => (failRead4 = () => reject(new ApiError(500, problem(500))))
      );
      bffApiCall.mockReset();
      bffApiCall.mockImplementation(async (path: string, options?: RequestInit) => {
        if (options?.method === 'DELETE') return undefined;
        if (/\/assignable-people$/.test(path)) return { value: [] };
        if (/\/projects\/[^/]+\/events$/.test(path) && options?.method === undefined) {
          lists += 1;
          if (lists === 1) {
            return {
              canDelete: true,
              value: [eventRow(1, 'My hearing', MINE_CAN), eventRow(2, 'Their hearing', THEIRS)],
            };
          }
          if (lists === 2) throw new ApiError(500, problem(500));
          if (lists === 3) {
            await read3;
            return { canDelete: true, value: [eventRow(2, 'Their hearing', THEIRS)] };
          }
          await read4;
        }
        throw new Error(`unexpected BFF call ${options?.method ?? 'GET'} ${path}`);
      });
      renderList();
      await documentRow('My hearing');
      fireEvent.click(await screen.findByRole('button', { name: 'Delete event My hearing' }, LOAD));
      const heading = await screen.findByText('Delete event');
      const confirm = heading.closest('[role="dialog"], [role="alertdialog"]') as HTMLElement;
      await new Promise(resolve => setTimeout(resolve, 350));
      fireEvent.click(within(confirm).getByRole('button', { name: 'Delete' }));
      const failed = await screen.findByTestId('events-refresh-error', undefined, LOAD);
      expect(failed.textContent).toContain('The event was deleted, but the list could not be reloaded.');

      const readRows = gridProps.rowSource as unknown as (arg: { signal: AbortSignal }) => Promise<unknown>;
      expect(readRows).toBeTypeOf('function');
      const superseded = new AbortController();
      const wanted = new AbortController();
      const lateSuccess = readRows({ signal: superseded.signal });
      await waitFor(() => expect(lists).toBe(3), LOAD);
      superseded.abort();
      const failure = readRows({ signal: wanted.signal }).catch(() => 'failed');
      await waitFor(() => expect(lists).toBe(4), LOAD);

      // The aborted read 3 answers first (a success), then the read that is still wanted fails.
      releaseRead3();
      await lateSuccess;
      failRead4();
      await failure;

      await waitFor(
        () => expect(screen.getByTestId('events-refresh-error').textContent).toContain('The event was deleted'),
        LOAD
      );
      expect(screen.getByTestId('events-refresh-error').textContent).not.toContain(
        'Events could not be loaded just now.'
      );
    },
    SLOW
  );

  it(
    'must-not-fire: a failed read that did not follow a delete keeps the generic message',
    async () => {
      install({ list: { throws: new ApiError(500, problem(500)) } });
      renderList();
      const bar = await screen.findByText('Events could not be loaded just now.', undefined, LOAD);
      expect(bar.textContent).not.toContain('deleted');
    },
    SLOW
  );
});

describe('the name-link row tags never land on a row action (D-25 review item 11)', () => {
  it(
    'must-fire: an event with no name does not get its Delete icon button marked as the row link; a named row keeps its mark',
    async () => {
      const opener = vi.fn<OpenChildRecord>();
      install({
        list: { canDelete: true, value: [eventRow(1, '', MINE_CAN), eventRow(2, 'Named hearing', MINE_CAN)] },
      });
      renderList({ opener });

      const named = await documentRow('Named hearing');
      await waitFor(
        () =>
          expect(within(named).getByRole('button', { name: 'Named hearing' }).hasAttribute('data-child-record')).toBe(
            true
          ),
        LOAD
      );
      const deletes = await screen.findAllByRole('button', { name: /^Delete/ }, LOAD);
      expect(deletes).toHaveLength(2);
      for (const button of deletes) expect(button.hasAttribute('data-child-record')).toBe(false);
      // Must-not-fire pair: no button of the nameless row carries a mark at all.
      const rows = screen.getAllByRole('row').filter(r => r.querySelector('[role="gridcell"]') !== null);
      expect(rows[0].querySelector('[data-child-record]')).toBeNull();
    },
    SLOW
  );
});

describe('Delete is a row action behind ONE gate: an explicit row canDelete AND an event the caller created', () => {
  const deleteButtons = (): HTMLElement[] => screen.queryAllByRole('button', { name: /^Delete event / });

  it(
    "must-fire: exactly the caller's own events, with the list allowing delete, offer Delete, each named for its row",
    async () => {
      install({
        list: {
          canDelete: true,
          value: [
            eventRow(1, 'My hearing', MINE_CAN),
            eventRow(2, 'Their hearing', THEIRS_CAN),
            eventRow(3, 'Unstamped hearing', { canDelete: true }),
          ],
        },
      });
      renderList();

      await documentRow('My hearing');
      await waitFor(() => expect(deleteButtons()).toHaveLength(1), LOAD);
      expect(deleteButtons()[0].getAttribute('aria-label')).toBe('Delete event My hearing');
      expect(within(await documentRow('Their hearing')).queryByRole('button', { name: /^Delete/ })).toBeNull();
      expect(within(await documentRow('Unstamped hearing')).queryByRole('button', { name: /^Delete/ })).toBeNull();
    },
    SLOW
  );

  it.each([
    ['the list says canDelete false', { canDelete: false }, MINE],
    ['the list says nothing (an older BFF)', {}, MINE],
    ["the row's own canDelete is false", { canDelete: true }, { ...MINE, canDelete: false }],
    // D-58: the list allowing delete and the creator stamp are not enough; the row must say canDelete true itself.
    [
      "the row's own canDelete is absent (the list says true and the row is creator-stamped)",
      { canDelete: true },
      MINE,
    ],
  ])(
    'must-fire: the creator is offered no Delete when %s',
    async (_label, listExtra, rowExtra) => {
      install({ list: { ...listExtra, value: [eventRow(1, 'My hearing', rowExtra)] } });
      renderList();

      await documentRow('My hearing');
      await new Promise(resolve => setTimeout(resolve, 300));
      expect(deleteButtons()).toHaveLength(0);
    },
    SLOW
  );

  it(
    "must-not-fire pair: the row's own canDelete true (a Dataverse-decided caller's row) with the list allowing it keeps Delete",
    async () => {
      install({ list: { canDelete: true, value: [eventRow(1, 'My hearing', { ...MINE, canDelete: true })] } });
      renderList();

      await documentRow('My hearing');
      await waitFor(() => expect(deleteButtons()).toHaveLength(1), LOAD);
    },
    SLOW
  );

  it(
    'a caller whose identity is unknown is offered no Delete at all',
    async () => {
      install({ list: { canDelete: true, value: [eventRow(1, 'My hearing', MINE_CAN)] } });
      renderList({ callerIdentity: null });

      await documentRow('My hearing');
      await new Promise(resolve => setTimeout(resolve, 300));
      expect(deleteButtons()).toHaveLength(0);
    },
    SLOW
  );

  it('the gate itself: a row shows Delete only for an explicit canDelete true AND a creator match (the one place the rule lives)', () => {
    const row = (extra: Record<string, unknown>): Record<string, unknown> => ({ ...eventRow(1, 'E', MINE), ...extra });
    expect(eventRowDeleteVisible(row({ canDelete: true }), caller)).toBe(true);
    // Each missing condition hides it (hide, never disable).
    expect(eventRowDeleteVisible(row({ canDelete: false }), caller)).toBe(false);
    expect(eventRowDeleteVisible(row({ canDelete: undefined }), caller)).toBe(false);
    expect(eventRowDeleteVisible(row({ canDelete: null }), caller)).toBe(false);
    expect(eventRowDeleteVisible(row({ canDelete: true, ...THEIRS }), caller)).toBe(false);
    expect(eventRowDeleteVisible(row({ canDelete: true }), null)).toBe(false);
    expect(eventRowDeleteVisible(row({ canDelete: true }), undefined)).toBe(false);
  });

  it(
    'a confirmed delete removes the event on the 204 (the grid re-reads and the row is gone), and the others stay',
    async () => {
      let deleted = false;
      install({
        list: () => ({
          canDelete: true,
          value: deleted
            ? [eventRow(2, 'Their hearing', THEIRS)]
            : [eventRow(1, 'My hearing', MINE_CAN), eventRow(2, 'Their hearing', THEIRS_CAN)],
        }),
        onDelete: () => {
          deleted = true;
          return undefined;
        },
      });
      renderList();

      await documentRow('My hearing');
      fireEvent.click(await screen.findByRole('button', { name: 'Delete event My hearing' }, LOAD));
      const heading = await screen.findByText('Delete event');
      const confirm = heading.closest('[role="dialog"], [role="alertdialog"]') as HTMLElement;
      await new Promise(resolve => setTimeout(resolve, 350));
      fireEvent.click(within(confirm).getByRole('button', { name: 'Delete' }));

      // The confirmation closes first (while it is open the page behind it is hidden from the accessibility tree, which
      // would make a "row is gone" query pass for nothing).
      await waitFor(() => expect(document.querySelector('[role="dialog"], [role="alertdialog"]')).toBeNull(), LOAD);
      expect(await screen.findByRole('button', { name: 'Their hearing' }, LOAD)).toBeTruthy();
      await waitFor(() => expect(screen.queryByRole('button', { name: 'My hearing' })).toBeNull(), LOAD);
      expect(bffApiCall.mock.calls.filter(c => (c[1] as RequestInit | undefined)?.method === 'DELETE')).toEqual([
        [`/api/v1/external/events/${eventGuid(1)}`, { method: 'DELETE' }],
      ]);
      expect(eventListReads()).toBe(2);
    },
    SLOW
  );

  it(
    'a refused delete (403) shows the error and the row stays; cancelling the confirmation deletes nothing',
    async () => {
      install({
        list: { canDelete: true, value: [eventRow(1, 'My hearing', MINE_CAN)] },
        onDelete: () => {
          throw new ApiError(
            403,
            JSON.stringify({ status: 403, title: 'refused', reasonCode: 'sdap.access.deny.delete_own' })
          );
        },
      });
      renderList();

      await documentRow('My hearing');
      fireEvent.click(await screen.findByRole('button', { name: 'Delete event My hearing' }, LOAD));
      const heading = await screen.findByText('Delete event');
      const confirm = heading.closest('[role="dialog"], [role="alertdialog"]') as HTMLElement;
      await new Promise(resolve => setTimeout(resolve, 350));
      fireEvent.click(within(confirm).getByRole('button', { name: 'Delete' }));

      await screen.findByText(/cannot delete this event.*Nothing was deleted/, undefined, LOAD);
      await waitFor(() => expect(document.querySelector('[role="dialog"], [role="alertdialog"]')).toBeNull(), LOAD);
      expect(await screen.findByRole('button', { name: 'My hearing' }, LOAD)).toBeTruthy();
    },
    SLOW
  );
});

describe('Add event and the create path', () => {
  it(
    'outside a template the list brings its own Create Event button only when the right is known true AND a type may be picked',
    async () => {
      install({ list: { value: [eventRow(1, 'First')], canCreate: true, creatableEventTypes: EVENT_TYPES } });
      renderList({ accessLevel: undefined });
      await documentRow('First');
      expect(await screen.findByRole('button', { name: 'Create Event' }, LOAD)).toBeTruthy();
      cleanup();

      // Each missing condition hides it (hide, don't disable).
      for (const list of [
        { value: [eventRow(1, 'First')], canCreate: false, creatableEventTypes: EVENT_TYPES },
        { value: [eventRow(1, 'First')], canCreate: true, creatableEventTypes: [] },
        { value: [eventRow(1, 'First')], canCreate: true },
        { value: [eventRow(1, 'First')] },
      ]) {
        install({ list });
        renderList();
        await documentRow('First');
        await new Promise(resolve => setTimeout(resolve, 200));
        expect(screen.queryByRole('button', { name: 'Create Event' })).toBeNull();
        cleanup();
      }
    },
    SLOW
  );

  it(
    'inside a record template the list shows no button of its own and offers Add event to the section through the reporter',
    async () => {
      const report = vi.fn();
      install({ list: { value: [eventRow(1, 'First')], canCreate: true, creatableEventTypes: EVENT_TYPES } });
      renderList({ onCreateActionChange: report });

      await documentRow('First');
      expect(screen.queryByRole('button', { name: 'Create Event' })).toBeNull();
      await waitFor(() => expect(report.mock.calls.some(c => c[0] !== null && c[0] !== undefined)).toBe(true), LOAD);
    },
    SLOW
  );

  it(
    'a create posts the new event and the list re-reads (the grid reads page 1 again and shows the new row)',
    async () => {
      let created = false;
      install({
        list: () => ({
          canCreate: true,
          creatableEventTypes: EVENT_TYPES,
          value: created ? [eventRow(1, 'First'), eventRow(7, 'Brand new')] : [eventRow(1, 'First')],
        }),
        onPost: body => {
          created = true;
          expect((body as { sprk_name?: string }).sprk_name).toBe('Brand new');
          return { sprk_eventid: eventGuid(7) };
        },
      });
      renderList();

      await documentRow('First');
      fireEvent.click(await screen.findByRole('button', { name: 'Create Event' }, LOAD));
      const dialog = await screen.findByRole('dialog', undefined, LOAD);
      fireEvent.change(within(dialog).getByPlaceholderText('Enter event title'), { target: { value: 'Brand new' } });
      fireEvent.change(within(dialog).getAllByRole('combobox')[0], { target: { value: EVENT_TYPES[1].id } });
      fireEvent.click(within(dialog).getByRole('button', { name: 'Create Event' }));

      await documentRow('Brand new');
      expect(eventListReads()).toBe(2);
    },
    SLOW
  );
});
