/**
 * The MCP email host (spaarkeai-mcp-bff-api-r2 task 011): attachment picker via spaarke_list_documents, Send via
 * spaarke_send_email with one idempotency key per compose session, tool refusals through the engine's failure path,
 * and no Xrm. A fake McpToolCaller stands in for the transport.
 */
import * as xrmContext from '../../../utils/xrmContext';
import { SendCommunicationError, sendCommunication } from '../../../services/communicationApi';
import { describeSendFailure, mayHaveBeenSent, toSendCommunicationError } from '../describeSendFailure';
import {
  McpHostRefusal,
  createMcpEmailComposeHandlers,
  type McpDocumentListOutcome,
} from '../createMcpEmailComposeHandlers';
import { EmailBodyReviewError } from '../emailBodyReview';
import type { McpToolCaller, McpToolCallResult } from '../mcpToolCaller';

const MATTER = { id: 'matter-1', name: 'Smith v. Jones' };

function fakeCaller(
  handler: (name: string, args: Record<string, unknown>) => McpToolCallResult | Promise<McpToolCallResult>
) {
  const callTool = jest.fn(async (name: string, args: Record<string, unknown>) => handler(name, args));
  return { callTool } as McpToolCaller & { callTool: jest.Mock };
}

const sendOptions = {
  to: ['a@example.com'],
  cc: ['c@example.com'],
  subject: 'Hello',
  body: '<p>Hi</p>',
  bodyFormat: 'html' as const,
  attachmentDocumentIds: ['doc-1', 'doc-2'],
  associations: [{ entityType: 'sprk_matter', entityId: 'matter-1' }],
};

/** A tool failure in the real server shape (McpToolResults.cs FromError). */
function serverError(body: { reasonCode: string; message: string; status: number; correlationId?: string }) {
  return {
    isError: true,
    content: [{ type: 'text', text: body.message }],
    structuredContent: body,
  } satisfies McpToolCallResult;
}

