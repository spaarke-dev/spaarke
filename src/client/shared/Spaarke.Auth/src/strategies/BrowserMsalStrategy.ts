import type { AccountInfo, AuthenticationResult, Configuration, PublicClientApplication } from '@azure/msal-browser';
import type { IAuthConfig, TokenResult } from '../types';
import type {
  AuthStrategy,
  AutomaticPopupHoldOptions,
  InteractiveSignInFailure,
  InteractiveTokenResult,
  PopupInProgress,
} from './AuthStrategy';
import { isDataverseHost, normalizeTenant, sameTenant, tenantFromAuthority } from '../tenant';
import { resolveRedirectUri } from '../redirectPage';
import {
  POPUP_CALLER_WAIT_MS,
  beforeMsal5,
  isMsal5OrLater,
  limitMsal5PopupLock,
  popupTimeoutOptions,
} from '../msalCompat';
import { dataverseUserObjectId, normalizeObjectId, peekDataverseUserObjectId } from '../dataverseUser';

/** How long a sign-in click waits for the Dataverse user lookup before treating the user as unverified. */
const CLICK_USER_LOOKUP_MS = 300;

/** Buffer (ms) before token expiry to consider it stale. Matches config.TOKEN_EXPIRY_BUFFER_MS. */
const EXPIRY_BUFFER_MS = 5 * 60 * 1000;

/**
 * Resolve a login hint for `ssoSilent`.
 *
 * AAD matches `loginHint` against the **UPN** (e.g. `user@tenant.onmicrosoft.com`)
 * of currently-signed-in accounts. Passing the user's display name (e.g. "Ralph
 * Schroeder") fails with AADSTS50058 → ssoSilent returns null → popup fires.
 *
 * Resolution order:
 *   1. `username` of the account chosen by `BrowserMsalStrategy._pickAccount`
 *      (UPN — authoritative when MSAL has any cached account; the account that
 *      matches the resolved tenant, not merely the first one cached — #1453)
 *   2. `Xrm.userSettings.userPrincipalName` via frame-walk (UPN per Dataverse SDK)
 *
 * If neither source yields a UPN, returns `undefined` — `ssoSilent` will then
 * try to resolve the user via the Entra session cookie alone. Returning a
 * non-UPN value (e.g. `userSettings.userName`, which is the display name in
 * most Dataverse contexts) would trigger AADSTS50058 and force a popup;
 * `undefined` is strictly better.
 *
 * NOTE on the pre-v2 bug: the original code in `MsalSilentStrategy` read
 * `userSettings.userName` as the hint, which is the display name. The first
 * v2 implementation (task 011) preserved a display-name fallback "for
 * compatibility with old hosts where userName happened to equal the UPN" —
 * but that fallback re-triggered the same AADSTS50058 in Code Page contexts
 * where `userPrincipalName` is undefined. Fix (task 011 post-mortem): the
 * fallback is removed entirely.
 */
function resolveLoginHint(account: AccountInfo | null): string | undefined {
  if (account?.username) {
    return account.username;
  }

  if (typeof window === 'undefined') return undefined;

  const frames: Window[] = [window];
  try {
    if (window.parent !== window) frames.push(window.parent);
  } catch {
    /* cross-origin */
  }
  try {
    if (window.top && window.top !== window) frames.push(window.top);
  } catch {
    /* cross-origin */
  }

  for (const frame of frames) {
    try {
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      const xrm = (frame as any).Xrm;
      const settings = xrm?.Utility?.getGlobalContext?.()?.userSettings;
      const upn = settings?.userPrincipalName;
      if (upn && typeof upn === 'string') return upn;
      // INTENTIONALLY NO fallback to userSettings.userName — see header comment.
    } catch {
      /* cross-origin */
    }
  }

  return undefined;
}

/**
 * Decode a JWT and return its expiry as a Unix-ms timestamp.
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

/** The `oid` claim of a JWT (base64url payload), lower-cased; `null` when absent or malformed. */
function tokenObjectId(jwt: string): string | null {
  try {
    const parts = jwt.split('.');
    if (parts.length !== 3) return null;
    const b64 = parts[1].replace(/-/g, '+').replace(/_/g, '/');
    const padded = b64 + '='.repeat((4 - (b64.length % 4)) % 4);
    const payload = JSON.parse(atob(padded)) as { oid?: unknown };
    return normalizeObjectId(payload.oid);
  } catch {
    return null;
  }
}

