/**
 * memoWrites wiring (#3097): the memo create takes its BFF base URL from `@spaarke/auth`'s
 * `ensureAuthFromRuntimeConfig` and its fetch from `authenticatedFetch`; a failed bootstrap writes nothing.
 */

const mockEnsureAuth = jest.fn<Promise<string>, []>();
const mockCreateChildRecordViaBff = jest.fn();

jest.mock('@spaarke/auth', () => ({
  ensureAuthFromRuntimeConfig: () => mockEnsureAuth(),
  authenticatedFetch: jest.fn(),
}));
jest.mock('@spaarke/ui-components/utils/adapters/bffChildWriteAdapter', () => ({
  createChildRecordViaBff: (...args: unknown[]) => mockCreateChildRecordViaBff(...args),
}));

import { authenticatedFetch } from '@spaarke/auth';
import { createMemoThroughBff } from '../memoWrites';

describe('createMemoThroughBff', () => {
  beforeEach(() => jest.clearAllMocks());

  it('creates the memo with the bootstrapped BFF URL and the authenticated fetch', async () => {
    mockEnsureAuth.mockResolvedValueOnce('https://bff.from-auth.test');
    mockCreateChildRecordViaBff.mockResolvedValueOnce('memo-1');

    await expect(createMemoThroughBff({ sprk_name: 'n' })).resolves.toBe('memo-1');

    expect(mockCreateChildRecordViaBff).toHaveBeenCalledTimes(1);
    const [fetchFn, base, table, payload] = mockCreateChildRecordViaBff.mock.calls[0];
    expect(base).toBe('https://bff.from-auth.test');
    expect(table).toBe('sprk_memo');
    expect(payload).toEqual({ sprk_name: 'n' });
    expect(fetchFn).toBe(authenticatedFetch);
  });

  it('rejects with the bootstrap error and creates nothing when auth cannot start', async () => {
    const err = new Error('auth bootstrap failed');
    mockEnsureAuth.mockRejectedValueOnce(err);

    await expect(createMemoThroughBff({ sprk_name: 'n' })).rejects.toBe(err);
    expect(mockCreateChildRecordViaBff).not.toHaveBeenCalled();
  });
});
