// D-59 (#3813): the session cache for grid configuration and entity metadata in the SPA's grid client adapter.
//
// Unit level: `CachingDataverseClient` over a counting fake `IDataverseClient`. Adapter level: the real
// `gridDataverseClient` over a recorded `fetch`, with the active backend switched between calls.
//
// Must-fire: a repeat configuration read, a repeat metadata read and concurrent reads each make ONE request.
// Must-not-fire: row fetches, other entities, a different column/attribute list, a rejected call and a different
// adapter / backend are never served from another entry.
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { IDataverseClient } from '@spaarke/ui-components/services/IDataverseClient';
import { CachingDataverseClient } from '../src/services/cachingDataverseClient';
import { hostGridMetadataFor } from '../src/api/hostGridMetadata';

const CONFIG_ID = '3F2504E0-4F89-11D3-9A0C-0305E82C3301';
const COLS = ['sprk_name', 'sprk_configjson'];

function fakeClient() {
  const inner = {
    retrieveSavedQuery: vi.fn(async () => ({ entityName: 'x', fetchXml: '', layoutXml: '', name: 'v' })),
    retrieveSavedQueriesForEntity: vi.fn(async () => []),
    retrieveEntityMetadata: vi.fn(async (entity: string) => ({
      primaryIdAttribute: `${entity}id`,
      primaryNameAttribute: 'name',
      attributes: {},
    })),
    retrieveMultipleRecords: vi.fn(async () => ({ entities: [{ id: 1 }], moreRecords: false })),
    retrieveRecord: vi.fn(async (entity: string, id: string) => ({ entity, id, sprk_configjson: '{}' })),
  };
  return { inner, client: new CachingDataverseClient(inner as unknown as IDataverseClient) };
}

