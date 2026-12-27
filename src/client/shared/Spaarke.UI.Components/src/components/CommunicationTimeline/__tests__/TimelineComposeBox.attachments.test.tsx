/**
 * TimelineComposeBox.attachments.test.tsx (#3931, #3930, #4522, #4687)
 *
 * The compose box's files and its audience:
 *   - an attach option shows only when the host passed its handler; with neither there is no attach control;
 *   - a picked file is uploaded and its document id is in the payload; Send waits for the upload; a failed upload is
 *     shown and never sent;
 *   - a file the send reports as not attached stays, marked and named; a send that throws keeps everything;
 *   - a message with files and no text sends only where the host allows it;
 *   - a sent email keeps its uploads (its attachment row names them), a sent Message discards them;
 *   - with `hideRecipients` no recipient is shown, required or sent;
 *   - the timeline's box sends a Message into the conversation, or an email where the conversation holds only email.
 */
import * as React from 'react';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { TimelineComposeBox } from '../subcomponents/TimelineComposeBox';
import type { ITimelineSendPayload, ITimelineSendResult } from '../subcomponents/TimelineComposeBox';
import { CommunicationTimeline } from '../CommunicationTimeline';
import type { CommunicationTimelineProps } from '../CommunicationTimeline.types';
import type { IPickedRecord, IUploadedLocalAttachment } from '../../EmailComposer/EmailComposer.types';
import { SendCommunicationError } from '../../../services/communicationApi';
import { throwingAuthenticatedFetch } from '../../../__tests__/helpers/authenticatedFetchDouble';

const PREFILL = { subject: 'Contract review', body: 'See attached.', bodyFormat: 'PlainText' as const };
const NO_TEXT = { ...PREFILL, body: '' };
const TO = ['alice@example.com'];

/** Uploads resolve to `doc-<n>`, each with a spy `discard`. */
function buildUpload() {
  const discards: jest.Mock[] = [];
  const onUploadLocalAttachment = jest.fn(async (): Promise<IUploadedLocalAttachment> => {
    const discard = jest.fn(async () => undefined);
    discards.push(discard);
    return { documentId: `doc-${discards.length}`, discard };
  });
  return { onUploadLocalAttachment, discards };
}

function renderBox(overrides: Partial<React.ComponentProps<typeof TimelineComposeBox>> = {}) {
  const onSend = jest.fn<Promise<ITimelineSendResult | void>, [ITimelineSendPayload]>().mockResolvedValue(undefined);
  const utils = render(
    <FluentProvider theme={webLightTheme}>
      <TimelineComposeBox isSending={false} onSend={onSend} defaultTo={TO} prefill={PREFILL} {...overrides} />
    </FluentProvider>
  );
  return { onSend, ...utils };
}

const pdf = (name: string) => new File(['x'], name, { type: 'application/pdf' });
const sendButton = () => screen.getByRole('button', { name: 'Send' });

async function pick(...files: File[]) {
  await userEvent.upload(screen.getByLabelText('Choose files from your computer'), files, { applyAccept: false });
}

async function flush() {
  await act(async () => {
    await new Promise(resolve => setTimeout(resolve, 0));
  });
}

async function clickSend() {
  await waitFor(() => expect(sendButton()).toBeEnabled());
  fireEvent.click(sendButton());
  await flush();
}

describe('TimelineComposeBox — the attach control exists only for what the host wired', () => {
  it('renders no attach control and no file input without a handler', () => {
    const { container } = renderBox();
    expect(screen.queryByRole('button', { name: /attach/i })).toBeNull();
    expect(container.querySelector('input[type="file"]')).toBeNull();
  });

  it('offers only the computer option with an upload handler alone', async () => {
    renderBox({ onUploadLocalAttachment: jest.fn() });
    await userEvent.click(screen.getByRole('button', { name: 'Attach' }));
    expect(screen.getByRole('menuitem', { name: 'From this computer' })).toBeInTheDocument();
    expect(screen.queryByRole('menuitem', { name: 'Spaarke document' })).toBeNull();
  });

  it('offers only the document option with a lookup handler alone, and sends the picked document', async () => {
    const onLookupRecord = jest
      .fn<Promise<IPickedRecord | null>, [string]>()
      .mockResolvedValue({ entityType: 'sprk_document', id: 'existing-1', name: 'Lease.docx' });
    const { onSend, container } = renderBox({ onLookupRecord });
    expect(container.querySelector('input[type="file"]')).toBeNull();
    await userEvent.click(screen.getByRole('button', { name: 'Attach' }));
    expect(screen.queryByRole('menuitem', { name: 'From this computer' })).toBeNull();
    await userEvent.click(screen.getByRole('menuitem', { name: 'Spaarke document' }));
    expect(await screen.findByText('Lease.docx')).toBeInTheDocument();
    expect(onLookupRecord).toHaveBeenCalledWith('sprk_document');

    await clickSend();
    expect(onSend.mock.calls[0][0].attachmentDocumentIds).toEqual(['existing-1']);
  });
});

