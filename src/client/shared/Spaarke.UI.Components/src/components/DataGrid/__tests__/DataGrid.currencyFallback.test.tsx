/**
 * DataGrid.currencyFallback.test - a Money amount with no server label is never drawn as dollars unless the row says USD
 * (D-35, #3046).
 *
 * Order of preference for a Money cell: the server label (`@formattedValues`); else the row's own ISO currency code
 * (`isocurrencycode`, or `{alias}.isocurrencycode` from a linked transactioncurrency); else the plain number
 * (locale grouping, two decimals, no currency symbol). The CSV export writes exactly the text the cell shows.
 */

// Node's Blob has `.arrayBuffer()`; jsdom's does not (same shim as DataGrid.moneySort.render.test.tsx).
const { Blob: NodeBlob } = require('node:buffer');
const { TextDecoder: NodeTextDecoder } = require('node:util');
(globalThis as any).Blob = NodeBlob;
(globalThis as any).TextDecoder = NodeTextDecoder;

import * as React from 'react';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { DataGrid, cellExportText, renderCellValue } from '../DataGrid';
import type { IDataverseClient, EntityMetadata, FetchMultipleResult } from '../../../services/IDataverseClient';
import type { DataGridConfiguration } from '../../../types/DataGridConfiguration';

const CONFIG_ID = '1c4e0c33-0000-4000-8000-000000000046';
const MONEY_COLUMN = { name: 'sprk_totalamount', renderer: 'currency' };
const money = (n: number) => ({ value: n, extensionData: null });

describe('ColumnRendererService Money renderer - no guessed currency (#3046)', () => {
  // eslint-disable-next-line @typescript-eslint/no-var-requires
  const { ColumnRendererService } = require('../../../services/ColumnRendererService');
  // eslint-disable-next-line @typescript-eslint/no-var-requires
  const { DataverseAttributeType } = require('../../../types');
  const column = { name: 'sprk_amount', displayName: 'Amount', dataType: DataverseAttributeType.Money };
  const text = (record: Record<string, unknown>): string =>
    ColumnRendererService.getRenderer(column)(1234.5, record, column).props.children;

  it('with no code, shows the plain number and no currency symbol', () => {
    const shown = text({});
    expect(shown).toContain('1,234.50');
    expect(shown).not.toMatch(/\$|USD/);
  });

  it('with the record code, formats in that currency; a malformed code falls back to the plain number', () => {
    expect(text({ sprk_amount_currency: 'EUR' })).toMatch(/€|EUR/);
    expect(text({ sprk_amount_currency: 'usd' })).toContain('$');
    expect(text({ sprk_amount_currency: 'dollars' })).not.toMatch(/\$/);
  });
});

describe('renderCellValue - Money with no server label', () => {
  it('with the row ISO code, formats in that currency', () => {
    const eur = renderCellValue(money(1234.5), 'currency', undefined, 'EUR');
    expect(eur).toMatch(/€|EUR/);
    expect(eur).not.toContain('$');
    expect(eur).toContain('1,234.50');
    expect(renderCellValue(money(1234.5), 'currency', undefined, 'usd')).toContain('$');
  });

  it('with no code, shows the plain number with grouping and two decimals, and no currency symbol', () => {
    for (const shown of [
      renderCellValue(money(1234.5), 'currency'),
      renderCellValue(1234.5, 'currency'),
      renderCellValue('1234.5', 'currency'),
    ]) {
      expect(shown).toBe('1,234.50');
      expect(shown).not.toContain('$');
    }
    expect(renderCellValue(money(9), 'currency')).toBe('9.00');
  });

  it('a code that is not three letters is no code (nothing guessed)', () => {
    for (const bad of ['', 'US', 'DOLLARS', '12$', ' US']) {
      expect(renderCellValue(money(5), 'currency', undefined, bad)).toBe('5.00');
    }
  });

  it('the server label still wins over the code (must-not-fire)', () => {
    expect(renderCellValue(money(1234.5), 'currency', 'EUR 1.234,50', 'EUR')).toBe('EUR 1.234,50');
  });

  it('the server label wins for a plain number too (the Xrm.WebApi shape), over the code and the bare number (#3046)', () => {
    expect(renderCellValue(1200, 'currency', '€1,200.00')).toBe('€1,200.00');
    expect(renderCellValue(1200, 'currency', '€1,200.00', 'USD')).toBe('€1,200.00');
    // Control: no label, so the code, then the plain number.
    expect(renderCellValue(1200, 'currency', undefined, 'USD')).toContain('$');
    expect(renderCellValue(1200, 'currency')).toBe('1,200.00');
  });

  it('an empty amount stays empty', () => {
    expect(renderCellValue(null, 'currency', undefined, 'EUR')).toBe('');
    expect(renderCellValue('', 'currency')).toBe('');
  });
});