describe('createMcpEmailComposeHandlers - Send', () => {
  it('calls spaarke_send_email once with the recipients, subject, body, matter, documents and an idempotency key', async () => {
    const caller = fakeCaller(() => ({ structuredContent: { communicationId: 'comm-9' } }));
    const host = createMcpEmailComposeHandlers({ caller, regarding: MATTER });
    const keyBeforeSend = host.idempotencyKey;

    const result = await sendCommunication(sendOptions, { authenticatedFetch: host.authenticatedFetch });

    expect(result).toEqual({ communicationId: 'comm-9' });
    expect(caller.callTool).toHaveBeenCalledTimes(1);
    const [name, args] = caller.callTool.mock.calls[0];
    expect(name).toBe('spaarke_send_email');
    expect(args).toMatchObject({
      to: ['a@example.com'],
      cc: ['c@example.com'],
      subject: 'Hello',
      body: '<p>Hi</p>',
      regardingEntityType: 'sprk_matter',
      regardingId: 'matter-1',
      attachmentDocumentIds: ['doc-1', 'doc-2'],
    });
    expect(typeof args.idempotencyKey).toBe('string');
    expect(args.idempotencyKey).toBe(keyBeforeSend);
    expect(host.associations).toEqual([
      { entityType: 'sprk_matter', entityId: 'matter-1', entityName: 'Smith v. Jones' },
    ]);
  });

  it('reuses the same idempotency key when Send is pressed again after a failure', async () => {
    let calls = 0;
    const caller = fakeCaller(() =>
      ++calls === 1
        ? serverError({ reasonCode: 'sdap.communication.sender_disabled', message: 'Sender disabled.', status: 403 })
        : { structuredContent: { communicationId: 'comm-2' } }
    );
    const host = createMcpEmailComposeHandlers({ caller, regarding: MATTER });

    await expect(
      sendCommunication(sendOptions, { authenticatedFetch: host.authenticatedFetch })
    ).rejects.toBeInstanceOf(SendCommunicationError);
    await sendCommunication(sendOptions, { authenticatedFetch: host.authenticatedFetch });

    const keys = caller.callTool.mock.calls.map(c => c[1].idempotencyKey);
    expect(keys).toHaveLength(2);
    expect(keys[0]).toBe(keys[1]);
  });

  it('uses a supplied idempotency key, and distinct compose sessions get distinct keys', () => {
    const caller = fakeCaller(() => ({}));
    expect(createMcpEmailComposeHandlers({ caller, regarding: MATTER, idempotencyKey: 'k-1' }).idempotencyKey).toBe(
      'k-1'
    );
    const a = createMcpEmailComposeHandlers({ caller, regarding: MATTER });
    const b = createMcpEmailComposeHandlers({ caller, regarding: MATTER });
    expect(a.idempotencyKey).not.toBe(b.idempotencyKey);
  });

  it('surfaces a 422 refusal through the send-failure path with the tool reasonCode, and does not retry', async () => {
    const caller = fakeCaller(() =>
      serverError({
        reasonCode: 'sdap.communication.recipient_refused',
        message: 'Recipient domain is not allowed.',
        status: 422,
        correlationId: 'corr-422',
      })
    );
    const host = createMcpEmailComposeHandlers({ caller, regarding: MATTER });

    const err = (await sendCommunication(sendOptions, { authenticatedFetch: host.authenticatedFetch }).catch(
      e => e
    )) as SendCommunicationError;

    expect(err).toBeInstanceOf(SendCommunicationError);
    expect(err.status).toBe(422);
    expect(err.code).toBe('sdap.communication.recipient_refused');
    expect(err.correlationId).toBe('corr-422');
    // The engine normalises with toSendCommunicationError and describes with describeSendFailure.
    const described = describeSendFailure(toSendCommunicationError(err));
    expect(described.message).toContain('Recipient domain is not allowed.');
    expect(described.reference).toBe('corr-422');
    expect(caller.callTool).toHaveBeenCalledTimes(1);
  });

  it('keeps a 403 as a 403 with its code and reference (permission wording, nothing "may have been sent")', async () => {
    const caller = fakeCaller(() =>
      serverError({
        reasonCode: 'sdap.communication.matter_access_denied',
        message: 'You do not have access to this matter.',
        status: 403,
        correlationId: 'corr-403',
      })
    );
    const host = createMcpEmailComposeHandlers({ caller, regarding: MATTER });

    const err = (await sendCommunication(sendOptions, { authenticatedFetch: host.authenticatedFetch }).catch(
      e => e
    )) as SendCommunicationError;

    expect(err.status).toBe(403);
    expect(err.code).toBe('sdap.communication.matter_access_denied');
    expect(err.correlationId).toBe('corr-403');
    expect(mayHaveBeenSent(err)).toBe(false);
    const described = describeSendFailure(err);
    expect(described.message).toContain("You don't have permission to send this email.");
    expect(described.message).toContain('You do not have access to this matter.');
    expect(described.reference).toBe('corr-403');
  });

  it('keeps a 500 as a 500: the email MAY have been sent, so nothing it carried is deleted', async () => {
    const caller = fakeCaller(() =>
      serverError({
        reasonCode: 'sdap.communication.send_failed',
        message: 'The send failed after the mailbox accepted it.',
        status: 500,
        correlationId: 'corr-500',
      })
    );
    const host = createMcpEmailComposeHandlers({ caller, regarding: MATTER });

    const err = (await sendCommunication(sendOptions, { authenticatedFetch: host.authenticatedFetch }).catch(
      e => e
    )) as SendCommunicationError;

    expect(err.status).toBe(500);
    expect(err.code).toBe('sdap.communication.send_failed');
    expect(mayHaveBeenSent(err)).toBe(true);
    expect(describeSendFailure(err).reference).toBe('corr-500');
  });

  it('defaults to 422 only when the structured result names no status', async () => {
    const caller = fakeCaller(() => ({
      isError: true,
      structuredContent: { reasonCode: 'sdap.communication.x', message: 'No status here.' },
    }));
    const host = createMcpEmailComposeHandlers({ caller, regarding: MATTER });
    const err = (await sendCommunication(sendOptions, { authenticatedFetch: host.authenticatedFetch }).catch(
      e => e
    )) as SendCommunicationError;
    expect(err.status).toBe(422);
    expect(err.code).toBe('sdap.communication.x');
  });

  it('treats an isError with no structured result as an unknown outcome: status 0, NETWORK, may have been sent', async () => {
    const caller = fakeCaller(() => ({
      isError: true,
      content: [{ type: 'text', text: 'An error occurred invoking spaarke_send_email.' }],
    }));
    const host = createMcpEmailComposeHandlers({ caller, regarding: MATTER });

    const err = (await sendCommunication(sendOptions, { authenticatedFetch: host.authenticatedFetch }).catch(
      e => e
    )) as SendCommunicationError;

    expect(err).toBeInstanceOf(SendCommunicationError);
    expect(err.status).toBe(0);
    expect(err.code).toBe('NETWORK');
    expect(mayHaveBeenSent(err)).toBe(true);
    expect(describeSendFailure(err).title).toBe('Email may not have been sent');
  });

  it('treats a rejected callTool the same way (NETWORK, may have been sent), with no retry', async () => {
    const caller = fakeCaller(() => {
      throw new TypeError('Failed to fetch');
    });
    const host = createMcpEmailComposeHandlers({ caller, regarding: MATTER });

    const err = (await sendCommunication(sendOptions, { authenticatedFetch: host.authenticatedFetch }).catch(
      e => e
    )) as SendCommunicationError;

    expect(err).toBeInstanceOf(SendCommunicationError);
    expect(err.status).toBe(0);
    expect(err.code).toBe('NETWORK');
    expect(mayHaveBeenSent(err)).toBe(true);
    expect(caller.callTool).toHaveBeenCalledTimes(1);
  });

  it('rotates the key after a Send that returned a communicationId, and keeps it after a "sent, unconfirmed" success', async () => {
    let calls = 0;
    const caller = fakeCaller(() => (++calls === 1 ? {} : { structuredContent: { communicationId: 'c' } }));
    const host = createMcpEmailComposeHandlers({ caller, regarding: MATTER });
    const first = host.idempotencyKey;

    await sendCommunication(sendOptions, { authenticatedFetch: host.authenticatedFetch }).catch(() => undefined); // no id
    expect(host.idempotencyKey).toBe(first);
    await sendCommunication(sendOptions, { authenticatedFetch: host.authenticatedFetch }); // id: key spent
    expect(host.idempotencyKey).not.toBe(first);
    await sendCommunication(sendOptions, { authenticatedFetch: host.authenticatedFetch });

    const keys = caller.callTool.mock.calls.map(c => c[1].idempotencyKey);
    expect(keys[0]).toBe(first);
    expect(keys[1]).toBe(first);
    expect(keys[2]).not.toBe(first);
  });

  describe('backstop: what the tool cannot send is refused, never dropped', () => {
    async function refused(options: Record<string, unknown>) {
      const caller = fakeCaller(() => ({ structuredContent: { communicationId: 'c' } }));
      const host = createMcpEmailComposeHandlers({ caller, regarding: MATTER });
      const err = (await sendCommunication({ ...sendOptions, ...options } as typeof sendOptions, {
        authenticatedFetch: host.authenticatedFetch,
      }).catch(e => e)) as SendCommunicationError;
      return { err, caller };
    }

    it('refuses a request that carries Bcc, without calling the tool', async () => {
      const { err, caller } = await refused({ bcc: ['hidden@example.com'] });
      expect(err).toBeInstanceOf(SendCommunicationError);
      expect(err.code).toBe(McpHostRefusal.BccNotSupported);
      expect(mayHaveBeenSent(err)).toBe(false);
      expect(describeSendFailure(err).message).toContain('Bcc recipients cannot be sent from here');
      expect(caller.callTool).not.toHaveBeenCalled();
    });

    it('refuses isInternalOnly=true, without calling the tool', async () => {
      const { err, caller } = await refused({ isInternalOnly: true });
      expect(err.code).toBe(McpHostRefusal.InternalOnlyNotSupported);
      expect(describeSendFailure(err).message).toContain('Internal Only emails cannot be sent from here');
      expect(caller.callTool).not.toHaveBeenCalled();
    });

    it('refuses sending from the user mailbox, without calling the tool', async () => {
      const { err, caller } = await refused({ sendMode: 'user' });
      expect(err.code).toBe(McpHostRefusal.OwnMailboxNotSupported);
      expect(caller.callTool).not.toHaveBeenCalled();
    });

    it('refuses when the request no longer relates the email to the matter (removed or swapped)', async () => {
      for (const associations of [[], undefined, [{ entityType: 'sprk_matter', entityId: 'someone-elses-matter' }]]) {
        const { err, caller } = await refused({ associations });
        expect(err.code).toBe(McpHostRefusal.MatterRemoved);
        expect(describeSendFailure(err).message).toContain('matter can no longer be removed');
        expect(caller.callTool).not.toHaveBeenCalled();
      }
    });

    it('sends normally when isInternalOnly is false, Bcc is empty and the matter is related (id case and braces ignored)', async () => {
      const { err: result, caller } = await refused({
        isInternalOnly: false,
        bcc: [],
        associations: [{ entityType: 'sprk_matter', entityId: '{MATTER-1}' }],
      });
      expect(result).toEqual({ communicationId: 'c' });
      expect(caller.callTool).toHaveBeenCalledTimes(1);
    });
  });

  it('refuses any request other than POST /api/communications/send', async () => {
    const caller = fakeCaller(() => ({}));
    const host = createMcpEmailComposeHandlers({ caller, regarding: MATTER });
    await expect(host.authenticatedFetch('/api/other', { method: 'POST', body: '{}' })).rejects.toThrow(/serves only/);
    expect(caller.callTool).not.toHaveBeenCalled();
  });
});