/** A cached account's object id in its tenant: the id token's `oid`, else MSAL's `localAccountId`. */
function accountObjectId(account: AccountInfo): string | null {
  return normalizeObjectId(account.idTokenClaims?.oid) ?? normalizeObjectId(account.localAccountId);
}

/** The outcome of `work`, or `undefined` when it takes longer than `ms`; `work` itself carries on. */
async function within<T>(work: Promise<T>, ms: number): Promise<T | undefined> {
  let timer: ReturnType<typeof setTimeout> | undefined;
  const limit = new Promise<undefined>(resolve => {
    timer = setTimeout(() => resolve(undefined), ms);
  });
  try {
    return await Promise.race([work, limit]);
  } finally {
    clearTimeout(timer);
  }
}

/**
 * BrowserMsalStrategy — token acquisition for browser-hosted Spaarke surfaces
 * (Dataverse PCFs + Code Pages) via MSAL.js.
 *
 * Resolution order on `acquire()`:
 *   1. `acquireTokenSilent` with a cached MSAL account (refresh-token-backed)
 *   2. `ssoSilent` with a UPN login hint (uses AAD session cookie)
 *   3. `acquireTokenPopup` (interactive — last resort, expected NOT to fire in steady state). Skipped with
 *      `requireSilentOnly`, inside Dataverse when the signed-in user cannot be read (#1656), during `holdAutomaticPopups()` (with `allowFirst`: only after the first one of this
 *      instance, or a sign-in click), and while a sign-in popup is still pending
 *
 * The cached account is chosen, not taken by position (#1453) — see _pickAccount.
 * A browser that also holds a home-tenant session (a B2B guest) would otherwise
 * retry the wrong account on every acquire and loop through popups; a browser
 * shared by two users of the same tenant would otherwise run silently as
 * whichever user signed in first.
 *
 * The returned token's `expiresOn` is the JWT `exp` claim (preferred) or MSAL's reported
 * `expiresOn` (fallback). Callers validate freshness against a 5-min buffer; if a token
 * acquisition somehow returns an already-stale token, an empty result is returned so
 * the caller can surface a diagnostic.
 *
 * Regression invariants (preserved by literal MSAL config lift from SpaarkeAuthProvider:44-68):
 *   - INV-1: cacheLocation 'localStorage'   — survives tab/browser close
 *   - INV-2: storeAuthStateInCookie true    — msal-browser 3/4 only; see the note in `_ensureInitialized`
 *   - INV-3: tenant-specific authority      — config.authority comes from resolveConfig(), which
 *            never yields a non-tenant authority inside a Dataverse host (#1453)
 *
 * v2 bug fix (vs. pre-v2 MsalSilentStrategy.resolveLoginHint):
 *   The pre-v2 code passed `Xrm.userSettings.userName` (display name) as loginHint,
 *   which AAD couldn't match (AADSTS50058) on tenants where userName != UPN. That bug
 *   was the proximate cause of popup-on-every-browser-startup. This impl uses the
 *   chosen account's `username` (always the UPN), then `userSettings.userPrincipalName`,
 *   and never the display-name `userName` field.
 */
export class BrowserMsalStrategy implements AuthStrategy {
  readonly name = 'browser-msal';

