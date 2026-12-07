/**
 * bffWrites wiring (#3097): the re-file takes its BFF base URL from `@spaarke/auth`'s `ensureAuthFromRuntimeConfig`
 * (the jest.config.js stub) and its fetch from `authenticatedFetch`; a failed bootstrap re-files nothing. Task 158 part 3c:
 * the association status change takes the same bootstrap and fetch.
 */

const mockRefile = jest.fn();
const mockBffRefile = jest.fn((..._args: unknown[]) => mockRefile);
const mockStatusChange = jest.fn();
const mockBffAssociationStatus = jest.fn((..._args: unknown[]) => mockStatusChange);

jest.mock('@spaarke/communication-components/logic/connections', () => ({
  bffRefile: (...args: unknown[]) => mockBffRefile(...args),
  bffAssociationStatus: (...args: unknown[]) => mockBffAssociationStatus(...args),
}));

import { authenticatedFetch, ensureAuthFromRuntimeConfig } from '@spaarke/auth';
import { associationStatusThroughBff, refileThroughBff } from '../CommunicationConnections/bffWrites';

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

describe('associationStatusThroughBff (task 158 part 3c)', () => {
  beforeEach(() => jest.clearAllMocks());

  it('changes the status through bffAssociationStatus with the bootstrapped BFF URL and the authenticated fetch', async () => {
    mockEnsureAuth.mockResolvedValueOnce('https://bff.from-auth.test');
    mockStatusChange.mockResolvedValueOnce({ documentsLeftBehind: 1 });

    await expect(associationStatusThroughBff('sprk_communication', 'c-1', 100000000)).resolves.toEqual({
      documentsLeftBehind: 1,
    });

    expect(mockEnsureAuth).toHaveBeenCalledTimes(1);
    expect(mockBffAssociationStatus).toHaveBeenCalledTimes(1);
    expect(mockBffAssociationStatus).toHaveBeenCalledWith(authenticatedFetch, 'https://bff.from-auth.test');
    expect(mockStatusChange).toHaveBeenCalledWith('sprk_communication', 'c-1', 100000000);
  });

  it('rejects with the bootstrap error and changes nothing when auth cannot start', async () => {
    const err = new Error('auth bootstrap failed');
    mockEnsureAuth.mockRejectedValueOnce(err);

    await expect(associationStatusThroughBff('sprk_communication', 'c-1', null)).rejects.toBe(err);
    expect(mockBffAssociationStatus).not.toHaveBeenCalled();
    expect(mockStatusChange).not.toHaveBeenCalled();
  });
});
