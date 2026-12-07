/**
 * spaarkeai-word-add-in-r1 task 158 fix round 1.
 *
 * Finding 2: a 409 `refile_unfinished` from the filing route says the change WAS saved and some of the email's documents
 * are still being filed. For a status change that is no refusal: `changeCommunicationStatusViaBff` resolves with
 * `documentsStillFiling`. Any other refusal (another 409 included) still rejects.
 *
 * Finding 4(e): the filing PATCH answers 200 with `documentsLeftBehind` when a clear left documents behind, and 204
 * otherwise; `updateChildRecordViaBff` reads the count from a 200 and says nothing (null) on a 204.
 */

import { fakeResponse } from '../../../__mocks__/bffChildWriteFake';
import {
  ChildRecordWriteError,
  REFILE_UNFINISHED_CODE,
  changeCommunicationStatusViaBff,
  isRefileUnfinished,
  updateChildRecordViaBff,
} from '../bffChildWriteAdapter';

const BFF = 'https://bff.example.com/';
const ID = '11111111-2222-3333-4444-555555555555';

const unfinishedBody = {
  detail:
    "The communication's change was saved, but some of its email documents are not filed with it yet (refile_unfinished).",
  reasonCode: REFILE_UNFINISHED_CODE,
};

describe('a 409 refile_unfinished on a status change (finding 2)', () => {
  it('resolves as saved, with documents still being filed', async () => {
    const fetchFn = jest.fn().mockResolvedValue(fakeResponse(409, unfinishedBody));

    await expect(changeCommunicationStatusViaBff(fetchFn, BFF, ID, 100000000)).resolves.toEqual({
      documentsLeftBehind: null,
      documentsStillFiling: true,
    });
  });

  it('resolves the same way when the host fetch THROWS it (ApiError)', async () => {
    const thrown = Object.assign(new Error(unfinishedBody.detail), {
      name: 'ApiError',
      status: 409,
      problemDetails: { status: 409, ...unfinishedBody },
    });
    const fetchFn = jest.fn().mockRejectedValue(thrown);

    await expect(changeCommunicationStatusViaBff(fetchFn, BFF, ID, 100000000)).resolves.toEqual({
      documentsLeftBehind: null,
      documentsStillFiling: true,
    });
  });

  it('a 409 with any other reason code still rejects', async () => {
    const fetchFn = jest
      .fn()
      .mockResolvedValue(
        fakeResponse(409, { detail: 'The owner could not be settled.', reasonCode: 'record_owner.unsettled' })
      );

    const error = await changeCommunicationStatusViaBff(fetchFn, BFF, ID, 100000000).catch((e: unknown) => e);

    expect(error).toBeInstanceOf(ChildRecordWriteError);
    expect(error).toMatchObject({ status: 409, reasonCode: 'record_owner.unsettled' });
  });

  it('isRefileUnfinished is true only for a 409 with that code', () => {
    expect(isRefileUnfinished(new ChildRecordWriteError('x', 409, REFILE_UNFINISHED_CODE))).toBe(true);
    expect(isRefileUnfinished(new ChildRecordWriteError('x', 400, REFILE_UNFINISHED_CODE))).toBe(false);
    expect(isRefileUnfinished(new ChildRecordWriteError('x', 409, 'other'))).toBe(false);
    expect(isRefileUnfinished(new Error('x'))).toBe(false);
    expect(isRefileUnfinished(undefined)).toBe(false);
  });
});

describe('updateChildRecordViaBff and the left-behind count (finding 4e)', () => {
  it('reads the count from a 200', async () => {
    const fetchFn = jest.fn().mockResolvedValue(fakeResponse(200, { documentsLeftBehind: 1 }));

    await expect(
      updateChildRecordViaBff(fetchFn, BFF, 'sprk_communication', ID, { sprk_regardingrecordid: null })
    ).resolves.toEqual({ documentsLeftBehind: 1 });
  });

  it('says nothing about the documents on a 204', async () => {
    const fetchFn = jest.fn().mockResolvedValue(fakeResponse(204));

    await expect(
      updateChildRecordViaBff(fetchFn, BFF, 'sprk_communication', ID, { sprk_regardingrecordid: null })
    ).resolves.toEqual({ documentsLeftBehind: null });
  });
});
