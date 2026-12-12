/**
 * DataGrid.emptyHeaderCard.test - no empty rounded band above the grid header (D-32, #3009).
 *
 * Renders the REAL DataGrid over a mock IDataverseClient. Must-fire: with the view selector off and the command bar
 * turned off (every default command off, no host commands) the header card is not drawn (the `Grid actions` toolbar is
 * its only content and is always rendered inside it), so nothing sits above the column header. Must-not-fire pairs:
 * the default command bar, a host command and the view selector each keep the card.
 */
import * as React from 'react';
import { render, screen } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { DataGrid } from '../DataGrid';
import type { DataGridHostCommand } from '../index';
import type {
  IDataverseClient,
  EntityMetadata,
  FetchMultipleResult,
  SavedQueryResult,
} from '../../../services/IDataverseClient';
import type { DataGridConfiguration } from '../../../types/DataGridConfiguration';

const CONFIG_ID = '61711823-1092-f111-b8dc-7ced8ddc4a05';

const FETCH =
  "<fetch><entity name='sprk_thing'><attribute name='sprk_thingid'/><attribute name='sprk_name'/>" +
  "<order attribute='sprk_name' descending='false'/></entity></fetch>";
const LAYOUT =
  "<grid name='result' object='1' jump='sprk_name' select='1'><row name='result' id='sprk_thingid'>" +
  "<cell name='sprk_name' width='220'/></row></grid>";

const BAR_OFF: DataGridConfiguration['commandBar'] = {
  showDefaultCommands: {
    newRecord: false,
    refresh: false,
    exportExcel: false,
    delete: false,
    editColumns: false,
    editFilters: false,
  },
};

function configWith(commandBar?: DataGridConfiguration['commandBar']): DataGridConfiguration {
  return {
    _version: '1.0',
    source: { type: 'inline', fetchXml: FETCH, layoutXml: LAYOUT },
    display: { title: 'Things' },
    ...(commandBar ? { commandBar } : {}),
  };
}

const METADATA: EntityMetadata = {
  primaryIdAttribute: 'sprk_thingid',
  primaryNameAttribute: 'sprk_name',
  attributes: {
    sprk_thingid: { attributeType: 'String', isPrimaryId: true },
    sprk_name: { attributeType: 'String', isPrimaryName: true, displayName: 'Name' },
  },
};

function makeClient(config: DataGridConfiguration): IDataverseClient {
  return {
    retrieveRecord: jest.fn(async () => ({ sprk_configjson: JSON.stringify(config) })),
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
    retrieveMultipleRecords: jest.fn(
      async (): Promise<FetchMultipleResult> => ({
        entities: [{ sprk_thingid: 't-1', sprk_name: 'First thing' }],
        moreRecords: false,
      })
    ),
  } as unknown as IDataverseClient;
}

function renderGrid(config: DataGridConfiguration, extra: Partial<React.ComponentProps<typeof DataGrid>> = {}) {
  return render(
    <FluentProvider theme={webLightTheme}>
      <DataGrid configId={CONFIG_ID} dataverseClient={makeClient(config)} showViewSelector={false} {...extra} />
    </FluentProvider>
  );
}

describe('DataGrid - header card', () => {
  beforeEach(() => {
    jest.spyOn(console, 'info').mockImplementation(() => undefined);
  });
  afterEach(() => jest.restoreAllMocks());

  it('no view selector and an empty command bar: nothing is drawn above the column header', async () => {
    renderGrid(configWith(BAR_OFF));
    expect(await screen.findByText('First thing')).toBeInTheDocument();
    expect(screen.queryByRole('toolbar', { name: 'Grid actions' })).not.toBeInTheDocument();
  });

  it('must-not-fire: the default command bar keeps the header card', async () => {
    renderGrid(configWith());
    expect(await screen.findByText('First thing')).toBeInTheDocument();
    expect(screen.getByRole('toolbar', { name: 'Grid actions' })).toBeInTheDocument();
  });

  it('must-not-fire: a host command keeps the header card even with every default command off', async () => {
    const hostCommands: DataGridHostCommand[] = [{ id: 'clear-all', label: 'Clear all', onInvoke: jest.fn() }];
    renderGrid(configWith(BAR_OFF), { hostCommands });
    expect(await screen.findByText('First thing')).toBeInTheDocument();
    expect(screen.getByRole('toolbar', { name: 'Grid actions' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Clear all' })).toBeInTheDocument();
  });

  it('must-not-fire: the view selector keeps the header card even with an empty command bar', async () => {
    renderGrid(configWith(BAR_OFF), { showViewSelector: true });
    expect(await screen.findByText('First thing')).toBeInTheDocument();
    // The card is drawn: the selector's active-view label is in it. (The bar itself stays empty.)
    expect(screen.getByRole('toolbar', { name: 'Grid actions' })).toBeInTheDocument();
  });
});
