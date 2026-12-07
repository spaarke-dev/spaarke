/**
 * R4 D-25 (#2960): the record Invoices list is the shared grid. The hand-rolled `<ul>` of row buttons is gone, so the contract
 * is now the grid's own over the same module read: the configured columns (Invoice, Status, Review detail, Total) at fixed
 * widths, ellipsis with a tooltip, the grid's loading / empty / error / incomplete-list states, the Review detail gate, the
 * name link that opens the invoice over the record, and focus coming back to that row after the section re-reads.
 *
 * Real: `InvoicesSection`, the shared `ExternalDataGrid` / `DataGrid` over a stub Dataverse client that serves the COMMITTED
 * configuration (`config/external-record-invoices.gridconfiguration.json`, see `documentsGridHarness`), `useChildRecordRowTags`.
 * Substituted: the network seam (`bffApiCall`). Each must-fire check has a must-not-fire pair.
 */
import * as React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { INVOICES_GRID_FILE, INVOICES_GRID_ID, documentRow, gridQueries, reportCutOff } from './documentsGridHarness';

const { bffApiCall } = vi.hoisted(() => ({ bffApiCall: vi.fn() }));

vi.mock('../src/auth/bff-client', async () => {
  const actual = await vi.importActual<typeof import('../src/auth/bff-client')>('../src/auth/bff-client');
  return { ...actual, bffApiCall };
});
vi.mock('../src/services/gridDataverseClient', async () => (await import('./documentsGridHarness')).gridClientModule());

import { RECORD_DETAIL_ENTITIES } from '../src/components/detail/RecordDetailFields';
import { ChildRecordContext, type OpenChildRecord } from '../src/components/record/childRecord';
import type { RecordSectionContext } from '../src/components/record/recordTemplate.types';
import {
  INVOICE_COLUMNS,
  InvoicesSection,
  RECORD_INVOICES_GRID,
} from '../src/components/record/sections/InvoicesSection';

const SLOW = { timeout: 60000 };
const LOAD = { timeout: 15000 };
const guid = (n: number): string => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;
const MATTER = guid(201);
const OTHER_MATTER = guid(202);

const TERMS = 659490000;
const TERMS_TEXT = 'Waiting for billing terms';
const IN_REVIEW = 1;
const PAID = 659490002;

/** An option set as the module fetch seam returns it (the SDK object, not a bare number). */
const sdk = (value: number | null): { value: number | null; extensionData: null } => ({ value, extensionData: null });

/** A row as the module fetch seam returns it: raw values plus the BFF's `@formattedValues` display strings. */
const invoice = (n: number, number: string | null, extra: Record<string, unknown> = {}): Record<string, unknown> => ({
  sprk_invoiceid: guid(500 + n),
  sprk_name: `Invoice name ${n}`,
  sprk_invoicenumber: number,
  sprk_invoicedate: '2026-02-01T00:00:00Z',
  statuscode: sdk(IN_REVIEW),
  sprk_totalamount: { value: 100 * n, extensionData: null },
  '@formattedValues': { statuscode: 'In Review', sprk_totalamount: `$${100 * n}.00` },
  ...extra,
});

interface FetchAnswer {
  entities?: Array<Record<string, unknown>>;
  moreRecords?: boolean;
  fail?: boolean;
}

/** The module fetch answers `answer`; any other path fails the test loudly. */
function fetchAnswers(answer: FetchAnswer): void {
  bffApiCall.mockImplementation(async (path: string) => {
    if (!path.endsWith('/api/dataverse/fetch')) throw new Error(`unexpected path ${path}`);
    if (answer.fail) throw new Error('boom');
    return { entities: answer.entities ?? [], moreRecords: answer.moreRecords === true };
  });
}

/** The fetch bodies the list read (one per read), parsed. */
const fetchBodies = (): Array<{ entityName: string; fetchXml: string }> =>
  bffApiCall.mock.calls
    .filter(c => String(c[0]).endsWith('/api/dataverse/fetch'))
    .map(c => JSON.parse(String((c[1] as RequestInit).body)) as { entityName: string; fetchXml: string });

