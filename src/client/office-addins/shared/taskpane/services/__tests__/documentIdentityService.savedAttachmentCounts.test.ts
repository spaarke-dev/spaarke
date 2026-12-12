/**
 * Task 145: `resolve-email-identity` also answers `savedAttachmentCounts` — how many saved attachment documents of each name
 * it lists — beside `savedAttachmentNames`.
 *
 * - On a saved email the counts are carried onto the resolved outcome; on a not-saved email they reach the standalone callback.
 * - Absent, null, an array or an object with no usable number is "no counts" (the outcome has no property): the pane keeps
 *   the name marks. Counts never appear without the names.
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
const DOC_ID = '6fb8c3fa-13c3-f111-a05c-0022482913fc';
const KEYS = { internetMessageId: '<CAF0-145@mail.example.com>', exchangeItemId: null };
const resolved = {
  resolved: true,
  documentId: DOC_ID,
  documentName: 'RE: Settlement',
  fileName: 'RE_ Settlement.eml',
  relatedRecord: null,
  reason: null,
};

describe('resolveEmailIdentity savedAttachmentCounts (task 145)', () => {
  beforeEach(() => mockPost.mockReset());

  it('carries the counts onto the resolved outcome beside the names', async () => {
    mockPost.mockResolvedValue({
      ...resolved,
      savedAttachmentNames: ['image001.png'],
      savedAttachmentCounts: { 'image001.png': 1 },
    });
    const outcome = await resolveEmailIdentity(KEYS);
    expect(outcome).toMatchObject({
      kind: 'resolved',
      savedAttachmentNames: ['image001.png'],
      savedAttachmentCounts: { 'image001.png': 1 },
    });
  });

  it.each([
    ['absent (an older server)', {}],
    ['null', { savedAttachmentCounts: null }],
    ['an array', { savedAttachmentCounts: [1] }],
    ['holding no usable number', { savedAttachmentCounts: { 'image001.png': 'one', 'b.png': -1 } }],
  ])('counts %s: the outcome has names but no counts (name marks)', async (_label, extra) => {
    mockPost.mockResolvedValue({ ...resolved, savedAttachmentNames: ['image001.png'], ...extra });
    const outcome = await resolveEmailIdentity(KEYS);
    expect(outcome).toMatchObject({ kind: 'resolved', savedAttachmentNames: ['image001.png'] });
    expect(outcome).not.toHaveProperty('savedAttachmentCounts');
  });

  it('counts without names are not carried (they only ever accompany the names)', async () => {
    mockPost.mockResolvedValue({ ...resolved, savedAttachmentCounts: { 'image001.png': 1 } });
    const outcome = await resolveEmailIdentity(KEYS);
    expect(outcome).not.toHaveProperty('savedAttachmentCounts');
  });

  it('a not-saved email: the standalone callback gets the names, and the counts as its second argument', async () => {
    mockPost.mockResolvedValue({
      resolved: false,
      reason: 'not_saved',
      savedAttachmentNames: ['image001.png'],
      savedAttachmentCounts: { 'image001.png': 1 },
    });
    const onNames = jest.fn();
    expect(await resolveEmailIdentity(KEYS, onNames)).toBeNull();
    expect(onNames).toHaveBeenCalledWith(['image001.png'], { 'image001.png': 1 });
  });

  it('a not-saved email without counts: the callback is called with the names alone, exactly as before', async () => {
    mockPost.mockResolvedValue({ resolved: false, reason: 'not_saved', savedAttachmentNames: ['image001.png'] });
    const onNames = jest.fn();
    await resolveEmailIdentity(KEYS, onNames);
    expect(onNames).toHaveBeenCalledWith(['image001.png']);
  });
});
