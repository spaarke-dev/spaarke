/**
 * DataGrid.refreshSignal.test - `refreshSignal`, the counter a HOST bumps to make the grid re-fetch
 * (spaarke-ip-module-r1 task 042: the grid refreshes after the IP create wizard closes).
 *
 * Must-fire: bumping the counter re-queries the data source once and shows the new row.
 * Must-not-fire: the first value is the starting point (no extra query); re-rendering with the SAME value does not re-query;
 * a grid with no `refreshSignal` is unchanged.
 */
import * as React from 'react';
import * as fs from 'fs';
import * as path from 'path';
import { render, screen } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { DataGrid } from '../DataGrid';
import type { IDataverseClient, EntityMetadata, FetchMultipleResult } from '../../../services/IDataverseClient';

const SEED_PATH = path.resolve(
  __dirname,
  '../../../../../../../../scripts/seed-data/reference/sprk_gridconfiguration.json'
);
const IP_CONFIG_ID = '00000000-0000-4000-8000-000000005020';

const METADATA: EntityMetadata = {
  primaryIdAttribute: 'sprk_iprightid',
  primaryNameAttribute: 'sprk_name',
  attributes: {
    sprk_iprightid: { attributeType: 'String', isPrimaryId: true },
    sprk_name: { attributeType: 'String', isPrimaryName: true, displayName: 'Name' },
    sprk_iptype: { attributeType: 'Picklist', displayName: 'IP Type', optionSet: [{ value: 659490000, label: 'Patent' }] },
    modifiedon: { attributeType: 'DateTime', displayName: 'Modified On' },
  },
};

const configJson = (): string => {
  const rows = JSON.parse(fs.readFileSync(SEED_PATH, 'utf8')).rows as Array<{
    sprk_gridconfigurationid: string;
    sprk_configjson: string;
  }>;
  return rows.find(r => r.sprk_gridconfigurationid === IP_CONFIG_ID)!.sprk_configjson;
};

function makeClient(rows: Array<{ sprk_iprightid: string; sprk_name: string; sprk_iptype: number }>) {
  const retrieveMultipleRecords = jest.fn(
    async (): Promise<FetchMultipleResult> => ({ entities: rows.map(r => ({ ...r })), moreRecords: false })
  );
  const client = {
    retrieveRecord: jest.fn(async () => ({ sprk_configjson: configJson() })),
    retrieveSavedQuery: jest.fn(),
    retrieveSavedQueriesForEntity: jest.fn(async () => []),
    retrieveEntityMetadata: jest.fn(async () => METADATA),
    retrieveMultipleRecords,
  } as unknown as IDataverseClient;
  return { client, retrieveMultipleRecords };
}

const grid = (client: IDataverseClient, refreshSignal?: number) => (
  <FluentProvider theme={webLightTheme}>
    <DataGrid configId={IP_CONFIG_ID} dataverseClient={client} showViewSelector={false} refreshSignal={refreshSignal} />
  </FluentProvider>
);

jest.setTimeout(30000);

describe('DataGrid refreshSignal', () => {
  beforeEach(() => {
    jest.spyOn(console, 'info').mockImplementation(() => undefined);
  });
  afterEach(() => jest.restoreAllMocks());

  it('must-fire: a changed value re-queries and shows the record the host just created', async () => {
    const rows = [{ sprk_iprightid: 'r1', sprk_name: 'Alpha Patent', sprk_iptype: 659490000 }];
    const { client, retrieveMultipleRecords } = makeClient(rows);
    const view = render(grid(client, 0));
    await screen.findByText('Alpha Patent');
    const before = retrieveMultipleRecords.mock.calls.length;

    rows.push({ sprk_iprightid: 'r2', sprk_name: 'Beta Patent', sprk_iptype: 659490000 });
    view.rerender(grid(client, 1));

    expect(await screen.findByText('Beta Patent')).toBeInTheDocument();
    expect(retrieveMultipleRecords.mock.calls.length).toBeGreaterThan(before);
  });

  it('must-not-fire: the same value never re-queries', async () => {
    const rows = [{ sprk_iprightid: 'r1', sprk_name: 'Alpha Patent', sprk_iptype: 659490000 }];
    const { client, retrieveMultipleRecords } = makeClient(rows);
    const view = render(grid(client, 3));
    await screen.findByText('Alpha Patent');
    const before = retrieveMultipleRecords.mock.calls.length;

    view.rerender(grid(client, 3));
    view.rerender(grid(client, 3));
    await new Promise(resolve => setTimeout(resolve, 100));
    expect(retrieveMultipleRecords.mock.calls.length).toBe(before);

  });

  it('must-not-fire: a grid with no signal (every other grid) is unchanged by a re-render', async () => {
    const rows = [{ sprk_iprightid: 'r1', sprk_name: 'Alpha Patent', sprk_iptype: 659490000 }];
    const { client, retrieveMultipleRecords } = makeClient(rows);
    const view = render(grid(client));
    await screen.findByText('Alpha Patent');
    const before = retrieveMultipleRecords.mock.calls.length;
    view.rerender(grid(client));
    await new Promise(resolve => setTimeout(resolve, 100));
    expect(retrieveMultipleRecords.mock.calls.length).toBe(before);
  });
});