const baseContext = (over: Partial<RecordSectionContext> = {}): RecordSectionContext =>
  ({
    detail: RECORD_DETAIL_ENTITIES.sprk_matter,
    recordId: MATTER,
    refreshSignal: 0,
    headerActions: [],
    ...over,
  }) as unknown as RecordSectionContext;

const tree = (context: RecordSectionContext, opener: OpenChildRecord | null): React.ReactElement => (
  <FluentProvider theme={webLightTheme}>
    <ChildRecordContext.Provider value={opener}>
      <InvoicesSection {...context} />
    </ChildRecordContext.Provider>
  </FluentProvider>
);

function renderSection(opener: OpenChildRecord | null = null, over: Partial<RecordSectionContext> = {}) {
  const view = render(tree(baseContext(over), opener));
  return {
    rerender: (next: Partial<RecordSectionContext>) => view.rerender(tree(baseContext({ ...over, ...next }), opener)),
  };
}

beforeEach(() => {
  bffApiCall.mockReset();
  gridQueries.length = 0;
  localStorage.clear();
});

afterEach(() => {
  cleanup();
  delete (HTMLElement.prototype as unknown as Record<string, unknown>).clientWidth;
  delete (HTMLElement.prototype as unknown as Record<string, unknown>).scrollWidth;
  vi.restoreAllMocks();
});