  private readonly _msalConfig: Configuration;
  private readonly _scope: string;
  private readonly _requireSilentOnly: boolean;
  /** Tenant of the authority; '' when the authority is not tenant-specific. */
  private readonly _tenant: string;
  /**
   * The account that last produced a token on THIS page (homeAccountId + tenantId).
   * In memory only: MSAL's persisted active account is deliberately not used,
   * because on a shared browser it would carry user A's choice over to user B.
   */
  private _pageAccount: { homeAccountId: string; tenantId: string } | null = null;
  /** After a sign-in as the wrong user: the next popup asks Entra for its account picker. */
  private _selectAccountNext = false;
  /** Counts sign-in clicks: an acquisition older than the latest click must not change this object's state. */
  private _clicks = 0;
  /** Sign-in popups MSAL is waiting for. More than one is possible: msal-browser 5 does not always cancel a replaced one. */
  private _openPopups = 0;
  /** Active `holdAutomaticPopups()` calls: above 0, acquire() opens no popup of its own. */
  private _popupHolds = 0;
  /** Active `holdAutomaticPopups({ allowFirst: true })` calls: above 0, acquire() opens no second popup of its own. */
  private _repeatPopupHolds = 0;
  /** acquire() has tried to open a popup of its own, or the user has clicked Sign in, whatever came of it. */
  private _automaticPopupUsed = false;
  /** The loaded msal-browser is 5.x or later (known once `_ensureInitialized` has run). */
  private _msal5 = false;
  private _instance: PublicClientApplication | null = null;
  /** The redirect URI MSAL uses, set only when the loaded msal-browser is 5.x (its logout popup needs the bridge page). */
  private _bridgeRedirectUri: string | null = null;
  private _initPromise: Promise<void> | null = null;

  constructor(config: Required<IAuthConfig>) {
    this._msalConfig = {
      auth: {
        clientId: config.clientId,
        authority: config.authority,
        redirectUri: config.redirectUri,
      },
      cache: {
        cacheLocation: 'localStorage', // INV-1 — MUST be localStorage
        // INV-2 (`storeAuthStateInCookie: true`) is added in _ensureInitialized, once the msal-browser major is known.
      },
      system: {
        loggerOptions: {
          logLevel: 3, // Warning
          piiLoggingEnabled: false,
        },
      },
    };
    this._scope = config.bffApiScope;
    this._requireSilentOnly = config.requireSilentOnly;
    this._tenant = tenantFromAuthority(config.authority) ?? normalizeTenant(config.tenantId) ?? '';
  }

