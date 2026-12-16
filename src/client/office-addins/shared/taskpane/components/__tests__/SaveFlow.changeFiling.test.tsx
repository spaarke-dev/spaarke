/**
 * Task 157c: the pane side of the Outlook Change / Clear filing dialog, the C-only status, the "filed to" notice of a save,
 * and "File to record" after an attachments-only save.
 *
 * - **Change** shows next to "Filed to" only when the email's Communication id is known, the email is filed, and the host
 *   can serve the dialog (`canChangeFilingInDialog`). Without the DialogApi gate: no button, the one-line note. Without
 *   the id, or unfiled: no button and no note (an unfiled email keeps "File to record").
 * - **Outcome**: changed / cleared → the identity is re-read and the new state shown (cleared → saved, not filed);
 *   unfinished → the filing is re-read and the pane shows its own notice (the dialog ended; fix round 4); refused / error
 *   → the old filing stays (the dialog showed the message); cancelled / unavailable → nothing changes.
 * - **C-only answer**: "This email is in Spaarke, filed to {record}" with Change; Save is still offered.
 * - **Save response `emailFiledTo`**: "This email is filed to {X}" with Change (a save never moves C).
 * - **Attachments-only save with no record**: "File to record" files each saved document through the existing
 *   `PUT /api/v1/documents/{id}`, and shows the server's answer per document.
 *
 * Real SaveFlow + real useSaveFlow; the dialog opener, fetch, SSE, the Profile section and the picker are doubled.
 */
import { useState } from 'react';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { SaveFlow } from '../SaveFlow';
import { EmailContentCaptureContext, type CaptureEmailContent } from '../../hooks/emailContentCaptureContext';
import type { EmailContentCapture } from '../../services/emailContentCapture';
import type { DocumentIdentityState, ResolvedRelatedRecord } from '../../services/documentIdentityService';
import { canChangeFilingInDialog, openRefileDialog, type RefileOutcome } from '@shared/commands/refileDialog';
import type { AttachmentInfo } from '@shared/adapters/types';

jest.mock('@shared/commands/refileDialog', () => ({
  ...jest.requireActual('@shared/commands/refileDialog'),
  openRefileDialog: jest.fn(),
  canChangeFilingInDialog: jest.fn(() => true),
}));
jest.mock('../DocumentProfileSection', () => ({ DocumentProfileSection: () => null }));
jest.mock('../RelatedToPicker', () => {
  const ReactModule = jest.requireActual('react');
  return {
    RelatedToPicker: (props: { onChange: (e: unknown) => void; disabled?: boolean }) =>
      ReactModule.createElement(
        'button',
        {
          type: 'button',
          disabled: props.disabled,
          onClick: () =>
            props.onChange({
              id: '22222222-2222-2222-2222-222222222222',
              entityType: 'Matter',
              logicalName: 'sprk_matter',
              name: 'Gamma Merger',
              displayInfo: 'MAT-000777',
            }),
        },
        'Pick matter'
      ),
  };
});
jest.mock('../../services/SseClient', () => ({
  createSseConnection: jest.fn(() => ({ close: jest.fn() })),
}));

const mockOpen = openRefileDialog as jest.MockedFunction<typeof openRefileDialog>;
const mockGate = canChangeFilingInDialog as jest.MockedFunction<typeof canChangeFilingInDialog>;

const mockFetch = jest.fn();
global.fetch = mockFetch;
Object.defineProperty(global.crypto, 'subtle', {
  configurable: true,
  value: { digest: jest.fn(async () => new Uint8Array(32).buffer) },
});

const EML_ID = '6fb8c3fa-13c3-f111-a05c-0022482913fc';
const COMM_ID = 'c0c0c0c0-0000-0000-0000-00000000000c';
const NOTE = 'Changing the filing needs a newer version of Outlook';

