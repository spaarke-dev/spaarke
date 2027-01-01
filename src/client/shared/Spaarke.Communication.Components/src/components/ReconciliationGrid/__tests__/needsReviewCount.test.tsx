/**
 * needsReviewCount.test.tsx - task 054: the aggregate card's count equals the Needs Review tab's.
 *
 * A fake IDataverseClient holds a fixture of sprk_communication rows and a small FetchXML evaluator
 * (and/or filters; eq/ne/null/in/like; `any` / `not any` links to the email review log). The "tab" path runs
 * the config's own FetchXML exactly as the grid does
 * (rows listed); the "card" path goes through loadNeedsReviewCount / ReconciliationAggregateCard. Both
 * must agree on the same fixture, including rows a naive status count would get wrong (inactive rows,
 * outgoing mail, null status).
 */
import * as React from 'react';
import { render, screen, waitFor, fireEvent } from '@testing-library/react';
import { FluentProvider, webDarkTheme } from '@fluentui/react-components';
import type { IDataverseClient } from '@spaarke/ui-components';
import * as fs from 'fs';
import * as path from 'path';
import { NEEDS_REVIEW_CONFIG_ID } from '../ReconciliationGrid';
import { buildCountFetchXml, loadNeedsReviewCount } from '../needsReviewCount';
import { ReconciliationAggregateCard } from '../ReconciliationAggregateCard';

const configJson = fs.readFileSync(path.join(__dirname, '..', 'needs-review.gridconfiguration.json'), 'utf8');
const CONFIG_FETCHXML: string = JSON.parse(configJson).source.fetchXml;

type Row = Record<string, number | string | null>;
const RESOLVED = 100000000;
const INCOMING = 100000000;
const FIXTURE: Row[] = [
  { statecode: 0, sprk_communicationtype: INCOMING, sprk_associationstatus: 100000001 }, // pending: counts
  { statecode: 0, sprk_communicationtype: INCOMING, sprk_associationstatus: 100000003 }, // suggested: counts
  { statecode: 0, sprk_communicationtype: INCOMING, sprk_associationstatus: null }, // null: counts
  { statecode: 0, sprk_communicationtype: INCOMING, sprk_associationstatus: RESOLVED }, // resolved: no
  { statecode: 1, sprk_communicationtype: INCOMING, sprk_associationstatus: 100000001 }, // inactive: no
  { statecode: 0, sprk_communicationtype: 100000001, sprk_associationstatus: 100000001 }, // outgoing: no
  { statecode: 0, sprk_communicationtype: INCOMING, sprk_associationstatus: RESOLVED, sprk_communicationid: 'waiting' }, // counts
  { statecode: 0, sprk_communicationtype: INCOMING, sprk_associationstatus: RESOLVED, sprk_communicationid: 'attach' }, // counts
  {
    statecode: 0,
    sprk_communicationtype: INCOMING,
    sprk_associationstatus: RESOLVED,
    sprk_communicationid: 'one-left',
  }, // counts
  {
    statecode: 0,
    sprk_communicationtype: INCOMING,
    sprk_associationstatus: RESOLVED,
    sprk_communicationid: 'all-done',
  }, // no
  { statecode: 0, sprk_communicationtype: INCOMING, sprk_associationstatus: RESOLVED, sprk_communicationid: 'field' }, // no
  {
    statecode: 1,
    sprk_communicationtype: INCOMING,
    sprk_associationstatus: RESOLVED,
    sprk_communicationid: 'inactive',
  }, // no
];
const PROPOSED = 100000001;
/** The email review log: a proposal is closed by a later row of the same email and target field. */
const log = (email: string, field: string, action: number): Row => ({
  sprk_communication: email,
  sprk_targetfield: field,
  sprk_action: action,
});
const LOG: Row[] = [
  log('waiting', '__create_task__:AA', PROPOSED),
  log('attach', '__attach_action__:BB', PROPOSED),
  log('one-left', '__create_task__:CC', PROPOSED),
  log('one-left', '__create_task__:DD', PROPOSED),
  log('one-left', '__create_task__:CC', 100000005),
  // The same task subject as in 'waiting' (the same target field): its close must not hide the other email.
  log('all-done', '__create_task__:AA', PROPOSED),
  log('all-done', '__create_task__:AA', 100000004),
  log('field', 'sprk_duedate', PROPOSED),
  log('field', '__regarding_intent__:EE', PROPOSED),
  log('inactive', '__create_task__:FF', PROPOSED),
];
const EXPECTED = 6;