describe('CachingDataverseClient — must fire', () => {
  it('two retrieveRecord(sprk_gridconfiguration) calls with the same id and columns make one request', async () => {
    const { inner, client } = fakeClient();
    const a = await client.retrieveRecord('sprk_gridconfiguration', CONFIG_ID, COLS);
    const b = await client.retrieveRecord('sprk_gridconfiguration', CONFIG_ID, COLS);
    expect(inner.retrieveRecord).toHaveBeenCalledTimes(1);
    expect(b).toEqual(a);
  });

  it('the id is matched case-insensitively and the column order does not matter', async () => {
    const { inner, client } = fakeClient();
    await client.retrieveRecord('sprk_gridconfiguration', CONFIG_ID, COLS);
    await client.retrieveRecord('sprk_gridconfiguration', CONFIG_ID.toLowerCase(), [...COLS].reverse());
    expect(inner.retrieveRecord).toHaveBeenCalledTimes(1);
  });

  it('the entity name is matched case-insensitively (SPRK_GridConfiguration shares one entry)', async () => {
    const { inner, client } = fakeClient();
    await client.retrieveRecord('sprk_gridconfiguration', CONFIG_ID, COLS);
    await client.retrieveRecord('SPRK_GridConfiguration', CONFIG_ID, COLS);
    expect(inner.retrieveRecord).toHaveBeenCalledTimes(1);

    await client.retrieveEntityMetadata('sprk_matter');
    await client.retrieveEntityMetadata('SPRK_Matter');
    expect(inner.retrieveEntityMetadata).toHaveBeenCalledTimes(1);
  });

  it('the attribute list is normalised like the Xrm client: trimmed, blanks dropped, de-duplicated, sorted', async () => {
    const { inner, client } = fakeClient();
    await client.retrieveEntityMetadata('sprk_matter', ['a']);
    await client.retrieveEntityMetadata('sprk_matter', ['a', 'a']);
    await client.retrieveEntityMetadata('sprk_matter', [' a ', '', '  ']);
    expect(inner.retrieveEntityMetadata).toHaveBeenCalledTimes(1);
    // An empty list (or one of blanks) names no attribute: the same request as no list.
    await client.retrieveEntityMetadata('sprk_matter');
    await client.retrieveEntityMetadata('sprk_matter', []);
    await client.retrieveEntityMetadata('sprk_matter', [' ']);
    expect(inner.retrieveEntityMetadata).toHaveBeenCalledTimes(2);

    await client.retrieveRecord('sprk_gridconfiguration', CONFIG_ID, ['x', 'y']);
    await client.retrieveRecord('sprk_gridconfiguration', CONFIG_ID, ['y', ' x', 'x', 'y']);
    expect(inner.retrieveRecord).toHaveBeenCalledTimes(1);
  });

  it('two identical retrieveEntityMetadata calls make one request', async () => {
    const { inner, client } = fakeClient();
    await client.retrieveEntityMetadata('sprk_matter');
    await client.retrieveEntityMetadata('sprk_matter');
    await client.retrieveEntityMetadata('sprk_matter', ['b', 'a']);
    await client.retrieveEntityMetadata('sprk_matter', ['a', 'b']);
    // No list is one entry; the same list in any order is another.
    expect(inner.retrieveEntityMetadata).toHaveBeenCalledTimes(2);
  });

  it('concurrent calls share one request', async () => {
    const { inner, client } = fakeClient();
    let release!: () => void;
    inner.retrieveEntityMetadata.mockImplementation(
      () =>
        new Promise(resolve => {
          release = () => resolve({ primaryIdAttribute: 'id', primaryNameAttribute: 'n', attributes: {} });
        })
    );
    const first = client.retrieveEntityMetadata('sprk_matter');
    const second = client.retrieveEntityMetadata('sprk_matter');
    release();
    await expect(Promise.all([first, second])).resolves.toHaveLength(2);
    expect(inner.retrieveEntityMetadata).toHaveBeenCalledTimes(1);

    const c1 = client.retrieveRecord('sprk_gridconfiguration', CONFIG_ID, COLS);
    const c2 = client.retrieveRecord('sprk_gridconfiguration', CONFIG_ID, COLS);
    await Promise.all([c1, c2]);
    expect(inner.retrieveRecord).toHaveBeenCalledTimes(1);
  });

  it('each caller gets its own copy: mutating one result does not change the next', async () => {
    const { client } = fakeClient();
    const a = await client.retrieveEntityMetadata('sprk_matter');
    a.attributes['injected'] = { attributeType: 'String' };
    const b = await client.retrieveEntityMetadata('sprk_matter');
    expect(b.attributes).toEqual({});
  });

  it('clear() forgets every entry (sign-out)', async () => {
    const { inner, client } = fakeClient();
    await client.retrieveEntityMetadata('sprk_matter');
    await client.retrieveRecord('sprk_gridconfiguration', CONFIG_ID, COLS);
    client.clear();
    await client.retrieveEntityMetadata('sprk_matter');
    await client.retrieveRecord('sprk_gridconfiguration', CONFIG_ID, COLS);
    expect(inner.retrieveEntityMetadata).toHaveBeenCalledTimes(2);
    expect(inner.retrieveRecord).toHaveBeenCalledTimes(2);
  });
});