const FILED: ResolvedRelatedRecord = {
  entityType: 'sprk_matter',
  id: 'aaaaaaaa-0000-0000-0000-00000000000a',
  name: 'MAT-000111',
  displayName: 'Acme v. Beta',
  number: 'MAT-000111',
};
const MOVED: ResolvedRelatedRecord = {
  entityType: 'sprk_matter',
  id: 'bbbbbbbb-0000-0000-0000-00000000000b',
  name: 'MAT-000222',
  displayName: 'Delta v. Echo',
  number: 'MAT-000222',
};

const savedEmail = (
  relatedRecord: ResolvedRelatedRecord | null,
  communicationId: string | null = COMM_ID, // null = the answer carried none (undefined would take the default)
  // Fix round 1 (D-R1): C's OWN filing; by default C is filed where the .eml is. null = the answer carried none.
  communicationRecord: ResolvedRelatedRecord | null = relatedRecord
): DocumentIdentityState => ({
  kind: 'resolved',
  documentId: EML_ID,
  documentName: 'RE: Discovery schedule',
  fileName: 'RE_ Discovery schedule.eml',
  relatedRecord,
  ...(communicationId ? { communicationId } : {}),
  ...(communicationId && communicationRecord ? { communicationRecord } : {}),
});

const pdf = (name: string): AttachmentInfo => ({
  id: `att-${name}`,
  name,
  contentType: 'application/pdf',
  size: 20_000,
  isInline: false,
});

const response = (status: number, body: unknown) => ({
  ok: status < 400,
  status,
  json: async () => body,
  text: async () => JSON.stringify(body),
});

const capture = jest.fn<Promise<EmailContentCapture>, Parameters<CaptureEmailContent>>(async (attachments, selected) => ({
  body: '<p>Hi</p>',
  isBodyHtml: true,
  attachments: attachments.map(a => ({
    attachmentId: a.id,
    fileName: a.name,
    size: a.size,
    contentType: a.contentType,
    contentBase64: `BYTES-${a.name}`,
    isInline: false,
  })),
  selectedAttachmentFileNames: attachments.filter(a => selected.has(a.id)).map(a => a.name),
  skipped: [],
}));

let setIdentityFromTest: (next: DocumentIdentityState | undefined) => void = () => undefined;
const retry = jest.fn();

function OutlookPane({
  initial,
  attachments = [],
  emailCommunication,
}: {
  initial: DocumentIdentityState | undefined;
  attachments?: AttachmentInfo[];
  emailCommunication?: { communicationId: string; record: ResolvedRelatedRecord };
}) {
  const [identity, setIdentity] = useState<DocumentIdentityState | undefined>(initial);
  setIdentityFromTest = setIdentity;
  return (
    <FluentProvider theme={webLightTheme}>
      <EmailContentCaptureContext.Provider value={capture}>
        <SaveFlow
          hostType="outlook"
          itemId="AAMkADAxZWI4YzM4LWVjNTgtNDcwOC1iY2EzLTI1MTc1MGU1MmFhMQBGAAAAAAD/abc+def="
          internetMessageId="<CAF0-157@mail.example.com>"
          itemName="RE: Discovery schedule"
          senderEmail="opposing@counsel.example"
          attachments={attachments}
          getAccessToken={jest.fn().mockResolvedValue('token')}
          apiBaseUrl="https://bff"
          {...(identity !== undefined ? { documentIdentity: identity } : {})}
          {...(emailCommunication ? { emailCommunication } : {})}
          onRetryDocumentIdentity={() => {
            retry();
            setIdentity('checking');
          }}
        />
      </EmailContentCaptureContext.Provider>
    </FluentProvider>
  );
}

const identitySettles = (next: DocumentIdentityState | undefined) => act(() => setIdentityFromTest(next));
const changeButton = () => screen.queryByRole('button', { name: 'Change' });