const isLike = (v: unknown, pattern: string): boolean =>
  typeof v === 'string' &&
  new RegExp(
    `^${pattern
      .replace(/\[_\]/g, '\u0000')
      .replace(/_/g, '.')
      .replace(/\u0000/g, '_')
      .replace(/%/g, '.*')}$`
  ).test(v);

/** `root` is the email the query is asked about: a `valueof` names it by its table. */
function evalFilter(el: Element, row: Row, root: Row = row): boolean {
  const results = Array.from(el.children).map(k => {
    if (k.tagName === 'filter') return evalFilter(k, row, root);
    if (k.tagName === 'link-entity') {
      if (k.getAttribute('name') !== 'sprk_emailreviewlog') throw new Error('unsupported link');
      const inner = Array.from(k.children).find(c => c.tagName === 'filter')!;
      const from = k.getAttribute('from') as string;
      const to = row[k.getAttribute('to') as string];
      const found = LOG.some(l => to !== undefined && l[from] === to && evalFilter(inner, l, root));
      const type = k.getAttribute('link-type');
      if (type === 'any') return found;
      if (type === 'not any') return !found;
      throw new Error(`unsupported link type ${type}`);
    }
    const v = row[k.getAttribute('attribute') as string];
    const op = k.getAttribute('operator');
    const other = k.getAttribute('valueof');
    if (other) {
      const [table, column] = other.split('.');
      if (op !== 'eq' || table !== 'sprk_communication') throw new Error(`unsupported valueof ${other}`);
      return v === root[column];
    }
    if (op === 'in') return Array.from(k.children).some(c => Number(c.textContent) === v);
    if (op === 'like') return isLike(v, k.getAttribute('value') as string);
    const want = Number(k.getAttribute('value'));
    if (op === 'eq') return v === want;
    if (op === 'ne') return v !== null && v !== undefined && v !== want;
    if (op === 'null') return v === null || v === undefined;
    throw new Error(`unsupported operator ${op}`);
  });
  return el.getAttribute('type') === 'or' ? results.some(Boolean) : results.every(Boolean);
}

function matching(fetchXml: string): Row[] {
  const doc = new DOMParser().parseFromString(fetchXml, 'text/xml');
  const entity = doc.documentElement.getElementsByTagName('entity')[0];
  const filter = Array.from(entity.children).find(c => c.tagName === 'filter');
  return FIXTURE.filter(r => (filter ? evalFilter(filter, r) : true));
}

function makeClient(overrides: Partial<IDataverseClient> = {}): jest.Mocked<IDataverseClient> {
  return {
    retrieveSavedQuery: jest.fn(),
    retrieveSavedQueriesForEntity: jest.fn(),
    retrieveEntityMetadata: jest.fn(),
    retrieveRecord: jest.fn(async () => ({ sprk_configjson: configJson })),
    retrieveMultipleRecords: jest.fn(async (_e: string, xml: string) => {
      const rows = matching(xml);
      const aggregate = /aggregate="true"/.test(xml);
      return {
        entities: (aggregate ? [{ sprk_needsreviewcount: rows.length }] : rows) as never,
        moreRecords: false,
      };
    }),
    ...overrides,
  } as unknown as jest.Mocked<IDataverseClient>;
}

