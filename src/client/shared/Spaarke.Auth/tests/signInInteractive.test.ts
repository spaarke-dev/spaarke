/**
 * #4110 — user-initiated sign-in. When silent sign-in fails (incognito, third-party cookies
 * blocked, no cached MSAL account) the library's own last-resort popup runs from a page-load
 * probe, not a click, so the browser blocks it and the page is stuck. `signInInteractive()` is
 * the entry point a click handler calls: it opens the popup NOW (ADR-028 INV-5).
 *
 * Covers the provider and the cache layer with stub strategies; the MSAL-level behaviour
 * (account rules, loginHint, #1656 mismatch) is in BrowserMsalStrategy.interactive.test.ts.
 */
import type { IAuthConfig, TokenResult } from '../src/types';
import type { AuthStrategy, InteractiveTokenResult } from '../src/strategies/AuthStrategy';
import { InMemoryCache } from '../src/strategies/InMemoryCache';
import { SpaarkeAuthProvider } from '../src/SpaarkeAuthProvider';

function makeJwt(expSeconds: number): string {
  const header = Buffer.from(JSON.stringify({ alg: 'none', typ: 'JWT' })).toString('base64');
  const payload = Buffer.from(JSON.stringify({ exp: expSeconds, tid: 'tenant-guid' })).toString('base64');
  return `${header}.${payload}.sig`;
}
const freshJwt = (): string => makeJwt(Math.floor(Date.now() / 1000) + 60 * 60);
const fresh = (accessToken = freshJwt()): TokenResult => ({ accessToken, expiresOn: Date.now() + 60 * 60 * 1000 });
const EMPTY: TokenResult = { accessToken: '', expiresOn: 0 };

/** A strategy whose silent chain is cold (`acquire()` fails) and that has an interactive path. */
class ColdStrategy implements AuthStrategy {
  readonly name = 'cold';
  silent: TokenResult = EMPTY;
  interactive: InteractiveTokenResult = fresh();
  acquire = jest.fn(async (): Promise<TokenResult> => this.silent);
  acquireInteractive = jest.fn(async (): Promise<InteractiveTokenResult> => this.interactive);
  clearCache = jest.fn();
  logout = jest.fn(async () => {});
}

/** A strategy with NO interactive path (e.g. Office NAA). */
class SilentOnlyStrategy implements AuthStrategy {
  readonly name = 'silent-only';
  acquire = jest.fn(async (): Promise<TokenResult> => EMPTY);
  clearCache = jest.fn();
  logout = jest.fn(async () => {});
}

const config: IAuthConfig = {
  clientId: 'test-client',
  authority: 'https://login.microsoftonline.com/tenant-guid',
  bffApiScope: 'api://bff/user_impersonation',
  bffBaseUrl: 'http://localhost/api',
  proactiveRefresh: false,
};

let spies: jest.SpyInstance[];
beforeEach(() => {
  spies = (['info', 'warn', 'error'] as const).map(m => jest.spyOn(console, m).mockImplementation(() => {}));
});
afterEach(() => spies.forEach(s => s.mockRestore()));