describe('the Invoices list is the shared grid on the committed configuration', () => {
  it('names the grid the committed configuration file defines (no drift between the constant and the file)', () => {
    expect(RECORD_INVOICES_GRID).toBe(INVOICES_GRID_ID);
    expect(INVOICES_GRID_FILE.id).toBe(INVOICES_GRID_ID);
    expect(INVOICES_GRID_FILE.entity).toBe('sprk_invoice');
  });

  it('the configuration carries the inventoried columns at fixed widths, truncation, sorting and no default command', () => {
    const config = INVOICES_GRID_FILE.configJson as {
      columns: Record<string, { label?: string; width?: number; hidden?: boolean }>;
      display: { truncateWithTooltip?: boolean };
      behavior: { enableSorting?: boolean; enableColumnResize?: boolean; selectionMode?: string };
      commandBar: { showDefaultCommands: Record<string, boolean> };
    };
    expect(
      ['sprk_invoicenumber', 'statuscode', 'sprk_reviewdetail', 'sprk_totalamount'].map(c => config.columns[c].label)
    ).toEqual(['Invoice', 'Status', 'Review detail', 'Total']);
    expect(
      ['sprk_invoicenumber', 'statuscode', 'sprk_reviewdetail', 'sprk_totalamount'].map(c => config.columns[c].width)
    ).toEqual([200, 150, 260, 140]);
    expect(config.display.truncateWithTooltip).toBe(true);
    expect(config.behavior.enableSorting).toBe(true);
    expect(config.behavior.enableColumnResize).toBe(true);
    expect(config.behavior.selectionMode).toBe('none');
    expect(Object.values(config.commandBar.showDefaultCommands).every(on => on === false)).toBe(true);
  });

  it(
    'draws the configured columns with the values of the module read, and no actions column',
    async () => {
      fetchAnswers({
        entities: [invoice(1, 'INV-1', { sprk_reviewdetail: sdk(TERMS) })],
      });
      renderSection();

      const body = await documentRow('INV-1');
      const grid = body.closest('[role="grid"]') as HTMLElement;
      const headers = within(grid)
        .getAllByRole('columnheader')
        .map(h => h.textContent);
      expect(headers).toEqual(['Invoice', 'Status', 'Review detail', 'Total']);
      expect(within(body).getByText('In Review')).toBeTruthy();
      expect(within(body).getByText(TERMS_TEXT)).toBeTruthy();
      expect(within(body).getByText('$100.00')).toBeTruthy();
      // Must-not-fire: an invoice has no row action (it is opened), so the name link is the row's only button.
      expect(within(body).getAllByRole('button')).toHaveLength(1);
      expect(headers).not.toContain('Actions');
    },
    SLOW
  );

  it(
    'reads once per load through the module fetch seam, filtered by this record and newest first, and runs no FetchXML of its own',
    async () => {
      fetchAnswers({ entities: [invoice(1, 'INV-1')] });
      renderSection();

      await documentRow('INV-1');
      const bodies = fetchBodies();
      expect(bodies).toHaveLength(1);
      expect(bodies[0].entityName).toBe('sprk_invoice');
      expect(bodies[0].fetchXml).toContain(`<condition attribute="sprk_matter" operator="eq" value="${MATTER}"/>`);
      expect(bodies[0].fetchXml).toContain('<order attribute="sprk_invoicedate" descending="true"/>');
      for (const column of INVOICE_COLUMNS) expect(bodies[0].fetchXml).toContain(`<attribute name="${column}"/>`);
      // Nothing else is read: the grid's own configuration and metadata come from the (stubbed) Dataverse client.
      expect(bffApiCall).toHaveBeenCalledTimes(1);
      expect(gridQueries).toEqual([]);
    },
    SLOW
  );

  it(
    'must-not-fire pair: another record reads its own rows, and a record with no invoice lookup reads nothing',
    async () => {
      fetchAnswers({ entities: [invoice(2, 'INV-2')] });
      renderSection(null, { recordId: OTHER_MATTER });
      await documentRow('INV-2');
      expect(fetchBodies()[0].fetchXml).toContain(`value="${OTHER_MATTER}"`);
      expect(fetchBodies()[0].fetchXml).not.toContain(MATTER);
      cleanup();

      bffApiCall.mockClear();
      renderSection(null, { detail: { ...RECORD_DETAIL_ENTITIES.sprk_matter, invoicesBy: undefined } });
      await new Promise(resolve => setTimeout(resolve, 200));
      expect(screen.queryByTestId('record-detail-invoices')).toBeNull();
      expect(bffApiCall).not.toHaveBeenCalled();
    },
    SLOW
  );

  it(
    'the Invoice cell is the number, or the name when the number is blank, or a dash when both are',
    async () => {
      fetchAnswers({
        entities: [
          invoice(1, 'INV-1'),
          invoice(2, null),
          invoice(3, '', { sprk_name: null }),
          invoice(4, null, { sprk_name: '' }),
        ],
      });
      renderSection();

      await documentRow('INV-1');
      await documentRow('Invoice name 2');
      expect(screen.getAllByRole('button', { name: '—' })).toHaveLength(2);
      // Must-not-fire: an invoice that has a number shows the number, not its name.
      expect(screen.queryByRole('button', { name: 'Invoice name 1' })).toBeNull();
    },
    SLOW
  );

  it(
    'shows the Review detail only while the invoice is In Review (the one gate), and nothing for any other status',
    async () => {
      fetchAnswers({
        entities: [
          invoice(1, 'INV-REVIEW', { sprk_reviewdetail: sdk(TERMS) }),
          invoice(2, 'INV-PAID', {
            statuscode: sdk(PAID),
            sprk_reviewdetail: sdk(TERMS),
            '@formattedValues': { statuscode: 'Paid' },
          }),
          invoice(3, 'INV-BLANK', { sprk_reviewdetail: sdk(null) }),
        ],
      });
      renderSection();

      const inReview = await documentRow('INV-REVIEW');
      const paid = await documentRow('INV-PAID');
      const blank = await documentRow('INV-BLANK');
      expect(within(inReview).getByText(TERMS_TEXT)).toBeTruthy();
      expect(within(paid).queryByText(TERMS_TEXT)).toBeNull();
      expect(within(paid).getByText('Paid')).toBeTruthy();
      expect(blank.textContent).not.toContain(TERMS_TEXT);
    },
    SLOW
  );
});