async function changeComesBackWith(outcome: RefileOutcome) {
  mockOpen.mockResolvedValueOnce(outcome);
  fireEvent.click(changeButton()!);
  await waitFor(() => expect(mockOpen).toHaveBeenCalledTimes(1));
  await act(async () => {
    for (let i = 0; i < 5; i++) await Promise.resolve();
  });
}

beforeEach(() => {
  jest.clearAllMocks();
  sessionStorage.clear();
  mockGate.mockReturnValue(true);
  mockFetch.mockReset();
  mockFetch.mockResolvedValue(response(200, { data: {} }));
});

describe('Change next to "Filed to" (an email already in Spaarke)', () => {
  it('filed + Communication id + DialogApi 1.2 → Change; it opens the dialog for C with the current record', async () => {
    render(<OutlookPane initial={savedEmail(FILED)} />);
    expect(screen.getByText('Acme v. Beta')).toBeInTheDocument();
    expect(changeButton()).toBeInTheDocument();
    expect(screen.queryByText(NOTE)).toBeNull();

    await changeComesBackWith({ kind: 'cancelled' });
    expect(mockOpen).toHaveBeenCalledWith(
      expect.objectContaining({
        communicationId: COMM_ID,
        currentRecord: FILED,
        pagePath: '/outlook/refile-dialog.html',
        apiBaseUrl: 'https://bff',
        search: expect.any(Function),
        getAccessToken: expect.any(Function),
      })
    );
  });

  it('no Communication id (the caller cannot read C) → no Change and no note', () => {
    render(<OutlookPane initial={savedEmail(FILED, null)} />);
    expect(screen.getByText('Acme v. Beta')).toBeInTheDocument();
    expect(changeButton()).toBeNull();
    expect(screen.queryByText(NOTE)).toBeNull();
  });

  it('no DialogApi 1.2 → no Change; the one-line note instead', () => {
    mockGate.mockReturnValue(false);
    render(<OutlookPane initial={savedEmail(FILED)} />);
    expect(changeButton()).toBeNull();
    expect(screen.getByText(NOTE)).toBeInTheDocument();
  });

  it('not filed → no Change (the unfiled email keeps "File to record")', () => {
    render(<OutlookPane initial={savedEmail(null)} />);
    expect(screen.getByText('Not filed to a record yet.')).toBeInTheDocument();
    expect(changeButton()).toBeNull();
    expect(screen.queryByText(NOTE)).toBeNull();
    expect(screen.getByRole('button', { name: 'File to record' })).toBeInTheDocument();
  });

  it('changed → the identity is re-read and the new filing shown', async () => {
    render(<OutlookPane initial={savedEmail(FILED)} />);
    await changeComesBackWith({ kind: 'changed', record: MOVED, documentsLeftBehind: 0 });
    expect(retry).toHaveBeenCalledTimes(1);
    identitySettles(savedEmail(MOVED));
    expect(screen.getByText('Delta v. Echo')).toBeInTheDocument();
    expect(screen.queryByText('Acme v. Beta')).toBeNull();
  });

  it('cleared → the identity is re-read: saved and not filed', async () => {
    render(<OutlookPane initial={savedEmail(FILED)} />);
    await changeComesBackWith({ kind: 'cleared', documentsLeftBehind: 0 });
    expect(retry).toHaveBeenCalledTimes(1);
    identitySettles(savedEmail(null));
    expect(screen.getByText('Saved to Spaarke')).toBeInTheDocument();
    expect(screen.getByText('Not filed to a record yet.')).toBeInTheDocument();
    expect(changeButton()).toBeNull();
  });

  // Fix round 2 (finding 2): `unfinished` re-reads the filing (C has moved) — see "fix round 2" below.
  it.each<[string, RefileOutcome]>([
    ['refused', { kind: 'refused', detail: 'You need Append To on Delta v. Echo.' }],
    ['error', { kind: 'error', message: 'Something failed.' }],
  ])('%s → the old filing stays; no re-read', async (_label, outcome) => {
    render(<OutlookPane initial={savedEmail(FILED)} />);
    await changeComesBackWith(outcome);
    expect(retry).not.toHaveBeenCalled();
    expect(screen.getByText('Acme v. Beta')).toBeInTheDocument();
    expect(changeButton()).toBeInTheDocument();
  });

  it.each<[string, RefileOutcome]>([
    ['cancelled', { kind: 'cancelled' }],
    ['unavailable', { kind: 'unavailable' }],
  ])('%s → nothing changes; nothing is sent', async (_label, outcome) => {
    render(<OutlookPane initial={savedEmail(FILED)} />);
    await changeComesBackWith(outcome);
    expect(retry).not.toHaveBeenCalled();
    expect(mockFetch).not.toHaveBeenCalledWith(expect.stringContaining('/api/communications/'), expect.anything());
    expect(screen.getByText('Acme v. Beta')).toBeInTheDocument();
  });
});

