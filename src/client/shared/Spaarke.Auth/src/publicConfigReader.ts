/**
 * publicConfigReader — the ONE reader of the BFF's anonymous `GET /api/config` on a page (#4503).
 *
 * The endpoint allows 10 requests per minute per IP, so every client of it shares this module's state: one request and one cache per
 * normalized BFF base URL. `createPublicConfigStore` (this package) and `publicFeatureFlags` (`@spaarke/ui-components`) are built on it.
 *
 * One rule for every caller:
 *   - callers that ask while a request is in flight share it;
 *   - a success is kept for the life of the page;
 *   - a failure (non-2xx, network error, or a body without a `featureFlags` object) is kept for `PUBLIC_CONFIG_RETRY_MS`; the first call
 *     after that asks again;
 *   - the returned promise never rejects.
 *
 * This file is also reached on its own as `@spaarke/auth/publicConfigReader` (`../publicConfigReader/package.json`), so that a consumer of
 * the flags does not load the auth barrel or MSAL: it may import only modules that are themselves free of MSAL, React and window globals
 * (`bffClientConfig` is one, by design).
 *
 * @module publicConfigReader
 */

import { normalizeBffBaseUrl } from './bffClientConfig';

export { normalizeBffBaseUrl };

/** Wire shape returned by `GET /api/config` (`ConfigEndpoints.cs`, `PublicConfigResponse`, camelCase). */
export interface IPublicConfig {
  bffUrl: string;
  msalClientId: string;
  tenantId: string;
  featureFlags: Record<string, boolean>;
}

/** The outcome of a read. A failure carries what a caller needs for its own log line. */
export type PublicConfigReadResult =
  | { ok: true; config: IPublicConfig }
  | { ok: false; url: string; status?: number; statusText?: string; error?: unknown };

/**
 * How long a FAILED read is kept before the next call may ask again (owner decision 2026-12-08: one retry after about 60 s, so a 429
 * from the anonymous limiter or a one-off network error does not hide gated UI until reload). Matches the endpoint's 60 s cache.
 */
export const PUBLIC_CONFIG_RETRY_MS = 60_000;

interface Entry {
  pending: Promise<PublicConfigReadResult>;
  /** Set once the read succeeded. */
  config: IPublicConfig | null;
  /** Time (ms) the read failed; null while in flight or after a success. */
  failedAt: number | null;
}

const entries = new Map<string, Entry>();

async function request(base: string): Promise<PublicConfigReadResult> {
  const url = `${base}/api/config`;
  try {
    // Anonymous endpoint — no credentials required.
    const response = await fetch(url, { method: 'GET', headers: { Accept: 'application/json' } });
    const { status, statusText } = response;
    if (!response.ok) return { ok: false, url, status, statusText };
    const config = (await response.json()) as IPublicConfig | null;
    const flags: unknown = config?.featureFlags;
    if (!config || !flags || typeof flags !== 'object' || Array.isArray(flags)) {
      return { ok: false, url, error: new Error('the response has no featureFlags object') };
    }
    return { ok: true, config };
  } catch (error) {
    return { ok: false, url, error };
  }
}

/** Read `{bffBaseUrl}/api/config`, shared with every other caller on the page (rule in the file header). */
export function readPublicConfig(bffBaseUrl: string): Promise<PublicConfigReadResult> {
  const base = normalizeBffBaseUrl(bffBaseUrl);
  const known = entries.get(base);
  if (known && (known.failedAt === null || Date.now() - known.failedAt < PUBLIC_CONFIG_RETRY_MS)) {
    return known.pending;
  }
  const entry: Entry = {
    config: null,
    failedAt: null,
    pending: request(base).then(result => {
      if (result.ok) entry.config = result.config;
      else entry.failedAt = Date.now();
      return result;
    }),
  };
  entries.set(base, entry);
  return entry.pending;
}

/** The bundle already read for `bffBaseUrl`, or null. Never sends a request. */
export function peekPublicConfig(bffBaseUrl: string): IPublicConfig | null {
  return entries.get(normalizeBffBaseUrl(bffBaseUrl))?.config ?? null;
}

/** Test-only: forget every read so each test starts with a fresh fetch. */
export function __resetPublicConfigReaderForTests(): void {
  entries.clear();
}
