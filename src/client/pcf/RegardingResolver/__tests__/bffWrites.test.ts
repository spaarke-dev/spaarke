/**
 * bffWrites wiring (#3097): the re-file takes its BFF base URL from `@spaarke/auth`'s `ensureAuthFromRuntimeConfig`
 * (the jest.config.js stub) and its fetch from `authenticatedFetch`; a failed bootstrap re-files nothing.
 */

const mockUpdateChildRecordViaBff = jest.fn();

jest.mock('@spaarke/ui-components/dist/utils/adapters/bffChildWriteAdapter', () => ({
  updateChildRecordViaBff: (...args: unknown[]) => mockUpdateChildRecordViaBff(...args),
}));

import { authenticatedFetch, ensureAuthFromRuntimeConfig } from '@spaarke/auth';
import { refileThroughBff } from '../RegardingResolver/handlers/bffWrites';

const mockEnsureAuth = ensureAuthFromRuntimeConfig as unknown as jest.Mock<Promise<string>, []>;

describe('refileThroughBff', () => {
  beforeEach(() => jest.clearAllMocks());

  it('re-files through the BFF with the bootstrapped BFF URL and the authenticated fetch', async () => {
    mockEnsureAuth.mockResolvedValueOnce('https://bff.from-auth.test');
    mockUpdateChildRecordViaBff.mockResolvedValueOnce(undefined);

    await refileThroughBff('sprk_todo', 't-1', { sprk_regardingmatter: null });

    expect(mockUpdateChildRecordViaBff).toHaveBeenCalledTimes(1);
    expect(mockUpdateChildRecordViaBff).toHaveBeenCalledWith(
      authenticatedFetch,
      'https://bff.from-auth.test',
      'sprk_todo',
      't-1',
      { sprk_regardingmatter: null }
    );
  });

  it('rejects with the bootstrap error and re-files nothing when auth cannot start', async () => {
    const err = new Error('auth bootstrap failed');
    mockEnsureAuth.mockRejectedValueOnce(err);

    await expect(refileThroughBff('sprk_todo', 't-1', {})).rejects.toBe(err);
    expect(mockUpdateChildRecordViaBff).not.toHaveBeenCalled();
  });
});
