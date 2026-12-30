/**
 * DataGrid.xrmAnnotations.test - labels from the OData annotations a model-driven-app host's rows carry (D-36, #3050).
 *
 * Rows read through `Xrm.WebApi` have no `@formattedValues` map. An option set arrives as its integer with the label
 * under `{column}@OData.Community.Display.V1.FormattedValue`; a lookup has no `{column}` key at all: its id is
 * `_{column}_value` and its name is that key's annotation. The grid must show (and sort, and export) the label.
 * The `@formattedValues` shape (BFF hosts) keeps working and wins when both are present.
 */

// Node's Blob has `.arrayBuffer()`; jsdom's does not (same shim as DataGrid.exportSort.test.tsx).
const { Blob: NodeBlob } = require('node:buffer');
const { TextDecoder: NodeTextDecoder } = require('node:util');
(globalThis as any).Blob = NodeBlob;
(globalThis as any).TextDecoder = NodeTextDecoder;

import * as React from 'react';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { DataGrid, cellExportText, compareColumnValues, formattedLabelOf } from '../DataGrid';
import type { IDataverseClient, EntityMetadata, FetchMultipleResult } from '../../../services/IDataverseClient';
import type { DataGridConfiguration } from '../../../types/DataGridConfiguration';

const CONFIG_ID = '403e5d37-0000-0000-0000-000000000002';
const SUFFIX = '@OData.Community.Display.V1.FormattedValue';
const LOOKUP_ID = '11111111-1111-1111-1111-111111111111';

const FETCH =
  "<fetch><entity name='sprk_servicerequest'><attribute name='sprk_servicerequestid'/>" +
  "<attribute name='sprk_name'/><attribute name='statuscode'/><attribute name='sprk_requestedby'/></entity></fetch>";
const LAYOUT =
  "<grid name='result' object='1' jump='sprk_name' select='1'><row name='result' id='sprk_servicerequestid'>" +
  "<cell name='sprk_name' width='200'/><cell name='statuscode' width='120'/>" +
  "<cell name='sprk_requestedby' width='160'/></row></grid>";

const CONFIG: DataGridConfiguration = {
  _version: '1.0',
  source: { type: 'inline', fetchXml: FETCH, layoutXml: LAYOUT },
  display: { title: 'Service Requests' },
  // Only Export to Excel, so it is the one inline button (as in DataGrid.exportSort.test).
  commandBar: { showDefaultCommands: { newRecord: false, delete: false, refresh: false, editFilters: false } },
};

const METADATA: EntityMetadata = {
  primaryIdAttribute: 'sprk_servicerequestid',
  primaryNameAttribute: 'sprk_name',
  attributes: {
    sprk_servicerequestid: { attributeType: 'String', isPrimaryId: true },
    sprk_name: { attributeType: 'String', isPrimaryName: true, displayName: 'Name' },
    statuscode: { attributeType: 'Status', displayName: 'Status' },
    sprk_requestedby: { attributeType: 'Lookup', displayName: 'Requested by' },
  },
};

function makeClient(entities: Array<Record<string, unknown>>): IDataverseClient {
  return {
    retrieveRecord: jest.fn(async () => ({
      sprk_configjson: JSON.stringify(CONFIG),
    })) as unknown as IDataverseClient['retrieveRecord'],
    retrieveSavedQueriesForEntity: jest.fn(async () => []),
    retrieveEntityMetadata: jest.fn(async (): Promise<EntityMetadata> => METADATA),
    retrieveMultipleRecords: jest.fn(async (): Promise<FetchMultipleResult> => ({ entities, moreRecords: false })),
  } as unknown as IDataverseClient;
}

function renderGrid(entities: Array<Record<string, unknown>>) {
  return render(
    <FluentProvider theme={webLightTheme}>
      <DataGrid configId={CONFIG_ID} dataverseClient={makeClient(entities)} showViewSelector={false} />
    </FluentProvider>
  );
}

