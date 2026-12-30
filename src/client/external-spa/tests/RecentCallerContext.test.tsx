/**
 * #4817 — one `/me` answer is shared by the record windows for up to a minute, and forgotten when it may be wrong.
 *
 * What runs for real: `useCallerContext`, `recentCallerContext.ts`, `bff-client.ts` (`bffApiCall`, `getExternalUserContext`),
 * `backend-selection.ts` and `WorkforceHomeGate`. What is substituted: the token acquirer, the plane check, the account list
 * and `fetch`.
 */
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, render, renderHook } from '@testing-library/react';

vi.mock('../src/auth/msal-auth', async () => ({
  ...(await vi.importActual<typeof import('../src/auth/msal-auth')>('../src/auth/msal-auth')),
  acquireActiveBffToken: vi.fn(async () => 'test-token'),
  isWorkforceHomePlaneActive: () => true,
  accountsForActivePlane: () => [],
}));
vi.mock('@azure/msal-react', () => ({ useMsal: () => ({ instance: {}, accounts: [] }) }));

import { activateBackend, clearActiveBackend, type Backend } from '../src/auth/backend-selection';
import { bffApiBlob, bffApiCall, getExternalUserContext } from '../src/auth/bff-client';
import {
  CALLER_CONTEXT_REUSE_MS,
  forgetCallerContext,
  freshCallerContext,
  recentCallerContext,
} from '../src/auth/recentCallerContext';
import { WorkforceHomeGate } from '../src/components/auth/WorkforceHomeGate';
import { postFetch } from '../src/components/record/recordReads';
import { useCallerContext } from '../src/hooks/useCallerContext';
import { gridDataverseClient } from '../src/services/gridDataverseClient';

const ME = '/api/v1/external/me';
const backend = (key: string): Backend => ({
  customerKey: key,
  displayName: key,
  bffBaseUrl: `https://${key}.example.test`,
  bffAppId: '00000000-0000-0000-0000-000000000140',
});

let fetchMock: ReturnType<typeof vi.fn>;
/** Status of the next `/me` answers; 200 when empty. */
let meStatuses: number[];

const json = (status: number, body: unknown): Response =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const meCalls = (): number => fetchMock.mock.calls.filter(c => String(c[0]).endsWith(ME)).length;
const settle = (): Promise<void> => act(async () => void (await vi.advanceTimersByTimeAsync(0)));

/** Opens a record window's `/me` read, waits for its answer and closes it. */
async function openWindow(): Promise<string | undefined> {
  const { result, unmount } = renderHook(() => useCallerContext(true));
  await settle();
  const email = result.current?.email;
  unmount();
  return email;
}

beforeEach(() => {
  vi.useFakeTimers();
  meStatuses = [];
  fetchMock = vi.fn(async (url: string) => {
    if (!String(url).endsWith(ME)) return json(200, { value: [] });
    const status = meStatuses.shift() ?? 200;
    return json(status, { contactId: 'c', email: `answer-${meCalls()}`, projects: [] });
  });
  vi.stubGlobal('fetch', fetchMock);
  activateBackend('ciam', backend('one'));
});

