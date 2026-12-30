/**
 * publicFeatureFlags (messaging-communication-app-r4, FR-11): the shared reader of the BFF's anonymous
 * `GET /api/config` feature flags, with the `messageAttachments` flag as the case in point.
 * `fetch` is the I/O seam (ADR-038). Every failure must read as "flag off".
 */
import { act, renderHook, waitFor } from '@testing-library/react';
import {
  MESSAGE_ATTACHMENTS_FEATURE_FLAG,
  PUBLIC_CONFIG_RETRY_MS,
  __resetPublicFeatureFlagsForTests,
  fetchPublicFeatureFlags,
  usePublicFeatureFlag,
} from '../publicFeatureFlags';
// Relative source import: jest then loads the same `publicConfigReader` file as `@spaarke/auth/publicConfigReader` does.
import { createPublicConfigStore } from '../../../../Spaarke.Auth/src/createPublicConfigStore';

const HOST = 'https://bff-one.example.test';
const OTHER_HOST = 'https://bff-two.example.test';

function configResponse(featureFlags: unknown, status = 200): Response {
  return {
    ok: status >= 200 && status < 300,
    status,
    json: async () => ({ bffUrl: 'x', msalClientId: 'y', tenantId: 'z', featureFlags }),
  } as unknown as Response;
}

let fetchMock: jest.Mock;

beforeEach(() => {
  __resetPublicFeatureFlagsForTests();
  fetchMock = jest.fn();
  (global as unknown as { fetch: jest.Mock }).fetch = fetchMock;
});

const flush = () => act(async () => undefined);

