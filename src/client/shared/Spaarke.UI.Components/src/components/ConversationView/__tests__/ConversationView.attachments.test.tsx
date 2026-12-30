/**
 * ConversationView.attachments.test.tsx (messaging-communication-app-r4 task 010; spec FR-01..04, FR-07, FR-08)
 *
 * Behaviour of the attach menu on the conversation compose bar, which runs the email composer's attach pipeline
 * (`useComposerAttachments` + `AttachmentList`):
 *   - the hide gate: an option shows only when the host passed its handler; with neither there is no attach control;
 *   - a local file passes the same file gate as email (25 MB, Communication allow-list) and the caps (150 files,
 *     35 MB total), is uploaded through the host handler, and shows as a chip; a refused file shows a role="alert"
 *     message and is never added or sent;
 *   - Send is enabled by text or a ready attachment and disabled while an upload runs; an attachment-only message sends;
 *   - FR-07: a pre-flight refusal keeps every file; full success clears the chips; a file in `attachmentsNotAttached`
 *     is marked "Not attached" and kept;
 *   - FR-08: after a success the temporary local upload is discarded, an existing Spaarke document never is, and a
 *     not-attached upload is kept.
 * The fake `authenticatedFetch` is the I/O seam (ADR-038), in its production throwing shape.
 */
import * as React from 'react';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { ConversationView } from '../ConversationView';
import type { ConversationViewProps } from '../ConversationView.types';
import type { IPickedRecord, IUploadedLocalAttachment } from '../../EmailComposer/EmailComposer.types';
import { throwingAuthenticatedFetch } from '../../../__tests__/helpers/authenticatedFetchDouble';

const USER_1 = '11111111-1111-1111-1111-111111111111';
const MB = 1024 * 1024;
const PDF = 'application/pdf';

// ---------------------------------------------------------------------------
// Fixtures
// ---------------------------------------------------------------------------

function fileOf(name: string, type: string, size = 10): File {
  const f = new File(['x'], name, { type });
  Object.defineProperty(f, 'size', { value: size });
  return f;
}

function ok(body: unknown): Response {
  return { ok: true, json: async () => body } as unknown as Response;
}

function problem(status: number, code: string, detail: string): Response {
  return {
    ok: false,
    status,
    headers: { get: () => 'application/json' },
    json: async () => ({ title: 'Refused', status, detail, errorCode: code }),
  } as unknown as Response;
}

/** `/send` is answered by `onSend`; every read is an empty thread. `sends` records the posted JSON bodies. */
function buildFetch(onSend: (payload: Record<string, unknown>) => Response | Promise<Response>) {
  const sends: Array<Record<string, unknown>> = [];
  const fetchMock = throwingAuthenticatedFetch(async (url: string, init?: RequestInit) => {
    if (url.includes('/send')) {
      const payload = JSON.parse(String(init?.body ?? '{}')) as Record<string, unknown>;
      sends.push(payload);
      return onSend(payload);
    }
    if (url.includes('/unread-count')) return ok({ threadId: 't1', since: null, unreadCount: 0 });
    return ok({ threadId: 't1', name: null, messages: [], count: 0 });
  });
  return { fetchMock, sends };
}

/** An upload handler whose results are `doc-<n>` with a spy `discard` each; `discards` is in call order of the uploads. */
function buildUpload() {
  const discards: jest.Mock[] = [];
  const onUploadLocalAttachment = jest.fn(async (file: File): Promise<IUploadedLocalAttachment> => {
    const discard = jest.fn(async () => undefined);
    discards.push(discard);
    return { documentId: `doc-${discards.length}`, discard };
  });
  return { onUploadLocalAttachment, discards };
}

function renderBar(overrides: Partial<ConversationViewProps>) {
  const props: ConversationViewProps = {
    threadId: 't1',
    currentUserSystemUserId: USER_1,
    pollIntervalMs: 100000,
    authenticatedFetch: undefined as unknown as ConversationViewProps['authenticatedFetch'],
    ...overrides,
  };
  return render(
    <FluentProvider theme={webLightTheme}>
      <ConversationView {...props} />
    </FluentProvider>
  );
}

function fileInput(): HTMLInputElement {
  return screen.getByLabelText('Choose files from your computer') as HTMLInputElement;
}

async function pickFiles(files: File | File[]) {
  await userEvent.upload(fileInput(), files, { applyAccept: false });
}

async function openAttachMenu() {
  await userEvent.click(screen.getByRole('button', { name: 'Attach' }));
}

async function flush() {
  await act(async () => {
    await new Promise(resolve => setTimeout(resolve, 0));
  });
}

const sendButton = () => screen.getByRole('button', { name: 'Send message' });

function asFetch(m: ReturnType<typeof buildFetch>['fetchMock']): ConversationViewProps['authenticatedFetch'] {
  return m as unknown as ConversationViewProps['authenticatedFetch'];
}

// ---------------------------------------------------------------------------
// The hide gate (FR-11 client side): an option shows only when its handler was passed
// ---------------------------------------------------------------------------