describe("the host-drawn Review detail cell is the grid's own truncated cell (D-25 review F1)", () => {
  const LONGEST = 'Waiting for the firm to be confirmed';
  const FIRM = 659490002;

  it(
    'must-fire: the longest label is in a truncated cell that clips overflow, keeps the full text, and shows it in the tooltip when cut off',
    async () => {
      fetchAnswers({ entities: [invoice(1, 'INV-LONG', { sprk_reviewdetail: sdk(FIRM) })] });
      renderSection();

      const body = await documentRow('INV-LONG');
      const host = within(body).getByTestId('invoice-review-detail');
      const cell = host.querySelector('[data-truncate-cell]') as HTMLElement;
      expect(cell).not.toBeNull();
      expect(cell.textContent).toBe(LONGEST);
      const style = getComputedStyle(cell);
      expect(style.textOverflow).toBe('ellipsis');
      expect(style.overflow).toBe('hidden');
      expect(style.whiteSpace).toBe('nowrap');
      // It is the Review detail column's cell.
      expect(host.closest('[role="gridcell"]')).toBe(within(body).getAllByRole('gridcell')[2]);

      // Cut off: the themed tooltip carries the full text (hover), and so does keyboard focus of the grid cell.
      reportCutOff(cell);
      fireEvent.pointerEnter(cell);
      fireEvent.mouseEnter(cell);
      expect((await screen.findByRole('tooltip', undefined, { timeout: 15000 })).textContent).toBe(LONGEST);
    },
    SLOW
  );

  it(
    'must-not-fire: a cell that fits shows no tooltip on hover or on focus of its grid cell',
    async () => {
      fetchAnswers({ entities: [invoice(1, 'INV-LONG', { sprk_reviewdetail: sdk(FIRM) })] });
      renderSection();

      const body = await documentRow('INV-LONG');
      const host = within(body).getByTestId('invoice-review-detail');
      const cell = host.querySelector('[data-truncate-cell]') as HTMLElement;
      fireEvent.pointerEnter(cell);
      fireEvent.mouseEnter(cell);
      fireEvent.focusIn(host.closest('[role="gridcell"]') as HTMLElement);
      await new Promise(resolve => setTimeout(resolve, 700));
      expect(screen.queryByRole('tooltip')).toBeNull();
    },
    SLOW
  );

  it(
    'must-not-fire: a blank review detail (In Review), a status that is not In Review, and an unknown value render no cell at all',
    async () => {
      fetchAnswers({
        entities: [
          invoice(1, 'INV-BLANK', { sprk_reviewdetail: sdk(null) }),
          invoice(2, 'INV-PAID', {
            statuscode: sdk(PAID),
            sprk_reviewdetail: sdk(FIRM),
            '@formattedValues': { statuscode: 'Paid' },
          }),
          invoice(3, 'INV-UNKNOWN', { sprk_reviewdetail: sdk(123456789) }),
        ],
      });
      renderSection();

      for (const number of ['INV-BLANK', 'INV-PAID', 'INV-UNKNOWN']) {
        const body = await documentRow(number);
        expect(within(body).queryByTestId('invoice-review-detail'), number).toBeNull();
        expect(body.textContent, number).not.toContain(LONGEST);
        expect(body.querySelector('[title]'), number).toBeNull();
      }
    },
    SLOW
  );
});

