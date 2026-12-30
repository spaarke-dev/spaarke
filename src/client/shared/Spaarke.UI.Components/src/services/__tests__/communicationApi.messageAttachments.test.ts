/**
 * communicationApi.messageAttachments.test.ts (messaging-communication-app-r4 task 010)
 *
 * The client half of a Message send that carries attachments:
 *   - an attachment-only Message (empty body) is allowed; an empty Message with no attachment is still refused
 *     before any network call (FR-08);
 *   - `attachmentsNotAttached` in the response is returned to the caller (FR-07), read in either casing, with
 *     malformed entries skipped; it is absent (not an empty list) when the server reported none, so a result with
 *     no such field is exactly what it was before.
 * The mocked boundary is `authenticatedFetch`.
 */
import { sendCommunication } from '../communicationApi';

function okResponse(body: unknown): Response {
  return { ok: true, status: 200, json: async () => body } as unknown as Response;
}

function clientFor(body: unknown) {
  const authenticatedFetch = jest.fn(async () => okResponse(body));
  return {
    authenticatedFetch: authenticatedFetch as unknown as Parameters<typeof sendCommunication>[1]['authenticatedFetch'],
    mock: authenticatedFetch,
  };
}

describe('sendCommunication — Message attachments', () => {
  it('refuses an empty Message with no attachment before any network call', async () => {
    const { authenticatedFetch, mock } = clientFor({ communicationId: 'c1' });
    await expect(
      sendCommunication({ communicationType: 'message', threadId: 't1', body: '   ' }, { authenticatedFetch })
    ).rejects.toThrow('body is required');
    await expect(
      sendCommunication(
        { communicationType: 'message', threadId: 't1', body: '', attachmentDocumentIds: [] },
        { authenticatedFetch }
      )
    ).rejects.toThrow('body is required');
    expect(mock).not.toHaveBeenCalled();
  });

  it('sends an attachment-only Message (empty body) with its document ids', async () => {
    const { authenticatedFetch, mock } = clientFor({ communicationId: 'c1' });
    await sendCommunication(
      { communicationType: 'message', threadId: 't1', body: '', attachmentDocumentIds: ['d1', 'd2'] },
      { authenticatedFetch }
    );
    const [, init] = mock.mock.calls[0] as unknown as [string, RequestInit];
    expect(JSON.parse(String(init.body))).toMatchObject({
      communicationType: 'Message',
      body: '',
      attachmentDocumentIds: ['d1', 'd2'],
    });
  });

  it('leaves the Email body rule as it was: an empty-string body passes through (the composer validates it, `allowEmptyBody`), a non-string one is refused', async () => {
    // The empty-body rule is a Message rule; an Email's emptiness is the composer's call (BODY_REQUIRED /
    // `allowEmptyBody`), so applying the Message rule to Email would break an email that is sent without a body.
    const sent = clientFor({ communicationId: 'c1' });
    await expect(
      sendCommunication({ to: ['a@b.co'], subject: 's', body: '' }, { authenticatedFetch: sent.authenticatedFetch })
    ).resolves.toEqual({ communicationId: 'c1' });
    expect(sent.mock).toHaveBeenCalledTimes(1);

    const refused = clientFor({ communicationId: 'c1' });
    await expect(
      sendCommunication(
        { to: ['a@b.co'], subject: 's', body: undefined as unknown as string, attachmentDocumentIds: ['d1'] },
        { authenticatedFetch: refused.authenticatedFetch }
      )
    ).rejects.toThrow('body is required');
    expect(refused.mock).not.toHaveBeenCalled();
  });

  it('returns a sent Message that has no communicationId (2xx, id null) with its files as not attached', async () => {
    const opts = { communicationType: 'message' as const, threadId: 't1', body: 'x', attachmentDocumentIds: ['d1'] };
    const withFiles = clientFor({
      communicationId: null,
      attachmentCount: 0,
      attachmentsNotAttached: [{ documentId: 'd1', fileName: 'A.pdf', reason: 'ATTACHMENT_NOT_STORED' }],
    });
    await expect(sendCommunication(opts, { authenticatedFetch: withFiles.authenticatedFetch })).resolves.toEqual({
      attachmentsNotAttached: [{ documentId: 'd1', fileName: 'A.pdf', reason: 'ATTACHMENT_NOT_STORED' }],
    });
    const bare = clientFor({ communicationId: null });
    const result = await sendCommunication(
      { communicationType: 'message', threadId: 't1', body: 'x' },
      { authenticatedFetch: bare.authenticatedFetch }
    );
    expect(result).toEqual({});
    expect(result.communicationId).toBeUndefined();
  });

  it('still throws for an Email whose 2xx has no communicationId (it cannot be known to have gone out)', async () => {
    const { authenticatedFetch } = clientFor({ communicationId: null });
    await expect(
      sendCommunication({ to: ['a@b.co'], subject: 's', body: 'x' }, { authenticatedFetch })
    ).rejects.toThrow(/did not include communicationId/);
  });

  it('returns attachmentsNotAttached from the response (camelCase or PascalCase), skipping malformed entries', async () => {
    const camel = clientFor({
      communicationId: 'c1',
      attachmentsNotAttached: [
        { documentId: 'd1', fileName: 'A.pdf', reason: 'ATTACHMENT_UPLOAD_FAILED' },
        { fileName: 'no id' },
        null,
        { documentId: 'd2' },
      ],
    });
    const pascal = clientFor({
      CommunicationId: 'c2',
      AttachmentsNotAttached: [{ DocumentId: 'd3', FileName: 'B.md', Reason: 'ATTACHMENT_NOT_STORED' }],
    });
    const opts = { communicationType: 'message' as const, threadId: 't1', body: 'x', attachmentDocumentIds: ['d1'] };

    await expect(sendCommunication(opts, { authenticatedFetch: camel.authenticatedFetch })).resolves.toEqual({
      communicationId: 'c1',
      attachmentsNotAttached: [
        { documentId: 'd1', fileName: 'A.pdf', reason: 'ATTACHMENT_UPLOAD_FAILED' },
        { documentId: 'd2', fileName: '', reason: '' },
      ],
    });
    await expect(sendCommunication(opts, { authenticatedFetch: pascal.authenticatedFetch })).resolves.toEqual({
      communicationId: 'c2',
      attachmentsNotAttached: [{ documentId: 'd3', fileName: 'B.md', reason: 'ATTACHMENT_NOT_STORED' }],
    });
  });

  it('returns recipientsNotReached from the response (camelCase or PascalCase), skipping malformed entries (#4502)', async () => {
    const camel = clientFor({
      communicationId: 'c1',
      recipientsNotReached: [
        { address: 'a@b.co', reason: 'NOT_A_SPAARKE_USER', detail: 'Not an active Spaarke user.' },
        { reason: 'no address' },
        null,
        { address: 'c@d.co' },
      ],
    });
    const pascal = clientFor({
      CommunicationId: 'c2',
      RecipientsNotReached: [{ Address: 'e@f.co', Reason: 'DELIVERY_FAILED', Detail: 'Try again.' }],
    });
    const empty = clientFor({ communicationId: 'c3', recipientsNotReached: [] });
    const opts = { communicationType: 'message' as const, to: ['a@b.co'], body: 'x' };

    await expect(sendCommunication(opts, { authenticatedFetch: camel.authenticatedFetch })).resolves.toEqual({
      communicationId: 'c1',
      recipientsNotReached: [
        { address: 'a@b.co', reason: 'NOT_A_SPAARKE_USER', detail: 'Not an active Spaarke user.' },
        { address: 'c@d.co', reason: '', detail: '' },
      ],
    });
    await expect(sendCommunication(opts, { authenticatedFetch: pascal.authenticatedFetch })).resolves.toEqual({
      communicationId: 'c2',
      recipientsNotReached: [{ address: 'e@f.co', reason: 'DELIVERY_FAILED', detail: 'Try again.' }],
    });
    await expect(sendCommunication(opts, { authenticatedFetch: empty.authenticatedFetch })).resolves.toEqual({
      communicationId: 'c3',
    });
  });

  it('leaves the field out when the response has none, so an email or attachment-free result is unchanged', async () => {
    const none = clientFor({ communicationId: 'c1', attachmentCount: 2 });
    const empty = clientFor({ communicationId: 'c1', attachmentsNotAttached: [] });
    const opts = { communicationType: 'message' as const, threadId: 't1', body: 'x' };
    await expect(sendCommunication(opts, { authenticatedFetch: none.authenticatedFetch })).resolves.toEqual({
      communicationId: 'c1',
    });
    await expect(sendCommunication(opts, { authenticatedFetch: empty.authenticatedFetch })).resolves.toEqual({
      communicationId: 'c1',
    });
  });
});
