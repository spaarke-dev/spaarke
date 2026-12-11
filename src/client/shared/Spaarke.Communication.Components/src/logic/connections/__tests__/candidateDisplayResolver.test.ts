/**
 * candidateDisplayResolver.test.ts — candidate names are resolved through the reader's own access.
 *
 * `resolveCandidateDisplayValues` reads each table's catalog-nominated name and number columns through the host's
 * Xrm.WebApi-compatible bridge, one read per table. A record the bridge does not return (the reader cannot read it),
 * a failed read, or an invalid table name / id resolves to `null`. Names and ids here are synthetic.
 */
import {
  _resetDisplayNameFieldCacheForTests,
  _resetRecordNumberFieldCacheForTests,
  type IPolymorphicWebApi,
} from '@spaarke/ui-components';
import { resolveCandidateDisplayValues, resolveCandidateDisplayValuesDetailed } from '../candidateDisplayResolver';
import { candidateDisplayKey } from '../provenance';

const M1 = 'cccccccc-0000-4000-8000-000000000001';
const M2 = 'cccccccc-0000-4000-8000-000000000002';
const C1 = 'cccccccc-0000-4000-8000-0000000000c1';

/** Catalog: matter names from sprk_mattername + number from sprk_matternumber; contact has no catalog row. */
function catalogRow(query: string): Record<string, unknown>[] {
  if (query.includes("'sprk_matter'")) {
    return [{ sprk_recorddisplaynamefield: 'sprk_mattername', sprk_regardingrecordnumberfield: 'sprk_matternumber' }];
  }
  return [];
}

function webApi(
  readable: Record<string, Record<string, Record<string, unknown>>>,
  fail: (entity: string, query: string) => boolean = () => false
): IPolymorphicWebApi & { retrieveMultipleRecords: jest.Mock } {
  return {
    retrieveMultipleRecords: jest.fn(async (entity: string, query: string) => {
      if (entity === 'sprk_recordtype_ref') return { entities: catalogRow(query) };
      if (fail(entity, query)) throw new Error('403');
      const rows = readable[entity] ?? {};
      const ids = Array.from(query.matchAll(/eq ([0-9a-f-]{36})/g)).map(m => m[1]);
      return { entities: ids.filter(id => rows[id]).map(id => ({ [`${entity}id`]: id, ...rows[id] })) };
    }),
  };
}

beforeEach(() => {
  _resetDisplayNameFieldCacheForTests();
  _resetRecordNumberFieldCacheForTests();
  jest.spyOn(console, 'warn').mockImplementation(() => undefined);
});
afterEach(() => jest.restoreAllMocks());

