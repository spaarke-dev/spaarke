/**
 * createPublicConfigStore — fetch-once, fail-soft reader of the BFF's public runtime config (`GET /api/config`).
 *
 * Introduced by customer-provisioning-orchestration-r1 task 087 (spec.md FR-36 + §7.9 close-pattern): the BFF endpoint returns
 * `{ bffUrl, msalClientId, tenantId, featureFlags }`, short-cached (60s + ETag). Browser clients fetch it at bootstrap so per-env changes
 * (especially feature flags) do NOT need a per-surface rebuild + redeploy — one build, N envs. LegalWorkspace and SpaarkeAi each kept a
 * byte-identical copy of this reader; this factory is the one copy (#3052). Each page makes ONE store at module load. The request and the
 * cache are NOT the store's own: they are `publicConfigReader`'s, shared per BFF base URL with every other store and with
 * `publicFeatureFlags` in `@spaarke/ui-components`, so one page sends one request and its flags cannot disagree (#4503).
 *
 * Scope:
 *   - `fetchPublicConfig(bffBaseUrl)` fetches `/api/config` once at bootstrap, after `setRuntimeConfig(config)` so the BFF URL is known
 *     (to hit `/api/config` the page needs the BFF origin first). Pages start it in the background and do NOT await it (#3894), so it
 *     never delays load or sign-in: a flag read before the response arrives returns the caller's default, and a feature that needs the
 *     real value at startup must await the promise this returns. A success is cached for the life of the page
 *     (the server's 60s cache + ETag make a per-env flag change take effect on the NEXT page load); a failure is kept for
 *     `PUBLIC_CONFIG_RETRY_MS`, after which a later call tries again.
 *   - `getFeatureFlag(name, defaultValue?)` reads one flag; `getPublicConfig()` the whole bundle.
 *
 * Non-goals:
 *   - Does NOT replace `createRuntimeConfigStore` (the MSAL / bootstrap-critical store).
 *   - Never throws and never blocks bootstrap: a network error, a non-2xx or a missing endpoint leaves the cache empty, and
 *     `getFeatureFlag(...)` returns the caller's `defaultValue` (flags are advisory: `PublicConfigOptions.cs`). The endpoint is anonymous:
 *     no credentials are sent.
 *
 * @see PublicConfigOptions.cs — the server-side Tier-1 options this consumes.
 * @see ConfigEndpoints.cs — the BFF endpoint (`/api/config`) surfacing the bundle (`PublicConfigResponse`, camelCase).
 * @see createRuntimeConfigStore — sibling factory (runtime-config singleton), same per-page-instance shape.
 *
 * @module createPublicConfigStore
 */

import { peekPublicConfig, readPublicConfig } from './publicConfigReader';
import type { IPublicConfig, PublicConfigReadResult } from './publicConfigReader';

export type { IPublicConfig } from './publicConfigReader';

export interface PublicConfigStoreOptions {
  /** The page's name in console lines, e.g. `"LegalWorkspace"`: keeps the log lines attributable. */
  logLabel: string;
}

export interface PublicConfigStore {
  /** Read the bundle; resolves the page's cached bundle on later calls, or `null` on any failure. Never rejects. */
  fetchPublicConfig: (bffBaseUrl: string) => Promise<IPublicConfig | null>;
  /** One feature flag; `defaultValue` (default `false`) when the flag is absent or the bundle was not fetched. */
  getFeatureFlag: (name: string, defaultValue?: boolean) => boolean;
  /** The whole cached bundle, or `null` when it was not fetched successfully. Prefer `getFeatureFlag(...)`. */
  getPublicConfig: () => IPublicConfig | null;
}

export function createPublicConfigStore({ logLabel }: PublicConfigStoreOptions): PublicConfigStore {
  // The BFF this page asked about. The bundle is read back from the shared reader, so a success that another caller obtained
  // (after this store's read failed) shows here too.
  let askedBaseUrl: string | null = null;
  // The last outcome logged: callers that share a read log it once.
  let logged: PublicConfigReadResult | null = null;

  function fetchPublicConfig(bffBaseUrl: string): Promise<IPublicConfig | null> {
    if (typeof bffBaseUrl !== 'string') {
      // Non-fatal — bootstrap MUST NOT hard-fail on this.
      console.warn(`[${logLabel}] No BFF URL to fetch /api/config from; feature flags will fall back to defaults.`);
      return Promise.resolve(null);
    }
    askedBaseUrl = bffBaseUrl;
    return readPublicConfig(bffBaseUrl).then(result => {
      if (result !== logged) {
        logged = result;
        log(result);
      }
      return result.ok ? result.config : null;
    });
  }

  function log(result: PublicConfigReadResult): void {
    if (result.ok) {
      console.info(
        `[${logLabel}] Public config loaded (${Object.keys(result.config.featureFlags).length} feature flag(s))`
      );
    } else if (result.error === undefined) {
      console.warn(
        `[${logLabel}] /api/config returned ${result.status} ${result.statusText}; ` +
          'feature flags will fall back to defaults.'
      );
    } else {
      console.warn(
        `[${logLabel}] Failed to fetch /api/config from ${result.url}; feature flags will fall back to defaults.`,
        result.error
      );
    }
  }

  function getFeatureFlag(name: string, defaultValue: boolean = false): boolean {
    const value = getPublicConfig()?.featureFlags[name];
    return typeof value === 'boolean' ? value : defaultValue;
  }

  function getPublicConfig(): IPublicConfig | null {
    return askedBaseUrl === null ? null : peekPublicConfig(askedBaseUrl);
  }

  return { fetchPublicConfig, getFeatureFlag, getPublicConfig };
}
