/**
 * Task 157 fix round 1 (finding 5): Clear removes EVERY filing of the email's Communication (C), not only the one record
 * the identity answer names. The body nulls the four typed lookups of `sprk_communication` and the five ADR-024 pair
 * fields the review panel's clear sends (`ConnectionsWriteHandler.clearPrimaryRegarding`). The server accepts exactly this
 * body (`tests/integration/data-mutation/RecordOwnership/CommunicationFullClearFilingPatchTests.cs`).
 */
import { buildClearBody, clearCommunicationFiling } from '../communicationFilingService';

const mockFetch = jest.fn();
global.fetch = mockFetch;

/** The body, key for key (the server test sends the same keys). */
const FULL_CLEAR_BODY = {
  'sprk_RegardingMatter@odata.bind': null,
  'sprk_RegardingProject@odata.bind': null,
  'sprk_RegardingInvoice@odata.bind': null,
  'sprk_RegardingWorkAssignment@odata.bind': null,
  sprk_regardingrecordid: null,
  sprk_regardingrecordname: null,
  sprk_regardingrecordnumber: null,
  sprk_regardingrecordurl: null,
  'sprk_RegardingRecordType@odata.bind': null,
};

const ID = 'aaaaaaaa-0000-0000-0000-00000000000a';

describe('buildClearBody: every filing of C', () => {
  it.each(['sprk_matter', 'sprk_project', 'sprk_invoice', 'sprk_workassignment'])(
    'filed to %s → all four typed lookups and the five pair fields are nulled',
    entityType => {
      expect(buildClearBody({ entityType, id: ID })).toEqual(FULL_CLEAR_BODY);
    }
  );

  it('a C filed to a matter AND a project: the project lookup is nulled too (the identity names the matter only)', () => {
    expect(buildClearBody({ entityType: 'sprk_matter', id: ID })).toHaveProperty(['sprk_RegardingProject@odata.bind'], null);
  });

  it('must not fire: a type C is never filed to → no body', () => {
    expect(buildClearBody({ entityType: 'contact', id: ID })).toBeNull();
  });

  it('the request carries exactly this body', async () => {
    mockFetch.mockReset().mockResolvedValue({ ok: true, status: 204, json: async () => ({}) });
    await clearCommunicationFiling(
      { apiBaseUrl: 'https://bff', getAccessToken: jest.fn().mockResolvedValue('tok'), communicationId: ID },
      { entityType: 'sprk_matter', id: ID }
    );
    expect(JSON.parse(mockFetch.mock.calls[0][1].body as string)).toEqual(FULL_CLEAR_BODY);
  });
});