describe('CachingDataverseClient — must not fire', () => {
  it('retrieveMultipleRecords is never cached', async () => {
    const { inner, client } = fakeClient();
    await client.retrieveMultipleRecords('sprk_matter', '<fetch/>');
    await client.retrieveMultipleRecords('sprk_matter', '<fetch/>');
    expect(inner.retrieveMultipleRecords).toHaveBeenCalledTimes(2);
  });

  it('retrieveRecord on another entity is never cached', async () => {
    const { inner, client } = fakeClient();
    await client.retrieveRecord('sprk_matter', CONFIG_ID, COLS);
    await client.retrieveRecord('sprk_matter', CONFIG_ID, COLS);
    expect(inner.retrieveRecord).toHaveBeenCalledTimes(2);
  });

  it('saved-query reads are not cached', async () => {
    const { inner, client } = fakeClient();
    await client.retrieveSavedQuery(CONFIG_ID);
    await client.retrieveSavedQuery(CONFIG_ID);
    await client.retrieveSavedQueriesForEntity('sprk_matter');
    await client.retrieveSavedQueriesForEntity('sprk_matter');
    expect(inner.retrieveSavedQuery).toHaveBeenCalledTimes(2);
    expect(inner.retrieveSavedQueriesForEntity).toHaveBeenCalledTimes(2);
  });

  it('a different column list, id or entity is a different entry', async () => {
    const { inner, client } = fakeClient();
    await client.retrieveRecord('sprk_gridconfiguration', CONFIG_ID, COLS);
    await client.retrieveRecord('sprk_gridconfiguration', CONFIG_ID, ['sprk_name']);
    await client.retrieveRecord('sprk_gridconfiguration', CONFIG_ID);
    await client.retrieveRecord('sprk_gridconfiguration', '00000000-0000-0000-0000-000000000002', COLS);
    expect(inner.retrieveRecord).toHaveBeenCalledTimes(4);

    await client.retrieveEntityMetadata('sprk_matter', ['a']);
    await client.retrieveEntityMetadata('sprk_matter', ['b']);
    await client.retrieveEntityMetadata('sprk_matter');
    await client.retrieveEntityMetadata('sprk_invoice');
    expect(inner.retrieveEntityMetadata).toHaveBeenCalledTimes(4);
  });

  it('a rejected call is not cached: the next call retries and can succeed', async () => {
    const { inner, client } = fakeClient();
    inner.retrieveEntityMetadata.mockRejectedValueOnce(new Error('boom'));
    inner.retrieveRecord.mockRejectedValueOnce(new Error('boom'));

    await expect(client.retrieveEntityMetadata('sprk_matter')).rejects.toThrow('boom');
    await expect(client.retrieveEntityMetadata('sprk_matter')).resolves.toMatchObject({
      primaryIdAttribute: 'sprk_matterid',
    });
    expect(inner.retrieveEntityMetadata).toHaveBeenCalledTimes(2);

    await expect(client.retrieveRecord('sprk_gridconfiguration', CONFIG_ID, COLS)).rejects.toThrow('boom');
    await expect(client.retrieveRecord('sprk_gridconfiguration', CONFIG_ID, COLS)).resolves.toMatchObject({
      id: CONFIG_ID,
    });
    expect(inner.retrieveRecord).toHaveBeenCalledTimes(2);
  });

  it('concurrent callers of a failing request all see the failure, then the next call retries', async () => {
    const { inner, client } = fakeClient();
    inner.retrieveEntityMetadata.mockRejectedValueOnce(new Error('boom'));
    const results = await Promise.allSettled([
      client.retrieveEntityMetadata('sprk_matter'),
      client.retrieveEntityMetadata('sprk_matter'),
    ]);
    expect(results.map(r => r.status)).toEqual(['rejected', 'rejected']);
    expect(inner.retrieveEntityMetadata).toHaveBeenCalledTimes(1);
    await client.retrieveEntityMetadata('sprk_matter');
    expect(inner.retrieveEntityMetadata).toHaveBeenCalledTimes(2);
  });

  it('a late rejection of an old request does not evict the newer entry that replaced it', async () => {
    const { inner, client } = fakeClient();
    let rejectOld!: (err: Error) => void;
    inner.retrieveEntityMetadata.mockImplementationOnce(
      () =>
        new Promise((_resolve, reject) => {
          rejectOld = reject;
        })
    );
    const old = client.retrieveEntityMetadata('sprk_matter'); // in flight
    client.clear();
    await client.retrieveEntityMetadata('sprk_matter'); // a new entry, resolved
    expect(inner.retrieveEntityMetadata).toHaveBeenCalledTimes(2);

    rejectOld(new Error('late'));
    await expect(old).rejects.toThrow('late');

    // The new entry survived: this is a hit.
    await client.retrieveEntityMetadata('sprk_matter');
    expect(inner.retrieveEntityMetadata).toHaveBeenCalledTimes(2);
  });

  it('a value that cannot be copied is evicted, so a later call retries', async () => {
    const { inner, client } = fakeClient();
    // A function cannot be structured-cloned (DataCloneError).
    inner.retrieveRecord.mockResolvedValueOnce({ sprk_configjson: '{}', bad: () => undefined } as never);
    await expect(client.retrieveRecord('sprk_gridconfiguration', CONFIG_ID, COLS)).rejects.toThrow();
    await expect(client.retrieveRecord('sprk_gridconfiguration', CONFIG_ID, COLS)).resolves.toMatchObject({
      id: CONFIG_ID,
    });
    expect(inner.retrieveRecord).toHaveBeenCalledTimes(2);
  });

  it('separate adapter instances never share entries', async () => {
    const one = fakeClient();
    const two = fakeClient();
    await one.client.retrieveEntityMetadata('sprk_matter');
    await two.client.retrieveEntityMetadata('sprk_matter');
    await one.client.retrieveRecord('sprk_gridconfiguration', CONFIG_ID, COLS);
    await two.client.retrieveRecord('sprk_gridconfiguration', CONFIG_ID, COLS);
    expect(one.inner.retrieveEntityMetadata).toHaveBeenCalledTimes(1);
    expect(two.inner.retrieveEntityMetadata).toHaveBeenCalledTimes(1);
    expect(one.inner.retrieveRecord).toHaveBeenCalledTimes(1);
    expect(two.inner.retrieveRecord).toHaveBeenCalledTimes(1);
  });
});

