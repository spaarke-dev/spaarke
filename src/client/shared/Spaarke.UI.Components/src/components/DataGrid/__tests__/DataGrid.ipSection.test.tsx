/**
 * DataGrid.ipSection.test - the Console IP section's grid (spaarke-ip-module-r1 task 041, FR-25) over the REAL seeded
 * configuration row (`scripts/seed-data/reference/sprk_gridconfiguration.json`, id 00000000-0000-4000-8000-000000005020).
 *
 * Renders the real DataGrid over a fake IDataverseClient that behaves like Dataverse for a caller: it returns only the rows the
 * caller can read and applies the `<condition>` elements the grid puts in the FetchXML.
 *
 * Must-fire:
 *   - the IP type filter offers Patent, Utility model, Design, Trademark, SPC; choosing Trademark sends an `sprk_iptype eq`
 *     condition and the grid then shows only trademark rights;
 *   - uac-r2 section 3c: an outsider's list equals an insider's minus the walled rights, and the grid's "Rows: N" footer counts
 *     only the rows the outsider received (nothing totals a right the reader cannot access), also under the Trademark filter.
 * Must-not-fire:
 *   - no query the grid sends carries an aggregate or a total request, so no server-side total can include a
 *     right the reader cannot access.
 */
import * as React from 'react';
import * as fs from 'fs';
import * as path from 'path';
import { render, screen, waitFor, fireEvent } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { DataGrid } from '../DataGrid';
import type { IDataverseClient, EntityMetadata, FetchMultipleResult } from '../../../services/IDataverseClient';

const SEED_PATH = path.resolve(
  __dirname,
  '../../../../../../../../scripts/seed-data/reference/sprk_gridconfiguration.json'
);
const IP_CONFIG_ID = '00000000-0000-4000-8000-000000005020';

const PATENT = 659490000;
const UTILITY_MODEL = 659490001;
const DESIGN = 659490002;
const TRADEMARK = 659490003;
const SPC = 659490004;

interface Right {
  sprk_iprightid: string;
  sprk_name: string;
  sprk_iptype: number;
}

const ALL_RIGHTS: Right[] = [
  { sprk_iprightid: 'r1', sprk_name: 'Alpha Battery Patent', sprk_iptype: PATENT },
  { sprk_iprightid: 'r2', sprk_name: 'Beta Hinge Utility Model', sprk_iptype: UTILITY_MODEL },
  { sprk_iprightid: 'r3', sprk_name: 'Gamma Chair Design', sprk_iptype: DESIGN },
  { sprk_iprightid: 'r4', sprk_name: 'Delta Wordmark', sprk_iptype: TRADEMARK },
  { sprk_iprightid: 'r5', sprk_name: 'Epsilon Logo Mark', sprk_iptype: TRADEMARK },
  { sprk_iprightid: 'r6', sprk_name: 'Zeta Secret Mark', sprk_iptype: TRADEMARK },
  { sprk_iprightid: 'r7', sprk_name: 'Eta Secret Patent', sprk_iptype: PATENT },
  { sprk_iprightid: 'r8', sprk_name: 'Theta Certificate', sprk_iptype: SPC },
];
/** Rights inside an ethical wall: the insider can read them, the outsider cannot. */
const WALLED_IDS = new Set(['r6', 'r7']);

const IP_TYPE_OPTIONS = [
  { value: PATENT, label: 'Patent' },
  { value: UTILITY_MODEL, label: 'Utility model' },
  { value: DESIGN, label: 'Design' },
  { value: TRADEMARK, label: 'Trademark' },
  { value: SPC, label: 'SPC' },
];

const METADATA: EntityMetadata = {
  primaryIdAttribute: 'sprk_iprightid',
  primaryNameAttribute: 'sprk_name',
  attributes: {
    sprk_iprightid: { attributeType: 'String', isPrimaryId: true },
    sprk_name: { attributeType: 'String', isPrimaryName: true, displayName: 'Name' },
    sprk_referencenumber: { attributeType: 'String', displayName: 'Reference Number' },
    sprk_iptype: { attributeType: 'Picklist', displayName: 'IP Type', optionSet: IP_TYPE_OPTIONS },
    sprk_officeid: { attributeType: 'Lookup', displayName: 'Office', targets: ['sprk_countryregion_ref'] },
    sprk_filingtypeid: { attributeType: 'Lookup', displayName: 'Filing Type', targets: ['sprk_ipfilingtype_ref'] },
    sprk_stageid: { attributeType: 'Lookup', displayName: 'Stage', targets: ['sprk_ipstage_ref'] },
    sprk_lifecycle: { attributeType: 'Picklist', displayName: 'Lifecycle', optionSet: [{ value: 1, label: 'Active' }] },
    sprk_filingdate: { attributeType: 'DateTime', displayName: 'Filing Date' },
    modifiedon: { attributeType: 'DateTime', displayName: 'Modified On' },
  },
};