describe('ConversationView attach menu — the hide gate', () => {
  it('renders no attach control and no file input when neither handler is supplied', () => {
    const { fetchMock } = buildFetch(() => ok({ communicationId: 'c1' }));
    renderBar({ authenticatedFetch: asFetch(fetchMock) });

    expect(screen.queryByRole('button', { name: 'Attach' })).toBeNull();
    expect(screen.queryByLabelText('Choose files from your computer')).toBeNull();
    expect(screen.queryByText('Attachments')).toBeNull();
  });

  it('with only the upload handler, offers only "From this computer"', async () => {
    const { fetchMock } = buildFetch(() => ok({ communicationId: 'c1' }));
    renderBar({
      authenticatedFetch: asFetch(fetchMock),
      onUploadLocalAttachment: buildUpload().onUploadLocalAttachment,
    });

    await openAttachMenu();
    expect(await screen.findByRole('menuitem', { name: 'From this computer' })).toBeInTheDocument();
    expect(screen.queryByRole('menuitem', { name: 'Spaarke document' })).toBeNull();
  });

  it('with only the document lookup, offers only "Spaarke document"', async () => {
    const { fetchMock } = buildFetch(() => ok({ communicationId: 'c1' }));
    renderBar({ authenticatedFetch: asFetch(fetchMock), onLookupRecord: jest.fn(async () => null) });

    await openAttachMenu();
    expect(await screen.findByRole('menuitem', { name: 'Spaarke document' })).toBeInTheDocument();
    expect(screen.queryByRole('menuitem', { name: 'From this computer' })).toBeNull();
    expect(screen.queryByLabelText('Choose files from your computer')).toBeNull();
  });
});

// ---------------------------------------------------------------------------
// Local files: gate, caps, chips, send
// ---------------------------------------------------------------------------

