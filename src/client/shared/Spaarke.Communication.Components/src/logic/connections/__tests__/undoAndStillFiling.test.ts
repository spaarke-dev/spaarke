/**
 * spaarkeai-word-add-in-r1 task 158 fix round 1.
 *
 * Finding 2: the BFF's 409 `refile_unfinished` on a status change is no refusal — the status was saved and some of the
 * email's documents are still being filed — so the Confirm is a success with `documentsStillFiling`. A real refusal (400,
 * 403, 404, or any other 409) stays an error.
 *
 * Finding 4 (uac-r2 Undo rulings, binding): the Undo keeps its order (clear the filing first, as the person, then reset the
 * status), and
 *   (a) refuses before ANY write when the host cannot reset the status;
 *   (c) a status reset that fails after the clear is a defined failure ("the filing was cleared, but the review status was
 *       not reset") with a retry, never a success;
 *   (e) reports the documents the clear left behind, as the Confirm does.
 */
import { ChildRecordWriteError } from '@spaarke/ui-components';
import {
  advanceAssociationStatus,
  bffAssociationStatus,
  clearPrimaryRegarding,
  resetAssociationStatus,
  type IResolverWriteContext,
} from '../ConnectionsWriteHandler';

const GUID = '11111111-1111-1111-1111-111111111111';
const SUGGESTED = 100000003;
const RESOLVED = 100000000;

const unfinished = () =>
  new ChildRecordWriteError(
    "The communication's change was saved, but some of its email documents are not filed with it yet (refile_unfinished).",
    409,
    'refile_unfinished'
  );

function ctx(overrides: Partial<IResolverWriteContext> = {}): IResolverWriteContext {
  return {
    webApi: { updateRecord: jest.fn().mockResolvedValue({}) } as unknown as IResolverWriteContext['webApi'],
    hostEntity: 'sprk_communication',
    hostRecordId: GUID,
    refileThroughBff: jest.fn().mockResolvedValue({ documentsLeftBehind: null }),
    associationStatusThroughBff: jest.fn().mockResolvedValue({ documentsLeftBehind: 0 }),
    ...overrides,
  };
}

const noFetch = jest.fn() as unknown as typeof fetch;

describe('finding 2: a 409 refile_unfinished on a status change is no refusal', () => {
  it('the Confirm is a success, flagged as documents still being filed', async () => {
    const c = ctx({
      associationStatusThroughBff: jest
        .fn()
        .mockResolvedValue({ documentsLeftBehind: null, documentsStillFiling: true }),
    });

    const res = await advanceAssociationStatus(c);

    expect(res).toMatchObject({ success: true, documentsStillFiling: true });
  });

  it('bffAssociationStatus maps the BFF 409 refile_unfinished to a saved change with documents still being filed', async () => {
    const fetchFn = jest.fn().mockResolvedValue({
      ok: false,
      status: 409,
      text: async () => JSON.stringify({ detail: 'saved, documents not filed yet', reasonCode: 'refile_unfinished' }),
      headers: new Headers({ 'content-type': 'application/problem+json' }),
    });

    const answer = await bffAssociationStatus(fetchFn, 'https://bff.example.com')('sprk_communication', GUID, RESOLVED);

    expect(answer).toEqual({ documentsLeftBehind: null, documentsStillFiling: true });
  });

  it.each([
    [400, 'child_record.not_filing'],
    [403, 'child_record.denied'],
    [404, 'child_record.not_found'],
    [409, 'record_owner.unsettled'],
  ])('a real refusal (%i %s) stays an error', async (status, reasonCode) => {
    const c = ctx({
      associationStatusThroughBff: jest
        .fn()
        .mockRejectedValue(new ChildRecordWriteError('Refused.', status, reasonCode)),
    });

    const res = await advanceAssociationStatus(c);

    expect(res.success).toBe(false);
    expect(res.error).toBe('Refused.');
    expect(res.documentsStillFiling).toBeFalsy();
  });
});

