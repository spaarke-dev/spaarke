/**
 * DataGrid.fetchXmlLoadError.test - a failed FetchXML page load is an error, not "No records" (D-24, #2939), and says so in
 * one fixed sentence with Try again, never the server's text (that goes to the console).
 *
 * Renders the REAL DataGrid over a mock IDataverseClient. Must-fire: a rejected `retrieveMultipleRecords` shows the fixed
 * sentence and a Try again button, NOT the raw message and NOT the empty state; the detail is logged once. Try again
 * loads again and recovers on success. Must-not-fire pairs: a host row source's error still shows the host's own message
 * (no Try again, nothing logged); a successful empty load still shows the empty state; a load with rows shows no banner.
 */
import * as React from 'react';
import { fireEvent, render, screen } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { DataGrid } from '../DataGrid';
import type {
  IDataverseClient,
  EntityMetadata,
  FetchMultipleResult,
  SavedQueryResult,
} from '../../../services/IDataverseClient';
import type { DataGridConfiguration } from '../../../types/DataGridConfiguration';

const CONFIG_ID = '61711823-1092-f111-b8dc-7ced8ddc4a05';
const EMPTY_TEXT = 'No records to display';
const FIXED_TEXT = 'The rows could not be loaded. Try again.';
const RAW_TEXT = '[gridDataverseClient] AADSTS70043 for user@firm.example tenant 11111111-2222-3333-4444-555555555555';

const FETCH =
  "<fetch><entity name='sprk_thing'><attribute name='sprk_thingid'/><attribute name='sprk_name'/>" +
  "<order attribute='sprk_name' descending='false'/></entity></fetch>";
const LAYOUT =
  "<grid name='result' object='1' jump='sprk_name' select='1'><row name='result' id='sprk_thingid'>" +
  "<cell name='sprk_name' width='220'/></row></grid>";

const CONFIG: DataGridConfiguration = {
  _version: '1.0',
  source: { type: 'inline', fetchXml: FETCH, layoutXml: LAYOUT },
  display: { title: 'Things' },
};

const METADATA: EntityMetadata = {
  primaryIdAttribute: 'sprk_thingid',
  primaryNameAttribute: 'sprk_name',
  attributes: {
    sprk_thingid: { attributeType: 'String', isPrimaryId: true },
    sprk_name: { attributeType: 'String', isPrimaryName: true, displayName: 'Name' },
  },
};

type Retrieve = jest.Mock<Promise<FetchMultipleResult>, []>;

function makeClient(retrieve: () => Promise<FetchMultipleResult>): IDataverseClient {
  return {
    retrieveRecord: jest.fn(async () => ({ sprk_configjson: JSON.stringify(CONFIG) })),
    retrieveSavedQuery: jest.fn(
      async (): Promise<SavedQueryResult> => ({
        entityName: 'sprk_thing',
        fetchXml: FETCH,
        layoutXml: LAYOUT,
        name: 'Things',
      })
    ),
    retrieveSavedQueriesForEntity: jest.fn(async () => []),
    retrieveEntityMetadata: jest.fn(async () => METADATA),
    retrieveMultipleRecords: jest.fn(retrieve),
  } as unknown as IDataverseClient;
}

function renderGrid(client: IDataverseClient, extra: Partial<React.ComponentProps<typeof DataGrid>> = {}) {
  return render(
    <FluentProvider theme={webLightTheme}>
      <DataGrid configId={CONFIG_ID} dataverseClient={client} showViewSelector={false} {...extra} />
    </FluentProvider>
  );
}

describe('DataGrid - FetchXML page load failure', () => {
  let consoleError: jest.SpyInstance;
  beforeEach(() => {
    jest.spyOn(console, 'info').mockImplementation(() => undefined);
    consoleError = jest.spyOn(console, 'error').mockImplementation(() => undefined);
  });
  afterEach(() => jest.restoreAllMocks());

  const rowsLoadLogs = () => consoleError.mock.calls.filter(c => String(c[0]).includes('rows did not load'));

  it('a rejected FetchXML load shows the fixed sentence and Try again, never the raw message, and not the empty state', async () => {
    renderGrid(makeClient(() => Promise.reject(new Error(RAW_TEXT))));
    expect(await screen.findByRole('alert')).toHaveTextContent(FIXED_TEXT);
    expect(screen.getByRole('button', { name: 'Try again' })).toBeInTheDocument();
    expect(screen.queryByText(/AADSTS|gridDataverseClient|user@firm/)).not.toBeInTheDocument();
    expect(screen.queryByText(EMPTY_TEXT)).not.toBeInTheDocument();
  });

  it('the detail goes to the console, once for the failure', async () => {
    renderGrid(makeClient(() => Promise.reject(new Error(RAW_TEXT))));
    await screen.findByRole('alert');
    expect(rowsLoadLogs()).toHaveLength(1);
    expect(rowsLoadLogs()[0][1]).toEqual(expect.objectContaining({ message: RAW_TEXT }));
  });

  it('Try again loads again and the grid recovers on success', async () => {
    const retrieve: Retrieve = jest.fn();
    retrieve.mockRejectedValueOnce(new Error(RAW_TEXT));
    retrieve.mockResolvedValueOnce({
      entities: [{ sprk_thingid: 't-1', sprk_name: 'First thing' }],
      moreRecords: false,
    });
    renderGrid(makeClient(retrieve));
    fireEvent.click(await screen.findByRole('button', { name: 'Try again' }));

    expect(await screen.findByText('First thing')).toBeInTheDocument();
    expect(retrieve).toHaveBeenCalledTimes(2);
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
  });

  it('must-not-fire: a host row source error still shows the host message, with no Try again and nothing logged', async () => {
    const rowSource = jest.fn(async () => {
      throw new Error('The host says: try again in a minute.');
    });
    renderGrid(
      makeClient(async () => ({ entities: [], moreRecords: false })),
      { rowSource }
    );
    expect(await screen.findByRole('alert')).toHaveTextContent('The host says: try again in a minute.');
    expect(screen.queryByText(FIXED_TEXT)).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
    expect(rowsLoadLogs()).toHaveLength(0);
  });

  it('must-not-fire: a successful empty load still shows the empty state and no banner', async () => {
    renderGrid(makeClient(async () => ({ entities: [], moreRecords: false })));
    expect(await screen.findByText(EMPTY_TEXT)).toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(rowsLoadLogs()).toHaveLength(0);
  });

  it('must-not-fire: a successful load with rows shows the rows and no banner', async () => {
    renderGrid(
      makeClient(async () => ({ entities: [{ sprk_thingid: 't-1', sprk_name: 'First thing' }], moreRecords: false }))
    );
    expect(await screen.findByText('First thing')).toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(screen.queryByText(EMPTY_TEXT)).not.toBeInTheDocument();
  });
});
