/**
 * publicFeatureFlags.ts — shared reader for the BFF's anonymous `GET {host}/api/config` feature flags
 * (messaging-communication-app-r4, FR-11; owner gate decision 2026-12-08, option (c)).
 *
 * The BFF answers `{ bffUrl, msalClientId, tenantId, featureFlags: Record<string, boolean> }`
 * (`ConfigEndpoints.cs`; anonymous, 60 s cache, rate-limited to 10 requests/minute per IP). Flags are ADVISORY and
 * per-environment: a client reads one to hide UI the BFF in that environment cannot serve yet.
 *
 * Rules this reader enforces:
 *   - the call is a plain anonymous `fetch` (no auth header), one successful request per BFF host per page (the rate
 *     limit); a failed read may be repeated once its `PUBLIC_CONFIG_RETRY_MS` has passed, and a mounted hook retries
 *     once after that delay;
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

/**
 * How long a FAILED read is kept before the next call may ask again (owner decision 2026-12-08: one retry after
 * about 60 s, so a 429 from the anonymous limiter or a one-off network error does not hide gated UI until reload).
 * Matches the endpoint's 60 s cache and stays well inside its 10/min/IP limit. A successful read is kept for the page.
 */
export const PUBLIC_CONFIG_RETRY_MS = 60_000;

interface ILoadResult {
  flags: Record<string, boolean>;
  /** False for a non-OK status, a network error or a malformed body. */
  ok: boolean;
}

const cache = new Map<string, Promise<ILoadResult>>();
/** Host → time (ms) its last read failed; present only while the cached read is a failure. */
const failedAt = new Map<string, number>();

/** Trim whitespace and trailing slashes, and a trailing `/api` (the BFF base URL is host-only). Undefined reads as ''. */
function normalizeHost(bffBaseUrl: string | undefined): string {
  return (bffBaseUrl ?? '')
    .trim()
    .replace(/\/+$/, '')
    .replace(/\/api$/i, '')
    .replace(/\/+$/, '');
}

async function load(host: string): Promise<ILoadResult> {
  const fail = (): ILoadResult => {
    failedAt.set(host, Date.now());
    return { flags: {}, ok: false };
  };
  try {
    const response = await fetch(`${host}/api/config`, { method: 'GET', headers: { Accept: 'application/json' } });
    if (!response.ok) return fail();
    const body = (await response.json()) as { featureFlags?: unknown } | null;
    const raw = body?.featureFlags;
    if (!raw || typeof raw !== 'object' || Array.isArray(raw)) return fail();
    const flags: Record<string, boolean> = {};
    for (const [key, value] of Object.entries(raw as Record<string, unknown>)) {
      if (typeof value === 'boolean') flags[key] = value;
    }
    failedAt.delete(host);
    return { flags, ok: true };
  } catch {
    // Advisory: a failed read leaves every flag at its default (false). Never block the host.
    return fail();
  }
}

/** The cached read for a normalized host; a failure older than `PUBLIC_CONFIG_RETRY_MS` is dropped and read again. */
function loadCached(host: string): Promise<ILoadResult> {
  const failed = failedAt.get(host);
  if (failed !== undefined && Date.now() - failed >= PUBLIC_CONFIG_RETRY_MS) {
    cache.delete(host);
    failedAt.delete(host);
  }
  let pending = cache.get(host);
  if (!pending) {
    pending = load(host);
    cache.set(host, pending);
  }
  return pending;
}

/**
 * Read the public feature flags of a BFF. A successful read is cached per normalized host for the life of the page,
 * so every caller shares one request; a failed read is shared for `PUBLIC_CONFIG_RETRY_MS`, after which the next
 * call asks again. Resolves to `{}` for an empty host, a failure or a malformed body; never rejects.
 */
export function fetchPublicFeatureFlags(bffBaseUrl: string): Promise<Record<string, boolean>> {
  const host = normalizeHost(bffBaseUrl);
  if (!host) return Promise.resolve({});
  return loadCached(host).then(r => r.flags);
}

/**
 * True when the BFF at `bffBaseUrl` reports `name` as `true`. False while loading, for an empty `bffBaseUrl`, and on any
 * failure. After a failed read the hook asks once more, `PUBLIC_CONFIG_RETRY_MS` later (one retry per mount and host;
 * mounted hooks for the same host share that second request). A late answer after unmount, or after `bffBaseUrl` /
 * `name` changed, is ignored.
 */
export function usePublicFeatureFlag(bffBaseUrl: string | undefined, name: string): boolean {
  const host = normalizeHost(bffBaseUrl);
  const [state, setState] = React.useState<{ host: string; name: string; value: boolean }>({
    host: '',
    name: '',
    value: false,
  });

  React.useEffect(() => {
    if (!host) return undefined;
    let cancelled = false;
    let retryTimer: ReturnType<typeof setTimeout> | undefined;
    const apply = (result: ILoadResult): void => {
      if (cancelled) return;
      const value = result.flags[name] === true;
      // A false answer reads the same as the initial state (the hook returns false either way), so keep the previous
      // state object and let React skip the re-render of the whole host (#1906).
      setState(prev => (!prev.value && !value ? prev : { host, name, value }));
    };
    void loadCached(host).then(first => {
      apply(first);
      if (first.ok || cancelled) return;
      retryTimer = setTimeout(() => {
        void loadCached(host).then(apply);
      }, PUBLIC_CONFIG_RETRY_MS);
    });
    return () => {
      cancelled = true;
      if (retryTimer !== undefined) clearTimeout(retryTimer);
    };
  }, [host, name]);

  // A result belongs to the host and flag it was read for; anything else (the inputs changed) reads as false.
  return !!host && state.host === host && state.name === name && state.value;
}

/** Test-only: forget the per-host cache so each test starts with a fresh fetch. */
export function __resetPublicFeatureFlagsForTests(): void {
  cache.clear();
  failedAt.clear();
}
