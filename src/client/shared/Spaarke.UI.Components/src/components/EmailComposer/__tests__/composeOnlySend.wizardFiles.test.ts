/**
 * composeOnlySend.wizardFiles.test.ts - #3897.
 *
 * `attachWizardFilesToEmail` is the Finish-side half of "the Send Email step offers the wizard's own files": it maps each
 * chosen wizard file to the document created from it and adds it as a document attachment, so the send carries it in
 * `attachmentDocumentIds` (the route's existing path, which keeps the server's read check per document).
 *
 * The mapping is by file id, never by position: a failed upload or document create drops its file from the result lists,
 * so the n-th created document is not the n-th file.
 */
import {
  EMPTY_COMPOSED_EMAIL,
  attachWizardFilesToEmail,
  isWizardFileIncluded,
  sendComposedEmail,
  setWizardFileIncluded,
} from '../composeOnlySend';
import type { IComposedEmail, IWizardEmailFile } from '../composeOnlySend';
import { throwingAuthenticatedFetch } from '../../../__tests__/helpers/authenticatedFetchDouble';

const FILES: IWizardEmailFile[] = [
  { id: 'f-1', name: 'brief.pdf', sizeBytes: 10 },
  { id: 'f-2', name: 'terms.docx', sizeBytes: 20 },
  { id: 'f-3', name: 'notes.txt', sizeBytes: 30 },
];

const EMAIL: IComposedEmail = {
  ...EMPTY_COMPOSED_EMAIL,
  to: [{ email: 'client@acme.example', resolved: false }],
  subject: 'New matter',
  body: 'Hello',
};

const attachedIds = (email: IComposedEmail) => email.attachments.map(a => a.documentId);

describe('attachWizardFilesToEmail (#3897)', () => {
  it('attaches every wizard file by default, as the documents created from them', () => {
    const result = attachWizardFilesToEmail(EMAIL, FILES, { 'f-1': 'doc-1', 'f-2': 'doc-2', 'f-3': 'doc-3' });

    expect(attachedIds(result.email)).toEqual(['doc-1', 'doc-2', 'doc-3']);
    expect(result.email.attachments.map(a => a.fileName)).toEqual(['brief.pdf', 'terms.docx', 'notes.txt']);
    expect(result.email.attachments.every(a => a.selected === true && a.source === 'wizard')).toBe(true);
    expect(result.warning).toBeUndefined();
  });

  it('never attaches a file the user excluded', () => {
    const excluded = setWizardFileIncluded(EMAIL, 'f-2', false);
    expect(isWizardFileIncluded(excluded, 'f-2')).toBe(false);

    const result = attachWizardFilesToEmail(excluded, FILES, { 'f-1': 'doc-1', 'f-2': 'doc-2', 'f-3': 'doc-3' });

    expect(attachedIds(result.email)).toEqual(['doc-1', 'doc-3']);
    expect(result.warning).toBeUndefined();
  });

  it('maps by file id when an earlier file failed: the second created document belongs to the THIRD file', () => {
    // brief.pdf's upload failed, so only two documents exist; by position doc-A would be taken for brief.pdf.
    const result = attachWizardFilesToEmail(EMAIL, FILES, { 'f-2': 'doc-A', 'f-3': 'doc-B' });

    expect(result.email.attachments.map(a => [a.fileName, a.documentId])).toEqual([
      ['terms.docx', 'doc-A'],
      ['notes.txt', 'doc-B'],
    ]);
  });

  it('leaves out a chosen file whose upload or document create failed, and names it in the warning', () => {
    const result = attachWizardFilesToEmail(EMAIL, FILES, { 'f-1': 'doc-1' });

    expect(attachedIds(result.email)).toEqual(['doc-1']);
    expect(result.warning).toContain('terms.docx, notes.txt');
  });

  it('does not name an excluded file that also failed', () => {
    const excluded = setWizardFileIncluded(EMAIL, 'f-3', false);
    const result = attachWizardFilesToEmail(excluded, FILES, { 'f-1': 'doc-1', 'f-2': 'doc-2' });

    expect(result.warning).toBeUndefined();
    expect(attachedIds(result.email)).toEqual(['doc-1', 'doc-2']);
  });

  it('attaches nothing when no document was created (secure-blocked, upload skipped)', () => {
    const none = attachWizardFilesToEmail(EMAIL, FILES, {});
    const undef = attachWizardFilesToEmail(EMAIL, FILES, undefined);

    expect(none.email.attachments).toEqual([]);
    expect(undef.email.attachments).toEqual([]);
  });

  it('keeps the attachments the user already picked in the composer and does not attach a document twice', () => {
    const picked: IComposedEmail = {
      ...EMAIL,
      attachments: [
        { id: 'p-1', source: 'spe', fileName: 'other.pdf', sizeBytes: 5, documentId: 'doc-1', selected: true },
      ],
    };

    const result = attachWizardFilesToEmail(picked, FILES, { 'f-1': 'doc-1', 'f-2': 'doc-2' });

    expect(attachedIds(result.email)).toEqual(['doc-1', 'doc-2']);
  });

  it('does nothing and reports nothing when there is no To (nothing is sent)', () => {
    const noTo: IComposedEmail = { ...EMAIL, to: [] };
    const result = attachWizardFilesToEmail(noTo, FILES, {});

    expect(result.email).toBe(noTo);
    expect(result.warning).toBeUndefined();
  });

  it('the attached documents reach POST /api/communications/send as attachmentDocumentIds', async () => {
    const sends: Array<Record<string, unknown>> = [];
    const authenticatedFetch = jest.fn(async (_url: string, init?: RequestInit) => {
      sends.push(JSON.parse(String(init?.body)));
      return {
        ok: true,
        status: 200,
        headers: { get: () => 'application/json' },
        json: async () => ({ communicationId: 'c-1' }),
      } as unknown as Response;
    });
    const { email } = attachWizardFilesToEmail(setWizardFileIncluded(EMAIL, 'f-1', false), FILES, {
      'f-1': 'doc-1',
      'f-2': 'doc-2',
    });

    const result = await sendComposedEmail(email, {
      associations: [{ entityType: 'sprk_matter', entityId: 'm-1', entityName: 'Acme' }],
      authenticatedFetch: authenticatedFetch as never,
      bffBaseUrl: 'https://bff.example.test',
    });

    expect(result.success).toBe(true);
    expect(sends).toHaveLength(1);
    expect(sends[0].attachmentDocumentIds).toEqual(['doc-2']);
  });
});

describe('sendComposedEmail — a send the mail service never confirmed', () => {
  it('says it may have been sent and to check first; never "not sent"', async () => {
    const fetch = throwingAuthenticatedFetch(
      async () =>
        ({
          ok: false,
          status: 500,
          json: async () => ({
            code: 'GRAPH_SEND_FAILED',
            title: 'Email Send Failed',
            detail: 'The mail service did not confirm that the email was sent.',
            sendOutcome: 'Unknown',
          }),
        }) as unknown as Response
    );

    const result = await sendComposedEmail(EMAIL, {
      authenticatedFetch: fetch,
      bffBaseUrl: 'https://example.test',
      associations: [],
    });

    expect(result.success).toBe(false);
    expect(result.warning).toBe(
      'The email may have been sent: the mail service did not confirm it. Check your Sent Items before sending it again.'
    );
  });
});
