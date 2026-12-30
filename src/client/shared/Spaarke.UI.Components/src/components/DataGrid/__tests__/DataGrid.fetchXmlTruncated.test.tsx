/**
 * DataGrid.fetchXmlTruncated.test - a FetchXML page the client says is `truncated` (the external module seam: the rows were
 * scoped through a set the BFF knows is incomplete, NFR-03) shows the grid's "list may be incomplete" notice (D-57 review F1,
 * #3734). Before this the notice followed only a host row source, so on the FetchXML path it never showed.
 *
 * Renders the REAL DataGrid over a mock IDataverseClient. Must-fire: `truncated: true` with rows shows the notice beside the
 * rows; `truncated: true` with no rows shows the notice and not the empty state. Must-not-fire: `truncated: false` and an
 * absent flag (every client but the external seam) render as before: no notice.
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
const NOTICE = 'datagrid-truncated-notice';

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

function makeClient(result: FetchMultipleResult): IDataverseClient {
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
    retrieveMultipleRecords: jest.fn(async () => result),
  } as unknown as IDataverseClient;
}

function renderGrid(client: IDataverseClient) {
  return render(
    <FluentProvider theme={webLightTheme}>
      <DataGrid configId={CONFIG_ID} dataverseClient={client} showViewSelector={false} />
    </FluentProvider>
  );
}

const ONE_ROW = [{ sprk_thingid: 't-1', sprk_name: 'First thing' }];

describe('DataGrid - FetchXML result flagged truncated', () => {
  beforeEach(() => {
    jest.spyOn(console, 'info').mockImplementation(() => undefined);
  });
  afterEach(() => jest.restoreAllMocks());

  it('must-fire: truncated with rows shows the rows and the incomplete-list notice', async () => {
    renderGrid(makeClient({ entities: ONE_ROW, moreRecords: false, truncated: true }));
    expect(await screen.findByText('First thing')).toBeInTheDocument();
    expect(screen.getByTestId(NOTICE)).toHaveTextContent('This list is incomplete');
  });

  it('must-fire: truncated with no rows shows the notice, not the empty state', async () => {
    renderGrid(makeClient({ entities: [], moreRecords: false, truncated: true }));
    expect(await screen.findByTestId(NOTICE)).toHaveTextContent('This does not mean there are none');
    expect(screen.queryByText(EMPTY_TEXT)).not.toBeInTheDocument();
  });

  it('must-not-fire: truncated false shows no notice', async () => {
    renderGrid(makeClient({ entities: ONE_ROW, moreRecords: false, truncated: false }));
    expect(await screen.findByText('First thing')).toBeInTheDocument();
    expect(screen.queryByTestId(NOTICE)).not.toBeInTheDocument();
  });

  it('must-not-fire: a client that never sets the flag renders as before (no notice; empty state when empty)', async () => {
    renderGrid(makeClient({ entities: [], moreRecords: false }));
    expect(await screen.findByText(EMPTY_TEXT)).toBeInTheDocument();
    expect(screen.queryByTestId(NOTICE)).not.toBeInTheDocument();
  });
});