/** An Xrm.WebApi row: an integer option set, a lookup under `_x_value`, both with OData annotations. */
const xrmRow = (over: Record<string, unknown> = {}): Record<string, unknown> => ({
  sprk_servicerequestid: 'r-1',
  sprk_name: 'SR-0001',
  statuscode: 1,
  [`statuscode${SUFFIX}`]: 'Draft',
  _sprk_requestedby_value: LOOKUP_ID,
  [`_sprk_requestedby_value${SUFFIX}`]: 'Contact One',
  ...over,
});

describe('formattedLabelOf - Xrm annotation rows', () => {
  it('reads an option set from {column}@...FormattedValue', () => {
    expect(formattedLabelOf(xrmRow(), 'statuscode')).toBe('Draft');
  });

  it('reads a lookup from _{column}_value@...FormattedValue', () => {
    expect(formattedLabelOf(xrmRow(), 'sprk_requestedby')).toBe('Contact One');
  });

  it('the BFF @formattedValues map wins when both shapes are present', () => {
    const row = xrmRow({ '@formattedValues': { statuscode: 'From map' } });
    expect(formattedLabelOf(row, 'statuscode')).toBe('From map');
  });

  it('no label in either shape is undefined (control: nothing invented)', () => {
    expect(formattedLabelOf({ statuscode: 1 }, 'statuscode')).toBeUndefined();
    expect(formattedLabelOf({ [`statuscode${SUFFIX}`]: '  ' }, 'statuscode')).toBeUndefined();
  });
});

describe('DataGrid - renders Xrm annotation labels', () => {
  it('shows the option-set label, not its number, and the lookup name, not its id', async () => {
    const { container } = renderGrid([xrmRow()]);

    expect(await screen.findByText('Draft')).toBeInTheDocument();
    expect(screen.getByText('Contact One')).toBeInTheDocument();
    expect(container.textContent).not.toContain(LOOKUP_ID);
    // The integer is not the cell text.
    expect(screen.queryByText('1')).not.toBeInTheDocument();
  });

  it('an Xrm lookup with no annotation is an empty cell, never its id (control)', async () => {
    const { container } = renderGrid([xrmRow({ [`_sprk_requestedby_value${SUFFIX}`]: undefined })]);

    expect(await screen.findByText('Draft')).toBeInTheDocument();
    expect(container.textContent).not.toContain(LOOKUP_ID);
  });

  it('the @formattedValues shape still renders (control: BFF hosts unchanged)', async () => {
    renderGrid([
      {
        sprk_servicerequestid: 'r-2',
        sprk_name: 'SR-0002',
        statuscode: { value: 1, extensionData: null },
        sprk_requestedby: { id: 'c-1', name: 'raw' },
        '@formattedValues': { statuscode: 'Submitted', sprk_requestedby: 'Contact Two' },
      },
    ]);
    expect(await screen.findByText('Submitted')).toBeInTheDocument();
    expect(screen.getByText('Contact Two')).toBeInTheDocument();
  });
});

