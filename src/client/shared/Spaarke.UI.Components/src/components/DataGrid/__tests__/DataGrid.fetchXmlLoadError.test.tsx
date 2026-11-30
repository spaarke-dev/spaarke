/**
 * DataGrid.fetchXmlLoadError.test - a failed FetchXML page load is an error, not "No records" (D-24, #2939).
 *
 * Renders the REAL DataGrid over a mock IDataverseClient. Must-fire: a rejected `retrieveMultipleRecords` shows the
 * row-error banner (the host row source's, reused) and NOT the empty state. Must-not-fire pairs: a successful empty
 * load still shows the empty state and no banner; a successful load with rows shows the rows and no banner.
 */
import * as React from 'react';
import { render, screen } from '@testing-library/react';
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

function renderGrid(client: IDataverseClient) {
  return render(
    <FluentProvider theme={webLightTheme}>
      <DataGrid configId={CONFIG_ID} dataverseClient={client} showViewSelector={false} />
    </FluentProvider>
  );
}

describe('DataGrid - FetchXML page load failure', () => {
  beforeEach(() => {
    jest.spyOn(console, 'info').mockImplementation(() => undefined);
  });
  afterEach(() => jest.restoreAllMocks());

  it('a rejected FetchXML load shows the error banner and not the empty state', async () => {
    renderGrid(makeClient(() => Promise.reject(new Error('Dataverse is unavailable'))));
    expect(await screen.findByRole('alert')).toHaveTextContent('Dataverse is unavailable');
    expect(screen.queryByText(EMPTY_TEXT)).not.toBeInTheDocument();
  });

  it('a rejection with no message still shows the banner, with the default sentence', async () => {
    renderGrid(makeClient(() => Promise.reject(new Error(''))));
    expect(await screen.findByRole('alert')).toHaveTextContent('The rows could not be loaded.');
    expect(screen.queryByText(EMPTY_TEXT)).not.toBeInTheDocument();
  });

  it('must-not-fire: a successful empty load still shows the empty state and no banner', async () => {
    renderGrid(makeClient(async () => ({ entities: [], moreRecords: false })));
    expect(await screen.findByText(EMPTY_TEXT)).toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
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
