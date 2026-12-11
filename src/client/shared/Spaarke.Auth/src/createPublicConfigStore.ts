/**
 * createPublicConfigStore — fetch-once, fail-soft reader of the BFF's public runtime config (`GET /api/config`).
 *
 * Introduced by customer-provisioning-orchestration-r1 task 087 (spec.md FR-36 + §7.9 close-pattern): the BFF endpoint returns
 * `{ bffUrl, msalClientId, tenantId, featureFlags }`, short-cached (60s + ETag). Browser clients fetch it at bootstrap so per-env changes
 * (especially feature flags) do NOT need a per-surface rebuild + redeploy — one build, N envs. LegalWorkspace and SpaarkeAi each kept a
 * byte-identical copy of this reader; this factory is the one copy (#3052). Each page makes ONE store at module load, so each page keeps
 * its own cache, as the per-page module variable did.
 *
 * Scope:
 *   - `fetchPublicConfig(bffBaseUrl)` fetches `/api/config` once at bootstrap, after `setRuntimeConfig(config)` so the BFF URL is known
 *     (to hit `/api/config` the page needs the BFF origin first). Pages start it in the background and do NOT await it (#3894), so it
 *     never delays load or sign-in: a flag read before the response arrives returns the caller's default, and a feature that needs the
 *     real value at startup must await the promise this returns. A success is cached for the life of the page
 *     (the server's 60s cache + ETag make a per-env flag change take effect on the NEXT page load); a failure is NOT cached, so a later
 *     call tries again.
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

/** Wire shape returned by `GET /api/config`. */
export interface IPublicConfig {
  bffUrl: string;
  msalClientId: string;
  tenantId: string;
  featureFlags: Record<string, boolean>;
}

export interface PublicConfigStoreOptions {
  /** The page's name in console lines, e.g. `"LegalWorkspace"`: keeps the log lines attributable. */
  logLabel: string;
}

export interface PublicConfigStore {
  /** Fetch the bundle once; resolves the cached bundle on later calls, or `null` on any failure. Never rejects. */
  fetchPublicConfig: (bffBaseUrl: string) => Promise<IPublicConfig | null>;
  /** One feature flag; `defaultValue` (default `false`) when the flag is absent or the bundle was not fetched. */
  getFeatureFlag: (name: string, defaultValue?: boolean) => boolean;
  /** The whole cached bundle, or `null` when it was not fetched successfully. Prefer `getFeatureFlag(...)`. */
  getPublicConfig: () => IPublicConfig | null;
}

export function createPublicConfigStore({ logLabel }: PublicConfigStoreOptions): PublicConfigStore {
  let cached: IPublicConfig | null = null;
  // The request in flight, shared by every caller until it settles (#3894): the page starts it in the background, and a feature that
  // needs the real flags at startup calls fetchPublicConfig again and awaits the SAME request rather than sending a second one.
  let inFlight: Promise<IPublicConfig | null> | null = null;

  function fetchPublicConfig(bffBaseUrl: string): Promise<IPublicConfig | null> {
    if (cached) {
      return Promise.resolve(cached);
    }
    if (!inFlight) {
      inFlight = load(bffBaseUrl).finally(() => {
        inFlight = null;
      });
    }
    return inFlight;
  }

  async function load(bffBaseUrl: string): Promise<IPublicConfig | null> {
    let url = '/api/config';
    try {
      url = `${bffBaseUrl.replace(/\/$/, '')}/api/config`;
      // Anonymous endpoint — no credentials required.
      const response = await fetch(url, {
        method: 'GET',
        headers: { Accept: 'application/json' },
      });

      if (!response.ok) {
        console.warn(
          `[${logLabel}] /api/config returned ${response.status} ${response.statusText}; ` +
            'feature flags will fall back to defaults.'
        );
        return null;
      }

      const data = (await response.json()) as IPublicConfig;
      cached = data;

      console.info(
        `[${logLabel}] Public config loaded (${Object.keys(data.featureFlags ?? {}).length} feature flag(s))`
      );
      return data;
    } catch (err) {
      // Non-fatal — bootstrap MUST NOT hard-fail on this.
      console.warn(
        `[${logLabel}] Failed to fetch /api/config from ${url}; feature flags will fall back to defaults.`,
        err
      );
      return null;
    }
  }

  function getFeatureFlag(name: string, defaultValue: boolean = false): boolean {
    if (!cached || !cached.featureFlags) {
      return defaultValue;
    }
    const value = cached.featureFlags[name];
    return typeof value === 'boolean' ? value : defaultValue;
  }

  function getPublicConfig(): IPublicConfig | null {
    return cached;
  }

  return { fetchPublicConfig, getFeatureFlag, getPublicConfig };
}
