/**
 * publicFeatureFlags.ts — shared reader for the BFF's anonymous `GET {host}/api/config` feature flags
 * (messaging-communication-app-r4, FR-11; owner gate decision 2026-12-08, option (c)).
 *
 * The BFF answers `{ bffUrl, msalClientId, tenantId, featureFlags: Record<string, boolean> }`
 * (`ConfigEndpoints.cs`; anonymous, 60 s cache, rate-limited to 10 requests/minute per IP). Flags are ADVISORY and
 * per-environment: a client reads one to hide UI the BFF in that environment cannot serve yet.
 *
 * Rules this reader enforces:
 *   - the call is a plain anonymous `fetch` (no auth header), one request per BFF host per page (the rate limit);
 *   - any failure (non-OK status, network error, malformed body) resolves to `{}` and never throws;
 *   - only boolean values are kept, so a flag that is absent, a string, a number or null reads as `false`;
 *   - a flag that is not yet loaded reads as `false` (the gated UI stays hidden until the answer arrives).
 *
 * React 16-safe (`useState` / `useEffect` only) and import-free apart from React, so it is also exported from the
 * PCF-safe entry. Hosts pass their BFF base URL (host only; a trailing `/` or `/api` is tolerated).
 */
import * as React from 'react';

/** The flag the BFF sets once the Message send path accepts attachments (FR-11). Absent means false. */
export const MESSAGE_ATTACHMENTS_FEATURE_FLAG = 'messageAttachments';

const cache = new Map<string, Promise<Record<string, boolean>>>();

/** Trim whitespace and trailing slashes, and a trailing `/api` (the BFF base URL is host-only). */
function normalizeHost(bffBaseUrl: string): string {
  return (bffBaseUrl ?? '')
    .trim()
    .replace(/\/+$/, '')
    .replace(/\/api$/i, '')
    .replace(/\/+$/, '');
}

async function load(host: string): Promise<Record<string, boolean>> {
  try {
    const response = await fetch(`${host}/api/config`, { method: 'GET', headers: { Accept: 'application/json' } });
    if (!response.ok) return {};
    const body = (await response.json()) as { featureFlags?: unknown } | null;
    const raw = body?.featureFlags;
    if (!raw || typeof raw !== 'object' || Array.isArray(raw)) return {};
    const flags: Record<string, boolean> = {};
    for (const [key, value] of Object.entries(raw as Record<string, unknown>)) {
      if (typeof value === 'boolean') flags[key] = value;
    }
    return flags;
  } catch {
    // Advisory: a failed read leaves every flag at its default (false). Never block the host.
    return {};
  }
}

/**
 * Read the public feature flags of a BFF. The promise is cached per normalized host for the life of the page, so
 * every caller shares one request. Resolves to `{}` for an empty host, a failure or a malformed body; never rejects.
 */
export function fetchPublicFeatureFlags(bffBaseUrl: string): Promise<Record<string, boolean>> {
  const host = normalizeHost(bffBaseUrl);
  if (!host) return Promise.resolve({});
  let pending = cache.get(host);
  if (!pending) {
    pending = load(host);
    cache.set(host, pending);
  }
  return pending;
}

/**
 * True when the BFF at `bffBaseUrl` reports `name` as `true`. False while loading, for an empty `bffBaseUrl`, and on any
 * failure. A late answer after unmount, or after `bffBaseUrl` / `name` changed, is ignored.
 */
export function usePublicFeatureFlag(bffBaseUrl: string | undefined, name: string): boolean {
  const host = normalizeHost(bffBaseUrl ?? '');
  const [state, setState] = React.useState<{ host: string; name: string; value: boolean }>({
    host: '',
    name: '',
    value: false,
  });

  React.useEffect(() => {
    if (!host) return undefined;
    let cancelled = false;
    void fetchPublicFeatureFlags(host).then(flags => {
      if (!cancelled) setState({ host, name, value: flags[name] === true });
    });
    return () => {
      cancelled = true;
    };
  }, [host, name]);

  // A result belongs to the host and flag it was read for; anything else (the inputs changed) reads as false.
  return !!host && state.host === host && state.name === name && state.value;
}

/** Test-only: forget the per-host cache so each test starts with a fresh fetch. */
export function __resetPublicFeatureFlagsForTests(): void {
  cache.clear();
}