describe('finding 4: the Undo clears the filing first, then resets the status', () => {
  it('pins the order: the filing-only clear, then the status alone, both through the BFF', async () => {
    const c = ctx();

    const res = await clearPrimaryRegarding(c, '', noFetch, SUGGESTED);

    expect(res.success).toBe(true);
    const refile = c.refileThroughBff as jest.Mock;
    const status = c.associationStatusThroughBff as jest.Mock;
    expect(refile).toHaveBeenCalledTimes(1);
    expect(Object.keys(refile.mock.calls[0][2]).sort()).toEqual(
      [
        'sprk_RegardingRecordType@odata.bind',
        'sprk_regardingrecordid',
        'sprk_regardingrecordname',
        'sprk_regardingrecordnumber',
        'sprk_regardingrecordurl',
      ].sort()
    );
    expect(status).toHaveBeenCalledWith('sprk_communication', GUID, SUGGESTED);
    expect(refile.mock.invocationCallOrder[0]).toBeLessThan(status.mock.invocationCallOrder[0]);
    expect(c.webApi.updateRecord).not.toHaveBeenCalled();
  });

  it('(a) a host without the status function is refused before ANY write', async () => {
    const c = ctx({ associationStatusThroughBff: undefined });

    const res = await clearPrimaryRegarding(c, '', noFetch, SUGGESTED);

    expect(res.success).toBe(false);
    expect(res.error).toContain('not connected to the Spaarke service');
    expect(c.refileThroughBff).not.toHaveBeenCalled();
    expect(c.webApi.updateRecord).not.toHaveBeenCalled();
  });

  it('(c) a status reset that fails after the clear is a defined failure with a retry, never a success', async () => {
    const c = ctx({ associationStatusThroughBff: jest.fn().mockRejectedValueOnce(new Error('denied')) });

    const res = await clearPrimaryRegarding(c, '', noFetch, SUGGESTED);

    expect(res.success).toBe(false);
    expect(res.filingClearedStatusNotReset).toBe(true);
    expect(res.error).toBe('The filing was cleared, but the review status was not reset: denied');

    (c.associationStatusThroughBff as jest.Mock).mockResolvedValueOnce({ documentsLeftBehind: 0 });
    const retried = await resetAssociationStatus(c, SUGGESTED);

    expect(retried.success).toBe(true);
    expect((c.associationStatusThroughBff as jest.Mock).mock.calls[1]).toEqual(['sprk_communication', GUID, SUGGESTED]);
    expect(c.refileThroughBff).toHaveBeenCalledTimes(1);
  });

  it('(e) reports the documents its clear of the filing left behind', async () => {
    const c = ctx({ refileThroughBff: jest.fn().mockResolvedValue({ documentsLeftBehind: 2 }) });

    const res = await clearPrimaryRegarding(c, '', noFetch, null);

    expect(res).toMatchObject({ success: true, documentsLeftBehind: 2 });
  });

  it('a clear the BFF saved with documents still moving (409 refile_unfinished) still resets the status', async () => {
    const c = ctx({ refileThroughBff: jest.fn().mockRejectedValue(unfinished()) });

    const res = await clearPrimaryRegarding(c, '', noFetch, SUGGESTED);

    expect(res).toMatchObject({ success: true, documentsStillFiling: true });
    expect(c.associationStatusThroughBff).toHaveBeenCalledWith('sprk_communication', GUID, SUGGESTED);
  });

  it('a refused clear writes nothing else, the status included', async () => {
    const c = ctx({ refileThroughBff: jest.fn().mockRejectedValue(new ChildRecordWriteError('Not found.', 404, 'x')) });

    const res = await clearPrimaryRegarding(c, '', noFetch, SUGGESTED);

    expect(res).toMatchObject({ success: false, error: 'Not found.' });
    expect(c.associationStatusThroughBff).not.toHaveBeenCalled();
  });
});
