/**
 * #5206: a related record is set and cleared only through the host's own regarding lookups, for every host table, with the
 * table's real lookup list (`tests/fixtures/regarding-lookups/host-lookups.json`; the server's rule is held to the same
 * list by `RegardingLookupListAgreementTests`).
 */
import * as fs from 'fs';
import * as path from 'path';

import {
  NO_REGARDING_LOOKUP_MESSAGE,
  REGARDING_LOOKUPS_UNREAD_MESSAGE,
  _resetDisplayNameFieldCacheForTests,
  _resetNavPropCacheForTests,
  _resetRecordNumberFieldCacheForTests,
  applyResolverFields,
  buildRegardingSelectionPayload,
  findHostRegardingLookup,
  isFilingKey,
  type INavPropEntry,
} from '../PolymorphicResolverService';
import {
  TODO_REGARDING_CATALOG,
  buildTodoRegardingClear,
  regardingCatalogForHost,
} from '../TodoRegardingUpdateBuilder';

interface IFixtureLookup {
  column: string;
  table: string;
  filing: boolean;
}

function fixture(): Record<string, IFixtureLookup[]> {
  let dir = __dirname;
  while (!fs.existsSync(path.join(dir, 'tests', 'fixtures', 'regarding-lookups'))) {
    const up = path.dirname(dir);
    if (up === dir) throw new Error('tests/fixtures/regarding-lookups not found');
    dir = up;
  }
  return JSON.parse(
    fs.readFileSync(path.join(dir, 'tests', 'fixtures', 'regarding-lookups', 'host-lookups.json'), 'utf8')
  ).hosts;
}

const HOSTS = fixture();
const ID = '11111111-1111-1111-1111-111111111111';
const BIND = '@odata.bind';
const CREATOR_COLUMNS = ['sprk_createdbycontact', 'sprk_createdbyperson'];
const nav = (l: { column: string; table: string }): INavPropEntry => ({
  columnName: l.column,
  navPropName: `nav_${l.column}`,
  referencedEntity: l.table,
});
const navProps = (host: string): INavPropEntry[] => HOSTS[host].map(nav);
const bound = (payload: Record<string, unknown>): string[] =>
  Object.keys(payload)
    .filter(k => k.endsWith(BIND))
    .map(k => k.slice('nav_'.length, -BIND.length));

const webApi = { retrieveMultipleRecords: jest.fn(async () => ({ entities: [{ sprk_recordtype_refid: 'rt' }] })) };
/** The picked record's own lookups, read to find its core record: one, left empty by webApi above. */
const targetLookups = (async () => ({
  ok: true,
  json: async () => ({
    value: [
      {
        ReferencingAttribute: 'sprk_regardingmatter',
        ReferencingEntityNavigationPropertyName: 'sprk_RegardingMatter',
        ReferencedEntity: 'sprk_matter',
      },
    ],
  }),
})) as unknown as typeof fetch;

beforeEach(() => {
  _resetNavPropCacheForTests();
  _resetRecordNumberFieldCacheForTests();
  _resetDisplayNameFieldCacheForTests();
  jest.spyOn(console, 'warn').mockImplementation(() => undefined);
});
afterEach(() => jest.restoreAllMocks());

const LOOKUPS = Object.entries(HOSTS).flatMap(([host, list]) => list.map(l => ({ host, ...l })));
const PICKS = Object.keys(HOSTS).flatMap(host =>
  ['as listed', 'reversed'].flatMap(order => TODO_REGARDING_CATALOG.map(target => ({ host, order, target })))
);

test.each(LOOKUPS)('$host.$column is a filing column: $filing', ({ column, filing }) => {
  expect(isFilingKey(column)).toBe(filing);
});

