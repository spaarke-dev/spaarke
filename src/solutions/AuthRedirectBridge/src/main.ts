/**
 * sprk_authbridge.html — the MSAL redirect page for msal-browser 5.x pages inside Dataverse (#3691, ISS-066).
 *
 * From msal-browser 5.0.2 the popup and silent-iframe flows no longer read the child window's URL: the redirect page
 * must hand Entra's response to the waiting page itself, through MSAL's redirect bridge (BroadcastChannel). This page
 * runs only that and nothing else (no app, no navigation, no handleRedirectPromise). @spaarke/auth selects it for
 * msal-browser 5.x and later (src/client/shared/Spaarke.Auth/src/redirectPage.ts); 3.x/4.x pages use the passive
 * sprk_authredirect.html instead, because the bridge clears the hash those versions read.
 *
 * Keep this page's msal-browser at least as new as the newest 5.x any Spaarke page bundles.
 */
import { broadcastResponseToMainFrame } from '@azure/msal-browser/redirect-bridge';

broadcastResponseToMainFrame().catch((err: unknown) => {
  console.error('[sprk_authbridge] could not hand the sign-in response back:', err);
});
