/**
 * bffWrites wiring (#3097): the re-file takes its BFF base URL from `@spaarke/auth`'s `ensureAuthFromRuntimeConfig`
 * (the jest.config.js stub) and its fetch from `authenticatedFetch`; a failed bootstrap re-files nothing.
 */

const mockRefile = jest.fn();
const mockBffRefile = jest.fn((..._args: unknown[]) => mockRefile);

jest.mock('@spaarke/communication-components/logic/connections', () => ({
  bffRefile: (...args: unknown[]) => mockBffRefile(...args),
}));

import { authenticatedFetch, ensureAuthFromRuntimeConfig } from '@spaarke/auth';
import { refileThroughBff } from '../CommunicationConnections/bffWrites';

const mockEnsureAuth = ensureAuthFromRuntimeConfig as unknown as jest.Mock<Promise<string>, []>;

describe('refileThroughBff', () => {
  beforeEach(() => jest.clearAllMocks());

  it('re-files through bffRefile with the bootstrapped BFF URL and the authenticated fetch', async () => {
    mockEnsureAuth.mockResolvedValueOnce('https://bff.from-auth.test');
    mockRefile.mockResolvedValueOnce(undefined);

    await refileThroughBff('sprk_communication', 'c-1', { sprk_regardingmatter: null });

    expect(mockBffRefile).toHaveBeenCalledTimes(1);
    expect(mockBffRefile).toHaveBeenCalledWith(authenticatedFetch, 'https://bff.from-auth.test');
    expect(mockRefile).toHaveBeenCalledWith('sprk_communication', 'c-1', { sprk_regardingmatter: null });
  });

  it('rejects with the bootstrap error and re-files nothing when auth cannot start', async () => {
    const err = new Error('auth bootstrap failed');
    mockEnsureAuth.mockRejectedValueOnce(err);

    await expect(refileThroughBff('sprk_communication', 'c-1', {})).rejects.toBe(err);
    expect(mockBffRefile).not.toHaveBeenCalled();
    expect(mockRefile).not.toHaveBeenCalled();
  });
});