describe('the C-only answer (the Communication exists, no .eml)', () => {
  it('"This email is in Spaarke, filed to {record}" with Change; Save is still offered', async () => {
    render(
      <OutlookPane
        initial={undefined}
        attachments={[pdf('Exhibit A.pdf')]}
        emailCommunication={{ communicationId: COMM_ID, record: FILED }}
      />
    );
    const notice = screen.getByTestId('email-communication-filed');
    expect(notice).toHaveTextContent('This email is in Spaarke, filed to Acme v. Beta');
    expect(within(notice).getByRole('button', { name: 'Change' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Save' })).toBeInTheDocument();
    expect(screen.getByRole('checkbox', { name: 'Save the email' })).toBeInTheDocument();

    await changeComesBackWith({ kind: 'changed', record: MOVED, documentsLeftBehind: 0 });
    expect(mockOpen).toHaveBeenCalledWith(expect.objectContaining({ communicationId: COMM_ID, currentRecord: FILED }));
    expect(retry).toHaveBeenCalledTimes(1);
  });

  it('without DialogApi 1.2: the status and the note, no Change', () => {
    mockGate.mockReturnValue(false);
    render(<OutlookPane initial={undefined} emailCommunication={{ communicationId: COMM_ID, record: FILED }} />);
    expect(screen.getByTestId('email-communication-filed')).toHaveTextContent('filed to Acme v. Beta');
    expect(changeButton()).toBeNull();
    expect(screen.getByText(NOTE)).toBeInTheDocument();
  });

  it('the refusal (no C-only answer) shows no name and no notice', () => {
    render(<OutlookPane initial={undefined} attachments={[pdf('Exhibit A.pdf')]} />);
    expect(screen.queryByTestId('email-communication-filed')).toBeNull();
    expect(screen.queryByText(/This email is in Spaarke/)).toBeNull();
    expect(changeButton()).toBeNull();
  });
});

describe('a save whose response names where the email is filed (emailFiledTo)', () => {
  it('"This email is filed to {X}" with Change; the saved bar names X', async () => {
    mockFetch.mockImplementation(async (url: string) =>
      String(url).includes('/api/office/save')
        ? response(202, {
            jobId: 'job-157',
            statusUrl: '/api/office/jobs/job-157',
            streamUrl: '/api/office/jobs/job-157/stream',
            status: 'Queued',
            duplicate: false,
            emailFiledTo: { entityType: 'sprk_matter', id: MOVED.id, name: 'Delta v. Echo' },
          })
        : String(url).includes('/api/office/jobs/')
          ? response(200, {
              jobId: 'job-157',
              status: 'Completed',
              completedPhases: [],
              result: { artifact: { type: 'Document', id: EML_ID } },
            })
          : response(200, { data: {} })
    );
    render(<OutlookPane initial={undefined} />);
    fireEvent.click(screen.getByRole('button', { name: 'Pick matter' }));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(screen.getByText('Saved to Spaarke')).toBeInTheDocument());

    const notice = screen.getByTestId('email-filed-to-notice');
    expect(notice).toHaveTextContent('This email is filed to Delta v. Echo');
    // The saved bar names the record the server filed it to, not the pick.
    expect(screen.queryByText('Gamma Merger')).toBeNull();
    // Change needs C's id, which the identity re-read after the save brings.
    expect(within(notice).queryByRole('button', { name: 'Change' })).toBeNull();
    identitySettles(savedEmail(MOVED));
    const change = within(screen.getByTestId('email-filed-to-notice')).getByRole('button', { name: 'Change' });
    // One Change only: the bar's is not shown beside the notice's.
    expect(screen.getAllByRole('button', { name: 'Change' })).toHaveLength(1);

    mockOpen.mockResolvedValueOnce({ kind: 'cancelled' });
    fireEvent.click(change);
    await waitFor(() =>
      expect(mockOpen).toHaveBeenCalledWith(
        expect.objectContaining({
          communicationId: COMM_ID,
          currentRecord: expect.objectContaining({ entityType: 'sprk_matter', id: MOVED.id }),
        })
      )
    );
  });

  it('a save filed where the user picked (no emailFiledTo) shows no notice', async () => {
    mockFetch.mockImplementation(async (url: string) =>
      String(url).includes('/api/office/save')
        ? response(202, { jobId: 'job-1', statusUrl: '/x', streamUrl: '/x/stream', status: 'Queued', duplicate: false })
        : String(url).includes('/api/office/jobs/')
          ? response(200, { jobId: 'job-1', status: 'Completed', result: { artifact: { type: 'Document', id: EML_ID } } })
          : response(200, { data: {} })
    );
    render(<OutlookPane initial={undefined} />);
    fireEvent.click(screen.getByRole('button', { name: 'Pick matter' }));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(screen.getByText('Saved to Spaarke')).toBeInTheDocument());
    expect(screen.queryByTestId('email-filed-to-notice')).toBeNull();
    expect(screen.getByText('Gamma Merger')).toBeInTheDocument();
  });
});

describe('attachments-only save with no record: File to record (owner Q9)', () => {
  const DOC_A = 'dddddddd-0000-0000-0000-0000000000a1';
  const DOC_B = 'dddddddd-0000-0000-0000-0000000000b2';

  function serverSaves(options: { filedTo?: boolean } = {}) {
    let n = 0;
    mockFetch.mockImplementation(async (url: string, init?: RequestInit) => {
      const u = String(url);
      if (u.includes('/api/office/save')) {
        n += 1;
        return response(202, {
          jobId: `job-${n}`,
          statusUrl: `/api/office/jobs/job-${n}`,
          streamUrl: `/api/office/jobs/job-${n}/stream`,
          status: 'Queued',
          duplicate: false,
          ...(options.filedTo ? { emailFiledTo: { entityType: 'sprk_matter', id: MOVED.id, name: 'Delta v. Echo' } } : {}),
        });
      }
      if (u.includes('/api/office/jobs/job-1')) {
        return response(200, { jobId: 'job-1', status: 'Completed', result: { artifact: { type: 'Document', id: DOC_A } } });
      }
      if (u.includes('/api/office/jobs/job-2')) {
        return response(200, { jobId: 'job-2', status: 'Completed', result: { artifact: { type: 'Document', id: DOC_B } } });
      }
      if (u.includes(`/api/v1/documents/${DOC_A}`) && init?.method === 'PUT') return response(200, {});
      if (u.includes(`/api/v1/documents/${DOC_B}`) && init?.method === 'PUT') return response(403, {});
      return response(200, { data: {} });
    });
  }

  async function saveTwoAttachmentsOnly() {
    render(<OutlookPane initial={undefined} attachments={[pdf('A.pdf'), pdf('B.pdf')]} />);
    fireEvent.click(screen.getByRole('checkbox', { name: 'Save the email' }));
    fireEvent.click(screen.getByRole('checkbox', { name: 'Select A.pdf' }));
    fireEvent.click(screen.getByRole('checkbox', { name: 'Select B.pdf' }));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(screen.getByTestId('attachments-only-outcome')).toBeInTheDocument());
  }

  it('offers File to record; files each saved document with the existing PUT; shows the answer per document', async () => {
    serverSaves();
    await saveTwoAttachmentsOnly();
    const section = await screen.findByTestId('attachments-only-file-to-record');
    fireEvent.click(within(section).getByRole('button', { name: 'Pick matter' }));
    fireEvent.click(within(section).getByRole('button', { name: 'File to record' }));

    await waitFor(() => expect(within(section).getAllByTestId('attachments-only-filed')).toHaveLength(2));
    const puts = mockFetch.mock.calls.filter(([, init]) => (init as RequestInit | undefined)?.method === 'PUT');
    expect(puts.map(([url]) => url)).toEqual([
      `https://bff/api/v1/documents/${DOC_A}`,
      `https://bff/api/v1/documents/${DOC_B}`,
    ]);
    expect(JSON.parse((puts[0]![1] as RequestInit).body as string)).toEqual({
      matterLookup: '22222222-2222-2222-2222-222222222222',
    });
    const lines = within(section).getAllByTestId('attachments-only-filed').map(line => line.textContent);
    // Fix round 1 (finding 6): the PUT re-files the whole email, and the line says so.
    expect(lines[0]).toContain('A.pdf: The email and its saved files were filed to Gamma Merger');
    expect(lines[1]).toContain('B.pdf: ');
    expect(lines[1]).toContain("You don't have permission");
  });

  it('a save filed to a record (the pick, or the server’s emailFiledTo) offers no File to record', async () => {
    serverSaves({ filedTo: true });
    await saveTwoAttachmentsOnly();
    expect(screen.queryByTestId('attachments-only-file-to-record')).toBeNull();
  });

  it('a saved attachment whose document id cannot be read is not offered (nothing to file)', async () => {
    mockFetch.mockImplementation(async (url: string) =>
      String(url).includes('/api/office/save')
        ? response(202, { jobId: 'job-x', statusUrl: '/x', streamUrl: '/x/s', status: 'Queued', duplicate: false })
        : response(200, { data: {} })
    );
    await saveTwoAttachmentsOnly();
    expect(screen.queryByTestId('attachments-only-file-to-record')).toBeNull();
  });
});

