import type { TokenResult } from '../types';
import type { AuthStrategy, AutomaticPopupHoldOptions, InteractiveTokenResult, PopupInProgress } from './AuthStrategy';

/** Buffer (ms) before token expiry to consider it stale. Matches config.TOKEN_EXPIRY_BUFFER_MS. */
const EXPIRY_BUFFER_MS = 5 * 60 * 1000;

/** How long a user-initiated sign-in waits for an in-flight acquisition before going ahead or answering 'busy'. */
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
 * of opening a second popup. Its token is cached under the same rule.
 *
 * A popup the strategy calls 'replaceable' (msal-browser 5, which does not notice a closed popup) is
 * not waited for: the click takes over. The replaced acquisition's late outcome is ignored, and
 * everyone waiting on it gets the new acquisition's result instead of waiting for its timeout. Silent
 * steps that outlast the bounded wait are replaced the same way (#4627): they may run for a minute,
 * and a click must not be refused for them. While a click waits, the strategy is told
 * (`holdAutomaticPopups`), so silent steps that fail in that second do not end in a popup of their own.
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
  /** The current acquisition. Only this one may write `_cached`; a replaced or detached one may not. */
  private _inFlight: Promise<TokenResult> | null = null;
  /** Settles `_inFlight` with another acquisition's outcome (a click that took over). */
  private _handOver: ((to: Promise<TokenResult>) => void) | null = null;
  /** Bumped by clearCache()/logout(), so a sign-in that spans one does not report success. */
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

    return this._start(() => this._inner.acquire());
  }

  /**
   * User-initiated sign-in (#4110): run the inner strategy's interactive path. Call it from a
   * click handler. Resolves with `failure: 'unsupported'` when the inner strategy has none.
   *
   * Waits (at most INTERACTIVE_WAIT_MS) for any in-flight acquisition first, and returns the cached
   * token when that acquisition produced one. If it is still running, the click goes ahead when no
   * popup is open, else answers `failure: 'busy'`, so it never opens a popup beside another one. With
   * nothing in flight, or with a replaceable popup, it awaits nothing before the popup opens, so the
   * click's user activation is still valid.
   *
   * A second call while the first one's popup is replaceable opens a second popup: a caller that
   * wants to guard against a double click must do so itself (the Console's SignInPrompt does).
   */
  async acquireInteractive(): Promise<InteractiveTokenResult> {
    const interactive = this._inner.acquireInteractive?.bind(this._inner);
    if (!interactive) return { accessToken: '', expiresOn: 0, failure: 'unsupported' };
    const release = this.holdAutomaticPopups();
    try {
      return await this._acquireInteractive(interactive);
    } finally {
      release();
    }
  }

  /** The popup the inner strategy is waiting for (AuthStrategy.popupInProgress); `null` when it cannot say. */
  popupInProgress(): PopupInProgress | null {
    return this._inner.popupInProgress?.() ?? null;
  }

  /** Forwards AuthStrategy.holdAutomaticPopups; a strategy without it opens no popup of its own to hold back. */
  holdAutomaticPopups(options?: AutomaticPopupHoldOptions): () => void {
    return this._inner.holdAutomaticPopups?.(options) ?? (() => undefined);
  }

  /**
   * Answer everyone who waits for an open sign-in popup now, without a token, and let the next `acquire()` start its
   * own silent steps. For a user who chose to go on without signing in: msal-browser 5 does not notice a closed popup,
   * so later requests would otherwise wait for a window that is gone, up to its 5-minute limit. The popup itself stays open. A sign-in completed there is in the inner strategy's cache for
   * the next `acquire()`. Does nothing when no popup is open.
   */
  stopWaitingForPopup(): void {
    if (this.popupInProgress() === null) return;
    // Resolves the newest run; the runs it replaced were handed over to it, so they are answered too.
    this._handOver?.(Promise.resolve({ accessToken: '', expiresOn: 0 }));
    this._inFlight = null; // not `_drop()`: a token that is still valid stays
    this._generation++;
  }

  private async _acquireInteractive(
    interactive: () => Promise<InteractiveTokenResult>
  ): Promise<InteractiveTokenResult> {
    // Another acquisition may start between two waits; loop until none is in flight. The wait is
    // bounded: a button that never answers is worse than "busy, try again", and the click's user
    // activation lasts only a few seconds.
    const deadline = Date.now() + INTERACTIVE_WAIT_MS;
    while (this._inFlight && this._inner.popupInProgress?.() !== 'replaceable') {
      const left = deadline - Date.now();
      if (left > 0 && (await this._idleWithin(left))) continue;
      const popup = this._inner.popupInProgress?.();
      if (popup === null || popup === 'replaceable') break;
      return { accessToken: '', expiresOn: 0, failure: 'busy' };
    }
    if (this._cached && this._isFresh(this._cached)) return this._cached;
    // Nothing is in flight, yet a popup is open that MSAL lets no other replace (msal-browser 3/4, after
    // `stopWaitingForPopup`). Asking anyway would only make its sign-in count as superseded.
    if (this._inner.popupInProgress?.() === 'blocking') return { accessToken: '', expiresOn: 0, failure: 'busy' };

    const generation = this._generation;
    const handOver = this._inFlight ? this._handOver : null;
    const run = this._start(interactive);
    handOver?.(run);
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
   * Start an inner acquisition and make it the current one. The inner call runs on a microtask, so
   * `_inFlight` is already set when it settles, even if the strategy throws synchronously.
   */
  private _start(acquire: () => Promise<TokenResult>): Promise<TokenResult> {
    const run: Promise<TokenResult> = new Promise((resolve, reject) => {
      this._handOver = resolve; // the first resolve() wins: a late outcome of a replaced run changes nothing
      Promise.resolve()
        .then(acquire)
        .then(
          result => {
            if (this._inFlight === run) {
              this._cached = result.accessToken && this._isFresh(result) ? result : null;
              this._inFlight = null;
            }
            resolve(result);
          },
          err => {
            if (this._inFlight === run) this._inFlight = null;
            reject(err);
          }
        );
    });
    this._inFlight = run;
    return run;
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
