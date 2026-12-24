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

/** A strategy that does not define acquireInteractive (no interactive path). */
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
  it('returns ok, caches the token, and later getAccessToken() calls need no further acquisition', async () => {
    const strategy = new ColdStrategy();
    const token = freshJwt();
    strategy.interactive = fresh(token);
    const provider = new SpaarkeAuthProvider(config, strategy);

    // The page-load probe: silent chain exhausted.
    expect(await provider.getAccessToken()).toBe('');
    expect(provider.isAuthenticated()).toBe(false);

    // The click.
    expect(await provider.signInInteractive()).toEqual({ ok: true });

    expect(provider.isAuthenticated()).toBe(true);
    expect(await provider.getAccessToken()).toBe(token);
    expect(strategy.acquire).toHaveBeenCalledTimes(1); // the probe only
    expect(strategy.acquireInteractive).toHaveBeenCalledTimes(1);
  });

  it('returns unsupported and logs when the strategy has no interactive path', async () => {
    const strategy = new SilentOnlyStrategy();
    const provider = new SpaarkeAuthProvider(config, strategy);

    expect(await provider.signInInteractive()).toEqual({ ok: false, failure: 'unsupported' });

    expect(provider.isAuthenticated()).toBe(false);
    expect(console.warn).toHaveBeenCalledWith(expect.stringContaining('did not complete: unsupported'));
  });

  it('returns failed when the popup fails or is closed, and a retry can still succeed', async () => {
    const strategy = new ColdStrategy();
    strategy.interactive = { ...EMPTY, failure: 'failed' };
    const provider = new SpaarkeAuthProvider(config, strategy);

    expect(await provider.signInInteractive()).toEqual({ ok: false, failure: 'failed' });
    expect(provider.isAuthenticated()).toBe(false);

    strategy.interactive = fresh();
    expect(await provider.signInInteractive()).toEqual({ ok: true });
    expect(provider.isAuthenticated()).toBe(true);
  });

  it('reports account_mismatch when the strategy discarded another user (#1656, fail closed)', async () => {
    const strategy = new ColdStrategy();
    strategy.interactive = { ...EMPTY, failure: 'account_mismatch' };
    const provider = new SpaarkeAuthProvider(config, strategy);

    expect(await provider.signInInteractive()).toEqual({ ok: false, failure: 'account_mismatch' });

    expect(provider.isAuthenticated()).toBe(false);
    expect(await provider.getAccessToken()).toBe(''); // acquire() still cold: nothing leaked into the cache
  });

  it('returns failed (never rejects) when the strategy throws', async () => {
    const strategy = new ColdStrategy();
    strategy.acquireInteractive.mockRejectedValueOnce(new Error('boom'));
    const provider = new SpaarkeAuthProvider(config, strategy);

    await expect(provider.signInInteractive()).resolves.toEqual({ ok: false, failure: 'failed' });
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

    expect(await oldProvider.signInInteractive()).toEqual({ ok: true });

    expect(oldStrategy.acquireInteractive).not.toHaveBeenCalled();
    expect(newStrategy.acquireInteractive).toHaveBeenCalledTimes(1);
    expect(newProvider.isAuthenticated()).toBe(true);

    newStrategy.interactive = { ...EMPTY, failure: 'account_mismatch' };
    newProvider.clearAllCaches();
    expect(await oldProvider.signInInteractive()).toEqual({ ok: false, failure: 'account_mismatch' });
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
    const result = await click;

    expect(cache.getCachedToken()).toBeNull();
    // Reporting success would leave the caller signed in to nothing.
    expect(result).toEqual({ accessToken: '', expiresOn: 0, failure: 'failed' });
  });

  describe('bounded wait for an in-flight acquisition', () => {
    beforeEach(() => jest.useFakeTimers());
    afterEach(() => jest.useRealTimers());

    it("answers 'busy' after about 1 s and never opens a popup beside the stuck acquisition", async () => {
      const strategy = new ColdStrategy();
      const cache = new InMemoryCache(strategy);
      heldSilent(strategy); // never released: a probe whose popup stays open

      void cache.acquire();
      await jest.advanceTimersByTimeAsync(0);
      const click = cache.acquireInteractive();
      await jest.advanceTimersByTimeAsync(900);
      let settled = false;
      void click.then(() => (settled = true));
      await jest.advanceTimersByTimeAsync(0);
      expect(settled).toBe(false); // still inside the wait

      await jest.advanceTimersByTimeAsync(200);

      expect(await click).toEqual({ accessToken: '', expiresOn: 0, failure: 'busy' });
      expect(strategy.acquireInteractive).not.toHaveBeenCalled();
    });

    it('with nothing in flight starts no timer at all (the popup opens through microtasks only)', async () => {
      const strategy = new ColdStrategy();
      const cache = new InMemoryCache(strategy);

      const click = cache.acquireInteractive();
      for (let i = 0; i < 10; i++) await Promise.resolve(); // microtasks only: the fake clock never advances

      expect(strategy.acquireInteractive).toHaveBeenCalledTimes(1);
      expect(jest.getTimerCount()).toBe(0);
      await click;
    });
  });

  describe('a click while a sign-in popup is open (#3891)', () => {
    /** A strategy whose popups stay open until settled, and which says whether a click may replace them. */
    class PopupStrategy extends ColdStrategy {
      popup: 'replaceable' | 'blocking' | null = null;
      readonly open: { resolve: (r: InteractiveTokenResult) => void; reject: (e: unknown) => void }[] = [];
      private readonly _hold = () =>
        new Promise<InteractiveTokenResult>((resolve, reject) => {
          this.popup = this.kind;
          this.open.push({ resolve, reject });
        });
      acquire = jest.fn(this._hold);
      acquireInteractive = jest.fn(this._hold);
      constructor(readonly kind: 'replaceable' | 'blocking') {
        super();
      }
      popupInProgress = () => this.popup;
    }
    const flush = async () => {
      for (let i = 0; i < 10; i++) await Promise.resolve();
    };

    it('replaceable: takes over at once, with no timer, from a page-load popup and from an earlier click', async () => {
      jest.useFakeTimers();
      try {
        const strategy = new PopupStrategy('replaceable');
        const cache = new InMemoryCache(strategy);
        void cache.acquire();
        await flush();
        void cache.acquireInteractive();
        await flush();
        expect(strategy.acquireInteractive).toHaveBeenCalledTimes(1);
        void cache.acquireInteractive();
        await flush();
        expect(strategy.acquireInteractive).toHaveBeenCalledTimes(2);
        expect(jest.getTimerCount()).toBe(0);
      } finally {
        jest.useRealTimers();
      }
    });

    it("everyone waiting on the replaced acquisition gets the new one's result, without waiting for its timeout", async () => {
      const strategy = new PopupStrategy('replaceable');
      const cache = new InMemoryCache(strategy);
      const pageLoad = cache.acquire();
      await flush();
      const click1 = cache.acquireInteractive();
      await flush();
      const click2 = cache.acquireInteractive();
      await flush();
      const token = freshJwt();

      strategy.open[2].resolve(fresh(token)); // popups 0 and 1 never settle

      expect((await click2).accessToken).toBe(token);
      expect((await click1).accessToken).toBe(token);
      expect((await pageLoad).accessToken).toBe(token);
    });

    it.each<[string, (o: { resolve: (r: InteractiveTokenResult) => void; reject: (e: unknown) => void }) => void]>([
      ['a token', o => o.resolve(fresh(makeJwt(Math.floor(Date.now() / 1000) + 7200)))],
      ['a failure', o => o.resolve({ ...EMPTY, failure: 'failed' })],
      ['an error', o => o.reject(new Error('timed_out'))],
    ])(
      'a replaced popup that ends late with %s: the newer sign-in stays in flight, then stays cached',
      async (_n, end) => {
        const strategy = new PopupStrategy('replaceable');
        const cache = new InMemoryCache(strategy);
        const click1 = cache.acquireInteractive();
        await flush();
        const click2 = cache.acquireInteractive();
        await flush();

        end(strategy.open[0]);
        await flush();

        expect(cache.getCachedToken()).toBeNull();
        void cache.acquire(); // joins the newer sign-in: no acquisition of its own
        await flush();
        expect(strategy.acquire).not.toHaveBeenCalled();
        const token = freshJwt();
        strategy.open[1].resolve(fresh(token));
        expect((await click2).accessToken).toBe(token);
        expect((await click1).accessToken).toBe(token);
        expect(cache.getCachedToken()).toBe(token);
      }
    );

    it('a replaced popup that ends after the newer sign-in finished does not overwrite its token', async () => {
      const strategy = new PopupStrategy('replaceable');
      const cache = new InMemoryCache(strategy);
      void cache.acquireInteractive();
      await flush();
      const click2 = cache.acquireInteractive();
      await flush();
      const token = freshJwt();
      strategy.open[1].resolve(fresh(token));
      await click2;

      strategy.open[0].resolve(fresh(makeJwt(Math.floor(Date.now() / 1000) + 7200)));
      await flush();

      expect(cache.getCachedToken()).toBe(token);
    });

    it('silent steps running (#4627): waits about 1 s, then goes ahead; their late token does not overwrite the new one', async () => {
      jest.useFakeTimers();
      try {
        const strategy = new PopupStrategy('blocking');
        const cache = new InMemoryCache(strategy);
        void cache.acquire();
        await jest.advanceTimersByTimeAsync(0);
        strategy.popup = null; // no popup: ssoSilent is waiting for its iframe

        const click = cache.acquireInteractive();
        await jest.advanceTimersByTimeAsync(900);
        expect(strategy.acquireInteractive).not.toHaveBeenCalled();
        await jest.advanceTimersByTimeAsync(200);
        expect(strategy.acquireInteractive).toHaveBeenCalledTimes(1);

        const token = freshJwt();
        strategy.open[1].resolve(fresh(token));
        expect((await click).accessToken).toBe(token);
        strategy.open[0].resolve(fresh(makeJwt(Math.floor(Date.now() / 1000) + 7200)));
        await jest.advanceTimersByTimeAsync(0);
        expect(cache.getCachedToken()).toBe(token);
      } finally {
        jest.useRealTimers();
      }
    });

    it('a silent run that finishes within the wait signs in without a popup', async () => {
      const strategy = new PopupStrategy('blocking');
      const cache = new InMemoryCache(strategy);
      void cache.acquire();
      await flush();
      strategy.popup = null;
      const click = cache.acquireInteractive();
      const token = freshJwt();
      strategy.open[0].resolve(fresh(token));

      expect((await click).accessToken).toBe(token);
      expect(strategy.acquireInteractive).not.toHaveBeenCalled();
    });

    it("blocking (msal-browser 3/4): waits, answers 'busy', and opens nothing beside the popup", async () => {
      jest.useFakeTimers();
      try {
        const strategy = new PopupStrategy('blocking');
        const cache = new InMemoryCache(strategy);
        void cache.acquireInteractive();
        await jest.advanceTimersByTimeAsync(0);

        const click = cache.acquireInteractive();
        await jest.advanceTimersByTimeAsync(1100);

        expect(await click).toEqual({ accessToken: '', expiresOn: 0, failure: 'busy' });
        expect(strategy.acquireInteractive).toHaveBeenCalledTimes(1);
      } finally {
        jest.useRealTimers();
      }
    });
  });
});