const seededConfigJson = (): string => {
  const rows = JSON.parse(fs.readFileSync(SEED_PATH, 'utf8')).rows as Array<{
    sprk_gridconfigurationid: string;
    sprk_configjson: string;
  }>;
  const row = rows.find(r => r.sprk_gridconfigurationid === IP_CONFIG_ID);
  if (!row) throw new Error('the IP grid configuration is not in the seed file');
  return row.sprk_configjson;
};

/** The sprk_iptype values the FetchXML restricts to (undefined = no restriction). */
function typeRestriction(fetchXml: string): number[] | undefined {
  const doc = new DOMParser().parseFromString(fetchXml, 'text/xml');
  const cond = Array.from(doc.querySelectorAll('condition')).find(c => c.getAttribute('attribute') === 'sprk_iptype');
  if (!cond) return undefined;
  if (cond.getAttribute('operator') === 'eq') return [Number(cond.getAttribute('value'))];
  return Array.from(cond.querySelectorAll('value')).map(v => Number(v.textContent));
}

interface Reader {
  /** The rights the caller can read (Dataverse record access). */
  canRead: (right: Right) => boolean;
}

function makeClient(reader: Reader) {
  const sent: string[] = [];
  const client = {
    retrieveRecord: jest.fn(async () => ({ sprk_configjson: seededConfigJson() })),
    retrieveSavedQuery: jest.fn(),
    retrieveSavedQueriesForEntity: jest.fn(async () => []),
    retrieveEntityMetadata: jest.fn(async () => METADATA),
    retrieveMultipleRecords: jest.fn(async (_entity: string, fetchXml: string): Promise<FetchMultipleResult> => {
      sent.push(fetchXml);
      const types = typeRestriction(fetchXml);
      const entities = ALL_RIGHTS.filter(r => reader.canRead(r)).filter(r => !types || types.includes(r.sprk_iptype));
      return { entities, moreRecords: false };
    }),
  } as unknown as IDataverseClient;
  return { client, sent };
}

const insider: Reader = { canRead: () => true };
const outsider: Reader = { canRead: r => !WALLED_IDS.has(r.sprk_iprightid) };

function renderGrid(client: IDataverseClient) {
  return render(
    <FluentProvider theme={webLightTheme}>
      <DataGrid configId={IP_CONFIG_ID} dataverseClient={client} showViewSelector={false} />
    </FluentProvider>
  );
}

const namesIn = (names: string[]) => names.filter(n => screen.queryByText(n) !== null);
const rowsFooter = () => screen.getByText(/^Rows:/).textContent;

/** The first Fluent menu / popover open in a cold jsdom run can take several seconds. */
const SLOW = { timeout: 8000 };
jest.setTimeout(30000);

/** The column-header filter (the grid's type filter): Type column menu > Filter by > the option checkboxes. */
async function openTypeFilter() {
  fireEvent.click(await screen.findByTestId('header-cell-content-trigger-sprk_iptype', {}, SLOW));
  fireEvent.click(await screen.findByTestId('header-cell-content-menu-filter-sprk_iptype', {}, SLOW));
  // The popover focuses its first control when it opens. jsdom has no layout, so that finds nothing to focus and the focus trap then
  // marks the popover aria-hidden. Focus it here, as a browser does.
  (await screen.findByTestId('header-cell-content-filter-close-sprk_iptype', {}, SLOW)).focus();
}

async function chooseTrademark() {
  await openTypeFilter();
  fireEvent.click(await screen.findByRole('checkbox', { name: 'Trademark' }, SLOW));
  fireEvent.click(await screen.findByRole('button', { name: 'Apply' }, SLOW));
}