describe('the email save skips an attachment already saved with the same name AND size (S17)', () => {
  it('same name + size: saved, not tickable; same name, other size: tickable', async () => {
    // Fix round 1 (D-R3): the size compared is the decoded content length (20 000 bytes for A), not Outlook's size (20 512).
    const same = { ...pdf('Exhibit A.pdf'), size: 20_512 };
    const other = { ...pdf('Exhibit B.pdf') };
    const readAttachmentContent = jest.fn(async (id: string) => ({
      content: id === same.id ? `${'A'.repeat(26_667)}=` : 'QUJD',
      format: 'base64' as const,
    }));
    render(
      <FluentProvider theme={webLightTheme}>
        <EmailContentCaptureContext.Provider value={capture}>
          <SaveFlow
            hostType="outlook"
            itemId="item"
            internetMessageId="<m@x>"
            itemName="Mail"
            attachments={[same, other]}
            getAccessToken={jest.fn().mockResolvedValue('token')}
            apiBaseUrl="https://bff"
            standaloneSavedAttachmentNames={['Exhibit A.pdf', 'Exhibit B.pdf']}
            standaloneSavedAttachmentFiles={[
              { name: 'Exhibit A.pdf', size: 20_000 },
              { name: 'Exhibit B.pdf', size: 1 },
            ]}
            readAttachmentContent={readAttachmentContent}
          />
        </EmailContentCaptureContext.Provider>
      </FluentProvider>
    );
    await waitFor(() => expect(screen.getByRole('checkbox', { name: 'Select Exhibit B.pdf' })).toBeInTheDocument());
    expect(screen.queryByRole('checkbox', { name: 'Select Exhibit A.pdf' })).toBeNull();
    expect(readAttachmentContent).toHaveBeenCalledTimes(2);
  });
});

