/**
 * childRecordWrites wiring (#3097): both BFF writes take their base URL from `@spaarke/auth`'s
 * `ensureAuthFromRuntimeConfig` and their fetch from `authenticatedFetch`; a failed bootstrap writes nothing.
 */

const mockEnsureAuth = jest.fn<Promise<string>, []>();
const mockCreateChildRecordViaBff = jest.fn();
const mockUpdateChildRecordViaBff = jest.fn();

jest.mock('@spaarke/auth', () => ({
  ensureAuthFromRuntimeConfig: () => mockEnsureAuth(),
  authenticatedFetch: jest.fn(),
}));
jest.mock('@spaarke/ui-components', () => ({
  createChildRecordViaBff: (...args: unknown[]) => mockCreateChildRecordViaBff(...args),
  updateChildRecordViaBff: (...args: unknown[]) => mockUpdateChildRecordViaBff(...args),
}));

import { authenticatedFetch } from '@spaarke/auth';
import { createChildThroughBff, refileEventThroughBff } from '../childRecordWrites';

const URL_FROM_AUTH = 'https://bff.from-auth.test';

describe('createChildThroughBff', () => {
  beforeEach(() => jest.clearAllMocks());

  it('creates the row with the bootstrapped BFF URL and the authenticated fetch', async () => {
    mockEnsureAuth.mockResolvedValueOnce(URL_FROM_AUTH);
    mockCreateChildRecordViaBff.mockResolvedValueOnce('todo-1');

    await expect(createChildThroughBff('sprk_todo', { sprk_name: 'n' })).resolves.toBe('todo-1');

    expect(mockCreateChildRecordViaBff).toHaveBeenCalledTimes(1);
    expect(mockCreateChildRecordViaBff).toHaveBeenCalledWith(authenticatedFetch, URL_FROM_AUTH, 'sprk_todo', {
      sprk_name: 'n',
    });
  });

  it('rejects with the bootstrap error and creates nothing when auth cannot start', async () => {
    const err = new Error('auth bootstrap failed');
    mockEnsureAuth.mockRejectedValueOnce(err);

    await expect(createChildThroughBff('sprk_todo', {})).rejects.toBe(err);
    expect(mockCreateChildRecordViaBff).not.toHaveBeenCalled();
  });
});

describe('refileEventThroughBff', () => {
  beforeEach(() => jest.clearAllMocks());

  it('re-files the event with the bootstrapped BFF URL and the authenticated fetch', async () => {
    mockEnsureAuth.mockResolvedValueOnce(URL_FROM_AUTH);
    mockUpdateChildRecordViaBff.mockResolvedValueOnce(undefined);

    await refileEventThroughBff('evt-1', { sprk_regardingmatter: null });

    expect(mockUpdateChildRecordViaBff).toHaveBeenCalledTimes(1);
    expect(mockUpdateChildRecordViaBff).toHaveBeenCalledWith(authenticatedFetch, URL_FROM_AUTH, 'sprk_event', 'evt-1', {
      sprk_regardingmatter: null,
    });
  });

  it('rejects with the bootstrap error and re-files nothing when auth cannot start', async () => {
    const err = new Error('auth bootstrap failed');
    mockEnsureAuth.mockRejectedValueOnce(err);

    await expect(refileEventThroughBff('evt-1', {})).rejects.toBe(err);
    expect(mockUpdateChildRecordViaBff).not.toHaveBeenCalled();
  });
});
