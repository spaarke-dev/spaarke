/**
 * DataGrid.xrmAnnotations.test - labels from the OData annotations a model-driven-app host's rows carry (D-36, #3050).
 *
 * Rows read through `Xrm.WebApi` have no `@formattedValues` map. An option set arrives as its integer with the label
 * under `{column}@OData.Community.Display.V1.FormattedValue`; a lookup has no `{column}` key at all: its id is
 * `_{column}_value` and its name is that key's annotation. The grid must show (and sort, and export) the label.
 * The `@formattedValues` shape (BFF hosts) keeps working and wins when both are present.
 */
import * as React from 'react';
import { render, screen } from '@testing-library/react';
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
});