  async acquire(): Promise<TokenResult> {
    // A sign-in click that arrives meanwhile replaces this run: its outcome is then ignored, and it must not open a popup.
    // Read before the first await, so a click during initialisation or the user lookup counts too.
    const clicks = this._clicks;
    const replaced = (): boolean => clicks !== this._clicks;
    const msal = await this._ensureInitialized();
    if (!msal) return { accessToken: '', expiresOn: 0 };

    const none: TokenResult = { accessToken: '', expiresOn: 0 };
    const scopes = [this._scope];
    // #1656: inside Dataverse, the signed-in user's Entra object id (null = unreadable -> fail closed).
    const expectedOid = await this._expectedUserOid();
    const account = this._pickAccount(msal, expectedOid);

    // 1. acquireTokenSilent — refresh-token-backed silent renewal
    try {
      console.info('[BrowserMsalStrategy] cached account:', account ? 'yes' : 'none', 'scope:', this._scope);
      if (account) {
        const result = await msal.acquireTokenSilent({ scopes, account });
        if (replaced()) return none;
        const token = this._accept(result, expectedOid);
        if (token) return token;
      }
    } catch (err) {
      console.warn('[BrowserMsalStrategy] acquireTokenSilent failed:', err);
    }

    // 2. ssoSilent with UPN hint. Inside Dataverse with the user's id unreadable (expectedOid
    //    === null) there is NO hint at all — not even Xrm's userPrincipalName: the call falls
    //    closed to the browser's own Entra session (ADR-028 A7, #1656).
    if (replaced()) return none;
    const loginHint = expectedOid === null ? undefined : resolveLoginHint(account);
    try {
      console.info('[BrowserMsalStrategy] ssoSilent', loginHint ? '(hint)' : '(no hint)');
      const result = await msal.ssoSilent({ scopes, loginHint });
      if (replaced()) return none;
      const token = this._accept(result, expectedOid);
      if (token) return token;
    } catch (err) {
      console.warn('[BrowserMsalStrategy] ssoSilent failed:', err);
    }

    // 3. acquireTokenPopup — last resort
    //
    // Suppressed when `requireSilentOnly` is set (e.g. by a popup/child host
    // like WorkspaceLayoutWizard that does not want to surface an involuntary
    // sign-in dialog every time its window opens with an empty MSAL cache).
    // Per spaarke-sso-binding INV-10 (popups only from a user action): a popup MUST only fire when the user explicitly
    // triggered an auth-dependent action. A wizard load is NOT explicit
    // user intent to authenticate.
    if (this._requireSilentOnly) {
      console.info(
        '[BrowserMsalStrategy] silent acquisition exhausted; acquireTokenPopup suppressed (requireSilentOnly=true)'
      );
      return none;
    }
    if (expectedOid === null) {
      // Whoever signs in in the popup could not be checked against the Dataverse user, so none opens (#1656), as for a
      // click. The failed read is retried after a short back-off, so a later acquire() can still get here with an id.
      console.warn(
        '[BrowserMsalStrategy] silent acquisition exhausted; the signed-in Dataverse user could not be read, so no popup opens (fails closed, #1656)'
      );
      return none;
    }
    if (replaced()) {
      console.info('[BrowserMsalStrategy] silent acquisition exhausted; a sign-in click has already opened a popup');
      return none;
    }
    if (this._popupHolds > 0) {
      console.info('[BrowserMsalStrategy] silent acquisition exhausted; the popup is left to the sign-in click');
      return none;
    }
    if (this._repeatPopupHolds > 0 && this._automaticPopupUsed) {
      console.info(
        '[BrowserMsalStrategy] silent acquisition exhausted; after one automatic popup or a click, the next popup needs a click'
      );
      return none;
    }
    if (this._openPopups > 0) {
      // It may still be in use, and MSAL refuses a second one only while it holds its lock (`limitMsal5PopupLock`). The silent steps above have run, so a sign-in completed in that
      // popup (or in another tab) has been picked up by now if there was one.
      console.info('[BrowserMsalStrategy] silent acquisition exhausted; an earlier sign-in popup is still pending');
      return none;
    }

    try {
      console.warn('[BrowserMsalStrategy] falling back to acquireTokenPopup (regression in steady state)');
      this._automaticPopupUsed = true;
      const popup = this._acquireByPopup(msal, { scopes, loginHint });
      // msal-browser 5 may be waiting for a window the user has closed, so its callers wait for a limited time. The popup
      // keeps MSAL's own, longer limit (MFA can take minutes); meanwhile later calls fail right after their silent steps,
      // and a click still replaces it (`popupInProgress`).
      const result = this._msal5 ? await within(popup, POPUP_CALLER_WAIT_MS) : await popup;
      if (result === undefined) {
        console.warn('[BrowserMsalStrategy] the sign-in popup has not answered; no longer waiting for it');
        // A late sign-in is in MSAL's cache; remembering its account lets the next acquire() use it silently.
        popup.then(
          late => {
            if (!replaced()) this._accept(late, expectedOid);
          },
          err => console.warn('[BrowserMsalStrategy] the unanswered sign-in popup ended:', err)
        );
        return none;
      }
      if (replaced()) {
        console.info('[BrowserMsalStrategy] popup result ignored: a sign-in click has replaced it');
        return none;
      }
      const token = this._accept(result, expectedOid);
      if (token) return token;
    } catch (err) {
      console.warn('[BrowserMsalStrategy] acquireTokenPopup failed:', err);
    }

    return none;
  }