describe('createMcpEmailComposeHandlers - a body the server sent back', () => {
  const LINK = { text: 'the matter', target: 'https://example.test/a' };
  const refusal = (reasonCode: string, review: unknown): McpToolCallResult => ({
    isError: true,
    structuredContent: { reasonCode, message: 'm', status: 400, correlationId: 'corr-b', review },
  });

  /** Sends once per answer; returns each outcome and the arguments of each call. */
  async function sendThrough(answers: Array<McpToolCallResult | Error>) {
    const queue = [...answers];
    const caller = fakeCaller(() => {
      const next = queue.shift()!;
      if (next instanceof Error) throw next;
      return next;
    });
    const host = createMcpEmailComposeHandlers({ caller, regarding: MATTER });
    const outcomes: unknown[] = [];
    for (let i = 0; i < answers.length; i += 1) {
      outcomes.push(
        await sendCommunication(sendOptions, { authenticatedFetch: host.authenticatedFetch }).catch(e => e)
      );
    }
    return { outcomes, args: caller.callTool.mock.calls.map(c => c[1]) };
  }

  it('is an EmailBodyReviewError with the reduced body, the links and the refusal; nothing may have been sent', async () => {
    const { outcomes, args } = await sendThrough([
      refusal('mcp.email_body_reduced', { reducedBody: '', links: [LINK, 'junk', { text: 'x' }] }),
    ]);
    const err = outcomes[0] as EmailBodyReviewError;
    expect(err).toBeInstanceOf(EmailBodyReviewError);
    expect(err).toBeInstanceOf(SendCommunicationError);
    expect(err).toMatchObject({
      status: 400,
      code: 'mcp.email_body_reduced',
      correlationId: 'corr-b',
      reducedBody: '',
    });
    expect(err.links).toEqual([LINK]);
    expect(mayHaveBeenSent(err)).toBe(false);
    expect(toSendCommunicationError(err)).toBe(err);
    expect(args).toHaveLength(1);
  });

  it('gets a new key for the reduced body, and keeps the key when only links are to be shown', async () => {
    const sent = { structuredContent: { communicationId: 'c' } };
    const reduced = await sendThrough([
      refusal('mcp.email_body_reduced', { reducedBody: '<p>x</p>', links: [] }),
      sent,
    ]);
    expect(reduced.args[1].idempotencyKey).not.toBe(reduced.args[0].idempotencyKey);
    const links = await sendThrough([refusal('mcp.email_links_not_acknowledged', { links: [LINK] }), sent]);
    expect(links.args[1].idempotencyKey).toBe(links.args[0].idempotencyKey);
  });

  it.each([
    ['no answer', new TypeError('Failed to fetch')],
    ['a success without an id', {}],
  ])('keeps the key for the reduced body after %s: that attempt may have gone out', async (_name, first) => {
    const { args } = await sendThrough([
      first,
      refusal('mcp.email_body_reduced', { reducedBody: '<p>x</p>', links: [] }),
      { structuredContent: { communicationId: 'c' } },
    ]);
    expect(new Set(args.map(a => a.idempotencyKey)).size).toBe(1);
  });

  it('says which links were shown until the email is sent, also on a retry after no answer', async () => {
    const { args } = await sendThrough([
      refusal('mcp.email_links_not_acknowledged', { links: [LINK] }),
      new TypeError('Failed to fetch'),
      { structuredContent: { communicationId: 'c' } },
      { structuredContent: { communicationId: 'd' } },
    ]);
    expect(args.map(a => a.acknowledgedLinks)).toEqual([undefined, [LINK], [LINK], undefined]);
  });
});