describe('cellExportText - Money matches the cell', () => {
  it('uses the row isocurrencycode', () => {
    const row = { sprk_totalamount: money(1234.5), isocurrencycode: 'EUR' };
    expect(cellExportText(row, MONEY_COLUMN)).toBe(renderCellValue(money(1234.5), 'currency', undefined, 'EUR'));
    expect(cellExportText(row, MONEY_COLUMN)).not.toContain('$');
  });

  it('uses a linked transactioncurrency alias ({alias}.isocurrencycode)', () => {
    const row = { sprk_totalamount: money(10), 'transactioncurrencyid1.isocurrencycode': 'GBP' };
    expect(cellExportText(row, MONEY_COLUMN)).toBe(renderCellValue(money(10), 'currency', undefined, 'GBP'));
    expect(cellExportText(row, MONEY_COLUMN)).toMatch(/£|GBP/);
  });

  it('with no label and no code writes the plain number, no $', () => {
    expect(cellExportText({ sprk_totalamount: money(1234.5) }, MONEY_COLUMN)).toBe('1,234.50');
  });

  it('with a label writes the label (control)', () => {
    const row = { sprk_totalamount: money(1200), '@formattedValues': { sprk_totalamount: '$1,200.00' } };
    expect(cellExportText(row, MONEY_COLUMN)).toBe('$1,200.00');
  });

  it('an Xrm.WebApi row (plain number + OData annotation) writes the server label, not the plain number (#3046)', () => {
    const row = {
      sprk_totalamount: 1200,
      'sprk_totalamount@OData.Community.Display.V1.FormattedValue': '€1,200.00',
    };
    expect(cellExportText(row, MONEY_COLUMN)).toBe('€1,200.00');
  });

  it('the server label beats the row ISO code for a plain number too', () => {
    const row = {
      sprk_totalamount: 1200,
      isocurrencycode: 'USD',
      '@formattedValues': { sprk_totalamount: '€1,200.00' },
    };
    expect(cellExportText(row, MONEY_COLUMN)).toBe('€1,200.00');
  });

  it('a column that is not currency ignores an isocurrencycode on the row (must-not-fire)', () => {
    expect(cellExportText({ qty: 5, isocurrencycode: 'EUR' }, { name: 'qty', renderer: 'default' })).toBe('5');
  });
});

