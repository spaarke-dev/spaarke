/**
 * spaarkeai-word-add-in-r1 task 158 fix round 3, item 4.
 *
 * The BFF's 409 `refile_unfinished` on a FILING write (a Confirm's filing, an unlink) is no refusal: the change was saved and
 * some of the email's documents are still being filed, which the server's alignment pass finishes. So `applyRegardingSelection`
 * and `unlinkRegarding` answer it as a success flagged `documentsStillFiling`, as round 1 did for the status change and the
 * Undo's clear. A real refusal (400, 403, 404, or any other 409) stays an error.
 */
import { ChildRecordWriteError } from '@spaarke/ui-components';
import {
  _resetNavPropCacheForTests,
  applyRegardingSelection,
  unlinkRegarding,
  type IResolverWriteContext,
} from '../ConnectionsWriteHandler';

const GUID = '11111111-1111-1111-1111-111111111111';
const MATTER = '22222222-2222-2222-2222-222222222222';

const unfinished = () =>
  new ChildRecordWriteError(
    "The communication's change was saved, but some of its email documents are not filed with it yet (refile_unfinished).",
    409,
    'refile_unfinished'
  );

const NAV_PROPS = {
  ok: true,
  json: async () => ({
    value: [
      {
        ReferencingAttribute: 'sprk_regardingmatter',
        ReferencingEntityNavigationPropertyName: 'sprk_RegardingMatter',
        ReferencedEntity: 'sprk_matter',
      },
    ],
  }),
};

function ctx(refile: jest.Mock): IResolverWriteContext {
  return {
    webApi: {
      updateRecord: jest.fn().mockResolvedValue({}),
      retrieveMultipleRecords: jest.fn().mockResolvedValue({ entities: [] }),
    } as unknown as IResolverWriteContext['webApi'],
    hostEntity: 'sprk_communication',
    hostRecordId: GUID,
    refileThroughBff: refile,
    associationStatusThroughBff: jest.fn().mockResolvedValue({ documentsLeftBehind: 0 }),
  };
}

const fetchImpl = () => jest.fn().mockResolvedValue(NAV_PROPS) as unknown as typeof fetch;
const selection = { entityType: 'sprk_matter', recordId: MATTER, recordName: 'Acme v Beta' };

beforeEach(() => _resetNavPropCacheForTests());

describe('applyRegardingSelection: a 409 refile_unfinished on the filing is no refusal', () => {
  it('is a success flagged documentsStillFiling, carrying what it wrote', async () => {
    const refile = jest.fn().mockRejectedValue(unfinished());

    const res = await applyRegardingSelection(ctx(refile), selection, undefined, fetchImpl());

    expect(res.success).toBe(true);
    expect(res.documentsStillFiling).toBe(true);
    expect(res.error).toBeUndefined();
    expect(res.catalogEntry?.entityType).toBe('sprk_matter');
    expect(res.payload).toHaveProperty(['sprk_RegardingMatter@odata.bind']);
  });

  it('a plain success carries no documentsStillFiling flag', async () => {
    const res = await applyRegardingSelection(ctx(jest.fn().mockResolvedValue({})), selection, undefined, fetchImpl());

    expect(res.success).toBe(true);
    expect(res.documentsStillFiling).toBeUndefined();
  });

  it.each([
    [400, 'child_record.not_filing'],
    [403, 'child_record.denied'],
    [404, 'child_record.not_found'],
    [409, 'record_owner.unsettled'],
  ])('a real refusal (%i %s) stays an error', async (status, reasonCode) => {
    const refile = jest.fn().mockRejectedValue(new ChildRecordWriteError('refused', status, reasonCode));

    const res = await applyRegardingSelection(ctx(refile), selection, undefined, fetchImpl());

    expect(res.success).toBe(false);
    expect(res.error).toBe('refused');
    expect(res.documentsStillFiling).toBeUndefined();
  });
});

describe('unlinkRegarding: a 409 refile_unfinished on the unlink is no refusal', () => {
  it('is a success flagged documentsStillFiling', async () => {
    const refile = jest.fn().mockRejectedValue(unfinished());

    const res = await unlinkRegarding(ctx(refile), 'sprk_matter', fetchImpl());

    expect(res).toEqual({ success: true, documentsStillFiling: true });
    expect(refile).toHaveBeenCalledWith('sprk_communication', GUID, { 'sprk_RegardingMatter@odata.bind': null });
  });

  it.each([
    [400, 'child_record.not_filing'],
    [403, 'child_record.denied'],
    [409, 'record_owner.unsettled'],
  ])('a real refusal (%i %s) stays an error', async (status, reasonCode) => {
    const refile = jest.fn().mockRejectedValue(new ChildRecordWriteError('refused', status, reasonCode));

    const res = await unlinkRegarding(ctx(refile), 'sprk_matter', fetchImpl());

    expect(res).toEqual({ success: false, error: 'refused' });
  });
});