describe('column sizing, truncation and resize', () => {
  const widthOf = (el: Element): number => parseInt((el as HTMLElement).style.width, 10);
  const LONG = 'INV-2026-000123-A-VERY-LONG-INVOICE-NUMBER-THAT-CANNOT-FIT-IN-ITS-COLUMN-AT-THE-MODAL-WIDTH';

  it(
    'at 1000px the four columns are sized, fit the container, and header and body cells of a column agree',
    async () => {
      Object.defineProperty(HTMLElement.prototype, 'clientWidth', { configurable: true, get: () => 1000 });
      fetchAnswers({ entities: [invoice(1, 'INV-1')] });
      renderSection();

      const grid = (await documentRow('INV-1')).closest('[role="grid"]') as HTMLElement;
      const sized = (role: 'columnheader' | 'gridcell'): HTMLElement[] =>
        within(grid)
          .getAllByRole(role)
          .filter(c => c.style.width !== '') as HTMLElement[];
      const headers = sized('columnheader');
      const cells = sized('gridcell');
      expect(headers.map(h => h.textContent)).toEqual(['Invoice', 'Status', 'Review detail', 'Total']);
      expect(cells).toHaveLength(headers.length);
      headers.forEach((h, i) => {
        expect(widthOf(cells[i])).toBe(widthOf(h));
        expect(cells[i].style.maxWidth).toBe(h.style.maxWidth);
        expect(widthOf(h)).toBeGreaterThanOrEqual(80);
      });
      expect(headers.reduce((sum, h) => sum + widthOf(h), 0)).toBeLessThanOrEqual(1000);
    },
    SLOW
  );

  it(
    'the columns are resizable (a resize handle on each column edge)',
    async () => {
      // The grid sizes its columns from the container's measured width (jsdom has none until a test says so).
      Object.defineProperty(HTMLElement.prototype, 'clientWidth', { configurable: true, get: () => 1000 });
      fetchAnswers({ entities: [invoice(1, 'INV-1')] });
      renderSection();

      const grid = (await documentRow('INV-1')).closest('[role="grid"]') as HTMLElement;
      const headers = within(grid).getAllByRole('columnheader');
      expect(headers).toHaveLength(4);
      // The grid draws a handle on the edge between two columns, so the last column has none (the same as every grid).
      const handles = headers.map(h => h.querySelectorAll('.fui-TableResizeHandle').length);
      expect(handles).toEqual([1, 1, 1, 0]);
    },
    SLOW
  );

  /** jsdom has no layout, so a cell is "cut off" only if the test says so (the grid's own overflow test). */
  function stubOverflow(): void {
    Object.defineProperty(HTMLElement.prototype, 'scrollWidth', {
      configurable: true,
      get(this: HTMLElement) {
        return (this.textContent ?? '').length > 40 ? 900 : 10;
      },
    });
    Object.defineProperty(HTMLElement.prototype, 'clientWidth', {
      configurable: true,
      get(this: HTMLElement) {
        return this.hasAttribute('data-truncate-cell') ? 100 : 1000;
      },
    });
  }

  it(
    'an invoice number that does not fit ends in an ellipsis wrapper and shows its full text in a tooltip when its cell is focused',
    async () => {
      stubOverflow();
      fetchAnswers({ entities: [invoice(1, LONG)] });
      renderSection();

      const body = await documentRow(LONG);
      const cell = within(body).getByText(LONG).closest('[role="gridcell"]') as HTMLElement;
      expect(cell.querySelector('[data-truncate-cell]')).not.toBeNull();

      expect(screen.queryByRole('tooltip')).toBeNull();
      fireEvent.focusIn(cell);
      expect((await screen.findByRole('tooltip', undefined, LOAD)).textContent).toBe(LONG);
    },
    SLOW
  );

  it(
    'must-not-fire pair: a short invoice number that fits shows no tooltip when its cell is focused',
    async () => {
      stubOverflow();
      fetchAnswers({ entities: [invoice(1, 'INV-1')] });
      renderSection();

      const body = await documentRow('INV-1');
      const cell = within(body).getByText('INV-1').closest('[role="gridcell"]') as HTMLElement;
      expect(cell.querySelector('[data-truncate-cell]')).not.toBeNull();
      fireEvent.focusIn(cell);
      await new Promise(resolve => setTimeout(resolve, 600));
      expect(screen.queryByRole('tooltip')).toBeNull();
    },
    SLOW
  );
});