describe('DataGrid - an unlabelled Money cell and its export say the same thing', () => {
  const FETCH =
    "<fetch><entity name='sprk_invoice'><attribute name='sprk_invoiceid'/><attribute name='sprk_name'/>" +
    "<attribute name='sprk_totalamount'/></entity></fetch>";
  const LAYOUT =
    "<grid name='result' object='1' jump='sprk_name' select='1'><row name='result' id='sprk_invoiceid'>" +
    "<cell name='sprk_name' width='160'/><cell name='sprk_totalamount' width='140'/></row></grid>";
  const CONFIG: DataGridConfiguration = {
    _version: '1.0',
    source: { type: 'inline', fetchXml: FETCH, layoutXml: LAYOUT },
    display: { title: 'Invoices' },
    behavior: { selectionMode: 'none', enableSorting: true },
    commandBar: { showDefaultCommands: { newRecord: false, delete: false, refresh: false, editFilters: false } },
  };
  const METADATA: EntityMetadata = {
    primaryIdAttribute: 'sprk_invoiceid',
    primaryNameAttribute: 'sprk_name',
    attributes: {
      sprk_invoiceid: { attributeType: 'String', isPrimaryId: true },
      sprk_name: { attributeType: 'String', isPrimaryName: true, displayName: 'Invoice' },
      sprk_totalamount: { attributeType: 'Money', displayName: 'Total amount' },
    },
  };
  const ROWS: Array<Record<string, unknown>> = [
    { sprk_invoiceid: 'i-1', sprk_name: 'INV-eur', sprk_totalamount: money(1234.5), isocurrencycode: 'EUR' },
    { sprk_invoiceid: 'i-2', sprk_name: 'INV-none', sprk_totalamount: money(99.5) },
    {
      sprk_invoiceid: 'i-3',
      sprk_name: 'INV-label',
      sprk_totalamount: money(7),
      '@formattedValues': { sprk_totalamount: 'CHF 7.00' },
    },
  ];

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

  function renderRows(rows: Array<Record<string, unknown>>) {
    const client = {
      retrieveRecord: jest.fn(async () => ({ sprk_configjson: JSON.stringify(CONFIG) })),
      retrieveSavedQueriesForEntity: jest.fn(async () => []),
      retrieveEntityMetadata: jest.fn(async () => METADATA),
      retrieveMultipleRecords: jest.fn(
        async (): Promise<FetchMultipleResult> => ({ entities: rows.map(r => ({ ...r })), moreRecords: false })
      ),
    } as unknown as IDataverseClient;
    return render(
      <FluentProvider theme={webLightTheme}>
        <DataGrid
          configId={CONFIG_ID}
          dataverseClient={client}
          showViewSelector={false}
          onRecordOpen={() => undefined}
        />
      </FluentProvider>
    );
  }

  async function exportedLines(): Promise<string[]> {
    fireEvent.click(await screen.findByRole('button', { name: /export to excel/i }));
    await waitFor(() => expect(captured).toBeDefined());
    const text = new TextDecoder('utf-8', { ignoreBOM: true }).decode(await (captured as any).arrayBuffer());
    return text.split('\r\n');
  }

  it('shows euros for the EUR row, the plain number for the no-code row, the label for the labelled row', async () => {
    const { container } = renderRows(ROWS);

    const eur = renderCellValue(money(1234.5), 'currency', undefined, 'EUR');
    expect(await screen.findByText(eur)).toBeInTheDocument();
    expect(screen.getByText('99.50')).toBeInTheDocument();
    expect(screen.getByText('CHF 7.00')).toBeInTheDocument();
    expect(container.textContent).not.toContain('$');

    const lines = await exportedLines();
    const quoted = (s: string) => (s.includes(',') ? `"${s}"` : s);
    expect(lines[1]).toBe(`INV-eur,${quoted(eur)}`);
    expect(lines[2]).toBe('INV-none,99.50');
    expect(lines[3]).toBe('INV-label,CHF 7.00');
  });

  it('an Xrm.WebApi row (plain number + OData annotation) shows and exports the server label (#3046)', async () => {
    const { container } = renderRows([
      {
        sprk_invoiceid: 'i-9',
        sprk_name: 'INV-xrm',
        sprk_totalamount: 1200,
        'sprk_totalamount@OData.Community.Display.V1.FormattedValue': '€1,200.00',
      },
    ]);

    expect(await screen.findByText('€1,200.00')).toBeInTheDocument();
    expect(container.textContent).not.toContain('$');
    const lines = await exportedLines();
    expect(lines[1]).toBe('INV-xrm,"€1,200.00"');
  });
});