const filterOf = (s: string): string =>
  new XMLSerializer().serializeToString(
    new DOMParser().parseFromString(s, 'text/xml').getElementsByTagName('filter')[0]
  );

describe('buildCountFetchXml', () => {
  it('keeps the filter verbatim and drops attributes and ordering', () => {
    const xml = buildCountFetchXml(CONFIG_FETCHXML)!;
    expect(filterOf(xml)).toBe(filterOf(CONFIG_FETCHXML));
    expect(xml).toContain('aggregate="true"');
    expect(xml).not.toContain('<order');
    expect(xml.match(/<attribute /g)).toHaveLength(1);
  });

  it('returns null for unparseable input', () => {
    expect(buildCountFetchXml('<fetch><entity')).toBeNull();
    expect(buildCountFetchXml('<fetch/>')).toBeNull();
  });
});

describe('loadNeedsReviewCount', () => {
  it('equals the number of rows the tab lists, on the same fixture', async () => {
    const client = makeClient();
    const tabRows = (await client.retrieveMultipleRecords('sprk_communication', CONFIG_FETCHXML)).entities;
    expect(tabRows).toHaveLength(EXPECTED);
    expect(await loadNeedsReviewCount(client)).toBe(tabRows.length);
    expect(client.retrieveRecord).toHaveBeenCalledWith('sprk_gridconfiguration', NEEDS_REVIEW_CONFIG_ID, [
      'sprk_configjson',
    ]);
  });

  it('lists an email while a task found in it waits, whatever its match, and no longer once each is decided', async () => {
    const ids = matching(CONFIG_FETCHXML)
      .map(r => r.sprk_communicationid)
      .filter(Boolean);
    expect(ids).toEqual(['waiting', 'attach', 'one-left']);
  });

  it('is null (not 0) when the config, its JSON or the query is unavailable', async () => {
    expect(await loadNeedsReviewCount(makeClient({ retrieveRecord: jest.fn(async () => ({})) }))).toBeNull();
    expect(
      await loadNeedsReviewCount(makeClient({ retrieveRecord: jest.fn(async () => ({ sprk_configjson: '{bad' })) }))
    ).toBeNull();
    expect(
      await loadNeedsReviewCount(makeClient({ retrieveMultipleRecords: jest.fn().mockRejectedValue(new Error('x')) }))
    ).toBeNull();
  });

  it('is a genuine zero when the queue is empty', async () => {
    const client = makeClient({
      retrieveMultipleRecords: jest.fn(async () => ({ entities: [{ sprk_needsreviewcount: 0 }], moreRecords: false })),
    });
    expect(await loadNeedsReviewCount(client)).toBe(0);
  });

  it('refuses a configuration the DataGrid would reject (schema-invalid) - Missing, not a number', async () => {
    const bad = JSON.stringify({ ...JSON.parse(configJson), _version: '9.9' });
    const client = makeClient({ retrieveRecord: jest.fn(async () => ({ sprk_configjson: bad })) });
    expect(await loadNeedsReviewCount(client)).toBeNull();
    expect(client.retrieveMultipleRecords).not.toHaveBeenCalled();
  });

  it('resolves a savedquery source through the same resolver the grid uses', async () => {
    const cfg = { ...JSON.parse(configJson), source: { type: 'savedquery', savedQueryId: 'sq-1' } };
    const client = makeClient({ retrieveRecord: jest.fn(async () => ({ sprk_configjson: JSON.stringify(cfg) })) });
    (client as unknown as { retrieveSavedQuery: jest.Mock }).retrieveSavedQuery = jest.fn(async () => ({
      entityName: 'sprk_communication',
      fetchXml: CONFIG_FETCHXML,
      layoutXml: '',
      name: 'v',
    }));
    expect(await loadNeedsReviewCount(client)).toBe(EXPECTED);
  });

  it.each([
    ['membershipFilter', { membershipFilter: true }],
    ['parentContextFilter', { parentContextFilter: { parentContextKey: 'matterId', attribute: 'sprk_matter' } }],
  ])('returns null when the config carries a %s overlay the count cannot reproduce', async (_n, behavior) => {
    const cfg = { ...JSON.parse(configJson), behavior: { ...JSON.parse(configJson).behavior, ...behavior } };
    const client = makeClient({ retrieveRecord: jest.fn(async () => ({ sprk_configjson: JSON.stringify(cfg) })) });
    expect(await loadNeedsReviewCount(client)).toBeNull();
    expect(client.retrieveMultipleRecords).not.toHaveBeenCalled();
  });

  it('returns null for a distinct fetch (a count of it would not be the row count)', async () => {
    expect(buildCountFetchXml(CONFIG_FETCHXML.replace('<fetch>', '<fetch distinct="true">'))).toBeNull();
  });

  it('issues exactly one count query (no separate status count)', async () => {
    const client = makeClient();
    await loadNeedsReviewCount(client);
    expect(client.retrieveMultipleRecords).toHaveBeenCalledTimes(1);
  });
});

