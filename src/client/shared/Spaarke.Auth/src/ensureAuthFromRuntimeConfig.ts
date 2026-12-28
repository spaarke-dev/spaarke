/**
 * ensureAuthFromRuntimeConfig.ts
 *
 * Lazy auth bootstrap for hosts that call the BFF only on an occasional write (#3097): the CommunicationConnections and
 * RegardingResolver PCFs, and the EventDetailSidePane, Notepad and SmartTodo code pages each carried a byte-identical
 * copy of this wrapper. They do not initialise `@spaarke/auth` on load; the first BFF write does it here.
 *
 * On first call: resolve the runtime config (Dataverse environment variables), then `initAuth` with it, then hand back
 * the BFF base URL. Later calls share that one promise. A failed bootstrap is not cached, so the next call tries again.
 * `initAuth` itself coalesces a duplicate init for the same client id, so a host that also initialises auth elsewhere
 * still ends up with one provider.
 *
 * `requireSilentOnly` is for a host that signs in while the page loads, not on a user action (spaarke-sso-binding INV-10):
 * no sign-in popup opens, and the call rejects when no token could be had silently, so the host can leave its feature off.
 *
 * Pair the returned base URL with `authenticatedFetch` from this package.
 *
 * @see ADR-028 - Spaarke Auth Architecture
 */

import { AuthError } from './errors';
import { initAuth } from './initAuth';
import { resolveRuntimeConfig } from './resolveRuntimeConfig';

export interface EnsureAuthOptions {
  /** Never open a sign-in popup; reject with an `AuthError` (`silent_sign_in_failed`) when there is no token. */
  requireSilentOnly?: boolean;
}

let bffBaseUrlPromise: Promise<string> | null = null;

/**
 * Initialise `@spaarke/auth` from the runtime config once, and resolve to the BFF base URL (host only). Rejects with
 * the config or init error; the next call retries. One mode per page bundle: the first call's options decide.
 */
export function ensureAuthFromRuntimeConfig(options: EnsureAuthOptions = {}): Promise<string> {
  if (!bffBaseUrlPromise) {
    bffBaseUrlPromise = (async () => {
      const config = await resolveRuntimeConfig();
      const provider = await initAuth({
        clientId: config.msalClientId,
        bffBaseUrl: config.bffBaseUrl,
        bffApiScope: config.bffOAuthScope,
        tenantId: config.tenantId || undefined,
        proactiveRefresh: true,
        ...(options.requireSilentOnly ? { requireSilentOnly: true } : {}),
      });
      // initAuth resolves without a token when the silent steps fail; a retry finds the same provider and asks again.
      if (options.requireSilentOnly && !provider.isAuthenticated() && !(await provider.getAccessToken())) {
        throw new AuthError(
          'No token could be acquired silently; no sign-in popup was opened.',
          'silent_sign_in_failed'
        );
      }
      return config.bffBaseUrl;
    })();
    bffBaseUrlPromise.catch(() => {
      bffBaseUrlPromise = null;
    });
  }
  return bffBaseUrlPromise;
}