describe("the grid's own loading, error, incomplete-list and empty states replace the SPA's", () => {
  it(
    'a cut-short list says so once, with the noun, and is the grid notice (not the SPA notice)',
    async () => {
      fetchAnswers({ entities: [invoice(1, 'INV-1')], moreRecords: true });
      renderSection();

      await documentRow('INV-1');
      const notice = await screen.findByTestId('datagrid-truncated-notice');
      expect(notice.textContent).toContain('This list is incomplete: only 1 invoice could be shown');
      expect(screen.queryByTestId('truncated-list-notice')).toBeNull();
      expect(screen.getAllByTestId('datagrid-truncated-notice')).toHaveLength(1);
    },
    SLOW
  );

  it(
    'a cut-short empty list says it could not be loaded, not that there are none',
    async () => {
      fetchAnswers({ entities: [], moreRecords: true });
      renderSection();

      const notice = await screen.findByTestId('datagrid-truncated-notice', undefined, LOAD);
      expect(notice.textContent).toContain('The invoices could not be loaded just now');
      expect(notice.textContent).toContain('does not mean there are none');
      expect(screen.queryByText('No invoices')).toBeNull();
    },
    SLOW
  );

  it(
    'must-not-fire pair: a complete list shows no notice',
    async () => {
      fetchAnswers({ entities: [invoice(1, 'INV-1'), invoice(2, 'INV-2')] });
      renderSection();

      await documentRow('INV-2');
      expect(screen.queryByTestId('datagrid-truncated-notice')).toBeNull();
    },
    SLOW
  );

  it(
    'a complete empty list shows the shared empty state with the same heading and sentence, and no notice',
    async () => {
      fetchAnswers({ entities: [] });
      renderSection();

      const heading = await screen.findByText('No invoices', undefined, LOAD);
      const region = heading.closest('[role="status"]');
      expect(region?.getAttribute('data-size')).toBe('compact');
      expect(region?.textContent).toContain('No invoices for this record.');
      expect(screen.queryByTestId('datagrid-truncated-notice')).toBeNull();
    },
    SLOW
  );

  it(
    'must-not-fire pair: a list with rows shows no empty state',
    async () => {
      fetchAnswers({ entities: [invoice(1, 'INV-1')] });
      renderSection();

      await documentRow('INV-1');
      expect(screen.queryByText('No invoices')).toBeNull();
    },
    SLOW
  );

  it(
    'a failed read shows the user-fit message in the grid banner, no rows and no empty state',
    async () => {
      vi.spyOn(console, 'error').mockImplementation(() => undefined);
      fetchAnswers({ fail: true });
      renderSection();

      const banner = await screen.findByRole('alert', undefined, LOAD);
      expect(banner.textContent).toBe('The invoices could not be loaded just now.');
      // No server detail leaks into the banner.
      expect(banner.textContent).not.toContain('boom');
      expect(screen.queryByText('No invoices')).toBeNull();
      expect(screen.queryByRole('button', { name: /INV/ })).toBeNull();
    },
    SLOW
  );

  it(
    'must-not-fire pair: a successful read shows no error banner',
    async () => {
      fetchAnswers({ entities: [invoice(1, 'INV-1')] });
      renderSection();

      await documentRow('INV-1');
      expect(screen.queryByRole('alert')).toBeNull();
    },
    SLOW
  );
});