describe('SpaarkeAuthProvider.signInInteractive (#4110)', () => {
  it('returns true, caches the token, and later getAccessToken() calls need no further acquisition', async () => {
    const strategy = new ColdStrategy();
    const token = freshJwt();
    strategy.interactive = fresh(token);
    const provider = new SpaarkeAuthProvider(config, strategy);

    // The page-load probe: silent chain exhausted.
    expect(await provider.getAccessToken()).toBe('');
    expect(provider.isAuthenticated()).toBe(false);

    // The click.
    expect(await provider.signInInteractive()).toBe(true);

    expect(provider.isAuthenticated()).toBe(true);
    expect(await provider.getAccessToken()).toBe(token);
    expect(strategy.acquire).toHaveBeenCalledTimes(1); // the probe only
    expect(strategy.acquireInteractive).toHaveBeenCalledTimes(1);
    expect(provider.getLastSignInFailure()).toBeNull();
  });

  it('returns false and logs when the strategy has no interactive path', async () => {
    const strategy = new SilentOnlyStrategy();
    const provider = new SpaarkeAuthProvider(config, strategy);

    expect(await provider.signInInteractive()).toBe(false);

    expect(provider.isAuthenticated()).toBe(false);
    expect(provider.getLastSignInFailure()).toBe('unsupported');
    expect(console.warn).toHaveBeenCalledWith(expect.stringContaining('did not complete: unsupported'));
  });

  it('returns false when the popup fails or is closed, and a retry can still succeed', async () => {
    const strategy = new ColdStrategy();
    strategy.interactive = { ...EMPTY, failure: 'failed' };
    const provider = new SpaarkeAuthProvider(config, strategy);

    expect(await provider.signInInteractive()).toBe(false);
    expect(provider.isAuthenticated()).toBe(false);
    expect(provider.getLastSignInFailure()).toBe('failed');

    strategy.interactive = fresh();
    expect(await provider.signInInteractive()).toBe(true);
    expect(provider.isAuthenticated()).toBe(true);
    expect(provider.getLastSignInFailure()).toBeNull();
  });

  it('returns false and reports account_mismatch when the strategy discarded another user (#1656, fail closed)', async () => {
    const strategy = new ColdStrategy();
    strategy.interactive = { ...EMPTY, failure: 'account_mismatch' };
    const provider = new SpaarkeAuthProvider(config, strategy);

    expect(await provider.signInInteractive()).toBe(false);

    expect(provider.isAuthenticated()).toBe(false);
    expect(await provider.getAccessToken()).toBe(''); // acquire() still cold: nothing leaked into the cache
    expect(provider.getLastSignInFailure()).toBe('account_mismatch');
  });

  it('returns false (never rejects) when the strategy throws', async () => {
    const strategy = new ColdStrategy();
    strategy.acquireInteractive.mockRejectedValueOnce(new Error('boom'));
    const provider = new SpaarkeAuthProvider(config, strategy);

    await expect(provider.signInInteractive()).resolves.toBe(false);
    expect(provider.getLastSignInFailure()).toBe('failed');
  });

  it('does not change acquire(): the silent chain still runs, and a later success is cached as before', async () => {
    const strategy = new ColdStrategy();
    const provider = new SpaarkeAuthProvider(config, strategy);

    await provider.signInInteractive(); // succeeds
    provider.clearCache(); // e.g. the 401 retry: drop the in-memory entry only
    const token = freshJwt();
    strategy.silent = fresh(token);

    expect(await provider.getAccessToken()).toBe(token);
    expect(strategy.acquire).toHaveBeenCalledTimes(1);
    expect(strategy.acquireInteractive).toHaveBeenCalledTimes(1); // acquire() never goes interactive on its own
  });

  it('a superseded provider forwards to its successor (#1453)', async () => {
    const oldStrategy = new ColdStrategy();
    const newStrategy = new ColdStrategy();
    const oldProvider = new SpaarkeAuthProvider(config, oldStrategy);
    const newProvider = new SpaarkeAuthProvider(config, newStrategy);
    oldProvider.supersede(newProvider);

    expect(await oldProvider.signInInteractive()).toBe(true);

    expect(oldStrategy.acquireInteractive).not.toHaveBeenCalled();
    expect(newStrategy.acquireInteractive).toHaveBeenCalledTimes(1);
    expect(newProvider.isAuthenticated()).toBe(true);

    newStrategy.interactive = { ...EMPTY, failure: 'account_mismatch' };
    newProvider.clearAllCaches();
    expect(await oldProvider.signInInteractive()).toBe(false);
    expect(oldProvider.getLastSignInFailure()).toBe('account_mismatch');
  });
});