describe('ReconciliationAggregateCard', () => {
  it('renders the same count as the tab and links to it, in dark theme', async () => {
    const onOpen = jest.fn();
    render(
      <FluentProvider theme={webDarkTheme}>
        <ReconciliationAggregateCard dataverseClient={makeClient()} onOpen={onOpen} />
      </FluentProvider>
    );
    await waitFor(() =>
      expect(screen.getByTestId('aggregate-count')).toHaveTextContent(`${EXPECTED} emails need review`)
    );
    fireEvent.click(screen.getByText(/Open Email Review/));
    expect(onOpen).toHaveBeenCalledTimes(1);
    expect(screen.getAllByTestId('aggregate-card')).toHaveLength(1);
  });

  it('shows a neutral placeholder (not Missing) while loading, then the count', async () => {
    render(
      <FluentProvider theme={webDarkTheme}>
        <ReconciliationAggregateCard dataverseClient={makeClient()} onOpen={jest.fn()} />
      </FluentProvider>
    );
    expect(screen.getByTestId('aggregate-card-loading')).toBeInTheDocument();
    expect(screen.queryByText('Missing')).not.toBeInTheDocument();
    await waitFor(() => expect(screen.getByTestId('aggregate-count')).toHaveTextContent(`${EXPECTED} emails`));
    expect(screen.queryByTestId('aggregate-card-loading')).not.toBeInTheDocument();
  });

  it('says "1 email awaits" for a count of one, and Missing after a failed load', async () => {
    const one = makeClient({
      retrieveMultipleRecords: jest.fn(async () => ({ entities: [{ sprk_needsreviewcount: 1 }], moreRecords: false })),
    });
    const { unmount } = render(
      <FluentProvider theme={webDarkTheme}>
        <ReconciliationAggregateCard dataverseClient={one} onOpen={jest.fn()} />
      </FluentProvider>
    );
    await waitFor(() => expect(screen.getByTestId('aggregate-count')).toHaveTextContent('1 email needs review'));
    unmount();
    const failing = makeClient({ retrieveRecord: jest.fn().mockRejectedValue(new Error('x')) });
    render(
      <FluentProvider theme={webDarkTheme}>
        <ReconciliationAggregateCard dataverseClient={failing} onOpen={jest.fn()} />
      </FluentProvider>
    );
    await waitFor(() => expect(screen.getByTestId('aggregate-count')).toHaveTextContent('Missing'));
  });

  it('reads Missing when there is no client', () => {
    render(
      <FluentProvider theme={webDarkTheme}>
        <ReconciliationAggregateCard dataverseClient={undefined} onOpen={jest.fn()} />
      </FluentProvider>
    );
    expect(screen.getByTestId('aggregate-count')).toHaveTextContent('Missing');
  });
});