  /**
   * User-initiated sign-in (#4110): `acquireTokenPopup` straight away, skipping the silent
   * steps. `acquire()` ends in the same popup, but it runs from a page-load probe, not a
   * click, so a browser blocks it; this one runs inside the caller's click handler.
   *
   * Same MSAL instance, scope, account choice, `loginHint` rule and `_accept` check (#1656 — a
   * token for anyone but the signed-in Dataverse user is discarded) as `acquire()`. Ignores
   * `requireSilentOnly`: the user asked for it.
   *
   * Fails closed inside Dataverse: when the signed-in user's Entra object id cannot be read,
   * nothing can be checked, so NO popup opens and the failure is 'user_unverified' (ADR-028 A7,
   * #1656; accepting any account here would also loop: the reload finds no account for an
   * unreadable id and asks again). A signed-in user who signs in as someone else gets
   * 'account_mismatch': that account is removed from MSAL's cache, and the next attempt asks
   * Entra to show the account picker so they can choose another.
   *
   * User activation: everything before the popup is already settled after a failed `acquire()`
   * (MSAL initialised; the Dataverse user id read), so the click's user activation is still
   * valid when the popup opens. The Dataverse lookup is never started or awaited for long here
   * (see `_expectedUserOidForClick`).
   *
   * Taking over (msal-browser 5): MSAL 5 does not notice a closed popup and holds its
   * `interaction_in_progress` lock until the popup times out, so the click passes
   * `overrideInteractionInProgress`. MSAL then drops the lock and usually rejects the older call, but
   * not always (it tracks one waiting popup or iframe, and cancels it only while the lock is there), so an older call that ends
   * after a newer click is ignored here: it sets no page account, and does not ask for the account
   * picker. msal-browser 3/4 have no such option and need none: they report a closed popup at once.
   */
  async acquireInteractive(): Promise<InteractiveTokenResult> {
    const failed = (failure: InteractiveSignInFailure): InteractiveTokenResult => ({
      accessToken: '',
      expiresOn: 0,
      failure,
    });

    const click = ++this._clicks;
    // Before the first await. If this sign-in fails, a popup that then opened by itself would block the next click
    // (msal-browser 3/4). A click that InMemoryCache answers 'busy' never gets here, but then a popup is already open,
    // so this is set already.
    this._automaticPopupUsed = true;
    const msal = await this._ensureInitialized();
    if (!msal) return failed('failed');

    const expectedOid = await this._expectedUserOidForClick();
    if (expectedOid === null) {
      console.warn(
        '[BrowserMsalStrategy] the signed-in Dataverse user could not be read; no sign-in popup opened (fails closed, #1656)'
      );
      return failed('user_unverified');
    }
    if (click !== this._clicks) return failed('failed'); // a newer click got here first: one popup, not two
    const account = this._pickAccount(msal, expectedOid);
    const loginHint = resolveLoginHint(account);
    const request = {
      scopes: [this._scope],
      loginHint,
      ...(this._selectAccountNext ? { prompt: 'select_account' } : {}),
      ...(this._msal5 ? { overrideInteractionInProgress: true } : {}),
    };

    try {
      console.info('[BrowserMsalStrategy] user-initiated sign-in: acquireTokenPopup');
      const result = await this._acquireByPopup(msal, request);
      const superseded = click !== this._clicks;
      const token = superseded ? null : this._accept(result, expectedOid);
      if (token) {
        this._selectAccountNext = false;
        return token;
      }
      // Drop the account only when the account itself is provably someone else: a token
      // without a readable oid must never cost the right user their cached account.
      if (
        result?.accessToken &&
        expectedOid &&
        tokenObjectId(result.accessToken) !== expectedOid &&
        result.account &&
        accountObjectId(result.account) !== null &&
        accountObjectId(result.account) !== expectedOid
      ) {
        await this._dropWrongAccount(msal, result.account);
        if (superseded) return failed('failed');
        this._selectAccountNext = true;
        return failed('account_mismatch');
      }
      if (superseded) {
        console.info('[BrowserMsalStrategy] sign-in result ignored: a newer sign-in click has replaced it');
      }
    } catch (err) {
      console.warn('[BrowserMsalStrategy] user-initiated acquireTokenPopup failed:', err);
    }
    return failed('failed');
  }

  /** The popup MSAL is waiting for, if any; msal-browser 5 lets a click replace it (AuthStrategy.popupInProgress). */
  popupInProgress(): PopupInProgress | null {
    if (this._openPopups === 0) return null;
    return this._msal5 ? 'replaceable' : 'blocking';
  }

  /** See AuthStrategy.holdAutomaticPopups. */
  holdAutomaticPopups(options?: AutomaticPopupHoldOptions): () => void {
    const holds = options?.allowFirst ? '_repeatPopupHolds' : '_popupHolds';
    this[holds]++;
    let held = true;
    return () => {
      if (held) this[holds]--;
      held = false;
    };
  }