describe('ConversationView attach menu — from this computer', () => {
  it('uploads a valid pdf, shows its chip, and sends its document id with an empty body (attachment-only)', async () => {
    const { fetchMock, sends } = buildFetch(() => ok({ communicationId: 'c1' }));
    const { onUploadLocalAttachment } = buildUpload();
    renderBar({ authenticatedFetch: asFetch(fetchMock), onUploadLocalAttachment });

    expect(sendButton()).toBeDisabled(); // no text, no attachment
    await pickFiles(fileOf('Contract.pdf', PDF));

    expect(await screen.findByText('Contract.pdf')).toBeInTheDocument();
    expect(onUploadLocalAttachment).toHaveBeenCalledTimes(1);
    await waitFor(() => expect(sendButton()).toBeEnabled()); // ready attachment alone enables Send

    await userEvent.click(sendButton());
    await waitFor(() => expect(sends).toHaveLength(1));
    expect(sends[0]).toMatchObject({
      communicationType: 'Message',
      threadId: 't1',
      body: '',
      attachmentDocumentIds: ['doc-1'],
    });
  });

  it('keeps Send disabled while an upload is in flight, and enables it once the upload resolves', async () => {
    const { fetchMock } = buildFetch(() => ok({ communicationId: 'c1' }));
    let finish: (r: IUploadedLocalAttachment) => void = () => undefined;
    const onUploadLocalAttachment = jest.fn(() => new Promise<IUploadedLocalAttachment>(resolve => (finish = resolve)));
    renderBar({ authenticatedFetch: asFetch(fetchMock), onUploadLocalAttachment });

    await userEvent.type(screen.getByRole('textbox', { name: 'Message' }), 'see attached');
    expect(sendButton()).toBeEnabled();

    await pickFiles(fileOf('Notes.md', 'text/markdown'));
    await waitFor(() => expect(onUploadLocalAttachment).toHaveBeenCalled());
    await waitFor(() => expect(sendButton()).toBeDisabled()); // text is there, but an upload is running

    await act(async () => finish({ documentId: 'doc-9' }));
    await waitFor(() => expect(sendButton()).toBeEnabled());
  });

  it('removing a file while it uploads frees Send at once, and discards the document when it arrives', async () => {
    const { fetchMock, sends } = buildFetch(() => ok({ communicationId: 'c1' }));
    let finish: (r: IUploadedLocalAttachment) => void = () => undefined;
    const discard = jest.fn(async () => undefined);
    const onUploadLocalAttachment = jest.fn(() => new Promise<IUploadedLocalAttachment>(resolve => (finish = resolve)));
    renderBar({ authenticatedFetch: asFetch(fetchMock), onUploadLocalAttachment });

    await userEvent.type(screen.getByRole('textbox', { name: 'Message' }), 'never mind the file');
    await pickFiles(fileOf('Wrong.pdf', PDF));
    await waitFor(() => expect(sendButton()).toBeDisabled());

    await userEvent.click(screen.getByRole('button', { name: 'Remove Wrong.pdf' }));
    await waitFor(() => expect(sendButton()).toBeEnabled()); // the upload is still running

    await userEvent.click(sendButton());
    await waitFor(() => expect(sends).toHaveLength(1));
    expect(sends[0]).toMatchObject({ body: 'never mind the file' });
    expect(sends[0].attachmentDocumentIds).toBeUndefined();

    await act(async () => finish({ documentId: 'doc-late', discard }));
    await waitFor(() => expect(discard).toHaveBeenCalledTimes(1));
    expect(screen.queryByText('Wrong.pdf')).toBeNull();
  });

  it('a removed file whose upload then fails raises no error', async () => {
    const { fetchMock } = buildFetch(() => ok({ communicationId: 'c1' }));
    let fail: (e: Error) => void = () => undefined;
    const onUploadLocalAttachment = jest.fn(
      () => new Promise<IUploadedLocalAttachment>((_, reject) => (fail = reject))
    );
    renderBar({ authenticatedFetch: asFetch(fetchMock), onUploadLocalAttachment });

    await pickFiles(fileOf('Wrong.pdf', PDF));
    await userEvent.click(await screen.findByRole('button', { name: 'Remove Wrong.pdf' }));
    await act(async () => fail(new Error('storage is down')));
    await flush();
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('text typed while a send is in flight is kept, with the Internal Only choice it was typed under', async () => {
    let answer: () => void = () => undefined;
    const gate = new Promise<void>(resolve => (answer = resolve));
    const sends: Record<string, unknown>[] = [];
    const { fetchMock } = buildFetch(() => ok({ communicationId: 'c1' }));
    const slow = jest.fn(async (url: string, init?: RequestInit) => {
      if (init?.method !== 'POST')
        return (fetchMock as unknown as (u: string, i?: RequestInit) => Promise<unknown>)(url, init);
      sends.push(JSON.parse(String(init.body)) as Record<string, unknown>);
      if (sends.length === 1) await gate;
      return ok({ communicationId: `c${sends.length}` });
    });
    renderBar({ authenticatedFetch: slow as unknown as ConversationViewProps['authenticatedFetch'] });

    const box = screen.getByRole('textbox', { name: 'Message' });
    await userEvent.click(screen.getByText('Internal Only'));
    await userEvent.type(box, 'first');
    await userEvent.click(sendButton());
    await waitFor(() => expect(sends).toHaveLength(1));
    await userEvent.type(box, ' second');
    await act(async () => answer());

    await waitFor(() => expect(box).toHaveValue('second')); // the sent text is gone, the new text is not
    await waitFor(() => expect(sendButton()).toBeEnabled());
    await userEvent.click(sendButton());
    await waitFor(() => expect(sends).toHaveLength(2));
    expect(sends.map(s => [s.body, s.isInternalOnly])).toEqual([
      ['first', true],
      ['second', true],
    ]);
    await waitFor(() => expect(box).toHaveValue(''));
  });

  it('an empty message with no attachment cannot be sent', async () => {
    const { fetchMock, sends } = buildFetch(() => ok({ communicationId: 'c1' }));
    renderBar({
      authenticatedFetch: asFetch(fetchMock),
      onUploadLocalAttachment: buildUpload().onUploadLocalAttachment,
    });

    await userEvent.type(screen.getByRole('textbox', { name: 'Message' }), '   ');
    expect(sendButton()).toBeDisabled();
    await userEvent.type(screen.getByRole('textbox', { name: 'Message' }), '{Enter}');
    await flush();
    expect(sends).toHaveLength(0);
  });

  it('rejects a 26 MB file and a disallowed type with a visible alert, and never adds or uploads them', async () => {
    const { fetchMock, sends } = buildFetch(() => ok({ communicationId: 'c1' }));
    const { onUploadLocalAttachment } = buildUpload();
    renderBar({ authenticatedFetch: asFetch(fetchMock), onUploadLocalAttachment });

    await pickFiles(fileOf('Huge.pdf', PDF, 26 * MB));
    expect(await screen.findByRole('alert')).toHaveTextContent(/Huge\.pdf exceeds the 25 MB per-file limit/);

    await pickFiles(fileOf('Archive.zip', 'application/zip'));
    expect(await screen.findByRole('alert')).toHaveTextContent(/Archive\.zip has an unsupported type/);

    expect(screen.queryByText('Huge.pdf')).toBeNull();
    expect(screen.queryByText('Archive.zip')).toBeNull();
    expect(onUploadLocalAttachment).not.toHaveBeenCalled();
    expect(sendButton()).toBeDisabled();
    expect(sends).toHaveLength(0);
  });

  it('accepts the widened Communication types (png, xlsx) that the email composer accepts', async () => {
    const { fetchMock } = buildFetch(() => ok({ communicationId: 'c1' }));
    const { onUploadLocalAttachment } = buildUpload();
    renderBar({ authenticatedFetch: asFetch(fetchMock), onUploadLocalAttachment });

    await pickFiles([
      fileOf('Photo.png', 'image/png'),
      fileOf('Sheet.xlsx', 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet'),
    ]);
    expect(await screen.findByText('Photo.png')).toBeInTheDocument();
    expect(screen.getByText('Sheet.xlsx')).toBeInTheDocument();
    expect(onUploadLocalAttachment).toHaveBeenCalledTimes(2);
  });

  it('refuses the 151st file (cap 150) with an alert and does not upload it', async () => {
    const { fetchMock } = buildFetch(() => ok({ communicationId: 'c1' }));
    const { onUploadLocalAttachment } = buildUpload();
    renderBar({ authenticatedFetch: asFetch(fetchMock), onUploadLocalAttachment });

    const files = Array.from({ length: 151 }, (_, i) => fileOf(`f${i}.txt`, 'text/plain', 1));
    await pickFiles(files);

    await waitFor(() =>
      expect(screen.getByRole('alert')).toHaveTextContent(
        /f150\.txt was not added: a message can carry at most 150 attachments/
      )
    );
    expect(onUploadLocalAttachment).toHaveBeenCalledTimes(150);
    expect(screen.getByText(/150\/150 files/)).toBeInTheDocument();
    expect(screen.queryByText('f150.txt')).toBeNull();
  });

  it('refuses a file that would push the total past 35 MB', async () => {
    const { fetchMock } = buildFetch(() => ok({ communicationId: 'c1' }));
    const { onUploadLocalAttachment } = buildUpload();
    renderBar({ authenticatedFetch: asFetch(fetchMock), onUploadLocalAttachment });

    await pickFiles([fileOf('A.pdf', PDF, 20 * MB), fileOf('B.pdf', PDF, 20 * MB)]);

    expect(await screen.findByText('A.pdf')).toBeInTheDocument();
    expect(screen.getByRole('alert')).toHaveTextContent(
      /B\.pdf was not added: the attachments would exceed the 35 MB total limit/
    );
    expect(screen.queryByText('B.pdf')).toBeNull();
    expect(onUploadLocalAttachment).toHaveBeenCalledTimes(1);
  });

  it('removing a chip with the keyboard discards the upload it made', async () => {
    const { fetchMock } = buildFetch(() => ok({ communicationId: 'c1' }));
    const { onUploadLocalAttachment, discards } = buildUpload();
    renderBar({ authenticatedFetch: asFetch(fetchMock), onUploadLocalAttachment });

    await pickFiles(fileOf('Draft.docx', 'application/vnd.openxmlformats-officedocument.wordprocessingml.document'));
    await screen.findByText('Draft.docx');
    await waitFor(() => expect(sendButton()).toBeEnabled());

    screen.getByRole('button', { name: 'Remove Draft.docx' }).focus();
    await userEvent.keyboard('{Enter}');

    await waitFor(() => expect(screen.queryByText('Draft.docx')).toBeNull());
    await waitFor(() => expect(discards[0]).toHaveBeenCalledTimes(1));
  });

  it('shows a failed upload as an alert and drops the file', async () => {
    const { fetchMock } = buildFetch(() => ok({ communicationId: 'c1' }));
    const onUploadLocalAttachment = jest.fn(async () => {
      throw new Error('storage is down');
    });
    renderBar({ authenticatedFetch: asFetch(fetchMock), onUploadLocalAttachment });

    await pickFiles(fileOf('Brief.pdf', PDF));
    expect(await screen.findByRole('alert')).toHaveTextContent('Could not attach Brief.pdf: storage is down.');
    expect(screen.queryByText('Brief.pdf')).toBeNull();
  });

  it('is operable from the keyboard: the Attach button opens its menu on Enter and a menu item activates on Enter', async () => {
    const { fetchMock } = buildFetch(() => ok({ communicationId: 'c1' }));
    const lookup = jest.fn(async (): Promise<IPickedRecord | null> => null);
    renderBar({
      authenticatedFetch: asFetch(fetchMock),
      onUploadLocalAttachment: buildUpload().onUploadLocalAttachment,
      onLookupRecord: lookup,
    });

    screen.getByRole('button', { name: 'Attach' }).focus();
    await userEvent.keyboard('{Enter}');
    expect(await screen.findByRole('menuitem', { name: 'From this computer' })).toBeInTheDocument();
    // (jsdom has no roving focus: the arrow-key travel itself is Fluent's own, so focus the item and press Enter.)
    screen.getByRole('menuitem', { name: 'Spaarke document' }).focus();
    await userEvent.keyboard('{Enter}');
    await waitFor(() => expect(lookup).toHaveBeenCalledWith('sprk_document'));
  });
});

// ---------------------------------------------------------------------------
// Existing Spaarke documents
// ---------------------------------------------------------------------------

describe('ConversationView attach menu — Spaarke document', () => {
  const picked: IPickedRecord = { entityType: 'sprk_document', id: 'doc-existing', name: 'Lease.pdf', sizeBytes: 2048 };

  it('shows a chip for the picked document and sends its id in attachmentDocumentIds', async () => {
    const { fetchMock, sends } = buildFetch(() => ok({ communicationId: 'c1' }));
    const lookup = jest.fn(async () => picked);
    renderBar({ authenticatedFetch: asFetch(fetchMock), onLookupRecord: lookup });

    await openAttachMenu();
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Spaarke document' }));

    expect(await screen.findByText('Lease.pdf')).toBeInTheDocument();
    expect(lookup).toHaveBeenCalledWith('sprk_document');
    // A Spaarke document has no Attach / Link toggles: every item on this bar is attached.
    expect(screen.queryByRole('checkbox')).toBeNull();

    await userEvent.type(screen.getByRole('textbox', { name: 'Message' }), 'the lease');
    await userEvent.click(sendButton());
    await waitFor(() => expect(sends).toHaveLength(1));
    expect(sends[0]).toMatchObject({ body: 'the lease', attachmentDocumentIds: ['doc-existing'] });
  });

  it('ignores a pick that is not a document and treats the same document picked twice as one attachment', async () => {
    const { fetchMock } = buildFetch(() => ok({ communicationId: 'c1' }));
    const lookup = jest
      .fn<Promise<IPickedRecord | null>, [string]>()
      .mockResolvedValueOnce({ entityType: 'contact', id: 'c-1', name: 'Not a doc' })
      .mockResolvedValue(picked);
    renderBar({ authenticatedFetch: asFetch(fetchMock), onLookupRecord: lookup });

    for (let i = 0; i < 3; i += 1) {
      await openAttachMenu();
      await userEvent.click(await screen.findByRole('menuitem', { name: 'Spaarke document' }));
      await flush();
    }
    expect(screen.queryByText('Not a doc')).toBeNull();
    expect(screen.getAllByText('Lease.pdf')).toHaveLength(1);
  });
});

// ---------------------------------------------------------------------------
// FR-07 outcomes and FR-08 discard
// ---------------------------------------------------------------------------

describe('ConversationView attach menu — send outcomes (FR-07) and discard (FR-08)', () => {
  const existingDoc: IPickedRecord = { entityType: 'sprk_document', id: 'doc-existing', name: 'Lease.pdf' };

  async function attachUploadAndDocument(render: { onUploadLocalAttachment: jest.Mock; discards: jest.Mock[] }) {
    await pickFiles(fileOf('Upload.pdf', PDF));
    await screen.findByText('Upload.pdf');
    await waitFor(() => expect(sendButton()).toBeEnabled());
    await openAttachMenu();
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Spaarke document' }));
    await screen.findByText('Lease.pdf');
    return render;
  }

  it('full success clears the chips, discards the temporary upload, and never discards an existing document', async () => {
    const { fetchMock, sends } = buildFetch(() => ok({ communicationId: 'c1', attachmentCount: 2 }));
    const upload = buildUpload();
    renderBar({
      authenticatedFetch: asFetch(fetchMock),
      onUploadLocalAttachment: upload.onUploadLocalAttachment,
      onLookupRecord: jest.fn(async () => existingDoc),
    });
    await attachUploadAndDocument(upload);

    await userEvent.click(sendButton());
    await waitFor(() => expect(sends).toHaveLength(1));
    expect(sends[0].attachmentDocumentIds).toEqual(['doc-1', 'doc-existing']);

    await waitFor(() => expect(screen.queryByText('Upload.pdf')).toBeNull());
    expect(screen.queryByText('Lease.pdf')).toBeNull();
    await waitFor(() => expect(upload.discards[0]).toHaveBeenCalledTimes(1));
    expect(screen.getByText('Sent')).toBeInTheDocument();
  });

  it('marks a file reported in attachmentsNotAttached as "Not attached", keeps it and its upload, and discards the rest', async () => {
    const { fetchMock, sends } = buildFetch(() =>
      ok({
        communicationId: 'c1',
        attachmentCount: 1,
        attachmentsNotAttached: [{ documentId: 'doc-1', fileName: 'Upload.pdf', reason: 'ATTACHMENT_UPLOAD_FAILED' }],
      })
    );
    const upload = buildUpload();
    renderBar({
      authenticatedFetch: asFetch(fetchMock),
      onUploadLocalAttachment: upload.onUploadLocalAttachment,
      onLookupRecord: jest.fn(async () => existingDoc),
    });
    await attachUploadAndDocument(upload);
    await userEvent.type(screen.getByRole('textbox', { name: 'Message' }), 'two files');

    await userEvent.click(sendButton());
    await waitFor(() => expect(sends).toHaveLength(1));

    // The existing document went through; the failed upload stays, marked, with its upload kept.
    await waitFor(() => expect(screen.queryByText('Lease.pdf')).toBeNull());
    const row = screen.getByText('Upload.pdf').parentElement as HTMLElement;
    expect(within(row).getByText('Not attached')).toBeInTheDocument();
    expect(screen.getByRole('alert')).toHaveTextContent(/Sent, but not attached: Upload\.pdf/);
    await flush();
    expect(upload.discards[0]).not.toHaveBeenCalled();
    // The text was sent, so the draft is cleared.
    expect(screen.getByRole('textbox', { name: 'Message' })).toHaveValue('');

    // Sending again offers the kept file once more (attachment-only), and its success discards the upload.
    (fetchMock as jest.Mock).mockClear();
    await waitFor(() => expect(sendButton()).toBeEnabled());
    await userEvent.click(sendButton());
    await waitFor(() => expect(sends).toHaveLength(2));
    expect(sends[1]).toMatchObject({ body: '', attachmentDocumentIds: ['doc-1'] });
  });

  it('a pre-flight refusal keeps every file and the text, shows the server detail, and discards nothing', async () => {
    const { fetchMock, sends } = buildFetch(() =>
      problem(413, 'ATTACHMENT_TOO_LARGE', "Attachment 'Upload.pdf' exceeds the size limit.")
    );
    const upload = buildUpload();
    renderBar({
      authenticatedFetch: asFetch(fetchMock),
      onUploadLocalAttachment: upload.onUploadLocalAttachment,
      onLookupRecord: jest.fn(async () => existingDoc),
    });
    await attachUploadAndDocument(upload);
    await userEvent.type(screen.getByRole('textbox', { name: 'Message' }), 'will fail');

    await userEvent.click(sendButton());
    await waitFor(() => expect(sends).toHaveLength(1));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      "Attachment 'Upload.pdf' exceeds the size limit. Nothing was sent."
    );
    expect(screen.getByText('Upload.pdf')).toBeInTheDocument();
    expect(screen.getByText('Lease.pdf')).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Message' })).toHaveValue('will fail');
    await flush();
    expect(upload.discards[0]).not.toHaveBeenCalled();
    expect(sendButton()).toBeEnabled(); // the user can retry
  });

  it('handles a refusal code it does not know (ATTACHMENT_SOURCE_PROTECTED) the same way: error shown, files kept', async () => {
    const { fetchMock } = buildFetch(() =>
      problem(422, 'ATTACHMENT_SOURCE_PROTECTED', 'Lease.pdf is protected and cannot be attached')
    );
    const upload = buildUpload();
    renderBar({
      authenticatedFetch: asFetch(fetchMock),
      onUploadLocalAttachment: upload.onUploadLocalAttachment,
      onLookupRecord: jest.fn(async () => existingDoc),
    });
    await attachUploadAndDocument(upload);

    await userEvent.click(sendButton());
    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Lease.pdf is protected and cannot be attached. Nothing was sent.'
    );
    expect(screen.getByText('Lease.pdf')).toBeInTheDocument();
    expect(screen.getByText('Upload.pdf')).toBeInTheDocument();
    await flush();
    expect(upload.discards[0]).not.toHaveBeenCalled();
  });

  it('keeps a Private message refusal about attachments on the server wording, not the private-send generic text', async () => {
    const { fetchMock } = buildFetch(() => problem(400, 'ATTACHMENT_LIMIT_EXCEEDED', 'Too many attachments'));
    const upload = buildUpload();
    renderBar({
      authenticatedFetch: asFetch(fetchMock),
      onUploadLocalAttachment: upload.onUploadLocalAttachment,
      about: { entityType: 'sprk_matter', id: 'm-1' },
    });
    await pickFiles(fileOf('Upload.pdf', PDF));
    await waitFor(() => expect(sendButton()).toBeEnabled());

    await userEvent.click(sendButton());
    expect(await screen.findByRole('alert')).toHaveTextContent('Too many attachments. Nothing was sent.');
  });

  it('a send with no attachments does not mention attachments and sends no attachmentDocumentIds', async () => {
    const { fetchMock, sends } = buildFetch(() => ok({ communicationId: 'c1' }));
    renderBar({
      authenticatedFetch: asFetch(fetchMock),
      onUploadLocalAttachment: buildUpload().onUploadLocalAttachment,
    });

    await userEvent.type(screen.getByRole('textbox', { name: 'Message' }), 'just text');
    await userEvent.click(sendButton());
    await waitFor(() => expect(sends).toHaveLength(1));
    expect(sends[0]).toMatchObject({ body: 'just text' });
    expect(sends[0].attachmentDocumentIds).toBeUndefined();
  });

  it('discards the temporary uploads still on the bar when the conversation is left, and never an existing document', async () => {
    const { fetchMock } = buildFetch(() => ok({ communicationId: 'c1' }));
    const upload = buildUpload();
    const view = renderBar({
      authenticatedFetch: asFetch(fetchMock),
      onUploadLocalAttachment: upload.onUploadLocalAttachment,
      onLookupRecord: jest.fn(async () => existingDoc),
    });
    await attachUploadAndDocument(upload);

    view.unmount();
    await waitFor(() => expect(upload.discards[0]).toHaveBeenCalledTimes(1));
  });
});

// ---------------------------------------------------------------------------
// Review fix round 1 (task 010)
// ---------------------------------------------------------------------------

describe('ConversationView attach menu — a Message that was not saved (503) or that its conversation refused (409): nothing sent', () => {
  it.each([
    [503, 'sdap.communication.message_not_saved', 'The message could not be saved, so it was not sent. Try again.'],
    [
      409,
      'sdap.communication.thread_refused_message',
      "This conversation can't take the message, so it was not sent. Sending it again won't help. Start a new conversation, or ask an administrator.",
    ],
  ])('%s: shows the server wording, keeps the draft and the file, discards nothing', async (status, code, detail) => {
    const { fetchMock, sends } = buildFetch(() => problem(status, code, detail));
    const upload = buildUpload();
    renderBar({ authenticatedFetch: asFetch(fetchMock), onUploadLocalAttachment: upload.onUploadLocalAttachment });
    await pickFiles(fileOf('Upload.pdf', PDF));
    await waitFor(() => expect(sendButton()).toBeEnabled());
    await userEvent.type(screen.getByRole('textbox', { name: 'Message' }), 'keep me');

    await userEvent.click(sendButton());
    await waitFor(() => expect(sends).toHaveLength(1));

    expect(await screen.findByRole('alert')).toHaveTextContent(detail);
    expect(screen.queryByText(/sendCommunication failed/)).toBeNull();
    expect(screen.getByRole('textbox', { name: 'Message' })).toHaveValue('keep me');
    expect(screen.getByText('Upload.pdf')).toBeInTheDocument();
    await flush();
    expect(upload.discards[0]).not.toHaveBeenCalled();
    expect(sendButton()).toBeEnabled();
  });
});

describe('ConversationView attach menu — a 2xx Message response with no record id (defensive; the server no longer sends one)', () => {
  it('shows "sent, not attached" (not a failure) when the 2xx has no communicationId, and keeps the file and its upload', async () => {
    const { fetchMock, sends } = buildFetch(() =>
      ok({
        communicationId: null,
        attachmentCount: 0,
        attachmentsNotAttached: [{ documentId: 'doc-1', fileName: 'Upload.pdf', reason: 'ATTACHMENT_NOT_STORED' }],
      })
    );
    const upload = buildUpload();
    renderBar({ authenticatedFetch: asFetch(fetchMock), onUploadLocalAttachment: upload.onUploadLocalAttachment });
    await pickFiles(fileOf('Upload.pdf', PDF));
    await waitFor(() => expect(sendButton()).toBeEnabled());
    await userEvent.type(screen.getByRole('textbox', { name: 'Message' }), 'hello');

    await userEvent.click(sendButton());
    await waitFor(() => expect(sends).toHaveLength(1));

    expect(await screen.findByRole('alert')).toHaveTextContent(/Sent, but not attached: Upload\.pdf/);
    expect(screen.queryByText(/did not include communicationId/)).toBeNull();
    expect(screen.queryByText(/Nothing was sent/)).toBeNull();
    // The message went out, so the text is cleared (a resend would duplicate it); the file stays, marked, upload kept.
    expect(screen.getByRole('textbox', { name: 'Message' })).toHaveValue('');
    const row = screen.getByText('Upload.pdf').parentElement as HTMLElement;
    expect(within(row).getByText('Not attached')).toBeInTheDocument();
    await flush();
    expect(upload.discards[0]).not.toHaveBeenCalled();
  });
});

describe('ConversationView attach menu — leaving the thread while a send is in flight', () => {
  /** A `/send` that answers only when `release` is called with the response. */
  function gatedSend() {
    let release: (r: Response) => void = () => undefined;
    const gate = new Promise<Response>(resolve => (release = resolve));
    const built = buildFetch(() => gate);
    return { ...built, release };
  }

  async function startSendThenUnmount(g: ReturnType<typeof gatedSend>) {
    const upload = buildUpload();
    const view = renderBar({
      authenticatedFetch: asFetch(g.fetchMock),
      onUploadLocalAttachment: upload.onUploadLocalAttachment,
    });
    await pickFiles(fileOf('Upload.pdf', PDF));
    await waitFor(() => expect(sendButton()).toBeEnabled());
    await userEvent.click(sendButton());
    await waitFor(() => expect(g.sends).toHaveLength(1));
    view.unmount();
    await flush();
    return upload;
  }

  it('does not discard the upload while the send is in flight, then discards it after a full success', async () => {
    const g = gatedSend();
    const upload = await startSendThenUnmount(g);
    expect(upload.discards[0]).not.toHaveBeenCalled(); // the server is still reading it

    await act(async () => g.release(ok({ communicationId: 'c1', attachmentCount: 1 })));
    await waitFor(() => expect(upload.discards[0]).toHaveBeenCalledTimes(1));
  });

  it('discards the upload the server reported as not attached once the send settles (nobody can resend it)', async () => {
    const g = gatedSend();
    const upload = await startSendThenUnmount(g);
    expect(upload.discards[0]).not.toHaveBeenCalled();

    await act(async () =>
      g.release(
        ok({
          communicationId: 'c1',
          attachmentsNotAttached: [{ documentId: 'doc-1', fileName: 'Upload.pdf', reason: 'ATTACHMENT_UPLOAD_FAILED' }],
        })
      )
    );
    await waitFor(() => expect(upload.discards[0]).toHaveBeenCalledTimes(1));
  });

  it('discards the upload after a refusal (the server sent nothing)', async () => {
    const g = gatedSend();
    const upload = await startSendThenUnmount(g);
    expect(upload.discards[0]).not.toHaveBeenCalled();

    await act(async () => g.release(problem(413, 'ATTACHMENT_TOO_LARGE', 'Too large')));
    await waitFor(() => expect(upload.discards[0]).toHaveBeenCalledTimes(1));
  });

  it('keeps the upload when the send may have gone out (a 5xx): the server may have attached it', async () => {
    const g = gatedSend();
    const upload = await startSendThenUnmount(g);

    await act(async () => g.release(problem(500, 'HTTP_500', 'Server error')));
    await flush();
    await flush();
    expect(upload.discards[0]).not.toHaveBeenCalled();
  });
});

describe('ConversationView attach menu — switching threads', () => {
  it("does not carry a chip (or the draft) to the next thread, and discards the chip's upload", async () => {
    const { fetchMock } = buildFetch(() => ok({ communicationId: 'c1' }));
    const upload = buildUpload();
    const props: ConversationViewProps = {
      threadId: 't1',
      currentUserSystemUserId: USER_1,
      pollIntervalMs: 100000,
      authenticatedFetch: asFetch(fetchMock),
      onUploadLocalAttachment: upload.onUploadLocalAttachment,
    };
    const tree = (p: ConversationViewProps) => (
      <FluentProvider theme={webLightTheme}>
        <ConversationView {...p} />
      </FluentProvider>
    );
    const view = render(tree(props));
    await pickFiles(fileOf('Upload.pdf', PDF));
    await screen.findByText('Upload.pdf');
    await waitFor(() => expect(sendButton()).toBeEnabled());
    await userEvent.type(screen.getByRole('textbox', { name: 'Message' }), 'for thread one');

    view.rerender(tree({ ...props, threadId: 't2' }));

    await waitFor(() => expect(screen.queryByText('Upload.pdf')).toBeNull());
    expect(screen.getByRole('textbox', { name: 'Message' })).toHaveValue(''); // behaviour change: the draft resets too
    await waitFor(() => expect(upload.discards[0]).toHaveBeenCalledTimes(1));
  });
});

describe('ConversationView attach menu — chip ids', () => {
  it('keeps two chips for the same file picked again after another was removed, each with its own upload', async () => {
    const { fetchMock, sends } = buildFetch(() => ok({ communicationId: 'c1' }));
    const upload = buildUpload();
    renderBar({ authenticatedFetch: asFetch(fetchMock), onUploadLocalAttachment: upload.onUploadLocalAttachment });

    await pickFiles(fileOf('X.pdf', PDF));
    await screen.findByText('X.pdf');
    await pickFiles(fileOf('b.pdf', PDF));
    await waitFor(() => expect(screen.getAllByText('b.pdf')).toHaveLength(1));
    await waitFor(() => expect(upload.discards).toHaveLength(2));
    await userEvent.click(screen.getByRole('button', { name: 'Remove X.pdf' }));
    await waitFor(() => expect(screen.queryByText('X.pdf')).toBeNull());
    await pickFiles(fileOf('b.pdf', PDF));

    await waitFor(() => expect(screen.getAllByText('b.pdf')).toHaveLength(2));
    await waitFor(() => expect(upload.discards).toHaveLength(3));
    await waitFor(() => expect(sendButton()).toBeEnabled());
    await userEvent.click(sendButton());
    await waitFor(() => expect(sends).toHaveLength(1));
    expect(sends[0].attachmentDocumentIds).toEqual(['doc-2', 'doc-3']);

    await waitFor(() => expect(upload.discards[1]).toHaveBeenCalledTimes(1));
    expect(upload.discards[2]).toHaveBeenCalledTimes(1);
    expect(upload.discards[0]).toHaveBeenCalledTimes(1); // X was discarded when removed, once
  });
});

describe('ConversationView attach menu — the "not attached" notice', () => {
  it('is cleared when the user starts typing the next message', async () => {
    const { fetchMock, sends } = buildFetch(() =>
      ok({
        communicationId: 'c1',
        attachmentsNotAttached: [{ documentId: 'doc-1', fileName: 'Upload.pdf', reason: 'ATTACHMENT_UPLOAD_FAILED' }],
      })
    );
    const upload = buildUpload();
    renderBar({ authenticatedFetch: asFetch(fetchMock), onUploadLocalAttachment: upload.onUploadLocalAttachment });
    await pickFiles(fileOf('Upload.pdf', PDF));
    await waitFor(() => expect(sendButton()).toBeEnabled());
    await userEvent.click(sendButton());
    await waitFor(() => expect(sends).toHaveLength(1));
    expect(await screen.findByRole('alert')).toHaveTextContent(/Sent, but not attached/);

    await userEvent.type(screen.getByRole('textbox', { name: 'Message' }), 'n');

    expect(screen.queryByText(/Sent, but not attached/)).toBeNull();
    // The file itself is still marked on its row.
    const row = screen.getByText('Upload.pdf').parentElement as HTMLElement;
    expect(within(row).getByText('Not attached')).toBeInTheDocument();
  });
});