afterEach(() => {
  clearActiveBackend();
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

describe('the answer is reused', () => {
  it('for windows opened one after the other within a minute', async () => {
    expect(await openWindow()).toBe('answer-1');
    await vi.advanceTimersByTimeAsync(CALLER_CONTEXT_REUSE_MS - 1);
    expect(await openWindow()).toBe('answer-1');
    expect(meCalls()).toBe(1);
  });

  it('while the first read is still in flight', async () => {
    const a = renderHook(() => useCallerContext(true));
    const b = renderHook(() => useCallerContext(true));
    await settle();
    expect(a.result.current?.email).toBe('answer-1');
    expect(b.result.current?.email).toBe('answer-1');
    expect(meCalls()).toBe(1);
  });

  it('after the record read every window sends, which is a POST', async () => {
    await openWindow();
    await postFetch('sprk_matter', '<fetch/>'); // the window's own read, so a changed path is caught here
    await openWindow();
    expect(meCalls()).toBe(1);
  });

  it('from the sign-in gate, which itself always asks the server', async () => {
    await openWindow();
    render(<WorkforceHomeGate>workspace</WorkforceHomeGate>);
    await settle();
    expect(document.body.textContent).toContain('workspace');
    expect(meCalls()).toBe(2);
    expect(await openWindow()).toBe('answer-2');
    expect(meCalls()).toBe(2);
  });
});

it('the answer is kept in memory only: nothing is added to browser storage', async () => {
  const stored = (): string => JSON.stringify([{ ...sessionStorage }, { ...localStorage }]);
  const before = stored();
  await openWindow();
  await openWindow();
  expect(stored()).toBe(before);
});

it('two windows that share a binder fault share its retry', async () => {
  vi.spyOn(console, 'warn').mockImplementation(() => undefined);
  let faults = 1;
  const real = fetchMock.getMockImplementation() as (url: string) => Promise<Response>;
  fetchMock.mockImplementation(async (url: string) =>
    faults-- > 0 ? json(503, { reasonCode: 'sdap.access.deny.contact_lookup_failed' }) : real(url)
  );
  const a = renderHook(() => useCallerContext(true));
  const b = renderHook(() => useCallerContext(true));
  await act(async () => void (await vi.advanceTimersByTimeAsync(1000)));
  expect(a.result.current?.email).toBe('answer-2');
  expect(b.result.current?.email).toBe('answer-2');
  expect(meCalls()).toBe(2);
});

it('each window gets its own object, so what is kept per opening is not shared', async () => {
  const a = renderHook(() => useCallerContext(true));
  const b = renderHook(() => useCallerContext(true));
  await settle();
  expect(a.result.current).toEqual(b.result.current);
  expect(a.result.current).not.toBe(b.result.current);
});

it('an old read that fails late does not drop a newer answer', async () => {
  let fail: (e: Error) => void = () => undefined;
  const old = freshCallerContext(() => new Promise((_, reject) => (fail = reject)));
  forgetCallerContext();
  await openWindow();
  fail(new Error('late'));
  await expect(old).rejects.toThrow('late');
  expect(await openWindow()).toBe('answer-1');
  expect(meCalls()).toBe(1);
});

describe('the server is asked again', () => {
  it('once the answer is a minute old', async () => {
    await openWindow();
    await vi.advanceTimersByTimeAsync(CALLER_CONTEXT_REUSE_MS);
    expect(await openWindow()).toBe('answer-2');
  });

  it.each(['POST', 'PATCH', 'DELETE', 'post'])('after a write (%s)', async method => {
    await openWindow();
    await bffApiCall('/api/v1/external/events/e', { method });
    expect(await openWindow()).toBe('answer-2');
  });

  it('after a write that failed (its effect is unknown)', async () => {
    await openWindow();
    fetchMock.mockRejectedValueOnce(new TypeError('network'));
    await expect(bffApiCall('/api/v1/external/events/e', { method: 'DELETE' })).rejects.toThrow('network');
    expect(await openWindow()).toBe('answer-2');
  });

  it('after a write, also when the earlier read was still in flight', async () => {
    let release: (r: Response) => void = () => undefined;
    fetchMock.mockImplementationOnce(() => new Promise<Response>(resolve => (release = resolve)));
    const early = renderHook(() => useCallerContext(true));
    await settle();
    await bffApiCall('/api/v1/external/events/e', { method: 'DELETE' });
    release(json(200, { contactId: 'c', email: 'before-the-write', projects: [] }));
    await settle();
    expect(early.result.current?.email).toBe('before-the-write');
    expect(await openWindow()).toBe('answer-2');
  });

  it('after a failed read', async () => {
    meStatuses = [500];
    expect(await openWindow()).toBeUndefined();
    expect(await openWindow()).toBe('answer-2');
  });

  describe.each([401, 403])('after a call was refused with %i', status => {
    it.each<[string, () => Promise<unknown>]>([
      ['a read', () => bffApiCall('/api/v1/external/matters/m/events')],
      ['a file', () => bffApiBlob('/api/v1/external/matters/m/documents/d/content')],
      ['a record read', () => postFetch('sprk_matter', '<fetch/>')],
      ['a grid read', () => gridDataverseClient.retrieveMultipleRecords('sprk_matter', '<fetch/>')],
    ])('%s; the refusal still reaches its caller', async (_label, call) => {
      await openWindow();
      fetchMock.mockImplementationOnce(async () => json(status, {}));
      if (status === 401) fetchMock.mockImplementationOnce(async () => json(status, {})); // the one retry
      await expect(call()).rejects.toThrow();
      expect(await openWindow()).toBe('answer-2');
    });
  });

  it('but not after a call that failed for another reason', async () => {
    await openWindow();
    fetchMock.mockImplementationOnce(async () => json(404, {}));
    await expect(bffApiCall('/api/v1/external/matters/m/events')).rejects.toThrow();
    expect(await openWindow()).toBe('answer-1');
  });

  it.each([null, {}])('after an empty answer (%j)', async empty => {
    fetchMock.mockImplementationOnce(async () => json(200, empty));
    expect(await openWindow()).toBeUndefined();
    expect(await openWindow()).toBe('answer-2');
  });

  it('for the next window after Refresh; the open one keeps its answer', async () => {
    const open = renderHook(({ attempt }) => useCallerContext(true, attempt), { initialProps: { attempt: 0 } });
    await settle();
    open.rerender({ attempt: 1 });
    await settle();
    expect(open.result.current?.email).toBe('answer-1');
    expect(await openWindow()).toBe('answer-2');
  });

  it('after sign-out alone', async () => {
    await openWindow();
    clearActiveBackend();
    const load = vi.fn(getExternalUserContext);
    await expect(recentCallerContext(load)).rejects.toThrow('No backend is active');
    expect(load).toHaveBeenCalledTimes(1);
  });

  it('for another backend', async () => {
    await openWindow();
    activateBackend('ciam', backend('two'));
    await openWindow();
    expect(String(fetchMock.mock.calls.at(-1)?.[0])).toBe(`https://two.example.test${ME}`);
    expect(meCalls()).toBe(2);
  });

  it('when the clock was set back', async () => {
    await openWindow();
    vi.setSystemTime(Date.now() - 3_600_000);
    expect(await openWindow()).toBe('answer-2');
  });
});
