/**
 * SmartTodo child-record writes through the BFF. Ontology task 234 (#3279, D-233): a to-do's status change goes through
 * `PATCH /api/v1/child-records/sprk_todo/{id}` (the shared `updateChildRecordViaBff`), which refuses closing an open
 * inquiry's outcome To Do; its error reaches the caller unchanged (nothing is written as the user through Xrm.WebApi).
 */

const mockUpdateChildRecordViaBff = jest.fn();
const mockCreateChildRecordViaBff = jest.fn();
const mockAuthenticatedFetch = jest.fn();
const mockEnsureAuth = jest.fn(async (): Promise<string> => 'https://bff.example');

jest.mock('@spaarke/auth', () => ({
  authenticatedFetch: (...args: unknown[]) => mockAuthenticatedFetch(...args),
  ensureAuthFromRuntimeConfig: () => mockEnsureAuth(),
}));

const mockRealAdapter = jest.fn((): boolean => false);
jest.mock('@spaarke/ui-components', () => {
  // Fix round 1 (F2-1): a test can run the REAL adapter (built dist), to prove what a host's thrown ApiError becomes.
  const real = jest.requireActual('@spaarke/ui-components/utils/adapters/bffChildWriteAdapter');
  return {
    createChildRecordViaBff: (...args: unknown[]) => mockCreateChildRecordViaBff(...args),
    updateChildRecordViaBff: (...args: unknown[]) =>
      mockRealAdapter() ? real.updateChildRecordViaBff(...args) : mockUpdateChildRecordViaBff(...args),
  };
});

import { authenticatedFetch } from '@spaarke/auth';
import { createTodoThroughBff, updateTodoThroughBff } from '../childRecordWrites';

describe('updateTodoThroughBff (task 234)', () => {
  beforeEach(() => jest.clearAllMocks());

  it('PATCHes the to-do through the BFF with the columns given', async () => {
    mockUpdateChildRecordViaBff.mockResolvedValueOnce(undefined);
    await updateTodoThroughBff('t-1', { statecode: 1, statuscode: 2 });
    expect(mockUpdateChildRecordViaBff).toHaveBeenCalledTimes(1);
    const [fetchFn, base, table, id, payload] = mockUpdateChildRecordViaBff.mock.calls[0];
    expect(typeof fetchFn).toBe('function');
    expect(base).toBe('https://bff.example');
    expect(table).toBe('sprk_todo');
    expect(id).toBe('t-1');
    expect(payload).toEqual({ statecode: 1, statuscode: 2 });
  });

  it("a refusal the host's fetch throws (ApiError 409) rejects as a ChildRecordWriteError with its reasonCode", async () => {
    mockRealAdapter.mockReturnValue(true);
    mockAuthenticatedFetch.mockRejectedValueOnce(
      Object.assign(new Error('server words'), {
        name: 'ApiError',
        status: 409,
        problemDetails: { status: 409, detail: 'server words', reasonCode: 'inquiry.disposition_required' },
      })
    );
    await expect(updateTodoThroughBff('t-1', { statecode: 1, statuscode: 659490002 })).rejects.toMatchObject({
      name: 'ChildRecordWriteError',
      status: 409,
      reasonCode: 'inquiry.disposition_required',
    });
    expect(mockAuthenticatedFetch).toHaveBeenCalledTimes(1);
    mockRealAdapter.mockReturnValue(false);
  });

  it('rejects with the auth bootstrap error and writes nothing when auth cannot start (#3097)', async () => {
    const err = new Error('auth bootstrap failed');
    mockEnsureAuth.mockRejectedValueOnce(err);

    await expect(updateTodoThroughBff('t-1', { statecode: 1 })).rejects.toBe(err);
    expect(mockUpdateChildRecordViaBff).not.toHaveBeenCalled();
  });
});

describe('createTodoThroughBff (#3097 wiring)', () => {
  beforeEach(() => jest.clearAllMocks());

  it('creates the to-do with the bootstrapped BFF URL and the authenticated fetch', async () => {
    mockEnsureAuth.mockResolvedValueOnce('https://bff.from-auth.test');
    mockCreateChildRecordViaBff.mockResolvedValueOnce('todo-1');

    await expect(createTodoThroughBff({ sprk_name: 'n' })).resolves.toBe('todo-1');

    expect(mockCreateChildRecordViaBff).toHaveBeenCalledTimes(1);
    expect(mockCreateChildRecordViaBff).toHaveBeenCalledWith(authenticatedFetch, 'https://bff.from-auth.test', 'sprk_todo', {
      sprk_name: 'n',
    });
  });

  it('rejects with the auth bootstrap error and creates nothing when auth cannot start', async () => {
    const err = new Error('auth bootstrap failed');
    mockEnsureAuth.mockRejectedValueOnce(err);

    await expect(createTodoThroughBff({ sprk_name: 'n' })).rejects.toBe(err);
    expect(mockCreateChildRecordViaBff).not.toHaveBeenCalled();
  });
});