describe('usePublicFeatureFlag', () => {
  it('is false until the config arrives, then true when the BFF reports the flag true', async () => {
    fetchMock.mockResolvedValue(configResponse({ [MESSAGE_ATTACHMENTS_FEATURE_FLAG]: true }));
    const { result } = renderHook(() => usePublicFeatureFlag(HOST, MESSAGE_ATTACHMENTS_FEATURE_FLAG));
    expect(result.current).toBe(false);
    await waitFor(() => expect(result.current).toBe(true));
  });

  it('reads an anonymous GET of {host}/api/config (no auth header), trailing slash and /api trimmed', async () => {
    fetchMock.mockResolvedValue(configResponse({ [MESSAGE_ATTACHMENTS_FEATURE_FLAG]: true }));
    renderHook(() => usePublicFeatureFlag(`${HOST}/api/`, MESSAGE_ATTACHMENTS_FEATURE_FLAG));
    await flush();
    expect(fetchMock).toHaveBeenCalledTimes(1);
    const [url, init] = fetchMock.mock.calls[0] as [string, RequestInit];
    expect(url).toBe(`${HOST}/api/config`);
    expect(JSON.stringify(init.headers ?? {})).not.toMatch(/authorization/i);
  });

  it('is false when the flag is absent', async () => {
    fetchMock.mockResolvedValue(configResponse({ somethingElse: true }));
    const { result } = renderHook(() => usePublicFeatureFlag(HOST, MESSAGE_ATTACHMENTS_FEATURE_FLAG));
    await flush();
    expect(result.current).toBe(false);
  });

  it.each([['"true"'], ['1'], ['null'], ['{}']])('is false when the flag value is not a boolean (%s)', async raw => {
    fetchMock.mockResolvedValue(configResponse({ [MESSAGE_ATTACHMENTS_FEATURE_FLAG]: JSON.parse(raw) }));
    const { result } = renderHook(() => usePublicFeatureFlag(HOST, MESSAGE_ATTACHMENTS_FEATURE_FLAG));
    await flush();
    expect(result.current).toBe(false);
  });

  it('a false answer does not re-render the host: the value it returns is unchanged (#1906)', async () => {
    fetchMock.mockResolvedValue(configResponse({ [MESSAGE_ATTACHMENTS_FEATURE_FLAG]: false }));
    let renders = 0;
    const { result } = renderHook(() => {
      renders += 1;
      return usePublicFeatureFlag(HOST, MESSAGE_ATTACHMENTS_FEATURE_FLAG);
    });
    // The hook attached its `.then` to the shared per-host request first, so once this resolves it has applied the answer.
    await act(async () => {
      await fetchPublicFeatureFlags(HOST);
    });
    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(result.current).toBe(false);
    expect(renders).toBe(1);
  });

  it('a true answer re-renders the host once, with the flag on', async () => {
    fetchMock.mockResolvedValue(configResponse({ [MESSAGE_ATTACHMENTS_FEATURE_FLAG]: true }));
    let renders = 0;
    const { result } = renderHook(() => {
      renders += 1;
      return usePublicFeatureFlag(HOST, MESSAGE_ATTACHMENTS_FEATURE_FLAG);
    });
    await act(async () => {
      await fetchPublicFeatureFlags(HOST);
    });
    expect(result.current).toBe(true);
    expect(renders).toBe(2);
  });

  it('is false when the flag is explicitly false', async () => {
    fetchMock.mockResolvedValue(configResponse({ [MESSAGE_ATTACHMENTS_FEATURE_FLAG]: false }));
    const { result } = renderHook(() => usePublicFeatureFlag(HOST, MESSAGE_ATTACHMENTS_FEATURE_FLAG));
    await flush();
    expect(result.current).toBe(false);
  });

  it('is false on an HTTP 500', async () => {
    fetchMock.mockResolvedValue(configResponse({ [MESSAGE_ATTACHMENTS_FEATURE_FLAG]: true }, 500));
    const { result } = renderHook(() => usePublicFeatureFlag(HOST, MESSAGE_ATTACHMENTS_FEATURE_FLAG));
    await flush();
    expect(result.current).toBe(false);
  });

  it('is false on a network error, and does not throw', async () => {
    fetchMock.mockRejectedValue(new TypeError('Failed to fetch'));
    const { result } = renderHook(() => usePublicFeatureFlag(HOST, MESSAGE_ATTACHMENTS_FEATURE_FLAG));
    await flush();
    expect(result.current).toBe(false);
  });

  it('is false when the body is malformed (no featureFlags / not JSON)', async () => {
    fetchMock.mockResolvedValueOnce({
      ok: true,
      status: 200,
      json: async () => {
        throw new SyntaxError('Unexpected token');
      },
    } as unknown as Response);
    const { result } = renderHook(() => usePublicFeatureFlag(HOST, MESSAGE_ATTACHMENTS_FEATURE_FLAG));
    await flush();
    expect(result.current).toBe(false);

    __resetPublicFeatureFlagsForTests();
    fetchMock.mockResolvedValueOnce({
      ok: true,
      status: 200,
      json: async () => ({ bffUrl: 'x' }),
    } as unknown as Response);
    const second = renderHook(() => usePublicFeatureFlag(HOST, MESSAGE_ATTACHMENTS_FEATURE_FLAG));
    await flush();
    expect(second.result.current).toBe(false);
  });

  it('fetches once per host across two hook mounts', async () => {
    fetchMock.mockResolvedValue(configResponse({ [MESSAGE_ATTACHMENTS_FEATURE_FLAG]: true }));
    const a = renderHook(() => usePublicFeatureFlag(HOST, MESSAGE_ATTACHMENTS_FEATURE_FLAG));
    const b = renderHook(() => usePublicFeatureFlag(HOST, MESSAGE_ATTACHMENTS_FEATURE_FLAG));
    await waitFor(() => expect(a.result.current).toBe(true));
    await waitFor(() => expect(b.result.current).toBe(true));
    expect(fetchMock).toHaveBeenCalledTimes(1);

    // A later mount (a re-opened widget) is served from the same cached read.
    const c = renderHook(() => usePublicFeatureFlag(HOST, MESSAGE_ATTACHMENTS_FEATURE_FLAG));
    await waitFor(() => expect(c.result.current).toBe(true));
    expect(fetchMock).toHaveBeenCalledTimes(1);
  });

  it('fetches different hosts separately and keeps their answers apart', async () => {
    fetchMock.mockImplementation(async (url: string) =>
      configResponse({ [MESSAGE_ATTACHMENTS_FEATURE_FLAG]: url.startsWith(HOST) })
    );
    const one = renderHook(() => usePublicFeatureFlag(HOST, MESSAGE_ATTACHMENTS_FEATURE_FLAG));
    const two = renderHook(() => usePublicFeatureFlag(OTHER_HOST, MESSAGE_ATTACHMENTS_FEATURE_FLAG));
    await waitFor(() => expect(one.result.current).toBe(true));
    await flush();
    expect(two.result.current).toBe(false);
    expect(fetchMock).toHaveBeenCalledTimes(2);
    expect(fetchMock.mock.calls.map(c => c[0]).sort()).toEqual([`${HOST}/api/config`, `${OTHER_HOST}/api/config`]);
  });

  it('makes no request and is false for an empty or missing bffBaseUrl', async () => {
    const empty = renderHook(() => usePublicFeatureFlag('', MESSAGE_ATTACHMENTS_FEATURE_FLAG));
    const missing = renderHook(() => usePublicFeatureFlag(undefined, MESSAGE_ATTACHMENTS_FEATURE_FLAG));
    await flush();
    expect(fetchMock).not.toHaveBeenCalled();
    expect(empty.result.current).toBe(false);
    expect(missing.result.current).toBe(false);
  });

  it('ignores a late answer after unmount', async () => {
    let release: (r: Response) => void = () => undefined;
    fetchMock.mockReturnValue(new Promise<Response>(resolve => (release = resolve)));
    const errorSpy = jest.spyOn(console, 'error').mockImplementation(() => undefined);
    const { unmount } = renderHook(() => usePublicFeatureFlag(HOST, MESSAGE_ATTACHMENTS_FEATURE_FLAG));
    unmount();
    await act(async () => {
      release(configResponse({ [MESSAGE_ATTACHMENTS_FEATURE_FLAG]: true }));
    });
    expect(errorSpy).not.toHaveBeenCalled();
    errorSpy.mockRestore();
  });

  it('reads false again when bffBaseUrl changes to a host that has not answered, and ignores the old host late answer', async () => {
    let releaseOld: (r: Response) => void = () => undefined;
    fetchMock.mockImplementation((url: string) =>
      url.startsWith(HOST)
        ? new Promise<Response>(resolve => (releaseOld = resolve))
        : Promise.resolve(configResponse({ [MESSAGE_ATTACHMENTS_FEATURE_FLAG]: false }))
    );
    const { result, rerender } = renderHook(
      ({ host }) => usePublicFeatureFlag(host, MESSAGE_ATTACHMENTS_FEATURE_FLAG),
      {
        initialProps: { host: HOST },
      }
    );
    rerender({ host: OTHER_HOST });
    await act(async () => {
      releaseOld(configResponse({ [MESSAGE_ATTACHMENTS_FEATURE_FLAG]: true }));
    });
    expect(result.current).toBe(false);
  });
});

