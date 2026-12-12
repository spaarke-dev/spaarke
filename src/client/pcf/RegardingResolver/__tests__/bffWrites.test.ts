/**
 * bffWrites wiring (#3097): the re-file takes its BFF base URL from `@spaarke/auth`'s `ensureAuthFromRuntimeConfig`
 * (the jest.config.js stub) and its fetch from `authenticatedFetch`; a failed bootstrap re-files nothing.
 */

const mockUpdateChildRecordViaBff = jest.fn();

jest.mock('@spaarke/ui-components/dist/utils/adapters/bffChildWriteAdapter', () => ({
  ...jest.requireActual('@spaarke/ui-components/dist/utils/adapters/bffChildWriteAdapter'),
  updateChildRecordViaBff: (...args: unknown[]) => mockUpdateChildRecordViaBff(...args),
}));

import { authenticatedFetch, ensureAuthFromRuntimeConfig } from '@spaarke/auth';
import { ChildRecordWriteError } from '@spaarke/ui-components/dist/utils/adapters/bffChildWriteAdapter';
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

  // spaarkeai-word-add-in-r1 task 158 fix round 3 (item 4): the BFF's 409 refile_unfinished is no refusal — the re-file was
  // saved and some of the email's documents are still being filed.
  it('resolves documentsStillFiling on the BFF 409 refile_unfinished (saved, no refusal)', async () => {
    mockEnsureAuth.mockResolvedValueOnce('https://bff.from-auth.test');
    mockUpdateChildRecordViaBff.mockRejectedValueOnce(
      new ChildRecordWriteError('saved, documents not filed yet', 409, 'refile_unfinished')
    );

    await expect(refileThroughBff('sprk_communication', 'c-1', {})).resolves.toEqual({ documentsStillFiling: true });
  });

  it('resolves no flag on a plain success', async () => {
    mockEnsureAuth.mockResolvedValueOnce('https://bff.from-auth.test');
    mockUpdateChildRecordViaBff.mockResolvedValueOnce(undefined);

    await expect(refileThroughBff('sprk_communication', 'c-1', {})).resolves.toEqual({});
  });

  it.each([
    [403, 'child_record.denied'],
    [409, 'record_owner.unsettled'],
  ])('a real refusal (%i %s) still rejects with the server error', async (status, reasonCode) => {
    mockEnsureAuth.mockResolvedValueOnce('https://bff.from-auth.test');
    const refusal = new ChildRecordWriteError('refused', status, reasonCode);
    mockUpdateChildRecordViaBff.mockRejectedValueOnce(refusal);

    await expect(refileThroughBff('sprk_communication', 'c-1', {})).rejects.toBe(refusal);
  });
});