describe('DataGrid over the seeded IP grid configuration (task 041)', () => {
  beforeEach(() => {
    jest.spyOn(console, 'info').mockImplementation(() => undefined);
  });
  afterEach(() => jest.restoreAllMocks());

  it('must-fire: lists every right the caller can read, and the footer counts exactly those rows', async () => {
    const { client } = makeClient(insider);
    renderGrid(client);
    expect(await screen.findByText('Alpha Battery Patent')).toBeInTheDocument();
    expect(namesIn(ALL_RIGHTS.map(r => r.sprk_name))).toHaveLength(ALL_RIGHTS.length);
    expect(rowsFooter()).toBe(`Rows: ${ALL_RIGHTS.length}`);
  });

  it('must-fire: the type filter offers Patent, Utility model, Design, Trademark and SPC', async () => {
    const { client } = makeClient(insider);
    renderGrid(client);
    await screen.findByText('Alpha Battery Patent', {}, SLOW);
    await openTypeFilter();
    for (const option of IP_TYPE_OPTIONS) {
      expect(await screen.findByRole('checkbox', { name: option.label }, SLOW)).toBeInTheDocument();
    }
  });

  it('must-fire: filtering by Trademark sends a type condition and shows only trademark rights', async () => {
    const { client, sent } = makeClient(insider);
    renderGrid(client);
    await screen.findByText('Alpha Battery Patent');

    await chooseTrademark();

    await waitFor(() => expect(screen.queryByText('Alpha Battery Patent')).not.toBeInTheDocument());
    expect(typeRestriction(sent[sent.length - 1])).toEqual([TRADEMARK]);
    const trademarks = ALL_RIGHTS.filter(r => r.sprk_iptype === TRADEMARK);
    expect(namesIn(ALL_RIGHTS.map(r => r.sprk_name)).sort()).toEqual(trademarks.map(r => r.sprk_name).sort());
    expect(rowsFooter()).toBe(`Rows: ${trademarks.length}`);
  });

  it('must-fire (uac-r2 3c): an outsider sees the insider list minus the walled rights, and nothing counts them', async () => {
    const { client } = makeClient(outsider);
    renderGrid(client);
    expect(await screen.findByText('Alpha Battery Patent')).toBeInTheDocument();

    const visible = ALL_RIGHTS.filter(r => !WALLED_IDS.has(r.sprk_iprightid));
    expect(namesIn(ALL_RIGHTS.map(r => r.sprk_name)).sort()).toEqual(visible.map(r => r.sprk_name).sort());
    expect(screen.queryByText('Zeta Secret Mark')).not.toBeInTheDocument();
    expect(screen.queryByText('Eta Secret Patent')).not.toBeInTheDocument();
    // The footer counts the outsider's rows (6), not the insider's (8), and there is no "N more" / hidden-count text.
    expect(rowsFooter()).toBe(`Rows: ${visible.length}`);
    expect(document.body.textContent).not.toMatch(/\bmore\b|hidden|restricted|walled|not shown/i);
  });

  it('must-fire (uac-r2 3c): the same holds under the Trademark filter (outsider = insider minus walled, count follows)', async () => {
    const { client } = makeClient(outsider);
    renderGrid(client);
    await screen.findByText('Alpha Battery Patent');

    await chooseTrademark();

    await waitFor(() => expect(screen.queryByText('Alpha Battery Patent')).not.toBeInTheDocument());
    expect(namesIn(ALL_RIGHTS.map(r => r.sprk_name)).sort()).toEqual(['Delta Wordmark', 'Epsilon Logo Mark']);
    expect(screen.queryByText('Zeta Secret Mark')).not.toBeInTheDocument();
    expect(rowsFooter()).toBe('Rows: 2');
  });

  it('must-not-fire: no query the grid sends is an aggregate or asks for a total (the page-size count is not a total)', async () => {
    const { client, sent } = makeClient(outsider);
    renderGrid(client);
    await screen.findByText('Alpha Battery Patent');
    await chooseTrademark();
    await waitFor(() => expect(screen.queryByText('Alpha Battery Patent')).not.toBeInTheDocument());

    expect(sent.length).toBeGreaterThanOrEqual(2);
    for (const fetchXml of sent) {
      expect(fetchXml).not.toMatch(/aggregate|groupby|returntotalrecordcount/i);
    }
  });
});
