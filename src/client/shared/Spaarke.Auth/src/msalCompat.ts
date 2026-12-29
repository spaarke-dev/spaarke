/**
 * msal-browser major-version compatibility: one source tree for MSAL 3.30, 4.28+ and 5.x (#3891).
 *
 * `@spaarke/auth` is built into consumers that resolve different msal-browser majors, so the code cannot assume one
 * option shape. MSAL 5 removed several config options that MSAL 3 and 4 still honour (`storeAuthStateInCookie`,
 * `supportsNestedAppAuth`, `navigateToLoginRequestUrl`), and its types reject them (TS2353). Rather than drop them,
 * the strategies read the `version` that msal-browser exports and add the legacy options only when the loaded major
 * is older than 5.
 *
 * An UNREADABLE version counts as "not 5": the legacy options are then passed, which MSAL 5 ignores at runtime, while
 * leaving them out would silently change MSAL 3/4 behaviour. (`redirectPage.redirectWebResourceFor` takes the opposite
 * default for the same reason: its failure mode is a missing redirect page.)
 *
 * @module msalCompat
 */

import { msalMajorVersion } from './redirectPage';

/** True only when `version` (msal-browser's exported `version`) is readable and its major is 5 or later. */
export function isMsal5OrLater(version: unknown): boolean {
  const major = msalMajorVersion(version);
  return major !== null && major >= 5;
}

/**
 * `options` when the loaded msal-browser is older than 5, else `{}`. Spread it into a config object:
 * `cache: { cacheLocation: 'localStorage', ...beforeMsal5(version, { storeAuthStateInCookie: true }) }`.
 * A spread is not excess-property checked, so the same line type-checks against every major's `Configuration`.
 */
export function beforeMsal5<T extends object>(version: unknown, options: T): T | Record<string, never> {
  return isMsal5OrLater(version) ? {} : options;
}

/**
 * How long msal-browser 5 waits for a sign-in or sign-out popup to report back, in ms (#4088).
 *
 * MSAL 5 starts this clock when the popup opens, however far the user has got, and its default of 60 s is too short for
 * MFA, a password reset or an account picker. The cost of a longer wait: MSAL 5 does not notice a popup the user closed
 * (Entra may sever the window link, so `closed` says nothing), so a closed popup is reported only when this runs out, and
 * MSAL refuses every other popup in the page until then (other pages in the tab: `limitMsal5PopupLock`). What that means for
 * a waiting page (`BrowserMsalStrategy`):
 *   - a popup from a click is waited for the whole time; another click replaces it at once;
 *   - `acquire()`'s own popup and the sign-out popup keep this limit too, but the page waits for them only for
 *     `POPUP_CALLER_WAIT_MS`.
 */
export const POPUP_BRIDGE_TIMEOUT_MS = 5 * 60 * 1000;

/**
 * msal-browser 5 only: how long the page waits for a popup that no sign-in click opened, in ms. A closed one would
 * otherwise keep every request, or `logout()`, pending for `POPUP_BRIDGE_TIMEOUT_MS` on pages with no Sign in button. The
 * window itself is not cut short: whoever is still using it can finish. msal-browser 3 and 4 need no such limit, because
 * they report a closed popup at once.
 */
export const POPUP_CALLER_WAIT_MS = 60 * 1000;

/**
 * The `system` option that sets the popup wait on msal-browser 5 (`system.popupBridgeTimeout`, present in every stable
 * 5.x), else `{}`: msal-browser 3 and 4 have no such option and no clock while the popup is on the sign-in page.
 * It does not touch `iframeBridgeTimeout`, so silent sign-in still fails as fast as before.
 */
export function popupTimeoutOptions(version: unknown): { popupBridgeTimeout?: number } {
  return isMsal5OrLater(version) ? { popupBridgeTimeout: POPUP_BRIDGE_TIMEOUT_MS } : {};
}

/** msal-browser's "a sign-in is in progress" lock: one per browser tab, shared by every page, client id and major. */
const INTERACTION_LOCK_KEY = 'msal.interaction.status';

/**
 * msal-browser 5 only: call right before opening a popup, and the returned function once that popup has ended. It limits
 * how long the popup keeps every OTHER page in the tab from opening one.
 *
 * MSAL 5 holds its lock until the popup reports back or `POPUP_BRIDGE_TIMEOUT_MS` runs out, even when the user closed the
 * popup, and for good when the page itself is closed first (a dialog, a side pane). Pages on msal-browser 2 to 4 have no
 * way past that lock. So it is dropped after `POPUP_CALLER_WAIT_MS` (MSAL's own default limit), and when the page goes.
 *
 * The popup does not need the lock: MSAL 5 listens for it on a channel of its own, so a slow sign-in still completes. This
 * page opens no second popup by itself meanwhile (`BrowserMsalStrategy._openPopups`).
 *
 * `takesOver`: this popup replaces an earlier one's lock (`overrideInteractionInProgress`), which ends the earlier limits.
 * MSAL can leave a replaced popup pending; its limit would later drop a lock that by then belongs to another page.
 */
export function limitMsal5PopupLock(takesOver: boolean): () => void {
  if (takesOver) lockLimits.forEach(stopOlder => stopOlder());
  const stop = (): void => {
    clearTimeout(timer);
    window.removeEventListener('pagehide', release);
    lockLimits.delete(stop);
  };
  const release = (): void => {
    stop();
    try {
      sessionStorage.removeItem(INTERACTION_LOCK_KEY);
    } catch {
      // Storage is blocked: then MSAL has no lock there either.
    }
  };
  const timer = setTimeout(release, POPUP_CALLER_WAIT_MS);
  window.addEventListener('pagehide', release);
  lockLimits.add(stop);
  return stop;
}

/** The limits still running on this page. */
const lockLimits = new Set<() => void>();
