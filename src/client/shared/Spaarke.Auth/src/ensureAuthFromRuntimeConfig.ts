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
 * Pair the returned base URL with `authenticatedFetch` from this package.
 *
 * @see ADR-028 - Spaarke Auth Architecture
 */

import { initAuth } from './initAuth';
import { resolveRuntimeConfig } from './resolveRuntimeConfig';

let bffBaseUrlPromise: Promise<string> | null = null;

/**
 * Initialise `@spaarke/auth` from the runtime config once, and resolve to the BFF base URL (host only). Rejects with
 * the config or init error; the next call retries.
 */
export function ensureAuthFromRuntimeConfig(): Promise<string> {
  if (!bffBaseUrlPromise) {
    bffBaseUrlPromise = (async () => {
      const config = await resolveRuntimeConfig();
      await initAuth({
        clientId: config.msalClientId,
        bffBaseUrl: config.bffBaseUrl,
        bffApiScope: config.bffOAuthScope,
        tenantId: config.tenantId || undefined,
        proactiveRefresh: true,
      });
      return config.bffBaseUrl;
    })();
    bffBaseUrlPromise.catch(() => {
      bffBaseUrlPromise = null;
    });
  }
  return bffBaseUrlPromise;
}