describe('opening an invoice, and focus returning to its row', () => {
  it(
    "a click on the name opens that invoice's record over this one and names the Invoices section to re-read",
    async () => {
      const opener = vi.fn<OpenChildRecord>();
      fetchAnswers({ entities: [invoice(1, 'INV-1'), invoice(2, 'INV-2')] });
      renderSection(opener);

      const link = within(await documentRow('INV-2')).getByRole('button', { name: 'INV-2' });
      link.focus();
      fireEvent.click(link);

      expect(opener).toHaveBeenCalledTimes(1);
      expect(opener).toHaveBeenCalledWith('sprk_invoice', guid(502), link, 'invoices');
    },
    SLOW
  );

  it(
    'must-not-fire pair: with no opener (inside a child record) a click opens nothing and does not throw',
    async () => {
      fetchAnswers({ entities: [invoice(1, 'INV-1')] });
      renderSection(null);

      const link = within(await documentRow('INV-1')).getByRole('button', { name: 'INV-1' });
      expect(() => fireEvent.click(link)).not.toThrow();
      expect(fetchBodies()).toHaveLength(1);
      // And no row carries a focus-return marker: nothing opens from it.
      await new Promise(resolve => setTimeout(resolve, 100));
      expect(document.querySelector('[data-child-record]')).toBeNull();
    },
    SLOW
  );

  const rowKey = (id: string): HTMLElement | null =>
    document.querySelector<HTMLElement>(`[data-child-record="sprk_invoice:${id}"]`);

  it(
    'marks each name link with its invoice key, and marks it again after the list re-reads (Refresh or a closed child)',
    async () => {
      fetchAnswers({ entities: [invoice(1, 'INV-1'), invoice(2, 'INV-2')] });
      const view = renderSection(vi.fn());

      await documentRow('INV-1');
      await waitFor(() => expect(rowKey(guid(501))?.textContent).toBe('INV-1'), LOAD);
      expect(rowKey(guid(502))?.textContent).toBe('INV-2');
      expect(rowKey(guid(501))?.tagName).toBe('BUTTON');

      // The template's refresh signal re-reads the list in place: the same keys are on the links of the new draw.
      view.rerender({ refreshSignal: 1 });
      await waitFor(() => expect(fetchBodies()).toHaveLength(2), LOAD);
      await waitFor(() => expect(rowKey(guid(502))?.textContent).toBe('INV-2'), LOAD);
      expect(document.querySelectorAll('[data-child-record]')).toHaveLength(2);
    },
    SLOW
  );

  it(
    'a re-read draws the new rows and drops the old ones (a row that left the list is no longer a focus target)',
    async () => {
      fetchAnswers({ entities: [invoice(1, 'INV-1'), invoice(2, 'INV-2')] });
      const view = renderSection(vi.fn());
      await documentRow('INV-2');

      fetchAnswers({ entities: [invoice(1, 'INV-1')] });
      view.rerender({ refreshSignal: 1 });

      await waitFor(() => expect(screen.queryByRole('button', { name: 'INV-2' })).toBeNull(), LOAD);
      expect(rowKey(guid(502))).toBeNull();
      await waitFor(() => expect(rowKey(guid(501))?.textContent).toBe('INV-1'), LOAD);
    },
    SLOW
  );

  it(
    'two invoices with the same number each get their own key, in the order the list was read',
    async () => {
      fetchAnswers({ entities: [invoice(1, 'INV-SAME'), invoice(2, 'INV-SAME')] });
      renderSection(vi.fn());

      await screen.findAllByRole('button', { name: 'INV-SAME' }, LOAD);
      await waitFor(() => expect(document.querySelectorAll('[data-child-record]')).toHaveLength(2), LOAD);
      const keys = Array.from(document.querySelectorAll('[data-child-record]')).map(el =>
        el.getAttribute('data-child-record')
      );
      expect(keys).toEqual([`sprk_invoice:${guid(501)}`, `sprk_invoice:${guid(502)}`]);
    },
    SLOW
  );
});

describe('the section around the list is unchanged', () => {
  it(
    'keeps the Invoices card, its header actions (Submit invoice) and its test id',
    async () => {
      fetchAnswers({ entities: [invoice(1, 'INV-1')] });
      const onClick = vi.fn();
      const submit = { key: 'submit-invoice', tooltip: 'Submit invoice', icon: <span />, onClick };
      renderSection(null, { headerActions: [submit] as unknown as RecordSectionContext['headerActions'] });

      await documentRow('INV-1');
      expect(screen.getByTestId('record-section-invoices')).toBeTruthy();
      expect(screen.getByTestId('record-detail-invoices')).toBeTruthy();
      const action = screen.getByTestId('header-toolbar-button-submit-invoice');
      fireEvent.click(action);
      expect(onClick).toHaveBeenCalledTimes(1);
    },
    SLOW
  );
});
