/**
 * Task 157c: the email identity answer's new fields (157a, all optional; the old server answer must still work).
 *
 * - `communicationId` (C's id): on a resolved `.eml` answer it is carried onto the resolved outcome; on a `not_saved`
 *   answer it comes with `communicationRecord` (both or neither) — the C-only answer ("This email is in Spaarke, filed to
 *   {record}"), reported through the unsaved-email callback's third argument.
 * - `savedAttachmentFiles` (`{ name, size? }`): beside `savedAttachmentNames`, on both branches. Malformed entries are
 *   dropped; a missing or non-numeric size is "no size" (the pane keeps the name rule for that name).
 * - An old server's answer (none of the fields) gives exactly what it gave before: no new properties, and the callback is
 *   called as before (or not at all).
 */
import { resolveEmailIdentity, resolveEmailIdentityAnswer } from '../documentIdentityService';
import { apiClient } from '@shared/services';

jest.mock('@shared/services', () => {
  const actual = jest.requireActual('@shared/services');
  return {
    ...actual,
    apiClient: {
      get: jest.fn(),
      post: jest.fn(),
      put: jest.fn(),
      delete: jest.fn(),
      uploadFile: jest.fn(),
      configure: jest.fn(),
    },
  };
});

const mockPost = apiClient.post as jest.Mock;
const DOC_ID = '6fb8c3fa-13c3-f111-a05c-0022482913fc';
const COMM_ID = 'c0c0c0c0-0000-0000-0000-00000000000c';
const KEYS = { internetMessageId: '<CAF0-157@mail.example.com>', exchangeItemId: null };
const RECORD = {
  entityType: 'sprk_matter',
  id: '{AAAAAAAA-0000-0000-0000-00000000000A}',
  name: 'MAT-1',
  displayName: 'Acme v. Beta',
  number: 'MAT-1',
};
const resolvedAnswer = {
  resolved: true,
  documentId: DOC_ID,
  documentName: 'RE: Settlement',
  fileName: 'RE_ Settlement.eml',
  relatedRecord: RECORD,
  reason: null,
};

beforeEach(() => mockPost.mockReset());

describe('resolved .eml answer', () => {
  it('carries communicationId and savedAttachmentFiles onto the resolved outcome', async () => {
    mockPost.mockResolvedValue({
      ...resolvedAnswer,
      communicationId: COMM_ID.toUpperCase(),
      savedAttachmentNames: ['a.pdf'],
      savedAttachmentFiles: [{ name: 'a.pdf', size: 2048 }],
    });
    const outcome = await resolveEmailIdentity(KEYS);
    expect(outcome).toMatchObject({
      kind: 'resolved',
      communicationId: COMM_ID,
      savedAttachmentFiles: [{ name: 'a.pdf', size: 2048 }],
    });
  });

  it('an old server answer gives no new properties', async () => {
    mockPost.mockResolvedValue({ ...resolvedAnswer, savedAttachmentNames: ['a.pdf'] });
    const outcome = await resolveEmailIdentity(KEYS);
    expect(outcome).not.toHaveProperty('communicationId');
    expect(outcome).not.toHaveProperty('savedAttachmentFiles');
  });

  it('a malformed communicationId or files entry is dropped; a size that is not a number is "no size"', async () => {
    mockPost.mockResolvedValue({
      ...resolvedAnswer,
      communicationId: 'not-a-guid',
      savedAttachmentNames: ['a.pdf', 'b.pdf'],
      savedAttachmentFiles: [{ name: 'a.pdf', size: '12' }, { size: 3 }, null, { name: 'b.pdf', size: 7 }],
    });
    const outcome = await resolveEmailIdentity(KEYS);
    expect(outcome).not.toHaveProperty('communicationId');
    expect(outcome).toMatchObject({ savedAttachmentFiles: [{ name: 'a.pdf' }, { name: 'b.pdf', size: 7 }] });
  });
});

describe('not_saved answer (the C-only answer)', () => {
  it('communicationId + communicationRecord reach the answer and the callback’s third argument', async () => {
    mockPost.mockResolvedValue({
      resolved: false,
      reason: 'not_saved',
      communicationId: COMM_ID,
      communicationRecord: RECORD,
    });
    const answer = await resolveEmailIdentityAnswer(KEYS);
    expect(answer.identity).toBeNull();
    expect(answer.communicationId).toBe(COMM_ID);
    expect(answer.communicationRecord).toEqual({
      entityType: 'sprk_matter',
      id: 'aaaaaaaa-0000-0000-0000-00000000000a',
      name: 'MAT-1',
      displayName: 'Acme v. Beta',
      number: 'MAT-1',
    });

    const callback = jest.fn();
    await expect(resolveEmailIdentity(KEYS, callback)).resolves.toBeNull();
    // No saved attachment names were sent: the names stay undetermined (undefined), never an empty "none saved".
    expect(callback).toHaveBeenCalledWith(undefined, undefined, {
      communicationId: COMM_ID,
      communicationRecord: expect.objectContaining({ id: 'aaaaaaaa-0000-0000-0000-00000000000a' }),
    });
  });

  it('with standalone names, counts and files: all three reach the callback', async () => {
    mockPost.mockResolvedValue({
      resolved: false,
      reason: 'not_saved',
      savedAttachmentNames: ['a.pdf'],
      savedAttachmentCounts: { 'a.pdf': 1 },
      savedAttachmentFiles: [{ name: 'a.pdf', size: 10 }],
      communicationId: COMM_ID,
      communicationRecord: RECORD,
    });
    const callback = jest.fn();
    await resolveEmailIdentity(KEYS, callback);
    expect(callback).toHaveBeenCalledWith(['a.pdf'], { 'a.pdf': 1 }, expect.objectContaining({
      savedAttachmentFiles: [{ name: 'a.pdf', size: 10 }],
      communicationId: COMM_ID,
    }));
  });

  it('only one of the pair (an id without a record, or a record without an id) → no C-only answer', async () => {
    mockPost.mockResolvedValue({ resolved: false, reason: 'not_saved', communicationId: COMM_ID });
    const callback = jest.fn();
    const answer = await resolveEmailIdentityAnswer(KEYS);
    expect(answer).toEqual({ identity: null });
    await resolveEmailIdentity(KEYS, callback);
    expect(callback).not.toHaveBeenCalled();

    mockPost.mockResolvedValue({ resolved: false, reason: 'not_saved', communicationRecord: RECORD });
    await expect(resolveEmailIdentityAnswer(KEYS)).resolves.toEqual({ identity: null });
  });

  it('an old server not_saved answer: the callback is called exactly as before (names only)', async () => {
    mockPost.mockResolvedValue({ resolved: false, reason: 'not_saved', savedAttachmentNames: ['a.pdf'] });
    const callback = jest.fn();
    await resolveEmailIdentity(KEYS, callback);
    expect(callback).toHaveBeenCalledTimes(1);
    expect(callback.mock.calls[0]).toEqual([['a.pdf']]);
  });

  it('the byte-identical refusal (plain not_saved) says nothing about C', async () => {
    mockPost.mockResolvedValue({ resolved: false, reason: 'not_saved' });
    const callback = jest.fn();
    await expect(resolveEmailIdentityAnswer(KEYS)).resolves.toEqual({ identity: null });
    await resolveEmailIdentity(KEYS, callback);
    expect(callback).not.toHaveBeenCalled();
  });
});
