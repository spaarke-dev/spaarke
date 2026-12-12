/**
 * DataGrid.exportSort.test - Export to Excel writes the rows in the order the user sees them (D-37, #3129).
 *
 * The grid used to hand the command bar the rows in LOAD order, so a user who sorted by amount and exported got a file
 * whose order differed from the screen. The export now follows the on-screen sort, using the same comparator and
 * direction the grid sorts with (a column menu sort, a header click, or a host's `initialSettings.sort`). With no sort
 * the file is in load order, as before.
 */

// Node's Blob has `.arrayBuffer()`; jsdom's does not (same shim as DataGrid.moneySort.render.test.tsx).
const { Blob: NodeBlob } = require('node:buffer');
const { TextDecoder: NodeTextDecoder } = require('node:util');
(globalThis as any).Blob = NodeBlob;
(globalThis as any).TextDecoder = NodeTextDecoder;

import * as React from 'react';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { DataGrid } from '../DataGrid';
import type { DataGridSettings } from '../index';
import type { IDataverseClient, EntityMetadata, FetchMultipleResult } from '../../../services/IDataverseClient';
import type { DataGridConfiguration } from '../../../types/DataGridConfiguration';

const CONFIG_ID = '1c4e0c33-0000-4000-8000-000000000037';

const FETCH =
  "<fetch><entity name='sprk_invoice'><attribute name='sprk_invoiceid'/><attribute name='sprk_name'/>" +
  "<attribute name='sprk_totalamount'/><attribute name='sprk_ref'/></entity></fetch>";
const LAYOUT =
  "<grid name='result' object='1' jump='sprk_name' select='1'><row name='result' id='sprk_invoiceid'>" +
  "<cell name='sprk_name' width='160'/><cell name='sprk_totalamount' width='140'/><cell name='sprk_ref' width='120'/>" +
  '</row></grid>';

const CONFIG: DataGridConfiguration = {
  _version: '1.0',
  source: { type: 'inline', fetchXml: FETCH, layoutXml: LAYOUT },
  display: { title: 'Invoices' },
  behavior: { selectionMode: 'none', enableSorting: true },
  // Only Export to Excel, so it is the one inline button.
  commandBar: { showDefaultCommands: { newRecord: false, delete: false, refresh: false, editFilters: false } },
};

const METADATA: EntityMetadata = {
  primaryIdAttribute: 'sprk_invoiceid',
  primaryNameAttribute: 'sprk_name',
  attributes: {
    sprk_invoiceid: { attributeType: 'String', isPrimaryId: true },
    sprk_name: { attributeType: 'String', isPrimaryName: true, displayName: 'Invoice' },
    sprk_totalamount: { attributeType: 'Money', displayName: 'Total amount' },
    sprk_ref: { attributeType: 'String', displayName: 'Reference' },
  },
};

const money = (n: number) => ({ value: n, extensionData: null });

/** Served in an order no sort direction matches: 10, 9, 100, (no amount). */
const ROWS: Array<Record<string, unknown>> = [
  { sprk_invoiceid: 'i-1', sprk_name: 'INV-ten', sprk_totalamount: money(10), sprk_ref: 'b' },
  { sprk_invoiceid: 'i-2', sprk_name: 'INV-nine', sprk_totalamount: money(9), sprk_ref: 'c' },
  { sprk_invoiceid: 'i-3', sprk_name: 'INV-hundred', sprk_totalamount: money(100), sprk_ref: 'a' },
  { sprk_invoiceid: 'i-4', sprk_name: 'INV-none', sprk_totalamount: null, sprk_ref: 'd' },
];

function makeClient(): IDataverseClient {
  return {
    retrieveRecord: jest.fn(async () => ({ sprk_configjson: JSON.stringify(CONFIG) })),
    retrieveSavedQueriesForEntity: jest.fn(async () => []),
    retrieveEntityMetadata: jest.fn(async () => METADATA),
    retrieveMultipleRecords: jest.fn(
      async (): Promise<FetchMultipleResult> => ({ entities: ROWS.map(r => ({ ...r })), moreRecords: false })
    ),
  } as unknown as IDataverseClient;
}

function renderGrid(initialSettings?: DataGridSettings) {
  return render(
    <FluentProvider theme={webLightTheme}>
      <DataGrid
        configId={CONFIG_ID}
        dataverseClient={makeClient()}
        showViewSelector={false}
        onRecordOpen={() => undefined}
        {...(initialSettings ? { initialSettings } : {})}
      />
    </FluentProvider>
  );
}

const screenOrder = () => screen.getAllByText(/^INV-/).map(el => el.textContent);

const headerOf = (label: string) =>
  screen.getAllByRole('columnheader').find(h => h.textContent?.includes(label)) as HTMLElement;