// ── Task 157 fix round 1 ────────────────────────────────────────────────────────────────────────────────────────────

describe('fix round 1, D-R1: Change acts on the Communication’s OWN filing', () => {
  it('scenario A: the .eml names one record, C another → the dialog gets C’s record, not the .eml’s', async () => {
    render(<OutlookPane initial={savedEmail(FILED, COMM_ID, MOVED)} />);
    expect(screen.getByText('Acme v. Beta')).toBeInTheDocument();
    await changeComesBackWith({ kind: 'cancelled' });
    expect(mockOpen).toHaveBeenCalledWith(expect.objectContaining({ communicationId: COMM_ID, currentRecord: MOVED }));
  });

  it('scenario B: C unfiled or its record not readable (no communicationRecord) → no Change, no note', () => {
    render(<OutlookPane initial={savedEmail(FILED, COMM_ID, null)} />);
    expect(screen.getByText('Acme v. Beta')).toBeInTheDocument();
    expect(changeButton()).toBeNull();
    expect(screen.queryByText(NOTE)).toBeNull();
  });

  it('after a save: Change in the saved bar opens on C’s record, and only once the re-read names it', async () => {
    mockFetch.mockImplementation(async (url: string) =>
      String(url).includes('/api/office/save')
        ? response(202, { jobId: 'job-r1', statusUrl: '/x', streamUrl: '/x/stream', status: 'Queued', duplicate: false })
        : String(url).includes('/api/office/jobs/')
          ? response(200, { jobId: 'job-r1', status: 'Completed', result: { artifact: { type: 'Document', id: EML_ID } } })
          : response(200, { data: {} })
    );
    render(<OutlookPane initial={undefined} />);
    fireEvent.click(screen.getByRole('button', { name: 'Pick matter' }));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(screen.getByText('Saved to Spaarke')).toBeInTheDocument());

    identitySettles(savedEmail(FILED, COMM_ID, null));
    expect(changeButton()).toBeNull();

    identitySettles(savedEmail(FILED, COMM_ID, MOVED));
    await changeComesBackWith({ kind: 'cancelled' });
    expect(mockOpen).toHaveBeenCalledWith(expect.objectContaining({ currentRecord: MOVED }));
  });
});