  /** `acquireTokenPopup`, counted in `_openPopups` while it runs. */
  private async _acquireByPopup(
    msal: PublicClientApplication,
    request: Parameters<PublicClientApplication['acquireTokenPopup']>[0]
  ): Promise<AuthenticationResult> {
    this._openPopups++;
    const endLockLimit = this._msal5 ? limitMsal5PopupLock('overrideInteractionInProgress' in request) : undefined;
    try {
      return await msal.acquireTokenPopup(request);
    } finally {
      endLockLimit?.();
      this._openPopups--;
    }
  }

  /** Remove another user's account (and its tokens) that a sign-in just cached, so it is never reused. */
  private async _dropWrongAccount(
    msal: PublicClientApplication,
    account: AccountInfo | null | undefined
  ): Promise<void> {
    if (!account) return;
    try {
      await msal.clearCache({ account });
    } catch (err) {
      console.warn('[BrowserMsalStrategy] could not remove the mismatched account from the MSAL cache:', err);
    }
  }

  /**
   * The signed-in Dataverse user's id for a sign-in CLICK (#4110). The popup must open while the
   * click's user activation lasts (a few seconds), but a fresh lookup can take 2 x 8 s, and a
   * failed one is retried after a minute. So: use the answer already settled; otherwise give the
   * lookup (a running one, or the retry) about 300 ms and, if it is still unknown, answer `null`
   * (unverified: no popup). `undefined` outside a Dataverse host.
   */
  private async _expectedUserOidForClick(): Promise<string | null | undefined> {
    const peek = peekDataverseUserObjectId();
    if (peek === undefined) return undefined;
    if (peek.settled && peek.oid !== null) return peek.oid;
    const lookup = dataverseUserObjectId();
    if (lookup === undefined) return undefined;
    let timer: ReturnType<typeof setTimeout> | undefined;
    const quick = new Promise<null>(resolve => {
      timer = setTimeout(() => resolve(null), CLICK_USER_LOOKUP_MS);
    });
    try {
      return await Promise.race([lookup, quick]);
    } finally {
      clearTimeout(timer);
    }
  }

  clearCache(): void {
    if (!this._instance) return;
    // MSAL v3: clearCache() clears the entire cache for this PCA instance
    // (accounts, tokens, telemetry). Fire-and-forget — logout is the primary caller
    // and doesn't need to await per-account cleanup.
    void this._instance.clearCache().catch(err => {
      console.warn('[BrowserMsalStrategy] clearCache failed:', err);
    });
  }

  /**
   * MSAL logout via popup. Clears the refresh token from `localStorage` AND ends
   * the Entra session (kills the session cookie). After this resolves, neither
   * `acquireTokenSilent` nor `ssoSilent` will succeed until the user re-auths.
   *
   * Popup-blocking fallback: if `logoutPopup` throws (browser blocked the popup,
   * or no foreground window), at least call `clearCache()` so local MSAL state
   * matches the user-intended logout. The Entra session may remain alive in this
   * degraded path; the user's next interactive login resyncs everything.
   *
   * msal-browser 5: resolves after POPUP_CALLER_WAIT_MS at the latest. MSAL clears its cache before it opens the popup, so
   * the page is signed out by then; the popup stays open and the user can still finish signing out in it.
   */
  async logout(): Promise<void> {
    const msal = await this._ensureInitialized();
    if (!msal) return;

    const account = this._pickAccount(msal, await this._expectedUserOid()) ?? undefined;
    const signOut = this._signOutByPopup(msal, account);
    if (this._msal5) await within(signOut, POPUP_CALLER_WAIT_MS);
    else await signOut;
  }

  private async _signOutByPopup(msal: PublicClientApplication, account: AccountInfo | undefined): Promise<void> {
    const endLockLimit = this._msal5 ? limitMsal5PopupLock(false) : undefined;
    try {
      // msal-browser 5: the popup ends on the post-logout page, which has to be the redirect bridge page; the default is
      // the current page, i.e. the whole app loaded again in the popup. What MSAL does with it depends on the version:
      //   - later 5.x (checked on 5.31.1) sends a `state` with the sign-out request, waits for the bridge page to report
      //     it back, and the bridge page closes the popup. A popup the user closed is not noticed: hence the limit above;
      //   - 5.6.2 sends no `state`, so it does not wait at all: logoutPopup() resolves as soon as the popup is open. The
      //     popup ends on the bridge page, which has nothing to report and stays blank until the user closes it.
      // msal-browser 3/4 get no extra argument, as before.
      await msal.logoutPopup(
        this._bridgeRedirectUri ? { account, postLogoutRedirectUri: this._bridgeRedirectUri } : { account }
      );
    } catch (err) {
      console.warn(
        '[BrowserMsalStrategy] logoutPopup failed; falling back to clearCache. Entra session may persist.',
        err
      );
      try {
        await msal.clearCache();
      } catch {
        /* best-effort */
      }
    } finally {
      endLockLimit?.();
    }
  }

