/**
 * createPublicConfigStore (#3052) — the fetch-once, fail-soft reader of `GET /api/config` that LegalWorkspace and SpaarkeAi each
 * copied into `config/publicConfig.ts`.
 *
 * Must-fire: one fetch for any number of calls once it succeeded; flags read through; a store keeps its own cache.
 * Must-not-fire: a non-2xx, a network error or a malformed body never throws and never caches (the next call tries again), and a missing
 * or non-boolean flag returns the caller's default.
 */

import { createPublicConfigStore, type IPublicConfig } from '../src/createPublicConfigStore';

const BFF = 'https://bff.example.com';
const BUNDLE: IPublicConfig = {
  bffUrl: BFF,
  msalClientId: 'client-1',
  tenantId: 'tenant-1',
  featureFlags: { on: true, off: false, notBool: 'yes' as unknown as boolean },
};

type Reply = { status: number; statusText?: string; body?: unknown } | 'throw';

function installFetch(reply: Reply): jest.Mock {
  const fetchMock = jest.fn(async () => {
    if (reply === 'throw') throw new TypeError('Failed to fetch');
    return {
      ok: reply.status >= 200 && reply.status < 300,
      status: reply.status,
      statusText: reply.statusText ?? '',
      json: async () => reply.body,
    };
  });
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  (globalThis as any).fetch = fetchMock;
  return fetchMock;
}

