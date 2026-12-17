/**
 * EventService.searchEventTypes — rules engine Q-301-1 (owner 2026-12-09): the Create Event wizard's inline event-type search
 * offers only hand-maintained `sprk_eventtype_ref` rows. A row the rules catalog manages (`sprk_catalogkind` set, task 301) is
 * never offered, and the rule is part of the Dataverse QUERY, not a filter on its result: the search reads the top 10, so a
 * post-filter could leave a name search full of catalog rows with no hand-maintained row in it.
 *
 * The data service double answers the query the way Dataverse would for the two clauses the search sends (the catalog-kind
 * null test and `contains(sprk_name, ...)`), and honours `$top`, so the tests prove the rule reaches the query.
 */
import { EventService } from '../eventService';
import type { IDataService } from '../../../types/serviceInterfaces';

interface Row {
  sprk_eventtype_refid: string;
  sprk_name: string;
  statecode: number;
  sprk_catalogkind: number | null;
}

const HAND_HEARING: Row = {
  sprk_eventtype_refid: 'a3010000-0000-4000-8000-0000000071e1',
  sprk_name: 'Hearing',
  statecode: 0,
  sprk_catalogkind: null,
};

/** A deactivated hand-maintained type: the side pane's lookup view offers active rows only, and so does the inline search. */
const HAND_RETIRED: Row = {
  sprk_eventtype_refid: 'a3010000-0000-4000-8000-0000000071e2',
  sprk_name: 'Hearing (retired)',
  statecode: 1,
  sprk_catalogkind: null,
};

/** Twelve catalog Task types whose names sort before the hand row and also match "Hear". */
const CATALOG_ROWS: Row[] = Array.from({ length: 12 }, (_, i) => ({
  sprk_eventtype_refid: `a3010000-0000-4000-8000-0000000071${(i + 10).toString(16).padStart(2, '0')}`,
  sprk_name: `Hear and respond ${String(i).padStart(2, '0')}`,
  statecode: 0,
  sprk_catalogkind: 100000001,
}));

function dataverseOver(rows: Row[]): { service: IDataService; queries: string[] } {
  const queries: string[] = [];
  const retrieveMultipleRecords = jest.fn(async (entity: string, query: string) => {
    queries.push(query);
    expect(entity).toBe('sprk_eventtype_ref');
    const filter = decodeURIComponent(/\$filter=([^&]*)/.exec(query)?.[1] ?? '');
    const term = /contains\(sprk_name,'([^']*)'\)/.exec(filter)?.[1]?.toLowerCase() ?? '';
    const top = Number(/\$top=(\d+)/.exec(query)?.[1] ?? '5000');
    const matching = rows
      .filter(r => !filter.includes('statecode eq 0') || r.statecode === 0)
      .filter(r => !filter.includes('sprk_catalogkind eq null') || r.sprk_catalogkind === null)
      .filter(r => r.sprk_name.toLowerCase().includes(term))
      .sort((a, b) => a.sprk_name.localeCompare(b.sprk_name))
      .slice(0, top);
    return { entities: matching as unknown as Record<string, unknown>[] };
  });
  return { service: { retrieveMultipleRecords } as unknown as IDataService, queries };
}

describe('EventService.searchEventTypes — hand-maintained types only (Q-301-1)', () => {
  it('lists an active hand-maintained row and no rules catalog row, even when catalog rows fill the first page', async () => {
    const { service, queries } = dataverseOver([...CATALOG_ROWS, HAND_HEARING, HAND_RETIRED]);

    const items = await new EventService(service).searchEventTypes('Hear');

    expect(items).toEqual([{ id: HAND_HEARING.sprk_eventtype_refid, name: 'Hearing' }]);
    expect(queries).toHaveLength(1);
  });

  it('puts the active and catalog-kind rules in the Dataverse $filter, alongside the name search', async () => {
    const { service, queries } = dataverseOver([HAND_HEARING]);

    await new EventService(service).searchEventTypes("O'Hear");

    expect(queries[0]).toContain(
      "&$filter=statecode eq 0 and sprk_catalogkind eq null and contains(sprk_name,'O''Hear')"
    );
    expect(queries[0]).toContain('&$top=10');
  });

  it('an empty search reads nothing', async () => {
    const { service, queries } = dataverseOver([HAND_HEARING]);

    await expect(new EventService(service).searchEventTypes('  ')).resolves.toEqual([]);
    expect(queries).toHaveLength(0);
  });
});