  /** Expose the underlying MSAL instance so SpaarkeAuthProvider can resolve tenant ID from accounts. */
  getMsalInstance(): PublicClientApplication | null {
    return this._instance;
  }

  /**
   * Choose the cached account for silent acquisition and the login hint (#1453):
   *   1. the account that already produced a token on this page, if still cached;
   *   2. the only cached account in the resolved tenant (or, when none is in the
   *      tenant, the only cached account at all — a guest's home account can
   *      still be redeemed silently for the tenant);
   *   3. otherwise `null`: with several candidates the library cannot tell which
   *      is the signed-in user (Xrm exposes no UPN or Entra object id —
   *      `userSettings` has only the systemuser id and display name), so step 2
   *      of acquire() lets ssoSilent use the browser's own Entra session instead.
   * Outside a tenant authority (the degraded /organizations fallback) the first
   * cached account is used, as before.
   *
   * Inside a Dataverse host (#1656) none of the above applies: `expectedOid` is the
   * signed-in Dataverse user's Entra object id, and the ONLY usable account is the
   * in-tenant one whose `oid` is that id. A lone cached account of anyone else —
   * another user of a shared workstation, or the user's own home-tenant account —
   * is never used, and its UPN is never the hint. `expectedOid === null` (the id
   * could not be read) uses no cached account: ssoSilent then runs with no hint on
   * the browser's own Entra session, and `_accept` checks nothing it cannot know.
   */
  private _pickAccount(msal: PublicClientApplication, expectedOid: string | null | undefined): AccountInfo | null {
    const accounts = msal.getAllAccounts();
    if (expectedOid !== undefined) {
      if (!expectedOid) return null;
      return (
        accounts.find(
          a => accountObjectId(a) === expectedOid && (!this._tenant || sameTenant(a.tenantId, this._tenant))
        ) ?? null
      );
    }
    const page = this._pageAccount;
    if (page) {
      const same = accounts.find(a => a.homeAccountId === page.homeAccountId && sameTenant(a.tenantId, page.tenantId));
      if (same) return same;
    }
    if (!this._tenant) return accounts[0] ?? null;

    const inTenant = accounts.filter(a => sameTenant(a.tenantId, this._tenant));
    const candidates = inTenant.length > 0 ? inTenant : accounts;
    return candidates.length === 1 ? candidates[0] : null;
  }

  /**
   * The signed-in Dataverse user's Entra object id (#1656): `undefined` outside a
   * Dataverse host, `null` when it could not be read. Read once per page.
   */
  private async _expectedUserOid(): Promise<string | null | undefined> {
    const pending = dataverseUserObjectId();
    return pending === undefined ? undefined : await pending;
  }

  /**
   * Validate a result and, when it is usable, remember its account for this page.
   * Inside a Dataverse host a token for anyone but the signed-in Dataverse user is
   * discarded (#1656) — e.g. a no-hint ssoSilent answered by another Entra session.
   */
  private _accept(result: AuthenticationResult | null, expectedOid: string | null | undefined): TokenResult | null {
    const token = this._validate(result);
    if (token && expectedOid && tokenObjectId(token.accessToken) !== expectedOid) {
      console.error(
        '[BrowserMsalStrategy] token is for a different user than the signed-in Dataverse user; discarded (#1656)'
      );
      return null;
    }
    if (token && result?.account?.homeAccountId) {
      this._pageAccount = { homeAccountId: result.account.homeAccountId, tenantId: result.account.tenantId };
    }
    return token;
  }