describe('createMcpEmailComposeHandlers - idempotency and unknown-outcome answers', () => {
  // The server's developer text, as McpIdempotency.cs / SendEmailTool.cs return it.
  const DEV_TEXT =
    'A send with this idempotencyKey is already in progress. Retry with the same idempotencyKey shortly.';

  async function failWith(reasonCode: string, status: number) {
    const caller = fakeCaller(() => serverError({ reasonCode, message: DEV_TEXT, status, correlationId: 'corr-x' }));
    const host = createMcpEmailComposeHandlers({ caller, regarding: MATTER });
    const err = (await sendCommunication(sendOptions, { authenticatedFetch: host.authenticatedFetch }).catch(
      e => e
    )) as SendCommunicationError;
    return { err, described: describeSendFailure(toSendCommunicationError(err)) };
  }

  function expectNoDeveloperOrMisleadingText(text: string) {
    expect(text).not.toMatch(/idempotencyKey/i);
    expect(text).not.toMatch(/Sent Items/i);
    expect(text).not.toMatch(/close it|reopen|changed elsewhere/i);
    expect(text).not.toContain(DEV_TEXT);
  }

  it('mcp.email_outcome_unknown (5xx): "may have been sent", never "not sent" or "try again", and no Sent Items', async () => {
    const { err, described } = await failWith('mcp.email_outcome_unknown', 500);
    expect(mayHaveBeenSent(err)).toBe(true);
    expect(described.title).toBe('Email may have been sent');
    expect(described.message).toContain("check the matter's sent email record");
    expect(`${described.title} ${described.message}`).not.toMatch(/not sent|try again/i);
    expectNoDeveloperOrMisleadingText(described.message);
    expect(described.reference).toBe('corr-x');
  });

  it('mcp.idempotency_in_progress (409): wait and press Send again, same compose, no close/reopen advice', async () => {
    const { err, described } = await failWith('mcp.idempotency_in_progress', 409);
    expect(mayHaveBeenSent(err)).toBe(true);
    expect(described.title).toBe('Email is still sending');
    expect(described.message).toContain('Still sending. Wait a moment, then press Send again. It will not send twice.');
    expectNoDeveloperOrMisleadingText(described.message);
  });

  it('mcp.idempotency_key_reused (409): says the first email may already have gone, no close/reopen advice', async () => {
    const { err, described } = await failWith('mcp.idempotency_key_reused', 409);
    expect(mayHaveBeenSent(err)).toBe(true);
    expect(described.title).toBe('Email may have been sent');
    expect(described.message).toContain(
      'This email was already sent or attempted before you changed it. Check whether it went out before you send a changed copy.'
    );
    expect(described.message).toContain('If it did not, start a new email to send the changed copy.');
    expectNoDeveloperOrMisleadingText(described.message);
  });

  it('mcp.email_not_sent (503): nothing was sent, try again, no developer text', async () => {
    const { described } = await failWith('mcp.email_not_sent', 503);
    expect(described.title).toBe('Email not sent');
    expect(described.message).toContain(
      "The email service couldn't send this email, so nothing was sent. Try sending again."
    );
    expectNoDeveloperOrMisleadingText(described.message);
  });

  it('mcp.idempotency_unavailable (503): this attempt sent nothing, but never claims the email was not sent', async () => {
    const { err, described } = await failWith('mcp.idempotency_unavailable', 503);
    expect(mayHaveBeenSent(err)).toBe(true);
    expect(described.title).toBe("Couldn't send right now");
    expect(described.title).not.toMatch(/not sent/i);
    expect(described.message).not.toMatch(/nothing was sent|was not sent/i);
    expect(described.message).toContain(
      "If you already pressed Send for this email, check the matter's sent email record before you try again."
    );
    expectNoDeveloperOrMisleadingText(described.message);
  });

  it.each([
    ['mcp.email_outcome_unknown', 500],
    ['mcp.idempotency_in_progress', 409],
    ['mcp.idempotency_key_reused', 409],
    ['mcp.idempotency_unavailable', 503],
    ['mcp.email_not_sent', 503],
  ])('%s keeps the idempotency key: the next Send carries the same one', async (reasonCode, status) => {
    let calls = 0;
    const caller = fakeCaller(() =>
      ++calls === 1
        ? serverError({ reasonCode, message: DEV_TEXT, status })
        : { structuredContent: { communicationId: 'comm-ok' } }
    );
    const host = createMcpEmailComposeHandlers({ caller, regarding: MATTER });
    const keyBefore = host.idempotencyKey;

    await sendCommunication(sendOptions, { authenticatedFetch: host.authenticatedFetch }).catch(() => undefined);
    expect(host.idempotencyKey).toBe(keyBefore);
    await sendCommunication(sendOptions, { authenticatedFetch: host.authenticatedFetch });

    const keys = caller.callTool.mock.calls.map(c => c[1].idempotencyKey);
    expect(keys).toEqual([keyBefore, keyBefore]);
    expect(host.idempotencyKey).not.toBe(keyBefore); // only the confirmed success rotates it
  });

  it('REST host unchanged: a generic 409 still reads "changed elsewhere", and a 500 still reads "try again shortly"', () => {
    const conflict = describeSendFailure(new SendCommunicationError(409, 'HTTP_409', 'Version conflict.'));
    expect(conflict.title).toBe('Email not sent');
    expect(conflict.message).toContain(
      'This email or its record was changed elsewhere while you were working. Close it, reopen it and try again.'
    );
    const server = describeSendFailure(new SendCommunicationError(500, 'HTTP_500', 'Boom happened.'));
    expect(server.message).toContain("The email service couldn't send this right now. Try again shortly.");
  });

  it('a non-mcp code with the same status is not remapped', () => {
    const d = describeSendFailure(new SendCommunicationError(409, 'sdap.communication.conflict', 'Other conflict.'));
    expect(d.message).toContain('changed elsewhere');
  });
});