async function pickSort(label: string, item: 'A to Z' | 'Z to A') {
  fireEvent.click(screen.getByRole('button', { name: `${label} column options` }));
  fireEvent.click(await screen.findByRole('menuitem', { name: item }));
}

describe('DataGrid - Export to Excel follows the on-screen sort', () => {
  let captured: Blob | undefined;
  let clickSpy: jest.SpyInstance;
  const originalCreate = (URL as unknown as { createObjectURL?: unknown }).createObjectURL;
  const originalRevoke = (URL as unknown as { revokeObjectURL?: unknown }).revokeObjectURL;

  beforeEach(() => {
    captured = undefined;
    (URL as unknown as { createObjectURL: (b: Blob) => string }).createObjectURL = (b: Blob) => {
      captured = b;
      return 'blob:test';
    };
    (URL as unknown as { revokeObjectURL: () => void }).revokeObjectURL = () => undefined;
    clickSpy = jest.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
  });

  afterEach(() => {
    clickSpy.mockRestore();
    (URL as unknown as { createObjectURL?: unknown }).createObjectURL = originalCreate;
    (URL as unknown as { revokeObjectURL?: unknown }).revokeObjectURL = originalRevoke;
  });

  /** Clicks Export to Excel and returns the first-column values of the exported rows, in file order. */
  async function exportedOrder(): Promise<string[]> {
    captured = undefined;
    fireEvent.click(await screen.findByRole('button', { name: /export to excel/i }));
    await waitFor(() => expect(captured).toBeDefined());
    const text = new TextDecoder('utf-8', { ignoreBOM: true }).decode(await (captured as any).arrayBuffer());
    return text
      .split('\r\n')
      .slice(1)
      .filter(line => line.length > 0)
      .map(line => line.split(',')[0]);
  }

  it('control: an unsorted grid exports in load order', async () => {
    renderGrid();
    await screen.findByText('INV-ten');
    expect(screenOrder()).toEqual(['INV-ten', 'INV-nine', 'INV-hundred', 'INV-none']);
    expect(await exportedOrder()).toEqual(['INV-ten', 'INV-nine', 'INV-hundred', 'INV-none']);
  });

  it('a Money column sorted Z to A from the column menu exports in the sorted order', async () => {
    renderGrid();
    await screen.findByText('INV-ten');

    await pickSort('Total amount', 'Z to A');
    // 100, 10, 9, then the row with no amount (which sorts lowest).
    expect(screenOrder()).toEqual(['INV-hundred', 'INV-ten', 'INV-nine', 'INV-none']);
    expect(await exportedOrder()).toEqual(['INV-hundred', 'INV-ten', 'INV-nine', 'INV-none']);
  });

  it('A to Z exports ascending, and the export is the screen order each time the sort changes', async () => {
    renderGrid();
    await screen.findByText('INV-ten');

    await pickSort('Total amount', 'A to Z');
    expect(screenOrder()).toEqual(['INV-none', 'INV-nine', 'INV-ten', 'INV-hundred']);
    expect(await exportedOrder()).toEqual(screenOrder());

    await pickSort('Total amount', 'Z to A');
    expect(await exportedOrder()).toEqual(screenOrder());
  });

  it('a text column sorted from the menu exports by that column', async () => {
    renderGrid();
    await screen.findByText('INV-ten');

    await pickSort('Reference', 'A to Z');
    expect(screenOrder()).toEqual(['INV-hundred', 'INV-ten', 'INV-nine', 'INV-none']); // a, b, c, d
    expect(await exportedOrder()).toEqual(['INV-hundred', 'INV-ten', 'INV-nine', 'INV-none']);
  });

  it("a header click's sort (Fluent's own toggle) exports in that order too", async () => {
    renderGrid();
    await screen.findByText('INV-ten');

    fireEvent.click(headerOf('Total amount'));
    expect(headerOf('Total amount').getAttribute('aria-sort')).toBe('ascending');
    expect(await exportedOrder()).toEqual(screenOrder());
  });

  it("a host's initialSettings.sort exports in that order from the first export", async () => {
    renderGrid({ sort: { columnId: 'sprk_totalamount', direction: 'descending' } });
    await screen.findByText('INV-ten');
    expect(await exportedOrder()).toEqual(['INV-hundred', 'INV-ten', 'INV-nine', 'INV-none']);
  });

  it('the export is not reordered by a sort on the screen that the grid did not apply (control: load order stays)', async () => {
    renderGrid();
    await screen.findByText('INV-ten');
    // Opening a column menu without choosing a sort changes nothing.
    fireEvent.click(screen.getByRole('button', { name: 'Total amount column options' }));
    expect(await exportedOrder()).toEqual(['INV-ten', 'INV-nine', 'INV-hundred', 'INV-none']);
  });
});
