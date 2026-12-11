/**
 * spaarkeai-word-add-in-r1 task 158 part 3c (owner ruling 2): a communication's association status changes ALONE through
 * its filing route, `PATCH /api/communications/{id}/filing` with a status-only body; the 200 body counts the email's
 * documents that stayed where they were. A refusal rejects with the server's words, whatever the injected fetch does.
 */

import { fakeResponse } from '../../../__mocks__/bffChildWriteFake';
import { ChildRecordWriteError, changeCommunicationStatusViaBff } from '../bffChildWriteAdapter';

const BFF = 'https://bff.example.com/';
const ID = '11111111-2222-3333-4444-555555555555';

describe('changeCommunicationStatusViaBff (task 158 part 3c)', () => {
  it('PATCHes the filing route with the status alone and reads the left-behind count', async () => {
    const fetchFn = jest.fn().mockResolvedValue(fakeResponse(200, { documentsLeftBehind: 2 }));

    const result = await changeCommunicationStatusViaBff(fetchFn, BFF, `{${ID.toUpperCase()}}`, 100000000);

    expect(fetchFn).toHaveBeenCalledTimes(1);
    expect(fetchFn.mock.calls[0][0]).toBe(`https://bff.example.com/api/communications/${ID}/filing`);
    expect(fetchFn.mock.calls[0][1].method).toBe('PATCH');
    expect(JSON.parse(fetchFn.mock.calls[0][1].body as string)).toEqual({ sprk_associationstatus: 100000000 });
    expect(result).toEqual({ documentsLeftBehind: 2 });
  });

  it('sends a null status as an explicit null (the body is still status-only)', async () => {
    const fetchFn = jest.fn().mockResolvedValue(fakeResponse(200, { documentsLeftBehind: 0 }));

    await changeCommunicationStatusViaBff(fetchFn, BFF, ID, null);

    expect(JSON.parse(fetchFn.mock.calls[0][1].body as string)).toEqual({ sprk_associationstatus: null });
  });

  it('an answer without a count says nothing about the documents (null), it does not claim 0', async () => {
    const fetchFn = jest.fn().mockResolvedValue(fakeResponse(200, {}));

    await expect(changeCommunicationStatusViaBff(fetchFn, BFF, ID, 100000000)).resolves.toEqual({
      documentsLeftBehind: null,
    });
  });

  it.each([403, 404, 409])('a returned %i refusal rejects with the server words and reasonCode', async status => {
    const fetchFn = jest
      .fn()
      .mockResolvedValue(fakeResponse(status, { detail: 'Refused by the service.', reasonCode: 'refile.denied' }));

    const error = await changeCommunicationStatusViaBff(fetchFn, BFF, ID, 100000000).catch((e: unknown) => e);

    expect(error).toBeInstanceOf(ChildRecordWriteError);
    expect(error).toMatchObject({ status, reasonCode: 'refile.denied', message: 'Refused by the service.' });
  });

  it('a refusal the host fetch THROWS (ApiError) becomes a ChildRecordWriteError', async () => {
    const thrown = Object.assign(new Error('The communication does not exist or is not visible.'), {
      name: 'ApiError',
      status: 403,
      problemDetails: { status: 403, detail: 'The communication does not exist or is not visible.', reasonCode: 'X' },
    });
    const fetchFn = jest.fn().mockRejectedValue(thrown);

    const error = await changeCommunicationStatusViaBff(fetchFn, BFF, ID, 100000000).catch((e: unknown) => e);

    expect(error).toBeInstanceOf(ChildRecordWriteError);
    expect(error).toMatchObject({ status: 403, reasonCode: 'X' });
  });
});
