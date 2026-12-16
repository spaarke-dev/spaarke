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