describe('resolveCandidateDisplayValues', () => {
  it('reads name and number for the records the reader can read; null for the ones it cannot', async () => {
    const api = webApi({ sprk_matter: { [M1]: { sprk_mattername: 'Alpha Matter', sprk_matternumber: 'MAT-1' } } });

    const values = await resolveCandidateDisplayValues(api, [
      { entity: 'sprk_matter', id: M1 },
      { entity: 'sprk_matter', id: `{${M2.toUpperCase()}}` },
    ]);

    expect(values.get(candidateDisplayKey('sprk_matter', M1))).toEqual({ name: 'Alpha Matter', recordNumber: 'MAT-1' });
    expect(values.get(candidateDisplayKey('sprk_matter', M2))).toBeNull();
  });

  it("batches per table: one record read for all of a table's ids, with the catalog columns selected", async () => {
    const api = webApi({ sprk_matter: {} });

    await resolveCandidateDisplayValues(api, [
      { entity: 'sprk_matter', id: M1 },
      { entity: 'sprk_matter', id: M2 },
      { entity: 'sprk_matter', id: M1 },
    ]);

    const reads = api.retrieveMultipleRecords.mock.calls.filter(([e]) => e === 'sprk_matter');
    expect(reads).toHaveLength(1);
    expect(reads[0][1]).toContain('$select=sprk_matterid,sprk_mattername,sprk_matternumber');
    expect(reads[0][1]).toContain(`sprk_matterid eq ${M1} or sprk_matterid eq ${M2}`);
  });

  it('uses the primary-name fallback for a table the catalog does not map (contact → fullname)', async () => {
    const api = webApi({ contact: { [C1]: { fullname: 'Pat Example' } } });

    const values = await resolveCandidateDisplayValues(api, [{ entity: 'contact', id: C1 }]);

    expect(values.get(candidateDisplayKey('contact', C1))).toEqual({ name: 'Pat Example', recordNumber: undefined });
  });

  it('a failed read (e.g. no read privilege on the table) leaves every record of that table unreadable', async () => {
    const api = webApi(
      { sprk_matter: { [M1]: { sprk_mattername: 'Alpha Matter' } } },
      entity => entity === 'sprk_matter'
    );

    const values = await resolveCandidateDisplayValues(api, [{ entity: 'sprk_matter', id: M1 }]);

    expect(values.get(candidateDisplayKey('sprk_matter', M1))).toBeNull();
  });

  it('a guessed fallback name column that fails is dropped and the read retried (a readable record keeps its row)', async () => {
    const api = webApi({ contact: { [C1]: {} } }, (_e, query) => query.includes('fullname'));

    const values = await resolveCandidateDisplayValues(api, [{ entity: 'contact', id: C1 }]);

    expect(values.get(candidateDisplayKey('contact', C1))).toEqual({ name: undefined, recordNumber: undefined });
  });

  it('a catalog number column the table does not have is dropped and the read retried once with the name only', async () => {
    // The catalog names sprk_matternumber, but the read fails on that column.
    const api = webApi(
      { sprk_matter: { [M1]: { sprk_mattername: 'Alpha Matter' } } },
      (entity, query) => entity === 'sprk_matter' && query.includes('sprk_matternumber')
    );

    const values = await resolveCandidateDisplayValues(api, [
      { entity: 'sprk_matter', id: M1 },
      { entity: 'sprk_matter', id: M2 },
    ]);

    expect(values.get(candidateDisplayKey('sprk_matter', M1))).toEqual({
      name: 'Alpha Matter',
      recordNumber: undefined,
    });
    // A record the name-only read does not return is still unreadable (fails closed).
    expect(values.get(candidateDisplayKey('sprk_matter', M2))).toBeNull();
    const reads = api.retrieveMultipleRecords.mock.calls.filter(([e]) => e === 'sprk_matter');
    expect(reads).toHaveLength(2);
    expect(reads[1][1]).toContain('$select=sprk_matterid,sprk_mattername&');
  });

  it('when the name-only retry also fails, the records stay unreadable (no further reads)', async () => {
    const api = webApi(
      { sprk_matter: { [M1]: { sprk_mattername: 'Alpha Matter' } } },
      entity => entity === 'sprk_matter'
    );

    const result = await resolveCandidateDisplayValuesDetailed(api, [{ entity: 'sprk_matter', id: M1 }]);

    expect(result.values.get(candidateDisplayKey('sprk_matter', M1))).toBeNull();
    // A failed read is reported as a failure (a caller may retry it), not as "the reader cannot read it".
    expect(result.failed.has(candidateDisplayKey('sprk_matter', M1))).toBe(true);
    expect(api.retrieveMultipleRecords.mock.calls.filter(([e]) => e === 'sprk_matter')).toHaveLength(2);
  });

  it('a record the read does not return is unreadable but not a failure', async () => {
    const api = webApi({ sprk_matter: {} });

    const result = await resolveCandidateDisplayValuesDetailed(api, [{ entity: 'sprk_matter', id: M1 }]);

    expect(result.values.get(candidateDisplayKey('sprk_matter', M1))).toBeNull();
    expect(result.failed.size).toBe(0);
  });

  it('an invalid table name or id never reaches a query and is unreadable', async () => {
    const api = webApi({});

    const values = await resolveCandidateDisplayValues(api, [
      { entity: 'sprk_matter', id: 'mtr-1' },
      { entity: "sprk_matter') or (1 eq 1", id: M1 },
    ]);

    expect(values.get(candidateDisplayKey('sprk_matter', 'mtr-1'))).toBeNull();
    expect(Array.from(values.values()).every(v => v === null)).toBe(true);
    expect(api.retrieveMultipleRecords.mock.calls.filter(([e]) => e !== 'sprk_recordtype_ref')).toHaveLength(0);
  });
});