describe('TimelineComposeBox — a picked file is uploaded and sent (#3931)', () => {
  it('puts the uploaded document id in the payload and clears the file after the send', async () => {
    const { onUploadLocalAttachment } = buildUpload();
    const { onSend } = renderBox({ onUploadLocalAttachment });
    await pick(pdf('terms.pdf'));
    expect(await screen.findByText('terms.pdf')).toBeInTheDocument();

    await clickSend();

    expect(onUploadLocalAttachment).toHaveBeenCalledTimes(1);
    expect(onSend).toHaveBeenCalledTimes(1);
    expect(onSend.mock.calls[0][0].attachmentDocumentIds).toEqual(['doc-1']);
    expect(screen.queryByText('terms.pdf')).toBeNull();
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('blocks Send while the upload is running', async () => {
    let finish: (r: IUploadedLocalAttachment) => void = () => undefined;
    const onUploadLocalAttachment = () => new Promise<IUploadedLocalAttachment>(resolve => (finish = resolve));
    renderBox({ onUploadLocalAttachment });
    expect(sendButton()).toBeEnabled();
    await pick(pdf('terms.pdf'));
    expect(sendButton()).toBeDisabled();
    await act(async () => finish({ documentId: 'doc-1' }));
    expect(sendButton()).toBeEnabled();
  });

  it('shows a failed upload and does not send the file', async () => {
    const onUploadLocalAttachment = jest.fn().mockRejectedValue(new Error('storage is unavailable'));
    const { onSend } = renderBox({ onUploadLocalAttachment });
    await pick(pdf('terms.pdf'));
    expect(await screen.findByRole('alert')).toHaveTextContent(/terms\.pdf.*storage is unavailable/);
    expect(onSend).not.toHaveBeenCalled();

    await clickSend();
    expect(onSend.mock.calls[0][0].attachmentDocumentIds).toEqual([]);
  });
});

describe('TimelineComposeBox — what stays after a send', () => {
  const partial: ITimelineSendResult = {
    // The server names the stored file, which may have been renamed; the user is shown the name they picked.
    attachmentsNotAttached: [{ documentId: 'DOC-2', fileName: 'b 1.pdf', reason: 'ATTACHMENT_NOT_STORED' }],
  };

  it('clears the attached file, keeps the one not attached and names it; removing it clears the notice', async () => {
    const { onUploadLocalAttachment } = buildUpload();
    const onSend = jest.fn().mockResolvedValue(partial);
    renderBox({ onUploadLocalAttachment, onSend });
    await pick(pdf('a.pdf'), pdf('b.pdf'));
    await screen.findByText('b.pdf');
    await clickSend();

    expect(onSend.mock.calls[0][0].attachmentDocumentIds).toEqual(['doc-1', 'doc-2']);
    expect(screen.queryByText('a.pdf')).toBeNull();
    expect(screen.getByText('b.pdf')).toBeInTheDocument();
    expect(screen.getByText('Not attached')).toBeInTheDocument();
    expect(screen.getByRole('alert')).toHaveTextContent(/^Sent, but not attached: b\.pdf\./);

    await userEvent.click(screen.getByRole('button', { name: /remove.*b\.pdf/i }));
    expect(screen.queryByText(/Sent, but not attached/)).toBeNull();
  });

  it('only marks the file when the host shows the outcome itself', async () => {
    const { onUploadLocalAttachment } = buildUpload();
    renderBox({ onUploadLocalAttachment, onSend: async () => partial, hostShowsNotAttached: true });
    await pick(pdf('a.pdf'), pdf('b.pdf'));
    await screen.findByText('b.pdf');
    await clickSend();
    expect(screen.getByText('Not attached')).toBeInTheDocument();
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('keeps the text and every file when the send throws', async () => {
    const { onUploadLocalAttachment, discards } = buildUpload();
    const onSend = jest.fn().mockRejectedValue(new SendCommunicationError(422, 'REFUSED', 'This thread is closed.'));
    renderBox({ onUploadLocalAttachment, onSend, discardUploadsAfterSend: true });
    await pick(pdf('a.pdf'), pdf('b.pdf'));
    await screen.findByText('b.pdf');
    await clickSend();

    expect(screen.getByRole('alert')).toHaveTextContent('This thread is closed.');
    expect(screen.getByText('a.pdf')).toBeInTheDocument();
    expect(screen.getByText('b.pdf')).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Message body' })).toHaveValue('See attached.');
    discards.forEach(d => expect(d).not.toHaveBeenCalled());
  });
});

describe('TimelineComposeBox — temporary uploads after a send', () => {
  async function sendOne(props: Partial<React.ComponentProps<typeof TimelineComposeBox>>) {
    const { onUploadLocalAttachment, discards } = buildUpload();
    const { unmount } = renderBox({ onUploadLocalAttachment, ...props });
    await pick(pdf('a.pdf'));
    await screen.findByText('a.pdf');
    await clickSend();
    unmount();
    await flush();
    return discards[0];
  }

  it('keeps the upload of a sent email, whose attachment row names it', async () => {
    expect(await sendOne({})).not.toHaveBeenCalled();
  });

  it('keeps the upload when the email may have gone out (5xx), even after the box closes', async () => {
    const onSend = jest.fn().mockRejectedValue(new SendCommunicationError(500, 'HTTP_500', 'Failed'));
    expect(await sendOne({ onSend })).not.toHaveBeenCalled();
  });

  it('discards the upload when a refused email (4xx) is abandoned', async () => {
    const onSend = jest.fn().mockRejectedValue(new SendCommunicationError(400, 'BAD', 'Refused'));
    expect(await sendOne({ onSend })).toHaveBeenCalledTimes(1);
  });

  it('discards the upload once a Message has its own copy', async () => {
    expect(await sendOne({ discardUploadsAfterSend: true })).toHaveBeenCalledTimes(1);
  });
});

describe('TimelineComposeBox — a message with files and no text (#3930)', () => {
  it('sends with an empty body where the host allows it, but not without a file', async () => {
    const { onUploadLocalAttachment } = buildUpload();
    const { onSend } = renderBox({ onUploadLocalAttachment, prefill: NO_TEXT, allowEmptyBodyWithAttachments: true });
    expect(sendButton()).toBeDisabled();
    await pick(pdf('a.pdf'));
    await screen.findByText('a.pdf');
    await clickSend();
    expect(onSend.mock.calls[0][0]).toMatchObject({ body: '', attachmentDocumentIds: ['doc-1'] });
  });

  it('sends an empty body when the rich-text editor left only an empty paragraph', async () => {
    const { onUploadLocalAttachment } = buildUpload();
    const { onSend } = renderBox({
      onUploadLocalAttachment,
      prefill: { ...PREFILL, body: '<p><br></p>', bodyFormat: 'HTML' },
      allowEmptyBodyWithAttachments: true,
    });
    await pick(pdf('a.pdf'));
    await screen.findByText('a.pdf');
    await clickSend();
    expect(onSend.mock.calls[0][0].body).toBe('');
  });

  it('is refused by default (an email needs a body)', async () => {
    const { onUploadLocalAttachment } = buildUpload();
    renderBox({ onUploadLocalAttachment, prefill: NO_TEXT });
    await pick(pdf('a.pdf'));
    await screen.findByText('a.pdf');
    await flush();
    expect(sendButton()).toBeDisabled();
  });
});

describe('TimelineComposeBox — hideRecipients (#4522)', () => {
  it('shows no recipient field, says who reads the message, and sends no recipients', async () => {
    const { onSend } = renderBox({ hideRecipients: true });
    for (const name of ['To', 'Cc', 'Bcc']) expect(screen.queryByRole('group', { name })).toBeNull();
    expect(screen.getByText('This message goes to everyone in this conversation.')).toBeInTheDocument();
    await clickSend();
    // `defaultTo` seeded a recipient; it must not reach the payload unseen.
    expect(onSend.mock.calls[0][0]).toMatchObject({ to: [], cc: undefined, bcc: undefined });
  });

  const INTERNAL = 'This message goes to the people in your organization in this conversation.';

  it('says only the organization reads it once Internal Only is on', () => {
    renderBox({ hideRecipients: true });
    fireEvent.click(screen.getByRole('switch'));
    expect(screen.getByText(INTERNAL)).toBeInTheDocument();
    expect(screen.queryByText(/everyone in this conversation/)).toBeNull();
  });

  it('says only the organization reads it in a Private thread', () => {
    renderBox({ hideRecipients: true, threadIsPrivate: true });
    expect(screen.getByText(INTERNAL)).toBeInTheDocument();
  });

  it('requires no recipient', () => {
    renderBox({ hideRecipients: true, defaultTo: undefined });
    expect(sendButton()).toBeEnabled();
  });

  it('shows and requires recipients otherwise', () => {
    renderBox({ defaultTo: undefined });
    expect(screen.getByRole('group', { name: 'To' })).toBeInTheDocument();
    expect(screen.queryByText(/everyone in this conversation/)).toBeNull();
    expect(sendButton()).toBeDisabled();
  });
});

describe('CommunicationTimeline — what its compose box sends (#4687)', () => {
  const EMAIL = 100000000;
  const MESSAGE = 100000004;
  const PAGE = 3;
  const ok = (body: unknown) => ({ ok: true, json: async () => body }) as unknown as Response;
  const row = (n: number, communicationType: number, from = 'alice@example.com') => ({
    messageId: `m${n}`,
    body: 'Hello',
    bodyFormat: 100000000,
    communicationType,
    from,
    subject: null,
    to: [] as string[],
    direction: 100000000,
    sentBy: null,
    sentByName: null,
    sentAt: new Date(Date.UTC(2026, 11, 1) + n * 60000).toISOString(),
    createdOn: new Date(Date.UTC(2026, 11, 1) + n * 60000).toISOString(),
    inReplyTo: null,
    privilege: 100000000,
    isInternalOnly: false,
    isPrivate: false,
    attachments: [],
  });
  /** An email we sent: its sender is our own mailbox. */
  const OURS = (n: number, to: string) => ({
    ...row(n, EMAIL, 'mailbox@ours.example'),
    direction: 100000001,
    to: [to],
  });
  const NOT_STORED = [{ documentId: 'doc-1', fileName: 'terms.pdf', reason: 'ATTACHMENT_NOT_STORED' }];

  /** A server that answers as the real one: the conversation's OLDEST rows after `since`, one page at a time (small here). */
  function renderTimeline(
    types: Array<number | ReturnType<typeof row>>,
    props: Partial<CommunicationTimelineProps> = {},
    sendResult: Record<string, unknown> = { communicationId: 'c1' },
    refuseSend = false
  ) {
    const sends: Array<Record<string, unknown>> = [];
    const server = {
      rows: types.map((type, n) => (typeof type === 'number' ? row(n, type) : type)),
      failReads: (_since: string | null) => false,
    };
    const authenticatedFetch = throwingAuthenticatedFetch(async (url: string, init?: RequestInit) => {
      if (url.includes('/send')) {
        sends.push(JSON.parse(String(init?.body ?? '{}')) as Record<string, unknown>);
        if (refuseSend)
          return { ok: false, status: 403, json: async () => ({ title: 'Forbidden' }) } as unknown as Response;
        return ok(sendResult);
      }
      if (url.includes('/unread-count')) return ok({ threadId: 't1', since: null, unreadCount: 0 });
      const query = new URL(url, 'https://bff.example').searchParams;
      const since = query.get('since');
      if (server.failReads(since)) throw new Error('offline');
      const messages = server.rows.filter(r => !since || r.createdOn > since).slice(0, PAGE);
      return ok({ threadId: 't1', name: null, messages, count: messages.length });
    });
    const all = { threadId: 't1', pollIntervalMs: 100000, authenticatedFetch, ...props } as CommunicationTimelineProps;
    render(
      <FluentProvider theme={webLightTheme}>
        <CommunicationTimeline {...all} />
      </FluentProvider>
    );
    return { sends, server };
  }

  const poll = async () => {
    fireEvent.focus(window);
    await flush();
  };
  const subject = () => screen.findByPlaceholderText('Subject');

  async function writeAndSend(text: string) {
    fireEvent.change(await subject(), { target: { value: 'Terms' } });
    fireEvent.click(screen.getByRole('button', { name: 'Switch to plain text' }));
    fireEvent.change(screen.getByRole('textbox', { name: 'Message body' }), { target: { value: text } });
    await clickSend();
  }

  it.each([
    ['only Messages', [MESSAGE, MESSAGE]],
    ['Messages and email', [EMAIL, MESSAGE]],
    ['nothing yet', []],
  ])('sends a Message into a conversation that holds %s', async (_name, types) => {
    const associations = [{ entityType: 'sprk_matter', entityId: 'matter-1' }];
    const { sends } = renderTimeline(types, { associations, archiveToSpe: true });
    await subject();
    expect(screen.queryByRole('group', { name: 'To' })).toBeNull();
    expect(screen.getByText('This message goes to everyone in this conversation.')).toBeInTheDocument();

    await writeAndSend('Agreed.');

    expect(sends).toHaveLength(1);
    expect(sends[0]).toMatchObject({
      communicationType: 'Message',
      threadId: 't1',
      to: [],
      subject: 'Terms',
      body: 'Agreed.',
      archiveToSpe: false,
    });
    expect(sends[0].associations).toBeUndefined();
  });

  it('sends an email, to its recipients, in a conversation that holds only email', async () => {
    const associations = [{ entityType: 'sprk_matter', entityId: 'matter-1' }];
    const { sends } = renderTimeline([EMAIL], { associations });
    await subject();
    expect(screen.getByRole('group', { name: 'To' })).toBeInTheDocument();

    await writeAndSend('Agreed.');

    expect(sends[0]).toMatchObject({
      communicationType: 'Email',
      threadId: 't1',
      to: ['alice@example.com'],
      associations,
    });
  });

  it('places an email reply in the conversation it answers (#4734)', async () => {
    const { sends } = renderTimeline([EMAIL]);
    await writeAndSend('Agreed.');
    expect(sends[0]).toMatchObject({ communicationType: 'Email', threadId: 't1' });
    expect(sends[0].associations).toBeUndefined();
  });

  it('keeps the text and says so when an email into the conversation is refused', async () => {
    const onError = jest.fn();
    renderTimeline([EMAIL], { onError }, undefined, true);
    await writeAndSend('Agreed.');
    expect(onError).toHaveBeenCalledTimes(1);
    expect(screen.getByRole('textbox', { name: 'Message body' })).toHaveValue('Agreed.');
    expect(screen.getByRole('alert')).toBeInTheDocument();
  });

  it('keeps a half-written email an email, to the same person, when a Message from someone else arrives', async () => {
    const { sends, server } = renderTimeline([EMAIL]);
    fireEvent.change(await subject(), { target: { value: 'Draft' } });
    server.rows.push(row(1, MESSAGE, 'carol@example.com'));
    await poll();
    expect(screen.getAllByText('Hello')).toHaveLength(2);
    expect(screen.getByRole('group', { name: 'To' })).toBeInTheDocument();
    await writeAndSend('Agreed.');
    expect(sends[0]).toMatchObject({ communicationType: 'Email', to: ['alice@example.com'] });
  });

  it('addresses an email nobody has started to the latest sender', async () => {
    const { sends, server } = renderTimeline([EMAIL]);
    await subject();
    server.rows.push(row(1, EMAIL, 'carol@example.com'));
    await poll();
    await writeAndSend('Agreed.');
    expect(sends[0].to).toEqual(['carol@example.com']);
  });

  it.each([
    [
      'the person who wrote, not our own mailbox, after our reply',
      [row(0, EMAIL), OURS(1, 'bob@example.com')],
      'alice@example.com',
    ],
    ['the people we wrote to while nobody has answered', [OURS(0, 'bob@example.com')], 'bob@example.com'],
  ])('addresses the next email to %s (#4734)', async (_name, rows, expected) => {
    const { sends } = renderTimeline(rows);
    await writeAndSend('Agreed.');
    expect(sends[0].to).toEqual([expected]);
  });

  it('finds a Message beyond the first pages of email', async () => {
    const { sends } = renderTimeline([...Array<number>(3 * PAGE + 1).fill(EMAIL), MESSAGE]);
    await subject();
    await writeAndSend('Agreed.');
    expect(sends[0]).toMatchObject({ communicationType: 'Message', threadId: 't1' });
  });

  it('replies by email to the latest sender of a long conversation that holds only email', async () => {
    const { sends, server } = renderTimeline(Array<number>(PAGE + 2).fill(EMAIL));
    server.rows[PAGE + 1] = row(PAGE + 1, EMAIL, 'carol@example.com');
    await subject();
    await writeAndSend('Agreed.');
    expect(sends[0]).toMatchObject({ communicationType: 'Email', to: ['carol@example.com'] });
  });

  it.each([
    ['its first read', (_since: string | null) => true],
    ['the read of the rest', (since: string | null) => since !== null],
  ])('offers no compose box until the conversation could be read (%s fails)', async (_name, fails) => {
    const { server } = renderTimeline([...Array<number>(PAGE).fill(EMAIL), MESSAGE]);
    server.failReads = fails;
    await flush();
    await flush();
    expect(screen.queryByRole('button', { name: 'Send' })).toBeNull();
    server.failReads = () => false;
    await poll();
    expect(await screen.findByText('This message goes to everyone in this conversation.')).toBeInTheDocument();
  });
  it('attaches to a Message only when the host says so, sends a file without text, and discards its upload', async () => {
    const { onUploadLocalAttachment, discards } = buildUpload();
    const { sends } = renderTimeline([MESSAGE], { onUploadLocalAttachment, messageAttachmentsEnabled: true });
    fireEvent.change(await subject(), { target: { value: 'Terms' } });
    await pick(pdf('terms.pdf'));
    await screen.findByText('terms.pdf');
    await clickSend();
    expect(sends[0]).toMatchObject({ communicationType: 'Message', body: '', attachmentDocumentIds: ['doc-1'] });
    expect(discards[0]).toHaveBeenCalledTimes(1);
  });

  it('offers no attach control on a Message without the flag, but does on an email', async () => {
    const { onUploadLocalAttachment } = buildUpload();
    renderTimeline([MESSAGE], { onUploadLocalAttachment });
    await subject();
    expect(screen.queryByRole('button', { name: 'Attach' })).toBeNull();
    cleanup();
    renderTimeline([EMAIL], { onUploadLocalAttachment });
    await subject();
    expect(screen.getByRole('button', { name: 'Attach' })).toBeInTheDocument();
  });

  it.each([
    ['an email', [EMAIL]],
    ['a Message', [MESSAGE]],
  ])('shows a file that %s was sent without', async (_name, types) => {
    const { onUploadLocalAttachment } = buildUpload();
    const props = { onUploadLocalAttachment, messageAttachmentsEnabled: true };
    const { sends } = renderTimeline(types, props, { communicationId: 'c1', attachmentsNotAttached: NOT_STORED });
    await subject();
    await pick(pdf('terms.pdf'));
    await screen.findByText('terms.pdf');
    await writeAndSend('Attached.');

    expect(sends[0].attachmentDocumentIds).toEqual(['doc-1']);
    expect(await screen.findByText(/Sent, but not attached: terms\.pdf/)).toBeInTheDocument();
    expect(screen.getByText('terms.pdf')).toBeInTheDocument();
  });

  it('shows no attach control when the host passes no handler', async () => {
    renderTimeline([EMAIL]);
    await subject();
    expect(screen.queryByRole('button', { name: /attach/i })).toBeNull();
  });
});