// ── Task 157 fix round 2 ────────────────────────────────────────────────────────────────────────────────────────────

describe('fix round 2, finding 2: an unfinished move re-reads the filing', () => {
  it('unfinished (C moved, its documents or its confirm did not follow) → the identity is re-read and the new filing shown', async () => {
    render(<OutlookPane initial={savedEmail(FILED)} />);
    await changeComesBackWith({ kind: 'unfinished' });
    expect(retry).toHaveBeenCalledTimes(1);
    identitySettles(savedEmail(MOVED));
    expect(screen.getByText('Delta v. Echo')).toBeInTheDocument();
    expect(screen.queryByText('Acme v. Beta')).toBeNull();
  });
});

// ── Task 157 fix round 4 ────────────────────────────────────────────────────────────────────────────────────────────

describe('fix round 4: an unfinished outcome ends the dialog, so the pane says so', () => {
  const UNFINISHED_TEXT =
    "The filing change did not finish. The filing shown is the email's current filing; use Change to try again.";
  /** The visible notice (never the sr-only live region copy of the announcement). */
  const visibleNotice = () => screen.queryAllByText(UNFINISHED_TEXT).filter(el => !el.closest('.sr-only'));

  it('unfinished → the visible message is shown after the re-read, beside the filing the re-read returned', async () => {
    render(<OutlookPane initial={savedEmail(FILED)} />);
    expect(visibleNotice()).toHaveLength(0);
    await changeComesBackWith({ kind: 'unfinished' });
    expect(retry).toHaveBeenCalledTimes(1);
    identitySettles(savedEmail(MOVED));

    expect(visibleNotice()).toHaveLength(1);
    expect(screen.getByText('Delta v. Echo')).toBeInTheDocument();
    expect(changeButton()).toBeInTheDocument();
  });

  it('unfinished → the message is shown once (the MessageBar is its only copy; no second sr-only announcement)', async () => {
    render(<OutlookPane initial={savedEmail(FILED)} />);
    await changeComesBackWith({ kind: 'unfinished' });
    expect(screen.getAllByText(UNFINISHED_TEXT)).toHaveLength(1);
  });

  it.each<[string, RefileOutcome]>([
    ['refused', { kind: 'refused', detail: 'You need Append To on Delta v. Echo.' }],
    ['error', { kind: 'error', message: 'Something failed.' }],
    ['cancelled', { kind: 'cancelled' }],
    ['unavailable', { kind: 'unavailable' }],
    ['changed', { kind: 'changed', record: MOVED, documentsLeftBehind: 0 }],
    ['cleared', { kind: 'cleared', documentsLeftBehind: 0 }],
  ])('%s → no unfinished message', async (_label, outcome) => {
    render(<OutlookPane initial={savedEmail(FILED)} />);
    await changeComesBackWith(outcome);
    expect(screen.queryAllByText(UNFINISHED_TEXT)).toHaveLength(0);
  });

  it('the next Change clears the message', async () => {
    render(<OutlookPane initial={savedEmail(FILED)} />);
    await changeComesBackWith({ kind: 'unfinished' });
    identitySettles(savedEmail(MOVED));
    expect(visibleNotice()).toHaveLength(1);

    mockOpen.mockResolvedValueOnce({ kind: 'cancelled' });
    fireEvent.click(changeButton()!);
    await waitFor(() => expect(mockOpen).toHaveBeenCalledTimes(2));
    await act(async () => {
      for (let i = 0; i < 5; i++) await Promise.resolve();
    });
    expect(visibleNotice()).toHaveLength(0);
  });
});

