import type { TokenResult } from '../types';
import type { AuthStrategy, InteractiveTokenResult } from './AuthStrategy';

/** Buffer (ms) before token expiry to consider it stale. Matches config.TOKEN_EXPIRY_BUFFER_MS. */
const EXPIRY_BUFFER_MS = 5 * 60 * 1000;

/** How long a user-initiated sign-in waits for an in-flight acquisition before answering 'busy'. */
const INTERACTIVE_WAIT_MS = 1000;

/**
 * Decode a JWT and return its `exp` claim as a Unix-ms timestamp.
 * Returns 0 if the token is malformed or has no `exp` claim.
 */
function decodeJwtExpMs(jwt: string): number {
  try {
    const parts = jwt.split('.');
    if (parts.length !== 3) return 0;
    const payload = JSON.parse(atob(parts[1])) as { exp?: number };
    return typeof payload.exp === 'number' ? payload.exp * 1000 : 0;
  } catch {
    return 0;
  }
}

/**
 * InMemoryCache — per-instance token cache wrapping any AuthStrategy.
 *
 * Replaces the pre-v2 CacheStrategy + SessionStorageStrategy two-layer cascade.
 * Cross-tab and cross-iframe sharing is now handled by MSAL.localStorage at the
 * inner BrowserMsalStrategy layer (INV-1); the dedicated sessionStorage layer
 * was redundant and is removed in task 012.
 *
 * Freshness is determined by the JWT `exp` claim with a 5-minute buffer. The
 * buffer matches BrowserMsalStrategy's internal validation so cache hits and
 * freshly acquired tokens agree on what "fresh" means. If a strategy returns a
 * token without a decodable `exp` claim, the strategy-reported `expiresOn` is
 * used as a fallback.
 *
 * Failed acquisitions (inner returns an empty access token) are never cached.
 *
 * Concurrent cache misses share ONE in-flight inner acquisition (#1453): before,
 * N components fetching on a cold cache each ran the strategy's silent → popup
 * chain, so a user could get N sign-in popups (or MSAL `interaction_in_progress`).
 *
 * `acquireInteractive()` (user-initiated sign-in, #4110) waits for any in-flight acquisition first
 * (an open popup holds MSAL's `interaction_in_progress` lock), then runs the inner strategy's
 * interactive path AS the in-flight acquisition: concurrent `acquire()` callers share it instead
 * of opening a second popup. Its token is cached under the same generation rule.
 *
 * `clearCache()` cascades to the inner strategy (use on logout / dispose).
 * It also detaches any in-flight acquisition, whose result is then returned to
 * its own callers but not cached (a logout must not be undone by a late token).
 * `invalidate()` clears only the in-memory entry without touching the inner
 * strategy (use for proactive refresh and the 401 retry — the inner may still
 * serve silently). It keeps an in-flight acquisition shared: that acquisition started after the
 * cache was emptied, and detaching it could open a second popup alongside it.
 */
export class InMemoryCache implements AuthStrategy {
  readonly name: string;

  private _cached: TokenResult | null = null;
  private _inFlight: Promise<TokenResult> | null = null;
  /** Bumped by clearCache()/logout() so an acquisition started earlier cannot repopulate the cache. */
  private _generation = 0;

  constructor(private readonly _inner: AuthStrategy) {
    this.name = `in-memory-cache(${_inner.name})`;
  }

  acquire(): Promise<TokenResult> {
    if (this._cached && this._isFresh(this._cached)) {
      return Promise.resolve(this._cached);
    }
    if (this._inFlight) {
      return this._inFlight;
    }

    // Start the inner call on a microtask: if _inner.acquire() throws synchronously,
    // the helper's `finally` would otherwise run before this assignment and leave a
    // rejected promise stuck in _inFlight for every later caller.
    const generation = this._generation;
    this._inFlight = Promise.resolve().then(() => this._acquireFromInner(generation, () => this._inner.acquire()));
    return this._inFlight;
  }

