/**
 * DataGrid.xrmMetadataAttributes.test - ISS-067: the grid names the attributes it needs when it asks for entity metadata.
 *
 * `Xrm.Utility.getEntityMetadata('entity')` with NO attribute list returns an EMPTY Attributes collection (verified live
 * on a Dataverse org); with a list it returns exactly those attributes, `AttributeType` as the numeric
 * `AttributeTypeCode` (13 = Status, 2 = DateTime). A grid whose configuration declares no column types (a saved query
 * with no `columns` block) therefore used to render every column with the default renderer: raw ISO dates, no chips.
 *
 * This test drives the REAL `XrmDataverseClient` against an Xrm stub that behaves that way.
 */

import * as React from 'react';
import { render, screen, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { DataGrid } from '../DataGrid';
import { collectRequestedAttributeNames } from '../configResolution';
import { XrmDataverseClient, _resetEntityMetadataCacheForTests } from '../../../services/XrmDataverseClient';
import type { DataGridConfiguration } from '../../../types/DataGridConfiguration';

const CONFIG_ID = '403e5d37-0000-0000-0000-0000000000a7';
const DUE_ISO = '2026-03-05T10:00:00Z';

const FETCH =
  "<fetch><entity name='sprk_invoice'><attribute name='sprk_invoiceid'/><attribute name='sprk_name'/>" +
  "<attribute name='statuscode'/><attribute name='sprk_invoicedate'/></entity></fetch>";
const LAYOUT =
  "<grid name='result' object='1' jump='sprk_name' select='1'><row name='result' id='sprk_invoiceid'>" +
  "<cell name='sprk_name' width='200'/><cell name='statuscode' width='120'/>" +
  "<cell name='sprk_invoicedate' width='160'/></row></grid>";

// No `columns` block: nothing in the configuration declares a column type.
const CONFIG: DataGridConfiguration = {
  _version: '1.0',
  source: { type: 'inline', fetchXml: FETCH, layoutXml: LAYOUT },
  display: { title: 'Invoices' },
};

/** Typed attributes in the shape the Xrm client API returns (numeric AttributeType). */
const XRM_ATTRIBUTES: Record<string, Record<string, unknown>> = {
  sprk_name: { LogicalName: 'sprk_name', AttributeType: 14, DisplayName: 'Name' },
  statuscode: {
    LogicalName: 'statuscode',
    AttributeType: 13,
    DisplayName: 'Status',
    OptionSet: { 1: { text: 'Draft', value: 1 }, 2: { text: 'Paid', value: 2 } },
  },
  sprk_invoicedate: { LogicalName: 'sprk_invoicedate', AttributeType: 2, DisplayName: 'Invoice Date' },
};

function installXrm() {
  // The behaviour under test: no list -> empty Attributes; a list -> those attributes.
  const getEntityMetadata = jest.fn(async (_entity: string, attributes?: string[]) => ({
    PrimaryIdAttribute: 'sprk_invoiceid',
    PrimaryNameAttribute: 'sprk_name',
    Attributes: (attributes ?? []).map(name => XRM_ATTRIBUTES[name]).filter(Boolean),
  }));
  (window as any).Xrm = {
    WebApi: {
      retrieveRecord: jest.fn(async () => ({ sprk_configjson: JSON.stringify(CONFIG) })),
      retrieveMultipleRecords: jest.fn(async () => ({
        entities: [{ sprk_invoiceid: 'i-1', sprk_name: 'INV-0001', statuscode: 1, sprk_invoicedate: DUE_ISO }],
      })),
    },
    Utility: { getEntityMetadata },
  };
  return getEntityMetadata;
}

describe('DataGrid - Xrm metadata is requested with the grid column names (ISS-067)', () => {
  let originalXrm: unknown;
  beforeEach(() => {
    originalXrm = (window as any).Xrm;
    _resetEntityMetadataCacheForTests();
  });
  afterEach(() => {
    (window as any).Xrm = originalXrm;
    _resetEntityMetadataCacheForTests();
  });

  it('passes the layout columns to getEntityMetadata and renders the date column with its type renderer', async () => {
    const getEntityMetadata = installXrm();

    render(
      <FluentProvider theme={webLightTheme}>
        <DataGrid configId={CONFIG_ID} dataverseClient={new XrmDataverseClient()} showViewSelector={false} />
      </FluentProvider>
    );

    expect(await screen.findByText('INV-0001')).toBeInTheDocument();

    const [entity, attributes] = getEntityMetadata.mock.calls[0];
    expect(entity).toBe('sprk_invoice');
    expect([...(attributes ?? [])].sort()).toEqual(['sprk_invoicedate', 'sprk_name', 'statuscode']);

    // DateTime (code 2) -> 'datetime' renderer -> a locale string, never the raw ISO value.
    await waitFor(() => expect(screen.queryByText(DUE_ISO)).not.toBeInTheDocument());
    expect(screen.getByText(new Date(DUE_ISO).toLocaleString())).toBeInTheDocument();
  });

  it('a grid with no declared columns still calls getEntityMetadata without a list (control: unchanged fallback)', async () => {
    const getEntityMetadata = installXrm();
    const empty: DataGridConfiguration = {
      _version: '1.0',
      source: { type: 'inline', fetchXml: FETCH, layoutXml: '<grid/>' },
    };
    (window as any).Xrm.WebApi.retrieveRecord = jest.fn(async () => ({ sprk_configjson: JSON.stringify(empty) }));

    render(
      <FluentProvider theme={webLightTheme}>
        <DataGrid configId={CONFIG_ID} dataverseClient={new XrmDataverseClient()} showViewSelector={false} />
      </FluentProvider>
    );

    await waitFor(() => expect(getEntityMetadata).toHaveBeenCalled());
    expect(getEntityMetadata.mock.calls[0]).toEqual(['sprk_invoice']);
  });
});

describe('collectRequestedAttributeNames', () => {
  it('collects layout columns, declared columns and chip-pinned attributes once each', () => {
    const names = collectRequestedAttributeNames(LAYOUT, {
      _version: '1.0',
      source: { type: 'inline', fetchXml: FETCH, layoutXml: LAYOUT },
      columns: { statuscode: { renderer: 'badge' }, sprk_extra: { width: 90 } },
      filterChips: {
        mode: 'explicit',
        explicit: [{ field: 'sprk_owner', kind: 'optionset' }],
        allowlist: ['sprk_invoicedate', 'sprk_tier'],
      },
    } as DataGridConfiguration);
    expect([...(names ?? [])].sort()).toEqual([
      'sprk_extra',
      'sprk_invoicedate',
      'sprk_name',
      'sprk_owner',
      'sprk_tier',
      'statuscode',
    ]);
  });

  it('requests only primary-entity logical names: link-entity aliases dropped, _x_value mapped to x', () => {
    const layout =
      "<grid name='result' object='1' jump='sprk_name' select='1'><row name='result' id='sprk_invoiceid'>" +
      "<cell name='sprk_name' width='200'/><cell name='sprk_matter' width='120'/>" +
      "<cell name='_sprk_client_value' width='120'/><cell name='a_1b2c.sprk_name' width='120'/>" +
      "<cell name='bad name' width='50'/><cell name='1abc' width='50'/></row></grid>";
    const names = collectRequestedAttributeNames(layout, {
      _version: '1.0',
      source: { type: 'inline', fetchXml: FETCH, layoutXml: layout },
      columns: { 'alias.statuscode': { width: 90 } },
    } as DataGridConfiguration);
    expect([...(names ?? [])].sort()).toEqual(['sprk_client', 'sprk_matter', 'sprk_name']);
    expect(collectRequestedAttributeNames("<grid><row><cell name='a.b'/></row></grid>", null)).toBeUndefined();
  });

  it('returns undefined when nothing is declared, and tolerates a null configuration and malformed layout', () => {
    expect(collectRequestedAttributeNames(undefined, null)).toBeUndefined();
    expect(collectRequestedAttributeNames('<grid', undefined)).toBeUndefined();
  });
});