describe('retry after a failed read (owner decision 2026-12-08)', () => {
  beforeEach(() => jest.useFakeTimers());
  afterEach(() => jest.useRealTimers());

  const settle = async () => {
    for (let i = 0; i < 5; i++) await act(async () => undefined);
  };
  const advance = async (ms: number) => {
    await act(async () => {
      jest.advanceTimersByTime(ms);
    });
    await settle();
  };

  it('asks once more after PUBLIC_CONFIG_RETRY_MS and shows the flag when the retry succeeds', async () => {
    fetchMock
      .mockResolvedValueOnce(configResponse({}, 429))
      .mockResolvedValueOnce(configResponse({ [MESSAGE_ATTACHMENTS_FEATURE_FLAG]: true }));
    const { result } = renderHook(() => usePublicFeatureFlag(HOST, MESSAGE_ATTACHMENTS_FEATURE_FLAG));
    await settle();
    expect(result.current).toBe(false);
    expect(fetchMock).toHaveBeenCalledTimes(1);

    await advance(PUBLIC_CONFIG_RETRY_MS - 1);
    expect(fetchMock).toHaveBeenCalledTimes(1);

    await advance(1);
    expect(fetchMock).toHaveBeenCalledTimes(2);
    expect(result.current).toBe(true);
  });

  it('retries only once per mount: a second failure stays false with no third request', async () => {
    fetchMock.mockRejectedValue(new TypeError('Failed to fetch'));
    const { result } = renderHook(() => usePublicFeatureFlag(HOST, MESSAGE_ATTACHMENTS_FEATURE_FLAG));
    await settle();
    await advance(PUBLIC_CONFIG_RETRY_MS);
    expect(fetchMock).toHaveBeenCalledTimes(2);
    await advance(PUBLIC_CONFIG_RETRY_MS * 3);
    expect(fetchMock).toHaveBeenCalledTimes(2);
    expect(result.current).toBe(false);
  });

  it('does not retry after unmount', async () => {
    fetchMock.mockResolvedValue(configResponse({}, 500));
    const { unmount } = renderHook(() => usePublicFeatureFlag(HOST, MESSAGE_ATTACHMENTS_FEATURE_FLAG));
    await settle();
    unmount();
    await advance(PUBLIC_CONFIG_RETRY_MS * 2);
    expect(fetchMock).toHaveBeenCalledTimes(1);
  });

  it('never re-reads after a successful read, even when the flag is false', async () => {
    fetchMock.mockResolvedValue(configResponse({ [MESSAGE_ATTACHMENTS_FEATURE_FLAG]: false }));
    renderHook(() => usePublicFeatureFlag(HOST, MESSAGE_ATTACHMENTS_FEATURE_FLAG));
    await settle();
    await advance(PUBLIC_CONFIG_RETRY_MS * 2);
    const later = renderHook(() => usePublicFeatureFlag(HOST, MESSAGE_ATTACHMENTS_FEATURE_FLAG));
    await settle();
    expect(later.result.current).toBe(false);
    expect(fetchMock).toHaveBeenCalledTimes(1);
  });

  it('two mounted hooks on one host share the retry request', async () => {
    fetchMock
      .mockResolvedValueOnce(configResponse({}, 429))
      .mockResolvedValue(configResponse({ [MESSAGE_ATTACHMENTS_FEATURE_FLAG]: true }));
    const a = renderHook(() => usePublicFeatureFlag(HOST, MESSAGE_ATTACHMENTS_FEATURE_FLAG));
    const b = renderHook(() => usePublicFeatureFlag(HOST, MESSAGE_ATTACHMENTS_FEATURE_FLAG));
    await settle();
    expect(fetchMock).toHaveBeenCalledTimes(1);
    await advance(PUBLIC_CONFIG_RETRY_MS);
    expect(fetchMock).toHaveBeenCalledTimes(2);
    expect(a.result.current).toBe(true);
    expect(b.result.current).toBe(true);
  });

  it('fetchPublicFeatureFlags shares a failure until PUBLIC_CONFIG_RETRY_MS has passed, then reads again', async () => {
    fetchMock
      .mockResolvedValueOnce(configResponse({}, 503))
      .mockResolvedValueOnce(configResponse({ [MESSAGE_ATTACHMENTS_FEATURE_FLAG]: true }));
    await expect(fetchPublicFeatureFlags(HOST)).resolves.toEqual({});
    await expect(fetchPublicFeatureFlags(HOST)).resolves.toEqual({});
    expect(fetchMock).toHaveBeenCalledTimes(1);
    jest.advanceTimersByTime(PUBLIC_CONFIG_RETRY_MS);
    await expect(fetchPublicFeatureFlags(HOST)).resolves.toEqual({ [MESSAGE_ATTACHMENTS_FEATURE_FLAG]: true });
    expect(fetchMock).toHaveBeenCalledTimes(2);
  });
});

