/**
 * publicFeatureFlags.ts — shared reader for the BFF's anonymous `GET {host}/api/config` feature flags
 * (messaging-communication-app-r4, FR-11; owner gate decision 2026-12-08, option (c)).
 *
 * The BFF answers `{ bffUrl, msalClientId, tenantId, featureFlags: Record<string, boolean> }`
 * (`ConfigEndpoints.cs`; anonymous, 60 s cache, rate-limited to 10 requests/minute per IP). Flags are ADVISORY and
 * per-environment: a client reads one to hide UI the BFF in that environment cannot serve yet.
 *
 * The request and its cache are `publicConfigReader`'s in `@spaarke/auth`, shared per BFF host with every
 * `createPublicConfigStore` on the page (#4503), so one page sends one request and agrees on success and failure.
 *
 * Rules:
 *   - the call is a plain anonymous `fetch` (no auth header), one successful request per BFF host per page (the rate
 *     limit); a failed read may be repeated once its `PUBLIC_CONFIG_RETRY_MS` has passed, and a mounted hook retries
 *     once after that delay;
 *   - any failure (non-OK status, network error, malformed body) resolves to `{}` and never throws;
 *   - only boolean values are kept, so a flag that is absent, a string, a number or null reads as `false`;
 *   - a flag that is not yet loaded reads as `false` (the gated UI stays hidden until the answer arrives).
 *
 * React 16-safe (`useState` / `useEffect` only). Apart from React it imports only `@spaarke/auth/publicConfigReader`,
 * which reaches no auth barrel and no MSAL, so it is also exported from the PCF-safe entry. Hosts pass their BFF base URL (host only; a trailing `/` or `/api` is tolerated).
 */
import * as React from 'react';
import {
  PUBLIC_CONFIG_RETRY_MS,
  __resetPublicConfigReaderForTests,
  normalizeBffBaseUrl,
  readPublicConfig,
} from '@spaarke/auth/publicConfigReader';

/** The flag the BFF sets once the Message send path accepts attachments (FR-11). Absent means false. */
export const MESSAGE_ATTACHMENTS_FEATURE_FLAG = 'messageAttachments';

/** How long a FAILED read is kept before the next call may ask again (the shared reader's rule). */
export { PUBLIC_CONFIG_RETRY_MS };

interface ILoadResult {
  flags: Record<string, boolean>;
  /** False for a non-OK status, a network error or a malformed body. */
  ok: boolean;
}

/** The shared read for a normalized host, keeping only boolean flag values. */
function loadCached(host: string): Promise<ILoadResult> {
  return readPublicConfig(host).then(result => {
    const flags: Record<string, boolean> = {};
    if (!result.ok) return { flags, ok: false };
    for (const [key, value] of Object.entries(result.config.featureFlags as Record<string, unknown>)) {
      if (typeof value === 'boolean') flags[key] = value;
    }
    return { flags, ok: true };
  });
}

/**
 * Read the public feature flags of a BFF. A successful read is cached per normalized host for the life of the page,
 * so every caller shares one request; a failed read is shared for `PUBLIC_CONFIG_RETRY_MS`, after which the next
 * call asks again. Resolves to `{}` for an empty host, a failure or a malformed body; never rejects.
 */
export function fetchPublicFeatureFlags(bffBaseUrl: string | undefined): Promise<Record<string, boolean>> {
  const host = normalizeBffBaseUrl(bffBaseUrl ?? '');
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
  const host = normalizeBffBaseUrl(bffBaseUrl ?? '');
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

/** Test-only: forget the shared per-host cache so each test starts with a fresh fetch. */
export function __resetPublicFeatureFlagsForTests(): void {
  __resetPublicConfigReaderForTests();
}