describe('createPublicConfigStore', () => {
  let warn: jest.SpyInstance;
  let info: jest.SpyInstance;

  beforeEach(() => {
    warn = jest.spyOn(console, 'warn').mockImplementation(() => {});
    info = jest.spyOn(console, 'info').mockImplementation(() => {});
  });

  afterEach(() => {
    jest.restoreAllMocks();
  });

  it('fetches GET {bff}/api/config anonymously, once, and returns the cached bundle afterwards', async () => {
    const fetchMock = installFetch({ status: 200, body: BUNDLE });
    const store = createPublicConfigStore({ logLabel: 'PageA' });

    expect(await store.fetchPublicConfig(`${BFF}/`)).toEqual(BUNDLE);
    expect(await store.fetchPublicConfig(BFF)).toEqual(BUNDLE);

    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(fetchMock).toHaveBeenCalledWith(`${BFF}/api/config`, {
      method: 'GET',
      headers: { Accept: 'application/json' },
    });
    expect(store.getPublicConfig()).toEqual(BUNDLE);
    expect(info).toHaveBeenCalledWith('[PageA] Public config loaded (3 feature flag(s))');
  });

  it('reads flags, and returns the default for an absent flag or a non-boolean value', async () => {
    installFetch({ status: 200, body: BUNDLE });
    const store = createPublicConfigStore({ logLabel: 'PageA' });
    await store.fetchPublicConfig(BFF);

    expect(store.getFeatureFlag('on')).toBe(true);
    expect(store.getFeatureFlag('off', true)).toBe(false);
    expect(store.getFeatureFlag('missing')).toBe(false);
    expect(store.getFeatureFlag('missing', true)).toBe(true);
    expect(store.getFeatureFlag('notBool', true)).toBe(true);
  });

  it('returns the defaults and no bundle before anything was fetched', () => {
    const store = createPublicConfigStore({ logLabel: 'PageA' });

    expect(store.getPublicConfig()).toBeNull();
    expect(store.getFeatureFlag('on')).toBe(false);
    expect(store.getFeatureFlag('on', true)).toBe(true);
  });

  it('treats a bundle without featureFlags as having no flags, and counts none', async () => {
    installFetch({ status: 200, body: { bffUrl: BFF } });
    const store = createPublicConfigStore({ logLabel: 'PageA' });

    await store.fetchPublicConfig(BFF);

    expect(store.getFeatureFlag('on', true)).toBe(true);
    expect(info).toHaveBeenCalledWith('[PageA] Public config loaded (0 feature flag(s))');
  });

  it('fails soft on a non-2xx: resolves null, warns under the page label, caches nothing', async () => {
    const fetchMock = installFetch({ status: 503, statusText: 'Service Unavailable' });
    const store = createPublicConfigStore({ logLabel: 'PageA' });

    await expect(store.fetchPublicConfig(BFF)).resolves.toBeNull();

    expect(warn).toHaveBeenCalledWith(
      '[PageA] /api/config returned 503 Service Unavailable; feature flags will fall back to defaults.'
    );
    expect(store.getPublicConfig()).toBeNull();
    expect(store.getFeatureFlag('on', true)).toBe(true);

    // Not cached: the next call asks again, and a recovered endpoint is picked up.
    installFetch({ status: 200, body: BUNDLE });
    await expect(store.fetchPublicConfig(BFF)).resolves.toEqual(BUNDLE);
    expect(fetchMock).toHaveBeenCalledTimes(1);
  });

  it('fails soft on a network error: resolves null, never throws, caches nothing', async () => {
    installFetch('throw');
    const store = createPublicConfigStore({ logLabel: 'PageA' });

    await expect(store.fetchPublicConfig(BFF)).resolves.toBeNull();

    expect(warn).toHaveBeenCalledWith(
      `[PageA] Failed to fetch /api/config from ${BFF}/api/config; feature flags will fall back to defaults.`,
      expect.any(TypeError)
    );
    expect(store.getPublicConfig()).toBeNull();
  });

  it('fails soft on a body that is not JSON', async () => {
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    (globalThis as any).fetch = jest.fn(async () => ({
      ok: true,
      status: 200,
      statusText: 'OK',
      json: async () => {
        throw new SyntaxError('Unexpected token <');
      },
    }));
    const store = createPublicConfigStore({ logLabel: 'PageA' });

    await expect(store.fetchPublicConfig(BFF)).resolves.toBeNull();
    expect(store.getPublicConfig()).toBeNull();
  });

  it('does not block a caller that starts it in the background (#3894): defaults until the response lands, then flags', async () => {
    let release!: (reply: unknown) => void;
    (globalThis as any).fetch = jest.fn(() => new Promise(resolve => (release = resolve))); // eslint-disable-line @typescript-eslint/no-explicit-any
    const store = createPublicConfigStore({ logLabel: 'PageA' });

    // The bootstrap pattern: start it, do not await it, carry on.
    const pending = store.fetchPublicConfig(BFF);

    expect(store.getPublicConfig()).toBeNull();
    expect(store.getFeatureFlag('on')).toBe(false);
    expect(store.getFeatureFlag('on', true)).toBe(true);

    release({ ok: true, status: 200, statusText: 'OK', json: async () => BUNDLE });
    await expect(pending).resolves.toEqual(BUNDLE);

    expect(store.getFeatureFlag('on')).toBe(true);
    expect(store.getFeatureFlag('off', true)).toBe(false);
  });

  it('shares the request in flight: a second caller awaits the background fetch instead of sending another (#3894)', async () => {
    let release!: (reply: unknown) => void;
    const fetchMock = jest.fn(() => new Promise(resolve => (release = resolve)));
    (globalThis as any).fetch = fetchMock; // eslint-disable-line @typescript-eslint/no-explicit-any
    const store = createPublicConfigStore({ logLabel: 'PageA' });

    const background = store.fetchPublicConfig(BFF);
    const feature = store.fetchPublicConfig(BFF);

    expect(fetchMock).toHaveBeenCalledTimes(1);
    release({ ok: true, status: 200, statusText: 'OK', json: async () => BUNDLE });
    await expect(feature).resolves.toEqual(BUNDLE);
    await expect(background).resolves.toEqual(BUNDLE);
  });

  it('a failed request in flight is not kept: the next call sends a new one', async () => {
    installFetch('throw');
    const store = createPublicConfigStore({ logLabel: 'PageA' });
    await expect(store.fetchPublicConfig(BFF)).resolves.toBeNull();

    const fetchMock = installFetch({ status: 200, body: BUNDLE });
    await expect(store.fetchPublicConfig(BFF)).resolves.toEqual(BUNDLE);
    expect(fetchMock).toHaveBeenCalledTimes(1);
  });

  it('never rejects, even when the BFF URL is not a string', async () => {
    const store = createPublicConfigStore({ logLabel: 'PageA' });

    await expect(store.fetchPublicConfig(undefined as unknown as string)).resolves.toBeNull();
    expect(warn).toHaveBeenCalled();
  });

  it('keeps one cache per store (two pages in one bundle do not share flags)', async () => {
    installFetch({ status: 200, body: BUNDLE });
    const a = createPublicConfigStore({ logLabel: 'PageA' });
    const b = createPublicConfigStore({ logLabel: 'PageB' });

    await a.fetchPublicConfig(BFF);

    expect(a.getPublicConfig()).toEqual(BUNDLE);
    expect(b.getPublicConfig()).toBeNull();
  });
});