describe('fetchPublicFeatureFlags', () => {
  it('keeps only boolean values', async () => {
    fetchMock.mockResolvedValue(configResponse({ a: true, b: false, c: 'true', d: 1, e: null }));
    await expect(fetchPublicFeatureFlags(HOST)).resolves.toEqual({ a: true, b: false });
  });

  it('resolves {} (never rejects) for an empty host', async () => {
    await expect(fetchPublicFeatureFlags('')).resolves.toEqual({});
    expect(fetchMock).not.toHaveBeenCalled();
  });
});

describe('one request and one cache with createPublicConfigStore (#4503)', () => {
  beforeEach(() => {
    jest.useFakeTimers();
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    jest.spyOn(console, 'info').mockImplementation(() => undefined);
  });
  afterEach(() => {
    jest.useRealTimers();
    jest.restoreAllMocks();
  });

  const stores = () => [createPublicConfigStore({ logLabel: 'A' }), createPublicConfigStore({ logLabel: 'B' })];

  it('two stores and the flag reader on one URL, all at once, send one request', async () => {
    fetchMock.mockResolvedValue(configResponse({ [MESSAGE_ATTACHMENTS_FEATURE_FLAG]: true }));
    const [a, b] = stores();

    const [, , flags] = await Promise.all([
      a.fetchPublicConfig(HOST),
      b.fetchPublicConfig(`${HOST}/`),
      fetchPublicFeatureFlags(`${HOST}/api`),
    ]);

    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(flags[MESSAGE_ATTACHMENTS_FEATURE_FLAG]).toBe(true);
    expect(a.getFeatureFlag(MESSAGE_ATTACHMENTS_FEATURE_FLAG)).toBe(true);
    expect(b.getFeatureFlag(MESSAGE_ATTACHMENTS_FEATURE_FLAG)).toBe(true);
  });

  it('agrees on a failure, and on the recovery after PUBLIC_CONFIG_RETRY_MS', async () => {
    fetchMock
      .mockResolvedValueOnce(configResponse({}, 429))
      .mockResolvedValue(configResponse({ [MESSAGE_ATTACHMENTS_FEATURE_FLAG]: true }));
    const [a] = stores();

    await expect(a.fetchPublicConfig(HOST)).resolves.toBeNull();
    await expect(fetchPublicFeatureFlags(HOST)).resolves.toEqual({});
    expect(a.getFeatureFlag(MESSAGE_ATTACHMENTS_FEATURE_FLAG)).toBe(false);
    expect(fetchMock).toHaveBeenCalledTimes(1);

    jest.advanceTimersByTime(PUBLIC_CONFIG_RETRY_MS);
    await expect(fetchPublicFeatureFlags(HOST)).resolves.toEqual({ [MESSAGE_ATTACHMENTS_FEATURE_FLAG]: true });
    expect(a.getFeatureFlag(MESSAGE_ATTACHMENTS_FEATURE_FLAG)).toBe(true);
    await expect(a.fetchPublicConfig(HOST)).resolves.not.toBeNull();
    expect(fetchMock).toHaveBeenCalledTimes(2);
  });
});