describe('fix round 1, finding 6: File to record on a saved attachment files the email', () => {
  it('says so before the PUT, once a record is picked; nothing is sent until File to record', async () => {
    mockFetch.mockImplementation(async (url: string) => {
      const u = String(url);
      if (u.includes('/api/office/save')) {
        return response(202, { jobId: 'job-1', statusUrl: '/api/office/jobs/job-1', streamUrl: '/s', status: 'Queued', duplicate: false });
      }
      if (u.includes('/api/office/jobs/job-1')) {
        return response(200, {
          jobId: 'job-1',
          status: 'Completed',
          result: { artifact: { type: 'Document', id: 'dddddddd-0000-0000-0000-0000000000a1' } },
        });
      }
      return response(200, { data: {} });
    });
    render(<OutlookPane initial={undefined} attachments={[pdf('A.pdf')]} />);
    fireEvent.click(screen.getByRole('checkbox', { name: 'Save the email' }));
    fireEvent.click(screen.getByRole('checkbox', { name: 'Select A.pdf' }));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    const section = await screen.findByTestId('attachments-only-file-to-record');
    expect(within(section).queryByTestId('attachments-only-files-the-email')).toBeNull();

    fireEvent.click(within(section).getByRole('button', { name: 'Pick matter' }));
    expect(within(section).getByTestId('attachments-only-files-the-email')).toHaveTextContent(
      'This files the email and its saved files to Gamma Merger.'
    );
    expect(mockFetch.mock.calls.some(([, init]) => (init as RequestInit | undefined)?.method === 'PUT')).toBe(false);
  });
});
