/**
 * spaarkeai-word-add-in-r1 task 158 part 3c (owner ruling 2): the review's association status (Confirm → Resolved, Undo →
 * the prior status) is changed ALONE through the BFF's filing route — the caller's own update, which files the email's
 * documents with a Resolved communication. No `webApi.updateRecord` write of `sprk_associationstatus` remains; a host
 * without the BFF status change is refused and writes nothing from the client.
 */
import * as fs from 'fs';
import * as path from 'path';
import { advanceAssociationStatus, bffAssociationStatus } from '../ConnectionsWriteHandler';

const GUID = '11111111-1111-1111-1111-111111111111';
const RESOLVED = 100000000;

function ctx(statusChange?: jest.Mock) {
  return {
    webApi: { updateRecord: jest.fn().mockResolvedValue({}) },
    hostEntity: 'sprk_communication',
    hostRecordId: `{${GUID.toUpperCase()}}`,
    refileThroughBff: jest.fn().mockResolvedValue(undefined),
    associationStatusThroughBff: statusChange,
  };
}

describe('advanceAssociationStatus through the BFF (task 158 part 3c)', () => {
  it('sends Resolved alone through the BFF and returns the left-behind count', async () => {
    const statusChange = jest.fn().mockResolvedValue({ documentsLeftBehind: 3 });
    const c = ctx(statusChange);

    const res = await advanceAssociationStatus(c);

    expect(res).toEqual({ success: true, documentsLeftBehind: 3 });
    expect(statusChange).toHaveBeenCalledWith('sprk_communication', GUID.toLowerCase(), RESOLVED);
    expect(c.webApi.updateRecord).not.toHaveBeenCalled();
    expect(c.refileThroughBff).not.toHaveBeenCalled();
  });

  it('a refusal is success:false with the server words, and nothing goes through webApi', async () => {
    const statusChange = jest.fn().mockRejectedValue(new Error('The communication does not exist or is not visible.'));
    const c = ctx(statusChange);

    const res = await advanceAssociationStatus(c);

    expect(res.success).toBe(false);
    expect(res.error).toBe('The communication does not exist or is not visible.');
    expect(c.webApi.updateRecord).not.toHaveBeenCalled();
  });

  it('a host without the BFF status change is REFUSED and writes nothing from the client', async () => {
    const c = ctx(undefined);

    const res = await advanceAssociationStatus(c);

    expect(res.success).toBe(false);
    expect(res.error).toMatch(/not connected to the Spaarke service/);
    expect(c.webApi.updateRecord).not.toHaveBeenCalled();
  });
});

describe('bffAssociationStatus (task 158 part 3c)', () => {
  it('PATCHes the communication filing route with the status alone, through the injected fetch', async () => {
    const fetchFn = jest.fn().mockResolvedValue({
      ok: true,
      status: 200,
      json: async () => ({ documentsLeftBehind: 1 }),
    });
    const baseUrl = jest.fn(() => 'https://bff.example.com');

    const result = await bffAssociationStatus(fetchFn as never, baseUrl)('sprk_communication', GUID, RESOLVED);

    expect(result).toEqual({ documentsLeftBehind: 1 });
    expect(baseUrl).toHaveBeenCalled(); // read at write time, not when built
    expect(fetchFn).toHaveBeenCalledTimes(1);
    expect(fetchFn.mock.calls[0][0]).toBe(`https://bff.example.com/api/communications/${GUID}/filing`);
    expect(fetchFn.mock.calls[0][1].method).toBe('PATCH');
    expect(JSON.parse(fetchFn.mock.calls[0][1].body)).toEqual({ sprk_associationstatus: RESOLVED });
  });

  it('refuses a host table that is no communication, without calling the BFF', async () => {
    const fetchFn = jest.fn();

    await expect(
      bffAssociationStatus(fetchFn as never, 'https://bff.example.com')('sprk_todo', GUID, RESOLVED)
    ).rejects.toThrow(/no review status/);
    expect(fetchFn).not.toHaveBeenCalled();
  });
});

describe('no client write of sprk_associationstatus remains (task 158 part 3c)', () => {
  it('ConnectionsWriteHandler never passes sprk_associationstatus to webApi.updateRecord', () => {
    const source = fs.readFileSync(path.join(__dirname, '..', 'ConnectionsWriteHandler.ts'), 'utf8');
    // Every updateRecord call, up to its closing `);`.
    const calls = source.match(/\.updateRecord\([\s\S]*?\);/g) ?? [];

    expect(calls.length).toBeGreaterThan(0); // must-not-fire control: the override reason still uses it
    for (const call of calls) {
      expect(call).not.toMatch(/sprk_associationstatus|ASSOCIATION_STATUS/);
    }
  });
});
