/**
 * DataGrid.fetchXmlPagingError.test - a failed FetchXML next page stops automatic paging until a refresh (D-24 follow-up).
 *
 * Renders the REAL DataGrid over a mock IDataverseClient with an IntersectionObserver stub (`intersect()` fires every live
 * observer as if the sentinel showed). Must-fire: after a rejected next page, showing the sentinel again does not query
 * again (the old code re-fetched on every intersection while the error banner was up). Must-not-fire: a Refresh after
 * the failure loads page 1 again and paging resumes; normal paging with no error is unchanged.
 */
import * as React from 'react';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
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
const PAGE = 25;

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

/** A full page (so the grid believes there is a next one): rows `${prefix}-0` .. `${prefix}-24`. */
const fullPage = (prefix: string): FetchMultipleResult => ({
  entities: Array.from({ length: PAGE }, (_, i) => ({
    sprk_thingid: `${prefix}-${i}`,
    sprk_name: `${prefix} row ${i}`,
  })),
  moreRecords: true,
});

type Retrieve = jest.Mock<Promise<FetchMultipleResult>, [string, string]>;

function makeClient(retrieve: Retrieve): IDataverseClient {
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
    retrieveMultipleRecords: retrieve,
  } as unknown as IDataverseClient;
}

// IntersectionObserver stub: jsdom has none. `intersect()` fires every live observer as if its sentinel showed.
type IoCallback = (entries: Array<{ isIntersecting: boolean }>) => void;
const liveObservers = new Set<{ cb: IoCallback }>();
class StubIntersectionObserver {
  private readonly entry: { cb: IoCallback };
  constructor(cb: IoCallback) {
    this.entry = { cb };
  }
  observe() {
    liveObservers.add(this.entry);
  }
  unobserve() {
    liveObservers.delete(this.entry);
  }
  disconnect() {
    liveObservers.delete(this.entry);
  }
}
function intersect() {
  act(() => {
    for (const o of Array.from(liveObservers)) o.cb([{ isIntersecting: true }]);
  });
}

function renderGrid(retrieve: Retrieve) {
  return render(
    <FluentProvider theme={webLightTheme}>
      <DataGrid configId={CONFIG_ID} dataverseClient={makeClient(retrieve)} showViewSelector={false} />
    </FluentProvider>
  );
}

describe('DataGrid - FetchXML next-page failure', () => {
  const originalIo = (globalThis as { IntersectionObserver?: unknown }).IntersectionObserver;
  beforeEach(() => {
    jest.spyOn(console, 'info').mockImplementation(() => undefined);
    jest.spyOn(console, 'error').mockImplementation(() => undefined);
    (globalThis as { IntersectionObserver?: unknown }).IntersectionObserver = StubIntersectionObserver;
    liveObservers.clear();
  });
  afterEach(() => {
    jest.restoreAllMocks();
    (globalThis as { IntersectionObserver?: unknown }).IntersectionObserver = originalIo;
  });

  it('after a rejected next page, showing the sentinel again does not query again', async () => {
    const retrieve: Retrieve = jest.fn();
    retrieve.mockResolvedValueOnce(fullPage('a'));
    retrieve.mockRejectedValueOnce(new Error('Page two failed'));
    retrieve.mockResolvedValue(fullPage('z')); // would load if a third query ran
    renderGrid(retrieve);
    expect(await screen.findByText('a row 0')).toBeInTheDocument();

    intersect(); // next page: rejects
    expect(await screen.findByRole('alert')).toHaveTextContent('The rows could not be loaded. Try again.');
    expect(retrieve).toHaveBeenCalledTimes(2);

    intersect();
    intersect();
    await act(async () => undefined);
    expect(retrieve).toHaveBeenCalledTimes(2);
    expect(screen.getByRole('alert')).toHaveTextContent('The rows could not be loaded. Try again.');
  });

  it('Try again after a failed next page restarts the list and paging resumes', async () => {
    const retrieve: Retrieve = jest.fn();
    retrieve.mockResolvedValueOnce(fullPage('a'));
    retrieve.mockRejectedValueOnce(new Error('Page two failed'));
    retrieve.mockResolvedValueOnce(fullPage('b')); // Try again: page 1
    retrieve.mockResolvedValueOnce({ entities: [{ sprk_thingid: 'c-0', sprk_name: 'c row 0' }], moreRecords: false });
    renderGrid(retrieve);
    expect(await screen.findByText('a row 0')).toBeInTheDocument();
    intersect();
    fireEvent.click(await screen.findByRole('button', { name: 'Try again' }));

    expect(await screen.findByText('b row 0')).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByRole('alert')).not.toBeInTheDocument());
    intersect();
    expect(await screen.findByText('c row 0')).toBeInTheDocument();
    expect(retrieve).toHaveBeenCalledTimes(4);
  });

  it('must-not-fire: a Refresh after the failure reloads page 1, clears the banner and paging resumes', async () => {
    const retrieve: Retrieve = jest.fn();
    retrieve.mockResolvedValueOnce(fullPage('a'));
    retrieve.mockRejectedValueOnce(new Error('Page two failed'));
    retrieve.mockResolvedValueOnce(fullPage('b')); // the refresh's page 1
    retrieve.mockResolvedValueOnce({
      entities: [{ sprk_thingid: 'c-0', sprk_name: 'c row 0' }],
      moreRecords: false,
    });
    renderGrid(retrieve);
    expect(await screen.findByText('a row 0')).toBeInTheDocument();
    intersect();
    expect(await screen.findByRole('alert')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Refresh' }));
    expect(await screen.findByText('b row 0')).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByRole('alert')).not.toBeInTheDocument());

    intersect(); // paging resumed
    expect(await screen.findByText('c row 0')).toBeInTheDocument();
    expect(retrieve).toHaveBeenCalledTimes(4);
  });

  it('must-not-fire: normal paging with no error is unchanged', async () => {
    const retrieve: Retrieve = jest.fn();
    retrieve.mockResolvedValueOnce(fullPage('a'));
    retrieve.mockResolvedValueOnce(fullPage('b'));
    retrieve.mockResolvedValueOnce({ entities: [{ sprk_thingid: 'c-0', sprk_name: 'c row 0' }], moreRecords: false });
    renderGrid(retrieve);
    expect(await screen.findByText('a row 0')).toBeInTheDocument();

    intersect();
    expect(await screen.findByText('b row 0')).toBeInTheDocument();
    intersect();
    expect(await screen.findByText('c row 0')).toBeInTheDocument();
    expect(retrieve).toHaveBeenCalledTimes(3);
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });
});
