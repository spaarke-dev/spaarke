/**
 * Task 157 fix round 1 (D-R1): the resolved `.eml` answer now also carries `communicationRecord` — the record the email's
 * Communication (C) ITSELF is filed to, which can differ from the `.eml`'s `relatedRecord`. The pane's Change and Clear act
 * on it. It is read only beside a valid `communicationId` (as on the C-only answer); without it the pane offers no Change.
 */
import { resolveEmailIdentity } from '../documentIdentityService';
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
const COMM_ID = 'c0c0c0c0-0000-0000-0000-00000000000c';
const KEYS = { internetMessageId: '<CAF0-157-r1@mail.example.com>', exchangeItemId: null };
const EML_RECORD = { entityType: 'sprk_matter', id: 'aaaaaaaa-0000-0000-0000-00000000000a', name: 'MAT-1' };
const C_RECORD = {
  entityType: 'sprk_project',
  id: '{BBBBBBBB-0000-0000-0000-00000000000B}',
  name: 'PRJ-2',
  displayName: 'Project Beta',
  number: 'PRJ-2',
};
const resolvedAnswer = {
  resolved: true,
  documentId: '6fb8c3fa-13c3-f111-a05c-0022482913fc',
  documentName: 'RE: Settlement',
  fileName: 'RE_ Settlement.eml',
  relatedRecord: EML_RECORD,
  reason: null,
};

beforeEach(() => mockPost.mockReset());

describe('resolved answer: communicationRecord (C’s own filing)', () => {
  it('is carried with C’s id, its id canonical, separate from the .eml’s relatedRecord', async () => {
    mockPost.mockResolvedValue({ ...resolvedAnswer, communicationId: COMM_ID, communicationRecord: C_RECORD });
    const outcome = await resolveEmailIdentity(KEYS);
    expect(outcome).toMatchObject({
      kind: 'resolved',
      relatedRecord: expect.objectContaining({ id: EML_RECORD.id }),
      communicationId: COMM_ID,
      communicationRecord: {
        entityType: 'sprk_project',
        id: 'bbbbbbbb-0000-0000-0000-00000000000b',
        name: 'PRJ-2',
        displayName: 'Project Beta',
        number: 'PRJ-2',
      },
    });
  });

  it('must not fire: without communicationId the record is not used', async () => {
    mockPost.mockResolvedValue({ ...resolvedAnswer, communicationRecord: C_RECORD });
    const outcome = await resolveEmailIdentity(KEYS);
    expect(outcome).not.toHaveProperty('communicationRecord');
  });

  it('must not fire: a malformed record is not used; C’s id still is', async () => {
    mockPost.mockResolvedValue({ ...resolvedAnswer, communicationId: COMM_ID, communicationRecord: { id: 'x' } });
    const outcome = await resolveEmailIdentity(KEYS);
    expect(outcome).toMatchObject({ communicationId: COMM_ID });
    expect(outcome).not.toHaveProperty('communicationRecord');
  });
});

// ── Task 157 fix round 2b: communicationStatus, C's association status, read only with communicationRecord ─────────

describe('fix round 2b: communicationStatus', () => {
  it('resolved answer: carried beside C’s record', async () => {
    mockPost.mockResolvedValue({
      ...resolvedAnswer,
      communicationId: COMM_ID,
      communicationRecord: C_RECORD,
      communicationStatus: 100000003,
    });
    const outcome = await resolveEmailIdentity(KEYS);
    expect(outcome).toMatchObject({ communicationId: COMM_ID, communicationStatus: 100000003 });
  });

  it('C-only answer: handed to the pane with C’s id and record', async () => {
    mockPost.mockResolvedValue({
      resolved: false,
      reason: 'not_saved',
      communicationId: COMM_ID,
      communicationRecord: C_RECORD,
      communicationStatus: 100000000,
    });
    const onUnsaved = jest.fn();
    const outcome = await resolveEmailIdentity(KEYS, onUnsaved);
    expect(outcome).toBeNull();
    expect(onUnsaved).toHaveBeenCalledWith(
      undefined,
      undefined,
      expect.objectContaining({ communicationId: COMM_ID, communicationStatus: 100000000 })
    );
  });

  it('absent: no status on the outcome (the pane reads that as "no status")', async () => {
    mockPost.mockResolvedValue({ ...resolvedAnswer, communicationId: COMM_ID, communicationRecord: C_RECORD });
    const outcome = await resolveEmailIdentity(KEYS);
    expect(outcome).toHaveProperty('communicationRecord');
    expect(outcome).not.toHaveProperty('communicationStatus');
  });

  it('must not fire: a status without C’s record is not used', async () => {
    mockPost.mockResolvedValue({ ...resolvedAnswer, communicationId: COMM_ID, communicationStatus: 100000003 });
    const outcome = await resolveEmailIdentity(KEYS);
    expect(outcome).not.toHaveProperty('communicationStatus');
  });

  it.each([
    ['a string', '100000003'],
    ['a fraction', 1.5],
    ['NaN', Number.NaN],
  ])('must not fire: a status that is not an integer (%s) is not used', async (_label, status) => {
    mockPost.mockResolvedValue({
      ...resolvedAnswer,
      communicationId: COMM_ID,
      communicationRecord: C_RECORD,
      communicationStatus: status,
    });
    const outcome = await resolveEmailIdentity(KEYS);
    expect(outcome).toHaveProperty('communicationRecord');
    expect(outcome).not.toHaveProperty('communicationStatus');
  });
});
