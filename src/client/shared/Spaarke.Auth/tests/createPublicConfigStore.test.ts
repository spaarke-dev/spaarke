/**
 * createPublicConfigStore (#3052) — the fail-soft store over the page's one reader of `GET /api/config` (#4503) that LegalWorkspace and
 * SpaarkeAi use in `config/publicConfig.ts`.
 *
 * Must-fire: one fetch for any number of calls and stores once it succeeded; flags read through; a failure is shared until
 * `PUBLIC_CONFIG_RETRY_MS`, then asked again.
 * Must-not-fire: a non-2xx, a network error or a malformed body never throws, different BFF URLs do not share, and a missing or
 * non-boolean flag returns the caller's default.
 */

import { createPublicConfigStore, type IPublicConfig } from '../src/createPublicConfigStore';
import { PUBLIC_CONFIG_RETRY_MS, __resetPublicConfigReaderForTests } from '../src/publicConfigReader';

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
    __resetPublicConfigReaderForTests();
    warn = jest.spyOn(console, 'warn').mockImplementation(() => {});
    info = jest.spyOn(console, 'info').mockImplementation(() => {});
  });

  afterEach(() => {
    jest.useRealTimers();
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

  it.each([[{ bffUrl: BFF }], [{ featureFlags: [] }], [null]])(
    'treats a body without a featureFlags object as a failed read (%j)',
    async body => {
      installFetch({ status: 200, body });
      const store = createPublicConfigStore({ logLabel: 'PageA' });

      await expect(store.fetchPublicConfig(BFF)).resolves.toBeNull();

      expect(store.getPublicConfig()).toBeNull();
      expect(store.getFeatureFlag('on', true)).toBe(true);
      expect(warn).toHaveBeenCalledWith(
        `[PageA] Failed to fetch /api/config from ${BFF}/api/config; feature flags will fall back to defaults.`,
        expect.any(Error)
      );
    }
  );

  it('fails soft on a non-2xx: resolves null, warns under the page label, and asks again after the retry time', async () => {
    jest.useFakeTimers();
    const fetchMock = installFetch({ status: 503, statusText: 'Service Unavailable' });
    const store = createPublicConfigStore({ logLabel: 'PageA' });

    await expect(store.fetchPublicConfig(BFF)).resolves.toBeNull();

    expect(warn).toHaveBeenCalledWith(
      '[PageA] /api/config returned 503 Service Unavailable; feature flags will fall back to defaults.'
    );
    expect(store.getPublicConfig()).toBeNull();
    expect(store.getFeatureFlag('on', true)).toBe(true);

    // Kept for the retry time: no second request, so the anonymous limiter is left alone.
    const recovered = installFetch({ status: 200, body: BUNDLE });
    jest.advanceTimersByTime(PUBLIC_CONFIG_RETRY_MS - 1);
    await expect(store.fetchPublicConfig(BFF)).resolves.toBeNull();
    expect(recovered).not.toHaveBeenCalled();
    expect(warn).toHaveBeenCalledTimes(1);

    // Then a recovered endpoint is picked up.
    jest.advanceTimersByTime(1);
    await expect(store.fetchPublicConfig(BFF)).resolves.toEqual(BUNDLE);
    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(recovered).toHaveBeenCalledTimes(1);
    expect(store.getFeatureFlag('on')).toBe(true);
  });

  it('fails soft on a network error: resolves null, never throws', async () => {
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

  it('two stores on one URL share one request in flight and one cache, trailing slash and /api aside (#4503)', async () => {
    let release!: (reply: unknown) => void;
    const fetchMock = jest.fn(() => new Promise(resolve => (release = resolve)));
    (globalThis as any).fetch = fetchMock; // eslint-disable-line @typescript-eslint/no-explicit-any
    const a = createPublicConfigStore({ logLabel: 'PageA' });
    const b = createPublicConfigStore({ logLabel: 'PageB' });

    const first = a.fetchPublicConfig(`${BFF}/api/`);
    const second = b.fetchPublicConfig(BFF);
    release({ ok: true, status: 200, statusText: 'OK', json: async () => BUNDLE });
    await expect(first).resolves.toEqual(BUNDLE);
    await expect(second).resolves.toEqual(BUNDLE);
    await expect(createPublicConfigStore({ logLabel: 'PageC' }).fetchPublicConfig(BFF)).resolves.toEqual(BUNDLE);

    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(a.getFeatureFlag('on')).toBe(true);
    expect(b.getFeatureFlag('on')).toBe(true);
  });

  it('two stores agree on a failure, and both see the recovery one of them obtains (#4503)', async () => {
    jest.useFakeTimers();
    const failing = installFetch({ status: 429, statusText: 'Too Many Requests' });
    const a = createPublicConfigStore({ logLabel: 'PageA' });
    const b = createPublicConfigStore({ logLabel: 'PageB' });

    await expect(a.fetchPublicConfig(BFF)).resolves.toBeNull();
    await expect(b.fetchPublicConfig(BFF)).resolves.toBeNull();
    expect(failing).toHaveBeenCalledTimes(1);

    const recovered = installFetch({ status: 200, body: BUNDLE });
    jest.advanceTimersByTime(PUBLIC_CONFIG_RETRY_MS);
    await a.fetchPublicConfig(BFF);

    expect(recovered).toHaveBeenCalledTimes(1);
    expect(a.getFeatureFlag('on')).toBe(true);
    expect(b.getFeatureFlag('on')).toBe(true);
  });

  it('does not share between different BFF URLs', async () => {
    const fetchMock = installFetch({ status: 200, body: BUNDLE });
    const a = createPublicConfigStore({ logLabel: 'PageA' });
    const b = createPublicConfigStore({ logLabel: 'PageB' });

    await a.fetchPublicConfig(BFF);
    await b.fetchPublicConfig('https://other.example.com');

    expect(fetchMock).toHaveBeenCalledTimes(2);
  });

  it('never rejects, even when the BFF URL is not a string', async () => {
    const store = createPublicConfigStore({ logLabel: 'PageA' });

    await expect(store.fetchPublicConfig(undefined as unknown as string)).resolves.toBeNull();
    expect(warn).toHaveBeenCalled();
  });

  it('reads no flags before it was told the BFF URL, even when another store has read it', async () => {
    installFetch({ status: 200, body: BUNDLE });
    const a = createPublicConfigStore({ logLabel: 'PageA' });
    const b = createPublicConfigStore({ logLabel: 'PageB' });

    await a.fetchPublicConfig(BFF);

    expect(a.getPublicConfig()).toEqual(BUNDLE);
    expect(b.getPublicConfig()).toBeNull();
  });
});