describe('InMemoryCache.acquireInteractive (#4110)', () => {
  /** Silent acquisition that stays open until released — an in-flight (e.g. probe) acquisition. */
  function heldSilent(strategy: ColdStrategy): { release: (r: TokenResult) => void } {
    let release!: (r: TokenResult) => void;
    strategy.acquire.mockImplementationOnce(() => new Promise<TokenResult>(resolve => (release = resolve)));
    return { release: r => release(r) };
  }

  it('stores the fresh token under the same freshness rule as acquire()', async () => {
    const strategy = new ColdStrategy();
    const cache = new InMemoryCache(strategy);
    const token = freshJwt();
    strategy.interactive = fresh(token);

    const result = await cache.acquireInteractive();

    expect(result.accessToken).toBe(token);
    expect(cache.getCachedToken()).toBe(token);
    expect((await cache.acquire()).accessToken).toBe(token);
    expect(strategy.acquire).not.toHaveBeenCalled();
  });

  it('does not cache a near-expiry token (the 5-minute buffer applies)', async () => {
    const strategy = new ColdStrategy();
    const cache = new InMemoryCache(strategy);
    strategy.interactive = fresh(makeJwt(Math.floor(Date.now() / 1000) + 2 * 60));

    await cache.acquireInteractive();

    expect(cache.getCachedToken()).toBeNull();
  });

  it("reports 'unsupported' when the inner strategy has no interactive path", async () => {
    const cache = new InMemoryCache(new SilentOnlyStrategy());

    expect(await cache.acquireInteractive()).toEqual({ accessToken: '', expiresOn: 0, failure: 'unsupported' });
  });

  it('waits for an in-flight acquisition before opening the popup (no interaction_in_progress)', async () => {
    const strategy = new ColdStrategy();
    const cache = new InMemoryCache(strategy);
    const held = heldSilent(strategy);

    const probe = cache.acquire();
    const click = cache.acquireInteractive();
    await Promise.resolve();
    await Promise.resolve();
    expect(strategy.acquireInteractive).not.toHaveBeenCalled();

    held.release(EMPTY);
    await probe;
    const result = await click;

    expect(strategy.acquireInteractive).toHaveBeenCalledTimes(1);
    expect(result.accessToken).not.toBe('');
  });

  it('returns the token an in-flight acquisition produced instead of opening a second popup', async () => {
    const strategy = new ColdStrategy();
    const cache = new InMemoryCache(strategy);
    const held = heldSilent(strategy);
    const token = freshJwt();

    const probe = cache.acquire();
    const click = cache.acquireInteractive();
    await Promise.resolve(); // the cache starts the inner acquisition on a microtask
    await Promise.resolve();
    held.release(fresh(token));
    await probe;

    expect((await click).accessToken).toBe(token);
    expect(strategy.acquireInteractive).not.toHaveBeenCalled();
  });

  it('shares the interactive acquisition with concurrent acquire() callers (one popup)', async () => {
    const strategy = new ColdStrategy();
    const cache = new InMemoryCache(strategy);
    let release!: (r: InteractiveTokenResult) => void;
    strategy.acquireInteractive.mockImplementationOnce(() => new Promise(resolve => (release = resolve)));

    const click = cache.acquireInteractive();
    await Promise.resolve();
    await Promise.resolve();
    const concurrent = cache.acquire();
    const token = freshJwt();
    release(fresh(token));

    expect((await concurrent).accessToken).toBe(token);
    expect((await click).accessToken).toBe(token);
    expect(strategy.acquire).not.toHaveBeenCalled();
    expect(strategy.acquireInteractive).toHaveBeenCalledTimes(1);
  });

  it('a logout during the popup discards the late token (generation rule)', async () => {
    const strategy = new ColdStrategy();
    const cache = new InMemoryCache(strategy);
    let release!: (r: InteractiveTokenResult) => void;
    strategy.acquireInteractive.mockImplementationOnce(() => new Promise(resolve => (release = resolve)));

    const click = cache.acquireInteractive();
    await Promise.resolve();
    await Promise.resolve();
    cache.clearCache();
    release(fresh());
    await click;

    expect(cache.getCachedToken()).toBeNull();
  });
});