  /**
   * User-initiated sign-in (#4110): run the inner strategy's interactive path. Call it from a
   * click handler. Resolves with `failure: 'unsupported'` when the inner strategy has none.
   *
   * Waits (at most INTERACTIVE_WAIT_MS, then `failure: 'busy'`) for any in-flight acquisition
   * first, so it never opens a popup beside another one, and returns the cached token when that
   * acquisition produced one. With nothing in flight it awaits nothing before the popup opens, so
   * the click's user activation is still valid.
   */
  async acquireInteractive(): Promise<InteractiveTokenResult> {
    const interactive = this._inner.acquireInteractive?.bind(this._inner);
    if (!interactive) return { accessToken: '', expiresOn: 0, failure: 'unsupported' };

    // Another acquisition may start between two waits; loop until none is in flight. The wait is
    // bounded: a button that never answers is worse than "busy, try again".
    const deadline = Date.now() + INTERACTIVE_WAIT_MS;
    while (this._inFlight) {
      const left = deadline - Date.now();
      if (left <= 0 || !(await this._idleWithin(left))) return { accessToken: '', expiresOn: 0, failure: 'busy' };
    }
    if (this._cached && this._isFresh(this._cached)) return this._cached;

    const generation = this._generation;
    const run = Promise.resolve().then(() => this._acquireFromInner(generation, interactive));
    this._inFlight = run;
    const result = await run;
    // A logout (or clearCache) landed while the popup was open: the token was not cached, so
    // reporting success would leave the caller signed in to nothing.
    if (generation !== this._generation) return { accessToken: '', expiresOn: 0, failure: 'failed' };
    return result;
  }

  /** `whenIdle()`, giving up after `ms`: true when idle, false on timeout. */
  private async _idleWithin(ms: number): Promise<boolean> {
    let timer: ReturnType<typeof setTimeout> | undefined;
    const timeout = new Promise<boolean>(resolve => {
      timer = setTimeout(() => resolve(false), ms);
    });
    try {
      return await Promise.race([this.whenIdle().then(() => true), timeout]);
    } finally {
      clearTimeout(timer);
    }
  }

  /**
   * Resolves once no acquisition is in flight (whatever its outcome). Used when
   * replacing a provider, so the new MSAL instance does not start an
   * interactive request while the old one's is still open (`interaction_in_progress`).
   */
  whenIdle(): Promise<void> {
    return this._inFlight
      ? this._inFlight.then(
          () => undefined,
          () => undefined
        )
      : Promise.resolve();
  }

  /**
   * One inner acquisition. Within a generation at most one runs (acquire() shares
   * it), so a matching generation means `_inFlight` is still this acquisition.
   */
  private async _acquireFromInner(generation: number, acquire: () => Promise<TokenResult>): Promise<TokenResult> {
    try {
      const result = await acquire();
      if (generation === this._generation) {
        this._cached = result.accessToken && this._isFresh(result) ? result : null;
      }
      return result;
    } finally {
      if (generation === this._generation) this._inFlight = null;
    }
  }

  clearCache(): void {
    this._drop();
    this._inner.clearCache();
  }

  async logout(): Promise<void> {
    this._drop();
    await this._inner.logout();
  }

  /**
   * Invalidate ONLY the in-memory cache without cascading to the inner strategy.
   * Used by proactive refresh to force the next `acquire()` to call the inner
   * strategy (which can still serve silently from its own caches — e.g., MSAL
   * acquireTokenSilent).
   */
  invalidate(): void {
    this._cached = null;
  }

  private _drop(): void {
    this._cached = null;
    this._inFlight = null;
    this._generation++;
  }

  /**
   * Synchronous accessor for the cached token string. Returns null if no token
   * is cached or the cached token has fallen outside the freshness buffer; the
   * stale entry is dropped on read.
   */
  getCachedToken(): string | null {
    if (!this._cached) return null;
    if (!this._isFresh(this._cached)) {
      this._cached = null;
      return null;
    }
    return this._cached.accessToken;
  }

  private _isFresh(token: TokenResult): boolean {
    const expFromJwt = decodeJwtExpMs(token.accessToken);
    const expiresOn = expFromJwt || token.expiresOn;
    if (!expiresOn) return false;
    return expiresOn - Date.now() >= EXPIRY_BUFFER_MS;
  }
}