describe('Xrm annotation rows - export and sort follow the cell text', () => {
  const statusCol = { name: 'statuscode', renderer: 'badge' };
  const lookupCol = { name: 'sprk_requestedby', renderer: 'link' };

  it('exports the option-set label and the lookup name', () => {
    expect(cellExportText(xrmRow(), statusCol)).toBe('Draft');
    expect(cellExportText(xrmRow(), lookupCol)).toBe('Contact One');
  });

  it('an option set with no label exports its raw number (control: the old text)', () => {
    expect(cellExportText({ statuscode: 1 }, statusCol)).toBe('1');
  });

  it('sorts a lookup by its name, not its id (ids chosen to disagree with the name order)', () => {
    const zed = xrmRow({ _sprk_requestedby_value: 'aaaa', [`_sprk_requestedby_value${SUFFIX}`]: 'Zed' });
    const amy = xrmRow({ _sprk_requestedby_value: 'bbbb', [`_sprk_requestedby_value${SUFFIX}`]: 'Amy' });
    expect(compareColumnValues(zed, amy, lookupCol)).toBeGreaterThan(0);
    expect(compareColumnValues(amy, zed, lookupCol)).toBeLessThan(0);
  });

  it('sorts an option set by its label, not its integer (Draft = 1 comes after Active = 2) (#3050)', () => {
    const draft = xrmRow({ statuscode: 1, [`statuscode${SUFFIX}`]: 'Draft' });
    const active = xrmRow({ statuscode: 2, [`statuscode${SUFFIX}`]: 'Active' });
    expect(compareColumnValues(draft, active, statusCol)).toBeGreaterThan(0);
    expect(compareColumnValues(active, draft, statusCol)).toBeLessThan(0);
    // The BFF @formattedValues shape sorts by label too, even when the raw values are plain numbers.
    const mapDraft = { statuscode: 1, '@formattedValues': { statuscode: 'Draft' } };
    const mapActive = { statuscode: 2, '@formattedValues': { statuscode: 'Active' } };
    expect(compareColumnValues(mapDraft, mapActive, statusCol)).toBeGreaterThan(0);
  });

  it('two plain numbers with no label still sort numerically (control: 9 before 10)', () => {
    expect(compareColumnValues({ statuscode: 9 }, { statuscode: 10 }, statusCol)).toBeLessThan(0);
    expect(compareColumnValues({ qty: 9 }, { qty: 10 }, { name: 'qty', renderer: 'default' })).toBeLessThan(0);
  });

  it('a labelled number column (Dataverse labels Whole Number and Decimal too) still sorts numerically: 900 before 1,200', () => {
    const qtyCol = { name: 'sprk_qty', renderer: 'default' };
    const small = { sprk_qty: 900, [`sprk_qty${SUFFIX}`]: '900' };
    const big = { sprk_qty: 1200, [`sprk_qty${SUFFIX}`]: '1,200' };
    expect(compareColumnValues(small, big, qtyCol)).toBeLessThan(0);
    expect(compareColumnValues(big, small, qtyCol)).toBeGreaterThan(0);
    const mapSmall = { sprk_qty: 900, '@formattedValues': { sprk_qty: '900.00' } };
    const mapBig = { sprk_qty: 1200, '@formattedValues': { sprk_qty: '1,200.00' } };
    expect(compareColumnValues(mapSmall, mapBig, qtyCol)).toBeLessThan(0);
  });
});

describe('DataGrid - an Xrm option-set column sorts and exports in label order (#3050)', () => {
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

  it('A to Z on Status shows Active (2) before Draft (1), and the export follows', async () => {
    renderGrid([
      xrmRow({ sprk_servicerequestid: 'r-1', sprk_name: 'SR-draft', statuscode: 1, [`statuscode${SUFFIX}`]: 'Draft' }),
      xrmRow({
        sprk_servicerequestid: 'r-2',
        sprk_name: 'SR-active',
        statuscode: 2,
        [`statuscode${SUFFIX}`]: 'Active',
      }),
    ]);
    await screen.findByText('SR-draft');
    const screenOrder = () => screen.getAllByText(/^SR-/).map(el => el.textContent);
    expect(screenOrder()).toEqual(['SR-draft', 'SR-active']);

    fireEvent.click(screen.getByRole('button', { name: 'Status column options' }));
    fireEvent.click(await screen.findByRole('menuitem', { name: 'A to Z' }));
    expect(screenOrder()).toEqual(['SR-active', 'SR-draft']);

    fireEvent.click(await screen.findByRole('button', { name: /export to excel/i }));
    await waitFor(() => expect(captured).toBeDefined());
    const text = new TextDecoder('utf-8', { ignoreBOM: true }).decode(await (captured as any).arrayBuffer());
    const exported = text
      .split('\r\n')
      .slice(1)
      .filter(line => line.length > 0)
      .map(line => line.split(',')[0]);
    expect(exported).toEqual(['SR-active', 'SR-draft']);
  });
});