test.each(PICKS)(
  '$host ($order): picking $target.entityType writes only filing columns',
  async ({ host, order, target }) => {
    const props = order === 'reversed' ? navProps(host).reverse() : navProps(host);
    const filing = HOSTS[host].filter(l => l.filing).map(l => l.column);
    const own = HOSTS[host].find(l => l.filing && l.table === target.entityType)?.column;

    const result = await buildRegardingSelectionPayload(
      webApi,
      props,
      TODO_REGARDING_CATALOG,
      target,
      ID,
      'Name',
      undefined,
      targetLookups
    );

    if (!own) {
      expect(result).toMatchObject({ success: false, error: NO_REGARDING_LOOKUP_MESSAGE });
      expect(result.payload).toBeUndefined();
      return;
    }
    expect(result.success).toBe(true);
    const payload = result.payload!;
    expect(payload[`nav_${own}${BIND}`]).toBe(`/${target.entitySet}(${ID})`);
    expect(bound(payload).filter(c => !filing.includes(c))).toEqual([]);
    // Every other lookup the catalog can set on this host is emptied, whatever its name on the host.
    const others = HOSTS[host]
      .filter(l => l.filing && l.column !== own && TODO_REGARDING_CATALOG.some(c => c.entityType === l.table))
      .map(l => l.column);
    expect(others.filter(c => payload[`nav_${c}${BIND}`] !== null)).toEqual([]);
  }
);

test.each(TODO_REGARDING_CATALOG)(
  'unreadable host fields: picking $entityType says so and reads nothing',
  async target => {
    const read = jest.fn();
    const result = await buildRegardingSelectionPayload(
      webApi,
      [],
      TODO_REGARDING_CATALOG,
      target,
      ID,
      'Name',
      undefined,
      read
    );
    expect(result).toMatchObject({ success: false, error: REGARDING_LOOKUPS_UNREAD_MESSAGE });
    expect(read).not.toHaveBeenCalled();
  }
);

test('a contact on a message is filed in sprk_regardingperson', () => {
  expect(findHostRegardingLookup(navProps('sprk_communication'), 'contact', 'sprk_regardingcontact')?.columnName).toBe(
    'sprk_regardingperson'
  );
});

test.each(Object.keys(HOSTS))('%s: the lookup names for its form are columns it has', host => {
  for (const entry of regardingCatalogForHost(host)) {
    const own = HOSTS[host].find(l => l.filing && l.table === entry.entityType);
    if (own) expect(entry.lookupAttribute).toBe(own.column);
  }
});

test('the creator columns are never a related record lookup, even when the host has no other one', async () => {
  for (const column of CREATOR_COLUMNS) {
    const props = [nav({ column, table: 'contact' })];
    expect(findHostRegardingLookup(props, 'contact')).toBeUndefined();
    expect(findHostRegardingLookup(props, 'contact', column)).toBeUndefined();

    const entity: Record<string, unknown> = {};
    await applyResolverFields(webApi, entity, props, 'contact', 'contacts', ID, 'Name', column);
    expect(bound(entity)).not.toContain(column);
    expect(buildTodoRegardingClear(props)).not.toHaveProperty([`nav_${column}${BIND}`]);
  }
});

test('clearing a to-do empties sprk_regardingcontact, whichever contact lookup is listed first', () => {
  for (const props of [navProps('sprk_todo'), navProps('sprk_todo').reverse()]) {
    const cleared = bound(buildTodoRegardingClear(props));
    expect(cleared).toContain('sprk_regardingcontact');
    expect(cleared.filter(c => !isFilingKey(c))).toEqual([]);
  }
});

test('two regarding lookups to one table without an exact name give none', () => {
  const props = [
    nav({ column: 'sprk_regardinga', table: 'contact' }),
    nav({ column: 'sprk_regardingb', table: 'contact' }),
  ];
  expect(findHostRegardingLookup(props, 'contact')).toBeUndefined();
  expect(findHostRegardingLookup(props, 'contact', 'sprk_regardingb')?.columnName).toBe('sprk_regardingb');
});
