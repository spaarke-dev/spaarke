import type { TokenResult } from '../types';

/**
 * Why a user-initiated sign-in produced no token (see AuthStrategy.acquireInteractive):
 *   - 'unsupported'      the strategy has no interactive path (it does not define
 *                        `acquireInteractive`);
 *   - 'account_mismatch' the user signed in as someone other than the signed-in Dataverse
 *                        user (#1656) — the token was discarded;
 *   - 'user_unverified'  the signed-in Dataverse user could not be read, so no account can be
 *                        checked: no popup was opened (fail closed, #1656);
 *   - 'busy'             another acquisition was still running after a short wait and could not be
 *                        replaced (e.g. a sign-in popup that msal-browser 3/4 holds open);
 *   - 'failed'           the popup was blocked, closed, or MSAL reported an error.
 */
export type InteractiveSignInFailure = 'unsupported' | 'account_mismatch' | 'user_unverified' | 'busy' | 'failed';

/** What `SpaarkeAuthProvider.signInInteractive()` resolves with. `failure` is set only when `ok` is false. */
export interface SignInResult {
  ok: boolean;
  failure?: InteractiveSignInFailure;
}

/** A `TokenResult` from a user-initiated sign-in. `failure` is set only when no token was produced. */
export interface InteractiveTokenResult extends TokenResult {
  failure?: InteractiveSignInFailure;
}

/**
 * A sign-in popup MSAL is waiting for (see AuthStrategy.popupInProgress):
 *   - 'replaceable'  a new click may open another popup now. msal-browser 5 does not notice a closed
 *                    popup, so it may be waiting for a window that is long gone;
 *   - 'blocking'     MSAL refuses a second popup. msal-browser 3/4 report a closed popup at once, so
 *                    this window is still open.
 */
export type PopupInProgress = 'replaceable' | 'blocking';

/** Options of `holdAutomaticPopups` (see AuthStrategy). */
export interface AutomaticPopupHoldOptions {
  /**
   * Still let `acquire()` open its popup when none has opened on this page yet, by itself or from a click. Default: hold
   * back every one.
   */
  allowFirst?: boolean;
}

/**
 * AuthStrategy — pluggable token acquisition interface (v2 architecture).
 *
 * Each Spaarke surface picks the strategy that matches its host environment:
 *   - BrowserMsalStrategy  → Dataverse PCFs + Code Pages (MSAL.js + localStorage)
 *   - OfficeNaaStrategy    → Outlook + Word Add-ins (Office NAA, added in task 080)
 *
 * SpaarkeAuthProvider is strategy-agnostic; it composes a cache layer in front of
 * whichever strategy is passed in. This replaces the pre-v2 6-strategy cascade
 * (Cache → SessionStorage → Bridge → Xrm → MsalSilent → MsalPopup) with a clean
 * single-strategy delegation.
 */
export interface AuthStrategy {
  /** Identifier for diagnostic logging (e.g. 'browser-msal', 'office-naa'). */
  readonly name: string;

  /**
   * Acquire a fresh access token. Implementations are responsible for their own
   * silent / fallback logic (e.g. acquireTokenSilent → ssoSilent → popup).
   *
   * MUST return a token whose `expiresOn` is in the future. Strategies that cannot
   * acquire a token return `{ accessToken: '', expiresOn: 0 }` rather than throwing,
   * so the caller can log a uniform "all acquisition exhausted" diagnostic.
   */
  acquire(): Promise<TokenResult>;

  /**
   * OPTIONAL. User-initiated sign-in: run the interactive (popup) flow NOW, skipping the silent
   * steps of `acquire()`. The caller MUST invoke it from a user gesture (a click handler) —
   * browsers block a popup that no gesture asked for, which is exactly why `acquire()`'s own
   * last-resort popup cannot rescue a page whose silent sign-in failed (spaarke-sso-binding INV-10:
   * popups only from a user action; #4110).
   *
   * BrowserMsalStrategy opens the popup at once. A strategy may try silent steps first:
   * OfficeNaaStrategy asks silently with `forceRefresh` and only then opens its popup. Same
   * account rules as `acquire()` (a token for anyone but the signed-in Dataverse user is
   * discarded, #1656). Ignores `requireSilentOnly`: the user asked for it. Never throws: returns
   * `{ accessToken: '', expiresOn: 0, failure }` when no token was produced (a plain
   * `TokenResult` with no token also counts, as 'failed'). A strategy without an interactive
   * path leaves this undefined.
   */
  acquireInteractive?(): Promise<InteractiveTokenResult>;

  /**
   * OPTIONAL. The sign-in popup the running `acquire()` or `acquireInteractive()` is waiting for, or
   * `null` when none is open. InMemoryCache asks when a click arrives while an acquisition is running:
   * on 'replaceable' it calls `acquireInteractive()` again at once; on `null` (silent steps are running)
   * it does so after a short wait. The strategy must then discard the replaced acquisition's late
   * outcome (no change to its account state, no token), and that acquisition must not open a popup of
   * its own any more. A strategy that leaves this undefined is never asked to replace anything.
   */
  popupInProgress?(): PopupInProgress | null;

  /**
   * OPTIONAL. Until the returned function is called, `acquire()` must not open its own last-resort popup:
   *   - by default none at all: a sign-in click is waiting or running (InMemoryCache), and a popup opened now would spend
   *     the click's user activation;
   *   - with `allowFirst`, none but the first: the host shows a Sign in button. Where the browser allows pop-ups, one
   *     window may still open and save the user the click; repeated ones would be in the click's way. An attempt counts
   *     as soon as it is made, whatever comes of it, and also when no hold was active then. So does a call of
   *     `acquireInteractive()`: the user has clicked, so a window opened after that would save nothing.
   * Silent steps, `acquireInteractive()` and a popup that is already open are not affected. Holds add up, and the stricter
   * one wins; releasing one twice changes nothing.
   */
  holdAutomaticPopups?(options?: AutomaticPopupHoldOptions): () => void;

  /** Clear any strategy-local cached state (used on logout / 401 retry). */
  clearCache(): void;

  /**
   * Sign the user out at the identity-provider layer.
   *
   * BrowserMsalStrategy: `MSAL.logoutPopup` — clears the refresh token from
   * `localStorage` AND ends the Entra session (kills the session cookie). After
   * this completes, both `acquireTokenSilent` and `ssoSilent` will fail until
   * the user re-authenticates.
   *
   * OfficeNaaStrategy: `MSAL.logoutPopup` routed through the Office NAA broker
   * (under NAA) or as a real popup (under fallback PCA). Same fallback to
   * `clearCache()` as BrowserMsalStrategy if logoutPopup throws.
   *
   * Implementations should swallow non-fatal errors and at minimum cascade to
   * `clearCache()` so the local cache state matches the user-intended outcome.
   */
  logout(): Promise<void>;
}