// ---------------------------------------------------------------------------------------------------------------
// The real adapter: gridDataverseClient over a recorded fetch.
// ---------------------------------------------------------------------------------------------------------------

const adapter = vi.hoisted(() => ({
  backend: {
    plane: 'ciam',
    customerKey: 'contoso',
    displayName: 'Contoso',
    bffBaseUrl: 'https://contoso-bff.test',
    bffScope: 'api://contoso/user_impersonation',
  },
  urls: [] as string[],
}));

vi.mock('../src/auth/backend-selection', () => ({ getActiveBackend: () => adapter.backend }));
vi.mock('../src/auth/msal-auth', () => ({ acquireActiveBffToken: async () => 'test-token' }));
vi.mock('../src/dev-mock', () => ({ isDevMockEnabled: () => false }));
vi.mock('../src/mocks/mock-service', () => ({ getMockDataverseGridResponse: vi.fn() }));

describe('gridDataverseClient — the cache is wired into the adapter', () => {
  beforeEach(() => {
    adapter.urls.length = 0;
    adapter.backend = { ...adapter.backend, customerKey: 'contoso', bffBaseUrl: 'https://contoso-bff.test' };
    vi.stubGlobal(
      'fetch',
      vi.fn(async (url: string) => {
        adapter.urls.push(String(url));
        const body = String(url).includes('/metadata/')
          ? { primaryIdAttribute: 'id', primaryNameAttribute: 'name', attributes: {} }
          : { entities: [], moreRecords: false, sprk_configjson: '{}' };
        return new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });
      })
    );
  });

  afterEach(async () => {
    const { clearGridClientCache } = await import('../src/services/gridDataverseClient');
    clearGridClientCache();
    vi.unstubAllGlobals();
  });

  it('a revisit re-reads neither the configuration nor the metadata, but always re-fetches rows', async () => {
    const { gridDataverseClient } = await import('../src/services/gridDataverseClient');
    for (let visit = 0; visit < 2; visit++) {
      await gridDataverseClient.retrieveRecord('sprk_gridconfiguration', CONFIG_ID, COLS);
      await gridDataverseClient.retrieveEntityMetadata('sprk_matter', ['sprk_name']);
      await gridDataverseClient.retrieveMultipleRecords('sprk_matter', '<fetch/>');
    }
    const count = (needle: string) => adapter.urls.filter(u => u.includes(needle)).length;
    expect(count('/api/dataverse/record/sprk_gridconfiguration/')).toBe(1);
    expect(count('/api/dataverse/metadata/sprk_matter')).toBe(1);
    expect(count('/api/dataverse/fetch')).toBe(2);
  });

  it('switching A -> B -> A refetches on each switch (the adapter keeps one backend entry at a time)', async () => {
    const { gridDataverseClient } = await import('../src/services/gridDataverseClient');
    const contoso = { ...adapter.backend };
    const fabrikam = { ...adapter.backend, customerKey: 'fabrikam', bffBaseUrl: 'https://fabrikam-bff.test' };
    adapter.backend = contoso;
    await gridDataverseClient.retrieveEntityMetadata('sprk_matter');
    adapter.backend = fabrikam;
    await gridDataverseClient.retrieveEntityMetadata('sprk_matter');
    adapter.backend = contoso;
    await gridDataverseClient.retrieveEntityMetadata('sprk_matter');
    expect(adapter.urls.map(u => new URL(u).origin)).toEqual([
      'https://contoso-bff.test',
      'https://fabrikam-bff.test',
      'https://contoso-bff.test',
    ]);
    // Back on A and unchanged: a hit.
    await gridDataverseClient.retrieveEntityMetadata('sprk_matter');
    expect(adapter.urls).toHaveLength(3);
  });

  it('a different backend does not share entries, and sign-out (clearGridClientCache) forgets them', async () => {
    const { gridDataverseClient, clearGridClientCache } = await import('../src/services/gridDataverseClient');
    await gridDataverseClient.retrieveEntityMetadata('sprk_matter');
    adapter.backend = { ...adapter.backend, customerKey: 'fabrikam', bffBaseUrl: 'https://fabrikam-bff.test' };
    await gridDataverseClient.retrieveEntityMetadata('sprk_matter');
    expect(adapter.urls.map(u => new URL(u).origin)).toEqual(['https://contoso-bff.test', 'https://fabrikam-bff.test']);

    await gridDataverseClient.retrieveEntityMetadata('sprk_matter');
    expect(adapter.urls).toHaveLength(2);
    clearGridClientCache();
    await gridDataverseClient.retrieveEntityMetadata('sprk_matter');
    expect(adapter.urls).toHaveLength(3);
  });

  it('host-described entities (sprk_event, sprk_storedfile) are answered from the host with the cache in place: no BFF call, before and after sign-out, while a Dataverse entity beside them is still cached once', async () => {
    const { gridDataverseClient, clearGridClientCache } = await import('../src/services/gridDataverseClient');
    const hostCalls = (): string[] =>
      adapter.urls.filter(u => u.includes('/metadata/sprk_event') || u.includes('/metadata/sprk_storedfile'));
    const count = (needle: string) => adapter.urls.filter(u => u.includes(needle)).length;

    for (let visit = 0; visit < 2; visit++) {
      // Must-fire: the host's own typed definition, not a BFF answer (the fake BFF answers an empty attribute set).
      expect(await gridDataverseClient.retrieveEntityMetadata('sprk_event')).toEqual(hostGridMetadataFor('sprk_event'));
      expect(await gridDataverseClient.retrieveEntityMetadata('sprk_storedfile', ['sprk_name'])).toEqual(
        hostGridMetadataFor('sprk_storedfile')
      );
      // Must-not-fire pair: a Dataverse entity is still read through the session cache (one request over both visits).
      await gridDataverseClient.retrieveEntityMetadata('sprk_matter');
    }
    expect(hostCalls()).toEqual([]);
    expect(count('/api/dataverse/metadata/sprk_matter')).toBe(1);

    // Sign-out empties the cache; the host answers need no backend, token or cache, so they are unchanged, and the Dataverse entity
    // is fetched again.
    clearGridClientCache();
    expect(await gridDataverseClient.retrieveEntityMetadata('sprk_event')).toEqual(hostGridMetadataFor('sprk_event'));
    await gridDataverseClient.retrieveEntityMetadata('sprk_matter');
    expect(hostCalls()).toEqual([]);
    expect(count('/api/dataverse/metadata/sprk_matter')).toBe(2);
  });
});
