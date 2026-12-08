/**
 * The MSAL redirect page inside a Dataverse host (#3691, ISS-066).
 *
 * MSAL's popup and silent-iframe flows (`acquireTokenPopup`, `ssoSilent`) send Entra's response back to `redirectUri` and
 * read it there. Inside Dataverse the library used to default `redirectUri` to the org root, and Dynamics answers the org
 * root by navigating to the app landing page (`/main.aspx?...`), which drops the URL fragment that carries the response:
 * MSAL 3.x/4.x then fail with `monitor_window_timeout`, and a cold start (no cached account) cannot sign in silently.
 * Microsoft's guidance is a page that does not navigate and does not run the app ("set the redirectUri to a blank page"),
 * and from msal-browser 5.0.2 that page must run MSAL's redirect bridge (`broadcastResponseToMainFrame`) — 5.x no longer
 * reads the child window's URL, so a passive page times out (`timed_out`). A page that does both is unsafe (the bridge
 * clears the hash before 3.x/4.x can read it), so there are two pages, chosen by the msal-browser major version the
 * consumer bundles:
 *
 *   - 3.x / 4.x → `sprk_authredirect.html`: an empty page; MSAL reads the hash from it.
 *   - 5.x and later → `sprk_authbridge.html`: runs only the redirect bridge (built from `src/solutions/AuthRedirectBridge`).
 *
 * Both are Dataverse web resources, so they are same-origin with every page and control that signs in, and both are
 * registered as SPA redirect URIs on the BFF app registration (provisioning H3) next to the origin.
 *
 * Only the DEFAULT is replaced: a caller that passed a redirectUri with a path keeps it. The bare org origin (what the
 * library defaulted to, and what two callers passed explicitly) is the value this replaces.
 *
 * @module redirectPage
 */

/** The passive redirect page for msal-browser 3.x and 4.x. */
export const PASSIVE_REDIRECT_WEB_RESOURCE = 'sprk_authredirect.html';

/** The redirect-bridge page for msal-browser 5.x and later. */
export const BRIDGE_REDIRECT_WEB_RESOURCE = 'sprk_authbridge.html';

/** The major version of an msal-browser `version` string ("5.12.0" → 5); `null` when it cannot be read. */
export function msalMajorVersion(version: unknown): number | null {
  if (typeof version !== 'string') return null;
  const match = /^\s*(\d+)\./.exec(version);
  if (!match) return null;
  const major = Number(match[1]);
  return Number.isFinite(major) ? major : null;
}

/** The web resource that serves as the redirect page for this msal-browser version. An unreadable version is treated
 * as 5.x (the bridge): every msal-browser that exports no readable version is either too old to be bundled here or new. */
export function redirectWebResourceFor(msalVersion: unknown): string {
  const major = msalMajorVersion(msalVersion);
  return major !== null && major < 5 ? PASSIVE_REDIRECT_WEB_RESOURCE : BRIDGE_REDIRECT_WEB_RESOURCE;
}

/**
 * The redirectUri MSAL should use.
 *
 * Returns `configured` unchanged unless ALL hold: the library runs inside a Dataverse host, `configured` parses as an
 * absolute URL on this window's origin, and it is the bare origin (path `/` or empty, no query, no fragment). Then it
 * returns `{origin}/WebResources/{page}` for the msal-browser version.
 */
export function resolveRedirectUri(
  configured: string,
  msalVersion: unknown,
  inDataverseHost: boolean,
  windowOrigin: string
): string {
  if (!inDataverseHost || !configured || !windowOrigin) return configured;
  let url: URL;
  try {
    url = new URL(configured);
  } catch {
    return configured;
  }
  if (url.origin.toLowerCase() !== windowOrigin.toLowerCase()) return configured;
  if ((url.pathname !== '/' && url.pathname !== '') || url.search || url.hash) return configured;
  return `${url.origin}/WebResources/${redirectWebResourceFor(msalVersion)}`;
}