describe('createMcpEmailComposeHandlers - attachment picker', () => {
  const documents = [
    { id: 'doc-1', name: 'Contract.pdf', sizeBytes: 100, fileType: 'pdf', url: 'https://x/doc-1' },
    { id: 'doc-2', name: 'Letter.docx' },
    { name: 'no id' },
  ];

  it('lists documents from spaarke_list_documents for the regarding matter only, and returns the picked record', async () => {
    const caller = fakeCaller(() => ({ structuredContent: { documents } }));
    const pickDocument = jest.fn(async (o: McpDocumentListOutcome) => o.documents?.[0] ?? null);
    const host = createMcpEmailComposeHandlers({ caller, regarding: MATTER, pickDocument });

    const picked = await host.onLookupRecord!('sprk_document');

    expect(caller.callTool).toHaveBeenCalledTimes(1);
    expect(caller.callTool).toHaveBeenCalledWith('spaarke_list_documents', {
      regardingEntityType: 'sprk_matter',
      regardingId: 'matter-1',
    });
    expect(pickDocument.mock.calls[0][0].documents?.map(d => d.id)).toEqual(['doc-1', 'doc-2']); // row without an id is dropped
    expect(picked).toEqual({
      entityType: 'sprk_document',
      id: 'doc-1',
      name: 'Contract.pdf',
      url: 'https://x/doc-1',
      sizeBytes: 100,
    });
  });

  it('returns null for any other entity type without calling a tool, and when the user cancels', async () => {
    const caller = fakeCaller(() => ({ structuredContent: { documents } }));
    const host = createMcpEmailComposeHandlers({ caller, regarding: MATTER, pickDocument: async () => null });
    expect(await host.onLookupRecord!('sprk_matter')).toBeNull();
    expect(caller.callTool).not.toHaveBeenCalled();
    expect(await host.onLookupRecord!('sprk_document')).toBeNull(); // cancelled
  });

  it('hands the picker an error to show when the list is refused (real server shape), and returns null', async () => {
    const failing = fakeCaller(() =>
      serverError({
        reasonCode: 'sdap.documents.matter_access_denied',
        message: 'You do not have access to this matter.',
        status: 403,
        correlationId: 'corr-list',
      })
    );
    const pick = jest.fn(async (_outcome: McpDocumentListOutcome) => null);
    const host = createMcpEmailComposeHandlers({ caller: failing, regarding: MATTER, pickDocument: pick });

    expect(await host.onLookupRecord!('sprk_document')).toBeNull();

    expect(pick).toHaveBeenCalledTimes(1);
    expect(pick).toHaveBeenCalledWith({ error: 'You do not have access to this matter.', reference: 'corr-list' });
  });

  it('hands the picker a readable error for an isError with no structured result, and when callTool rejects', async () => {
    const noStructured = fakeCaller(() => ({ isError: true, content: [{ type: 'text', text: 'Tool failed.' }] }));
    const pick1 = jest.fn(async (_outcome: McpDocumentListOutcome) => null);
    await createMcpEmailComposeHandlers({
      caller: noStructured,
      regarding: MATTER,
      pickDocument: pick1,
    }).onLookupRecord!('sprk_document');
    expect(pick1).toHaveBeenCalledWith({ error: 'Tool failed.', reference: undefined });

    const rejecting = fakeCaller(() => {
      throw new TypeError('Failed to fetch');
    });
    const pick2 = jest.fn(async (_outcome: McpDocumentListOutcome) => null);
    const picked = await createMcpEmailComposeHandlers({
      caller: rejecting,
      regarding: MATTER,
      pickDocument: pick2,
    }).onLookupRecord!('sprk_document');
    expect(picked).toBeNull();
    expect(pick2).toHaveBeenCalledTimes(1); // the rejection is caught here, not left to the engine's console.warn
    const outcome = pick2.mock.calls[0][0];
    expect(outcome.error).toMatch(/could not be loaded/i);
    expect(outcome.documents).toBeUndefined();
  });

  it('hands the picker {documents} (no error) on success, including an empty matter', async () => {
    const caller = fakeCaller(() => ({ structuredContent: { documents: [] } }));
    const pick = jest.fn(async (_outcome: McpDocumentListOutcome) => null);
    await createMcpEmailComposeHandlers({ caller, regarding: MATTER, pickDocument: pick }).onLookupRecord!(
      'sprk_document'
    );
    expect(pick).toHaveBeenCalledWith({ documents: [] });
  });

  it('leaves the picker undefined without a pickDocument UI, and every out-of-scope handler is absent', () => {
    const host = createMcpEmailComposeHandlers({ caller: fakeCaller(() => ({})), regarding: MATTER });
    expect(host.onLookupRecord).toBeUndefined();
    for (const key of [
      'onLookupRecipients',
      'onAddRelationship',
      'onUploadLocalAttachment',
      'onListEmailTemplates',
      'onRenderEmailTemplate',
      'onDraftWithAi',
      'onSearchRecipients',
    ]) {
      expect(host).not.toHaveProperty(key);
    }
    expect(host.attachmentSources).toEqual([{ kind: 'related' }]); // no local-file source
  });
});

describe('createMcpEmailComposeHandlers - no Xrm', () => {
  it('never reads window.Xrm or calls getXrm', async () => {
    const getXrmSpy = jest.spyOn(xrmContext, 'getXrm');
    const xrmGetter = jest.fn();
    Object.defineProperty(window, 'Xrm', { configurable: true, get: xrmGetter });
    try {
      const caller = fakeCaller(name =>
        name === 'spaarke_list_documents'
          ? { structuredContent: { documents: [{ id: 'd', name: 'D' }] } }
          : { structuredContent: { communicationId: 'c' } }
      );
      const host = createMcpEmailComposeHandlers({
        caller,
        regarding: MATTER,
        pickDocument: async o => o.documents?.[0] ?? null,
      });
      await host.onLookupRecord!('sprk_document');
      await sendCommunication(sendOptions, { authenticatedFetch: host.authenticatedFetch });
      expect(getXrmSpy).not.toHaveBeenCalled();
      expect(xrmGetter).not.toHaveBeenCalled();
    } finally {
      delete (window as unknown as Record<string, unknown>).Xrm;
      getXrmSpy.mockRestore();
    }
  });
});
