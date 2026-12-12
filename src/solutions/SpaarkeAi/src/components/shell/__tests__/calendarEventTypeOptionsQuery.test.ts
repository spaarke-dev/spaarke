/**
 * calendarEventTypeOptionsQuery.test.ts - the Console Calendar widget's Event Type filter options (rules engine Q-301-1, owner
 * 2026-12-09): only hand-maintained `sprk_eventtype_ref` rows are offered. A row the rules catalog manages (`sprk_catalogkind`
 * set, task 301's sync, about 1,600 rows) never is, and the rule is in the Dataverse QUERY: the widget reads the first 200 rows
 * by name, so a filter on the result could leave the list full of catalog rows and cut hand-maintained types off.
 *
 * RUNNER - `@spaarke/events-components` has no Jest config of its own; its tests live in the Console, which bundles its source
 * (see eventsCalendar.toIsoDateString.test.ts, GitHub #3927).
 *
 * The query is evaluated against an in-memory table the way Dataverse would answer its clauses (statecode, the catalog-kind null
 * test, name order, $top), so a query without the catalog rule fails the first test.
 */

import { EVENT_TYPE_OPTIONS_QUERY } from '../../../../../../client/shared/Spaarke.Events.Components/src/utils/eventTypeOptionsQuery';

interface Row {
  sprk_eventtype_refid: string;
  sprk_name: string;
  statecode: number;
  sprk_catalogkind: number | null;
}

function answer(query: string, rows: Row[]): Row[] {
  const filter = /\$filter=([^&]*)/.exec(query)?.[1] ?? '';
  const top = Number(/\$top=(\d+)/.exec(query)?.[1] ?? '5000');
  return rows
    .filter(r => !filter.includes('statecode eq 0') || r.statecode === 0)
    .filter(r => !filter.includes('sprk_catalogkind eq null') || r.sprk_catalogkind === null)
    .sort((a, b) => a.sprk_name.localeCompare(b.sprk_name))
    .slice(0, top);
}

const HAND_ACTIVE: Row = { sprk_eventtype_refid: 'hand-active', sprk_name: 'Reminder', statecode: 0, sprk_catalogkind: null };
const HAND_INACTIVE: Row = { sprk_eventtype_refid: 'hand-inactive', sprk_name: 'Old type', statecode: 1, sprk_catalogkind: null };

/** 250 active catalog Action types whose names sort before every hand-maintained type. */
const CATALOG: Row[] = Array.from({ length: 250 }, (_, i) => ({
  sprk_eventtype_refid: `catalog-${i}`,
  sprk_name: `Action ${String(i).padStart(3, '0')}`,
  statecode: 0,
  sprk_catalogkind: 100000000,
}));

describe('Calendar Event Type filter options (Q-301-1)', () => {
  it('offers the active hand-maintained types and no rules catalog type, however many catalog rows sort first', () => {
    const offered = answer(EVENT_TYPE_OPTIONS_QUERY, [...CATALOG, HAND_ACTIVE, HAND_INACTIVE]);

    expect(offered.map(r => r.sprk_eventtype_refid)).toEqual(['hand-active']);
  });

  it('asks Dataverse for active, non-catalog rows by name (the rule is in the $filter, not applied to the result)', () => {
    expect(EVENT_TYPE_OPTIONS_QUERY).toBe(
      '?$select=sprk_eventtype_refid,sprk_name&$filter=statecode eq 0 and sprk_catalogkind eq null&$orderby=sprk_name asc&$top=200'
    );
  });
});