  /**
   * Validate an MSAL AuthenticationResult: prefer the JWT `exp` claim (canonical),
   * fall back to MSAL's reported `expiresOn`. Reject if no access token, or if the
   * token is already within the 5-min expiry buffer.
   */
  private _validate(result: AuthenticationResult | null): TokenResult | null {
    if (!result?.accessToken) return null;
    const expFromJwt = decodeJwtExpMs(result.accessToken);
    const expFromMsal = result.expiresOn?.getTime() ?? 0;
    const expiresOn = expFromJwt || expFromMsal;
    if (!expiresOn) return null;
    if (expiresOn - Date.now() < EXPIRY_BUFFER_MS) {
      // ERROR (not WARN): MSAL handed us a token that's structurally near
      // its `exp` claim. This usually signals a real refresh-logic problem
      // upstream (cached refresh token is stale; clock skew; etc.) and the
      // operator should see it in Application Insights.
      console.error(
        '[BrowserMsalStrategy] acquired token already within expiry buffer; rejecting and falling through',
        { msToExpiry: expiresOn - Date.now(), bufferMs: EXPIRY_BUFFER_MS }
      );
      return null;
    }
    return { accessToken: result.accessToken, expiresOn };
  }

  private async _ensureInitialized(): Promise<PublicClientApplication | null> {
    if (this._instance) return this._instance;

    if (!this._initPromise) {
      this._initPromise = (async () => {
        try {
          // Dynamic import keeps MSAL out of the bundle if a non-browser strategy is used
          const msalModule = await import('@azure/msal-browser');
          const PCA = msalModule.PublicClientApplication;
          // #3691: inside Dataverse the org root is not a usable redirect page (it navigates and drops the response);
          // use the redirect page for the msal-browser major version this bundle carries.
          const configuredRedirect = this._msalConfig.auth.redirectUri ?? '';
          const redirectUri = resolveRedirectUri(
            configuredRedirect,
            (msalModule as { version?: unknown }).version,
            isDataverseHost(),
            typeof window !== 'undefined' ? window.location.origin : ''
          );
          if (redirectUri !== configuredRedirect) {
            console.info('[BrowserMsalStrategy] redirect page:', redirectUri);
          }
          // INV-2 — `storeAuthStateInCookie: true` MUST stay on msal-browser 3 and 4 (pinned in spaarke-sso-binding.md).
          // Per the MSAL docs it keeps the auth request state in cookies as well; it does not by itself make ssoSilent
          // succeed (that depends on the tenant-specific authority, INV-3). msal-browser 5 removed the option (its type
          // rejects it and it is ignored at runtime), so it is passed only to the majors that honour it.
          const msalVersion = (msalModule as { version?: unknown }).version;
          const cache = { ...this._msalConfig.cache, ...beforeMsal5(msalVersion, { storeAuthStateInCookie: true }) };
          this._msal5 = isMsal5OrLater(msalVersion);
          this._bridgeRedirectUri = this._msal5 && redirectUri ? redirectUri : null;
          const instance = new PCA({
            ...this._msalConfig,
            cache,
            auth: { ...this._msalConfig.auth, redirectUri },
            // Covers every popup this instance opens: acquire()'s last resort, acquireInteractive() and logout (#4088).
            system: { ...this._msalConfig.system, ...popupTimeoutOptions(msalVersion) },
          });
          await instance.initialize();
          // handleRedirectPromise() can reject without the instance being unusable: with the
          // auth state kept in cookies, a leftover `msal.interaction.status` lock (a popup that
          // was still open when the page reloaded, or one in another tab) makes it throw
          // `no_token_request_cache_error`, and MSAL has already reset the lock by then. Losing
          // the whole instance for this page load would leave every later acquisition, including
          // the sign-in click, with nothing to run on (#4110).
          try {
            await instance.handleRedirectPromise();
          } catch (err) {
            console.warn('[BrowserMsalStrategy] handleRedirectPromise failed; continuing with the instance:', err);
          }
          this._instance = instance;
        } catch (err) {
          console.warn('[BrowserMsalStrategy] MSAL initialization failed:', err);
          this._instance = null;
          // Allow a later call to try again instead of caching this failure for the page load.
          this._initPromise = null;
        }
      })();
    }

    await this._initPromise;
    return this._instance;
  }
}
